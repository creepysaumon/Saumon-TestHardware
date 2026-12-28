// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using Saumon.Workers;

namespace Saumon.Core;

/// Autorisation d'écriture donnée par l'utilisateur : une campagne, un support, un volume, un emplacement, des usages et un nombre d'octets.
/// Cap est la valeur affichée et acceptée ; rien de ce qui change ensuite (espace libéré, autre durée) ne peut l'augmenter.
/// BackupConfirmed : l'utilisateur a aussi confirmé ses sauvegardes, après une donnée fausse relevée avant At. Ce n'est pas une autorisation d'écrire.
public sealed record WriteConsent(string Campaign, string Disk, string Support, string Volume, string Root, string Folder, bool Ssd, bool Board, long Cap, bool BackupConfirmed, DateTime At)
{
    /// Raison pour laquelle cette autorisation ne couvre pas l'écriture demandée, ou null.
    public string? Mismatch(string campaign, bool board, DiskInfo d, string folder, string support, string? volume) =>
        Campaign != campaign ? "l'autorisation d'écriture vient d'une autre campagne"
        : !(board ? Board : Ssd) ? "cette écriture ne fait pas partie de ce que vous avez autorisé"
        : Disk != d.Key || Root != d.TestPath || Support != support ? "le disque n'est plus celui que vous avez autorisé"
        : volume == null || Volume != volume ? $"{Root} ne désigne plus le volume que vous avez autorisé"
        : Folder != folder ? "l'emplacement du fichier d'essai n'est plus celui que vous avez autorisé"
        : Cap < DiskTest.MinBytes ? "la limite autorisée est trop petite pour un essai"
        : null;
}

/// Campagne acceptée : tests à lancer, autorisations d'écriture et raisons des écritures écartées. Ne sert qu'une fois.
public sealed class CampaignPlan
{
    int _started;
    public required string Id { get; init; }
    public required IReadOnlyList<TestDef> Tests { get; init; }
    /// Par support (clé du disque).
    public IReadOnlyDictionary<string, WriteConsent> Consents { get; init; } = new Dictionary<string, WriteConsent>();
    /// Supports sur lesquels aucune écriture n'a pu être proposée, avec la raison.
    public IReadOnlyDictionary<string, string> Refused { get; init; } = new Dictionary<string, string>();
    /// Vrai une seule fois : un plan déjà lancé ne rouvre jamais son budget.
    public bool TryStart() => Interlocked.Exchange(ref _started, 1) == 0;
}

public enum AskKind { Start, Write, Backup, Replay }
/// Non est la réponse par défaut de toute question sur une écriture. Cancel : la campagne entière est abandonnée.
public enum Answer { No, Yes, Cancel }

/// Question posée à l'utilisateur. Cap : octets affichés dans Text, et rien d'autre ; 0 si la question ne porte pas sur une écriture.
public sealed record Ask(AskKind Kind, string Title, string Text, string Disk = "", long Cap = 0);

/// Écriture déclarée dans un fichier de campagne : ce disque, ce volume, cet emplacement et ce nombre d'octets, rien d'autre.
public sealed record DeclaredWrite(string Disk, string Root, long MaxBytes, string Folder);

/// Décision de campagne, commune à la fenêtre et à la recette : une question par support, une limite calculée une seule fois en octets.
public static class WriteApproval
{
    public const string Declined = "vous n'avez pas autorisé l'écriture d'un fichier temporaire";
    public const string StartText = "Ces tests poussent le PC à fond. Un composant instable peut provoquer un écran bleu ou un arrêt brutal.\n\nEnregistrez votre travail et fermez vos applications avant de continuer. Si le PC s'arrête, rouvrez Saumon-TestHardware : il saura quel test était en cours.";

    public static bool IsSsd(TestDef t) => t.Workers is [("disk", _)];
    public static bool IsActiveBoard(TestDef t) => t.Id == "board" && t.Seconds > 10;

    /// Plafond du profil sur un support : celui de son test SSD, qui comprend alors le parcours carte mère, ou celui du parcours seul.
    public static long ProfileCap(TestDef? ssd) => ssd != null ? DiskProfile.For(ssd.Seconds).Cap : DiskProfile.BoardCap;

    /// Limite d'écriture : la plus petite entre le profil et la moitié de l'espace au-delà de la réserve, en blocs entiers.
    /// 0 et une raison si l'espace est illisible ou insuffisant.
    public static (long Cap, string? Why) Limit(long profile, long? free, long reserve)
    {
        if (free is not { } f) return (0, "l'espace libre est illisible");
        long cap = Math.Min(profile, DiskArgs.SpaceCap(f, reserve)) / WriteBudget.Block * WriteBudget.Block;
        return cap >= DiskTest.MinBytes ? (cap, null) : (0, $"pas assez d'espace libre pour un essai sûr ({DiskSummary.AtLeast(f)} libres, réserve de {DiskSummary.Size(reserve)} gardée)");
    }

    /// Pose les questions et renvoie la campagne à lancer, ou null si elle est abandonnée. Aucun disque n'est écrit ici.
    public static CampaignPlan? Decide(IReadOnlyList<TestDef> asked, IReadOnlyList<DiskInfo> disks, IReadOnlyList<TestResult> history, Func<string, DateTime?> since, RunnerHost host, Func<Ask, Answer> ask)
    {
        var tests = asked.ToList();
        if (tests.Count == 0) return null;
        if (tests.Any(t => t.Workers.Length > 0 || IsActiveBoard(t)) && ask(new(AskKind.Start, "Avant de commencer", StartText)) != Answer.Yes) return null;
        string id = Guid.NewGuid().ToString("N");
        var consents = new Dictionary<string, WriteConsent>();
        var refused = new Dictionary<string, string>();
        foreach (var d in disks.DistinctBy(d => d.Key))
        {
            var ssd = tests.FirstOrDefault(t => IsSsd(t) && t.Key == d.Key);
            var board = tests.FirstOrDefault(t => IsActiveBoard(t) && t.BoardDisk == d.Key);
            if (ssd == null && board == null) continue;
            void NoBoard(string why) { if (board != null) tests[tests.IndexOf(board)] = board with { BoardDisk = null, BoardDiskWhy = why }; }

            string folder = (ssd ?? board)!.Folder;
            // Une cible douteuse n'est jamais proposée : rien à accepter, la raison est donnée dans le résultat.
            var (volume, tag, cap, reserve, why) = Examine(d, ssd, host);
            if (why != null) { refused[d.Key] = why; NoBoard(why); continue; }

            string what = DiskSafety.Announce(d, cap, ssd != null ? Diagnosis.Duration(ssd.Seconds) : "préparation du parcours carte mère", reserve, folder)
                + (ssd == null || board == null ? "" : " Le parcours carte mère préparera lui aussi un fichier temporaire sur ce disque : ses écritures sont comprises dans cette limite."
                    + (cap < 2 * DiskTest.MinBytes ? " L'espace libre ne suffit que pour l'un des deux essais : l'autre ne sera pas lancé sur ce disque." : ""));
            var answer = ask(new(AskKind.Write, "Écritures de test sur un disque", what + "\n\nAutoriser ces écritures de test ?", d.Key, cap));
            if (answer == Answer.Cancel) return null;
            bool backup = false;
            if (answer == Answer.Yes && DiskSafety.BackupFirst(history, d.Key, since(d.Key), host.HistoryLost) is { } bad)
            {
                var safe = ask(BackupQuestion(bad, d.Key));
                if (safe == Answer.Cancel) return null;
                backup = safe == Answer.Yes;
                if (!backup) answer = Answer.No;
            }
            if (answer != Answer.Yes)
            {
                // Refus : aucun chemin de la campagne n'écrit sur ce support. Le reste du parcours carte mère continue sans SSD.
                if (ssd != null) tests.Remove(ssd);
                NoBoard(Declined);
                continue;
            }
            consents[d.Key] = new WriteConsent(id, d.Key, DiskSafety.Tag(volume!), tag!, d.TestPath, folder, ssd != null, board != null, cap, backup, DateTime.Now);
        }
        return tests.Count == 0 ? null : new CampaignPlan { Id = id, Tests = tests, Consents = consents, Refused = refused };
    }

    /// Contrôles d'un support avant toute autorisation, communs à la fenêtre et au mode sans interface. Rien n'est écrit ici. Why null : une écriture peut être autorisée, jusqu'à Cap octets.
    static (Native.DiskId? Volume, string? Tag, long Cap, long Reserve, string? Why) Examine(DiskInfo d, TestDef? ssd, RunnerHost host)
    {
        var volume = host.DiskOfVolume(d.TestPath);
        string? tag = host.VolumeTag(d.TestPath);
        string? why = !d.Testable ? d.Untestable : DiskSafety.Moved(d, volume, host.DiskOfPhysical(d.Number)) ?? (tag == null ? $"le volume {d.TestPath} n'est pas identifiable" : null);
        long reserve = host.Reserve(d.TestPath), cap = 0;
        if (why == null) (cap, why) = Limit(ProfileCap(ssd), host.Free(d.TestPath), reserve);
        return (volume, tag, cap, reserve, why);
    }

    /// Campagne sans interface : chaque écriture a été écrite d'avance par l'utilisateur, avec son disque, son volume et ses octets. Aucune question n'est posée, et aucune réponse n'est supposée :
    /// ce qui demanderait une confirmation (vos sauvegardes, après une donnée fausse) est refusé. Un seul refus empêche tout le lancement. Rien n'est écrit ici.
    public static (CampaignPlan? Plan, List<(string Disk, string Why)> Refused) Declare(IReadOnlyList<TestDef> tests, IReadOnlyList<DiskInfo> disks, IReadOnlyList<TestResult> history, Func<string, DateTime?> since, RunnerHost host, IReadOnlyList<DeclaredWrite> declared)
    {
        string id = Guid.NewGuid().ToString("N");
        var consents = new Dictionary<string, WriteConsent>();
        var refused = new List<(string, string)>();
        foreach (string key in tests.Where(IsSsd).Select(t => t.Key).Concat(tests.Where(IsActiveBoard).Select(t => t.BoardDisk).OfType<string>()).Distinct())
        {
            var ssd = tests.FirstOrDefault(t => IsSsd(t) && t.Key == key);
            var board = tests.FirstOrDefault(t => IsActiveBoard(t) && t.BoardDisk == key);
            var d = disks.FirstOrDefault(x => x.Key == key);
            // Un même disque visé deux fois : une seule limite, la plus petite des deux.
            var asked = declared.Where(w => w.Disk == key).ToList();
            string? Refusal(out WriteConsent? ok)
            {
                ok = null;
                if (d == null) return "ce disque n'est pas présent";
                if (!d.Stable) return "ce disque n'a pas de numéro de série : il ne peut pas être reconnu avec certitude sans la fenêtre";
                if (asked.Count == 0 || asked.Any(w => w.Root != d.TestPath || w.Folder != asked[0].Folder)) return "l'autorisation déclarée ne désigne pas ce volume, ou deux emplacements différents";
                if (new[] { ssd, board }.OfType<TestDef>().Any(t => t.Folder != asked[0].Folder)) return "l'emplacement du fichier d'essai n'est pas celui déclaré";
                var (volume, tag, cap, _, why) = Examine(d, ssd, host);
                if (why != null) return why;
                if (asked[0].Folder != "" && host.CheckFolder(d.TestPath, asked[0].Folder) is { } folder) return folder;
                if (DiskSafety.WriteBlock(d, host.Health(d) ?? d.Nvme, d.Nvme) is { } risk) return risk;
                if (DiskSafety.BackupFirst(history, key, since(key), host.HistoryLost) is { } bad) return $"{bad}. Il faut d'abord confirmer dans la fenêtre que vos fichiers sont sauvegardés ailleurs : un fichier de campagne ne peut pas le faire à votre place";
                cap = Math.Min(cap, asked.Min(w => w.MaxBytes)) / WriteBudget.Block * WriteBudget.Block;
                if (cap < DiskTest.MinBytes * (ssd != null && board != null ? 2 : 1)) return "la limite d'écriture est trop petite pour les essais demandés sur ce disque";
                ok = new WriteConsent(id, key, DiskSafety.Tag(volume!), tag!, d.TestPath, asked[0].Folder, ssd != null, board != null, cap, false, DateTime.Now);
                return null;
            }
            if (Refusal(out var consent) is { } no) refused.Add((key, no)); else consents[key] = consent!;
        }
        return refused.Count > 0 ? (null, refused) : (new CampaignPlan { Id = id, Tests = tests, Consents = consents }, refused);
    }

    /// Rejeu d'un motif : autorisation neuve et limitée à 256 Mio. Un écart déjà relevé demande aussi la confirmation des sauvegardes.
    public static (WriteConsent? Consent, string? Why) DecideReplay(DiskFault fault, DiskInfo d, string folder, IReadOnlyList<TestResult> history, DateTime? since, RunnerHost host, Func<Ask, Answer> ask)
    {
        var volume = host.DiskOfVolume(d.TestPath);
        string? tag = host.VolumeTag(d.TestPath);
        if (!d.Testable) return (null, d.Untestable);
        if ((DiskSafety.Moved(d, volume, host.DiskOfPhysical(d.Number)) ?? (tag == null ? $"le volume {d.TestPath} n'est pas identifiable" : null) ?? DiskSafety.WriteBlock(d, host.Health(d) ?? d.Nvme, d.Nvme)) is { } risk) return (null, risk);
        long reserve = host.Reserve(d.TestPath);
        var (cap, why) = Limit(DiskTest.MinBytes, host.Free(d.TestPath), reserve);
        if (why != null) return (null, why);
        if (ask(new(AskKind.Replay, "Refaire ce motif", $"Refaire ce motif ?\n\n{DiskText.Fault(fault)}\n\n{DiskSafety.Announce(d, cap, "30 s environ", reserve, folder)} "
            + "L'écart d'origine reste dans l'historique et ce rejeu ne donne aucune durée acquise.\n\nAutoriser ces écritures de test ?", d.Key, cap)) != Answer.Yes) return (null, null);
        bool backup = false;
        if (DiskSafety.BackupFirst(history, d.Key, since, host.HistoryLost) is { } bad && !(backup = ask(BackupQuestion(bad, d.Key)) == Answer.Yes)) return (null, null);
        return (new WriteConsent(Guid.NewGuid().ToString("N"), d.Key, DiskSafety.Tag(volume!), tag!, d.TestPath, folder, true, false, cap, backup, DateTime.Now), null);
    }

    static Ask BackupQuestion(string bad, string disk) => new(AskKind.Backup, "Vos données d'abord", $"Attention, {bad}.\n\nVos fichiers importants de ce disque sont-ils sauvegardés ailleurs ?", disk);
}
