// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

namespace Saumon.Core;

/// Point de départ choisi par l'utilisateur : ce qu'il a vu, pas une cause.
public enum Symptom { Freeze, RamErrors, SharedGpu, SlowDisk, Reboot, AfterSleep }

/// Où en est une étape. Partial : essai fait, mais incomplet ou sans travail vérifié.
public enum StepState { ToDo, Clean, Partial, Fault, Incident }

/// Étape du parcours. Id : essai à préparer ; « lire » ou « comparer » : lecture seule, sans charge.
public sealed record IsolationStep(string Id, string Name, string IfClean, string IfFault)
{
    public StepState State { get; init; }
    /// Dernier essai de cette étape, avec les mêmes pièces et les mêmes réglages.
    public TestResult? Last { get; init; }
    public bool Reading => Id is Isolation.Read or Isolation.Inventory;
    public string StateText => State switch
    {
        StepState.Clean => $"fait le {Last!.Start:dd/MM à HH:mm}, aucun écart en {PlanText.Length(Last.Seconds)}",
        StepState.Partial => $"essai du {Last!.Start:dd/MM à HH:mm} incomplet : rien n'est conclu",
        StepState.Fault => $"écart vérifié le {Last!.Start:dd/MM à HH:mm}",
        StepState.Incident => $"incident le {Last!.Start:dd/MM à HH:mm}, sans écart de calcul démontré",
        _ => Reading ? "à lire" : "pas encore fait",
    };
}

/// Parcours calculé sur les résultats présents. Next null : aucune charge proposée, Conclusion dit pourquoi.
public sealed record IsolationPlan(Symptom Symptom, string Title, IReadOnlyList<IsolationStep> Steps, IsolationStep? Next, string Why, string Conclusion, IReadOnlyList<string> Facts)
{
    /// Durée de charge encore possible si toutes les étapes restantes étaient faites.
    public int Remaining => Steps.Count(s => !s.Reading && s.State is StepState.ToDo or StepState.Partial) * Isolation.Seconds;
}

/// « Isoler l'origine du problème » : propose un essai à la fois, le plus utile pour départager deux explications. Rien n'est jamais enchaîné ni lancé d'office.
public static class Isolation
{
    public const string Read = "lire", Inventory = "comparer";
    /// Même durée et même graine pour toutes les étapes de charge : sinon la comparaison ne voudrait rien dire.
    public const int Seconds = 480;
    public const ulong Seed = 7919;

    public static string Label(Symptom s) => s switch
    {
        Symptom.Freeze => "Le PC ou un jeu se fige",
        Symptom.RamErrors => "Le test de mémoire a trouvé des erreurs",
        Symptom.SharedGpu => "Erreurs sur une carte graphique intégrée au processeur",
        Symptom.SlowDisk => "Un disque est lent, ou tout se fige pendant un chargement",
        Symptom.Reboot => "Le PC s'éteint ou redémarre d'un coup",
        _ => "Problème juste après une mise en veille",
    };

    static IsolationStep Cpu => new("cpu", "Processeur seul", "le processeur seul tient cette charge", "le défaut apparaît sans la carte graphique ni la charge combinée : processeur, mémoire, réglages du BIOS ou alimentation du processeur");
    static IsolationStep Ram => new("ram", "Mémoire vive seule", "aucun écart sur la zone vérifiée, une petite partie de la mémoire", "le défaut apparaît sans la carte graphique : barrette, emplacement, réglages de la mémoire ou contrôleur du processeur");
    static IsolationStep Gpu => new("gpu", "Carte graphique seule", "les calculs de la carte seule sont justes ; le rendu 3D d'un jeu n'est pas vérifié", "le défaut apparaît avec la carte seule : carte, pilote, liaison ou alimentation de la carte");
    static IsolationStep CpuGpu => new(TestDef.CpuGpu, "Processeur et carte graphique ensemble", "les deux tiennent ensemble cette charge", "si les essais séparés étaient bons, le défaut ne vient qu'ensemble : alimentation, refroidissement, pilote ou carte mère restent possibles, sans pouvoir choisir");
    static IsolationStep RamGpu => new(TestDef.RamGpu, "Mémoire vive et carte graphique ensemble", "les deux tiennent ensemble cette charge", "si les essais séparés étaient bons, le défaut ne vient qu'ensemble : mémoire partagée, contrôleur, alimentation ou refroidissement restent possibles");
    static IsolationStep CpuRam => new(TestDef.CpuRam, "Processeur et mémoire ensemble", "les deux tiennent ensemble cette charge", "comparé au processeur seul, la mémoire ou son contrôleur devient une piste plus forte, sans désigner de barrette");
    static IsolationStep Events => new(Read, "Lire les incidents déjà relevés, sans aucune charge", "", "");
    static IsolationStep Parts => new(Inventory, "Comparer les pièces avant et après, sans aucune charge", "", "");

    static IsolationStep[] Steps(Symptom s) => s switch
    {
        Symptom.Freeze => [Events, Cpu, Gpu, CpuGpu, RamGpu],
        Symptom.RamErrors => [Events, Ram, Cpu, CpuRam],
        Symptom.SharedGpu => [Events, Ram, Gpu, RamGpu],
        Symptom.Reboot => [Events, Cpu, Gpu, Ram, CpuGpu],
        _ => [Events, Parts, Gpu],
    };

    public static bool Pair(string id) => id is TestDef.CpuGpu or TestDef.RamGpu or TestDef.CpuRam;

    /// disk : disque concerné pour « lent », sinon ignoré. gpuCard : carte choisie, ou null pour la première disponible. L'une ou l'autre n'est jamais remplacée en silence.
    public static IsolationPlan For(Symptom s, Diagnosis d, IReadOnlyList<TestResult> results, SystemInfo sys, string? gpuCard = null, string? disk = null)
    {
        var card = Card(sys, gpuCard);
        IEnumerable<IsolationStep> steps = Steps(s);
        var facts = new List<string>();
        var target = s == Symptom.SlowDisk ? sys.Disks.FirstOrDefault(x => x.Key == disk) : null;
        if (s == Symptom.SlowDisk)
            steps = target == null ? [Events] : [Events, new(target.Key, $"Disque {target.Title} seul", "les données du fichier d'essai sont justes ; les vitesses avant, pendant et après sont dans le détail", "une donnée fausse passe avant tout : sauvegardez vos fichiers")];
        if (card == null && steps.Any(NeedsCard)) { facts.Add(gpuCard != null ? "La carte graphique choisie n'est pas disponible : ses étapes sont retirées, aucune autre carte ne la remplace." : "Aucune carte graphique testable : ses étapes sont retirées."); steps = steps.Where(x => !NeedsCard(x)); }
        else if (card != null && steps.Any(NeedsCard)) facts.Add($"Carte graphique visée à toutes les étapes : {card.Name}.");
        var valid = results.Where(r => !Proofs.Simulated(r) && (d.ResetAt is not { } reset || Period.ToUtc(r.Start) > Period.ToUtc(reset))).ToList();
        var list = steps.Select(x => Fill(x, valid, sys, card)).ToList();
        string title = Label(s);
        IsolationPlan Plan(IsolationStep? next, string why, string conclusion) => new(s, title, list, next, why, conclusion, facts);

        // 1. Données en danger : aucune charge, la sauvegarde d'abord.
        if (Summary.Of(d, sys, results) is { Urgent: true } urgent) return Plan(null, "", $"{urgent.First} Aucun essai n'est proposé avant. Une fois la sauvegarde faite, l'onglet « Historique » donne la vérification suivante, composant par composant.");
        if (s == Symptom.SlowDisk)
        {
            if (target == null) return Plan(null, "", "Choisissez d'abord le disque concerné.");
            if ((DiskSafety.WriteBlock(target, target.Nvme, target.Nvme) ?? DiskSafety.HistoryBlock(valid, target.Key, null)) is { } block) return Plan(null, "", $"Essai d'écriture écarté : {block}. L'état du disque reste consultable.");
        }
        // 2. Arrêt du PC ou incident grave récent pendant un essai : jamais une charge plus forte dans la foulée.
        var crash = valid.LastOrDefault(r => r.Status == TestStatus.PcCrash);
        bool shaken = crash != null && !valid.Any(r => r.Start > crash.Start && r.Status == TestStatus.Ok);
        if (shaken) facts.Add($"L'essai « {crash!.Name} » du {crash.Start:dd/MM à HH:mm} a été coupé, puis Windows a redémarré. Laissez le PC refroidir, vérifiez les câbles d'alimentation PC éteint, et enregistrez votre travail avant tout nouvel essai.");
        // 3. Un écart établi suffit : l'essai suivant ne le rendrait pas plus vrai.
        if (list.FirstOrDefault(x => x.State == StepState.Fault && !Pair(x.Id)) is { } bad)
        {
            string more = bad.Id == "ram" ? Readers(bad.Last!) : "";
            var contrast = s == Symptom.RamErrors && bad.Id == "ram" && !shaken ? list.FirstOrDefault(x => x.Id == "cpu" && x.State is StepState.ToDo or StepState.Partial) : null;
            return Plan(contrast, contrast == null ? "" : "le même processeur, presque sans la mémoire : s'il se trompe aussi, la piste du processeur se renforce ; sinon, celle de la mémoire et de ses réglages.",
                $"{bad.Name} : {bad.IfFault}.{more}" + (contrast == null ? " Aucune charge plus forte n'est utile : traitez d'abord cette piste, puis refaites ce même essai." : ""));
        }
        if (list.FirstOrDefault(x => Pair(x.Id) && x.State is StepState.Fault or StepState.Incident) is { } both)
        {
            bool alone = Parted(both.Id).All(id => list.Any(x => x.Id == id && x.State == StepState.Clean));
            if (alone || shaken) return Plan(null, "", $"{both.Name} : {both.IfFault}. {(alone ? "Les essais séparés, eux, sont passés." : "Les essais séparés manquent encore : rien n'est départagé.")} Ne remplacez aucune pièce sur ce seul résultat.");
        }
        // 4. Le prochain essai : dans l'ordre, les essais séparés avant les essais ensemble.
        var next = list.FirstOrDefault(x => !x.Reading && x.State is StepState.ToDo or StepState.Partial or StepState.Incident && !(shaken && (Pair(x.Id) || Key(x.Id, card) == crash!.Key)));
        if (next == null)
            return Plan(null, "", shaken ? "Tant qu'aucun essai n'a tenu depuis cet arrêt, aucune charge plus forte n'est proposée. Une observation en usage normal est plus utile pour l'instant."
                : list.All(x => x.Reading) ? "Aucun essai n'est possible sur ce PC pour ce symptôme."
                : "Tous les essais de ce parcours sont passés : le problème ne s'est pas reproduit ici. Cela ne prouve pas que les pièces sont saines. Le refaire à l'identique n'a d'intérêt que si le problème revient, ou après un changement.");
        string again = next.State == StepState.Partial ? "L'essai précédent n'est pas allé au bout : " : next.State == StepState.Incident ? "Un incident a déjà eu lieu ici sans écart démontré ; le refaire dit s'il revient : " : "";
        return Plan(next, $"{again}si aucun écart n'apparaît, {next.IfClean}. Si un défaut apparaît, {next.IfFault}.", "");
    }

    static bool NeedsCard(IsolationStep x) => x.Id is "gpu" or TestDef.CpuGpu or TestDef.RamGpu;
    static string[] Parted(string pair) => pair switch { TestDef.CpuGpu => ["cpu", "gpu"], TestDef.RamGpu => ["ram", "gpu"], _ => ["cpu", "ram"] };
    static GpuDevice? Card(SystemInfo sys, string? id) => sys.GpuCards?.FirstOrDefault(c => c.Available && (id == null || c.Id == id));
    static string Key(string id, GpuDevice? card) => id == "gpu" ? card?.Key ?? "gpu" : Pair(id) ? "power" : id;

    static IsolationStep Fill(IsolationStep x, List<TestResult> results, SystemInfo sys, GpuDevice? card)
    {
        if (x.Reading) return x;
        string key = Key(x.Id, card);
        // Autre pièce, autres réglages, autre carte : ce n'est plus la même expérience.
        var last = results.LastOrDefault(r => r.Key == key && (!Pair(x.Id) ? r.Id == key || r.Id == x.Id : r.Id == x.Id) && r.Status is not (TestStatus.Inventory or TestStatus.Stopped)
            && Identity.Of(r, key, sys) == Fit.Same && (!Pair(x.Id) || card == null || x.Id == TestDef.CpuRam || r.Load?.Expected.Contains(card.Id) != false));
        if (last == null) return x;
        var state = last.Errors.Any(Proofs.Verified) ? StepState.Fault
            : last.Status is TestStatus.PcCrash or TestStatus.Crashed or TestStatus.Errors || last.Windows is { Count: > 0 } ? StepState.Incident
            : last.Status == TestStatus.Ok && last.Seconds >= Seconds * 0.9 && (Pair(x.Id) ? last is { Errors.Count: 0, Load: { Complete: true, Format: LoadSummary.Version, Halt: "" } } : Diagnosis.Counted(last) > 0) ? StepState.Clean : StepState.Partial;
        return x with { State = state, Last = last };
    }

    /// Un seul cœur lecteur concerné, ou plusieurs : c'est le contraste utile pour une erreur de mémoire.
    static string Readers(TestResult r)
    {
        var f = r.Errors.Where(e => e.Ram != null && Proofs.Real(e)).Select(e => e.Ram!).ToList();
        int cores = f.Where(x => x.Located).Select(x => x.Core).Distinct().Count();
        return f.Count == 0 || cores == 0 ? "" : cores == 1 && f.Count > 1 ? " Les écarts viennent d'un seul cœur lecteur : la piste du processeur gagne du poids." : cores > 1 ? $" Les écarts viennent de {cores} cœurs lecteurs différents : la piste de la mémoire gagne du poids." : "";
    }

    /// Essai d'une étape, prêt à être présenté : cible, durée et conséquences exactes. Null : impossible sur ce PC.
    public static Targeted? Prepare(SystemInfo sys, string id, string? gpuCard = null, Func<string, string?>? folder = null)
    {
        if (sys.Disks.Any(d => d.Key == id)) return Targeted.For(sys, id, folder);
        var card = Card(sys, gpuCard);
        TestDef? t = Pair(id) ? TestDef.Paired(sys, id, card)
            : TestDef.Plan(sys, Depth.Standard, cpuSeconds: Seconds, gpuSeconds: Seconds, gpuCard: card?.Id).FirstOrDefault(x => x.Key == Key(id, card) && !WriteApproval.IsActiveBoard(x)) is { } one ? one with { Seconds = Seconds } : null;
        if (t == null || id is "gpu" && card == null) return null;
        t = t with { Workers = [.. t.Workers.Select(w => (w.Kind, $"{w.Args} seed={Seed}".Trim()))], Profile = $"Isolement · {PlanText.Length(Seconds)}" };
        return new(id, [t], $"Préparer cet essai · {PlanText.Length(Seconds)}", $"{t.Title} · {PlanText.Length(Seconds)}",
        [
            $"Cible : {t.Description}.",
            $"Durée : environ {PlanText.Length(Seconds)}. Cet essai seulement : aucun autre ne s'enchaîne, quel que soit le résultat.",
            "Mêmes calculs et même durée que les autres étapes de ce parcours, pour pouvoir les comparer.",
            "Aucun fichier de test écrit.",
            "Le PC sera poussé à fond : un composant instable peut provoquer un écran bleu. Enregistrez votre travail avant de lancer.",
        ]);
    }
}
