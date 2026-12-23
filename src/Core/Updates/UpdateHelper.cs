// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.ComponentModel;
using System.Diagnostics;

namespace Saumon.Core.Updates;

/// Version lancée par l'auxiliaire.
public interface IUpdateChild
{
    int Pid { get; }
    bool Exited { get; }
    /// Demande de fermeture ordinaire, comme la croix de la fenêtre. Jamais d'arrêt forcé.
    void AskClose();
}

/// Ce que l'auxiliaire demande à Windows. La recette le remplace.
public class UpdateSystem
{
    /// Attend la fin de ce processus précis (numéro et heure de départ). Vrai s'il est terminé.
    public virtual bool WaitExit(int pid, DateTime startUtc, TimeSpan max)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return Math.Abs((p.StartTime.ToUniversalTime() - startUtc).TotalSeconds) > 1 || p.WaitForExit(max); // autre heure de départ : numéro réutilisé, l'instance attendue est finie
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return true; }
        catch (Win32Exception) { return false; }
    }

    public virtual bool InUse(string file) => Installation.InUse(file);

    public virtual IUpdateChild Launch(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return new Child(Process.Start(psi)!);
    }

    public virtual void Pause(TimeSpan t) => Thread.Sleep(t);
    public virtual TimeSpan Elapsed => _sw.Elapsed;
    readonly Stopwatch _sw = Stopwatch.StartNew();

    sealed class Child(Process p) : IUpdateChild
    {
        public int Pid { get; } = p.Id;
        public bool Exited => p.HasExited;
        public void AskClose() { try { p.CloseMainWindow(); } catch (InvalidOperationException) { } }
    }
}

public enum HelperEnd { Confirmed, Restored, Unchanged, Blocked }

/// Auxiliaire : la copie vérifiée de l'ancien exécutable, lancée depuis le dossier de travail, donc hors des fichiers à remplacer.
/// Il ne reçoit qu'un identifiant : la cible se déduit de son propre emplacement, le contenu est de nouveau authentifié avec ses propres clés.
public sealed class UpdateHelper(UpdateSystem sys, TrustedKeys keys, Action<string> say)
{
    public const string Apply = "--maj-appliquer", Restore = "--maj-restaurer", After = "--apres-maj";

    public TimeSpan ParentMax { get; init; } = TimeSpan.FromSeconds(60);
    public TimeSpan FreeMax { get; init; } = TimeSpan.FromSeconds(45);
    /// Lecture du matériel et du journal de Windows comprise, sur un PC lent.
    public TimeSpan ConfirmMax { get; init; } = TimeSpan.FromMinutes(3);
    public TimeSpan CloseMax { get; init; } = TimeSpan.FromMinutes(10);
    /// Recette : suit chaque étape durable de la transaction.
    internal Action<string>? Cut { get; set; }
    internal Action<UpdateTransaction>? Opened { get; set; }
    static readonly TimeSpan Beat = TimeSpan.FromMilliseconds(200);

    bool Until(Func<bool> done, TimeSpan max)
    {
        for (var end = sys.Elapsed + max; !done(); sys.Pause(Beat)) if (sys.Elapsed > end) return false;
        return true;
    }

    /// Installation d'où cette copie a été sortie, si elle est dans « …\Saumon-TestHardware-mise-a-jour\ancien ». Sinon null.
    public static string? Home(string baseDir)
    {
        var here = new DirectoryInfo(Path.TrimEndingDirectorySeparator(baseDir));
        return here.Name == UpdateTransaction.Backup && here.Parent is { Name: UpdateTransaction.FolderName, Parent: { } home } ? home.FullName : null;
    }

    /// ready : appelé dès que l'auxiliaire tient la place, pour que la fenêtre puisse se fermer.
    public HelperEnd RunApply(string dir, string id, Action ready)
    {
        if (UpdateTransaction.Open(dir).Tx is not { } tx || tx.Journal.Id != id || tx.Journal.Stage != Stage.Engaged) return HelperEnd.Unchanged;
        ready();
        say($"Fermeture de l'application avant l'installation de la version {tx.Journal.To}…");
        bool gone = sys.WaitExit(tx.Journal.Parent, tx.Journal.ParentStart, ParentMax);
        // Relu : la fenêtre a pu renoncer entre-temps.
        if (UpdateTransaction.Open(dir).Tx is not { } now || now.Journal.Id != id || now.Journal.Stage != Stage.Engaged) return HelperEnd.Unchanged;
        if (Cut != null) now.Cut = Cut;
        Opened?.Invoke(now);
        return Continue(now, gone);
    }

    internal HelperEnd Continue(UpdateTransaction tx, bool parentGone)
    {
        if (!parentGone) { tx.Move(Stage.Ready, "La fenêtre ne s'est pas fermée à temps. Rien n'a été remplacé."); return HelperEnd.Unchanged; }
        // Autre fenêtre, test lancé à la main : on diffère, on n'arrête personne.
        if (!Until(() => !sys.InUse(tx.Exe), FreeMax)) return Later(tx, "Une autre fenêtre ou un test utilisait encore l'application. Rien n'a été remplacé : fermez-la, puis réessayez.");
        if (tx.VerifyStaged(keys) is { Length: > 0 } why) { tx.Move(Stage.Restored, $"Le fichier reçu n'a pas pu être vérifié ({why}). Votre version actuelle est conservée."); Open(tx); return HelperEnd.Unchanged; }
        if (!tx.AllOld) { tx.Move(Stage.Restored, "Les fichiers de l'application ont changé entre-temps. Rien n'a été remplacé."); Open(tx); return HelperEnd.Unchanged; }

        say($"Installation de la version {tx.Journal.To}. N'éteignez pas le PC : cela prend quelques secondes…");
        try { tx.Replace(); tx.Move(Stage.Relaunched); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return RunRestore(tx, $"Le remplacement a échoué ({e.Message.TrimEnd('.')}).", false); }

        say($"Ouverture de la version {tx.Journal.To} et vérification…");
        IUpdateChild child;
        try { child = sys.Launch(tx.Exe, After, tx.Journal.Id); }
        catch (Exception e) when (e is Win32Exception or IOException or InvalidOperationException) { return RunRestore(tx, $"La version {tx.Journal.To} n'a pas pu être lancée ({e.Message.TrimEnd('.')}).", true); }
        Until(() => tx.Confirmed(child.Pid) || child.Exited, ConfirmMax);
        if (tx.Confirmed(child.Pid)) { Note(tx, Stage.Confirmed, ""); return HelperEnd.Confirmed; }
        string reason = child.Exited ? $"La version {tx.Journal.To} s'est fermée avant d'être prête." : $"La version {tx.Journal.To} n'a pas confirmé son démarrage à temps.";
        if (!child.Exited)
        {
            child.AskClose();
            say($"{reason} Fermez sa fenêtre : l'ancienne version sera alors rétablie automatiquement.");
            if (!Until(() => child.Exited, CloseMax)) { Note(tx, Stage.Restoring, reason, true); return HelperEnd.Blocked; }
        }
        return RunRestore(tx, reason, true);
    }

    /// Journal impossible à écrire (disque plein) : la suite est quand même tentée. Les empreintes des fichiers suffisent à la prochaine ouverture.
    static void Note(UpdateTransaction tx, Stage to, string? reason = null, bool? faulty = null) { try { tx.Move(to, reason, faulty); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }

    HelperEnd Later(UpdateTransaction tx, string why) { tx.Move(Stage.Ready, why); Open(tx); return HelperEnd.Unchanged; }

    /// Une seule relance, sans condition : si elle échoue aussi, l'utilisateur ouvre l'application lui-même.
    void Open(UpdateTransaction tx) { try { sys.Launch(tx.Exe, After, tx.Journal.Id); } catch (Exception e) when (e is Win32Exception or IOException or InvalidOperationException) { } }

    /// Rétablit l'ancienne version, puis la rouvre une fois. Bloqué : rien n'est écrasé, sauvegarde et journal restent en place.
    public HelperEnd RunRestore(UpdateTransaction tx, string reason, bool faulty)
    {
        say($"{reason} Retour à la version {tx.Journal.From}…");
        Note(tx, Stage.Restoring, reason, faulty);
        // Seul l'exécutable peut être tenu par un processus ; absent, il ne l'est pas.
        if (!Until(() => !sys.InUse(tx.Exe), FreeMax)) return HelperEnd.Blocked;
        try { tx.Restore(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (tx.RestoreObstacle() is { Length: > 0 } why) Note(tx, Stage.Blocked, $"{reason} Le retour à la version {tx.Journal.From} n'est pas possible : {why}.");
            return HelperEnd.Blocked;
        }
        Note(tx, Stage.Restored);
        Open(tx);
        return HelperEnd.Restored;
    }

    /// Marche à suivre quand l'automatisme s'arrête, avec l'emplacement exact.
    public static string Procedure(string dir) => $"1. Fermez toutes les fenêtres de Saumon-TestHardware.\n2. Ouvrez « {Path.Combine(dir, UpdateTransaction.FolderName, UpdateTransaction.Backup, Package.Exe)} » et choisissez « Restaurer l'ancienne version ».\n\nSi cela ne suffit pas, décompressez de nouveau le fichier .zip de la version voulue par-dessus. Vos résultats et réglages sont à part et ne sont pas touchés.";
}

public enum StartAction { Open, Wait, Restore }

/// Première chose faite à l'ouverture, avant la fenêtre : reconnaître une mise à jour inachevée.
public static class UpdateStart
{
    public static (StartAction Action, UpdateTransaction? Tx) Decide(string dir, UpdateGate gate, string? after)
    {
        var (state, tx) = UpdateTransaction.Open(dir);
        if (after != null && tx?.Journal.Id == after) return (StartAction.Open, tx);
        if (gate.UpdateActive) return (StartAction.Wait, tx);
        if (state != FolderState.Mine || tx!.Journal.Stage is Stage.Download or Stage.Ready or Stage.Confirmed or Stage.Restored) return (StartAction.Open, tx);
        try
        {
            // L'auxiliaire a disparu (coupure, fermeture forcée). La nouvelle version avait-elle eu le temps de confirmer ?
            if (tx.Journal.Stage == Stage.Relaunched && tx.Confirmed(null)) { tx.Move(Stage.Confirmed, ""); return (StartAction.Open, tx); }
            if (tx.AllOld) { tx.Move(Stage.Restored, tx.Journal.Reason != "" ? null : "L'installation a été interrompue."); return (StartAction.Open, tx); }
            if (tx.RestoreObstacle() is { Length: > 0 } why)
            {
                if (tx.Journal.Stage != Stage.Blocked) tx.Move(Stage.Blocked, $"La mise à jour vers la version {tx.Journal.To} a été interrompue, et le retour automatique n'est pas possible : {why}.");
                return (StartAction.Open, tx);
            }
            return (StartAction.Restore, tx);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (StartAction.Open, tx); }
    }
}
