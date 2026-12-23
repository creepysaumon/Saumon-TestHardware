// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using Saumon.Workers;

namespace Saumon.Core;

/// Ce que le prochain clic va faire, en mots : durées, nature des tests, écritures à autoriser. Lu sur le plan réel, jamais recalculé à part.
public static class PlanText
{
    /// Durée arrondie, toujours précédée de « environ » dans les phrases.
    public static string Length(double s)
    {
        if (s < 90) return $"{s:0} s";
        int m = (int)Math.Round(s / 60);
        return m < 60 ? $"{m} min" : m % 60 == 0 ? $"{m / 60} h" : $"{m / 60} h {m % 60:00}";
    }

    /// Lecture d'un état, sans charge ni fichier d'essai.
    public static bool Passive(TestDef t) => t.Workers.Length == 0 && !WriteApproval.IsActiveBoard(t);
    public static bool Writes(TestDef t) => WriteApproval.IsSsd(t) || WriteApproval.IsActiveBoard(t) && t.BoardDisk != null;
    /// Préparation du fichier du parcours carte mère : avant le test, hors de sa durée, comptée une seule fois.
    public static double Preparation(IEnumerable<TestDef> tests) => tests.Any(t => WriteApproval.IsActiveBoard(t) && t.BoardDisk != null) ? BoardCampaign.PrepareMax : 0;

    public static (string Intent, string Limit) Profile(Depth d) => d switch
    {
        Depth.Quick => ("Rapide, premier tri", "Ne voit que les défauts francs."),
        Depth.Standard => ("Standard, recommandé", "Un défaut rare peut passer inaperçu."),
        _ => ("Approfondi, à lancer la nuit", "Même long, un essai réussi ne prouve pas qu'une pièce est saine."),
    };

    /// Résumé du lancement. La première ligne se suffit à elle-même quand la place manque.
    public static List<string> Summary(IReadOnlyList<TestDef> tests, IReadOnlyList<DiskInfo> disks)
    {
        if (tests.Count == 0) return ["Aucun composant choisi.", "Cochez au moins un composant pour pouvoir lancer les tests."];
        int read = tests.Count(Passive), run = tests.Count - read;
        string what = string.Join(" et ", new[] { run > 0 ? Diagnosis.Plural(run, "test") : "", read > 0 ? Diagnosis.Plural(read, "consultation") : "" }.Where(s => s != ""));
        var lines = new List<string> { $"{what} · environ {Length(tests.Sum(t => t.Seconds))}" };
        var written = disks.Where(d => tests.Any(t => WriteApproval.IsSsd(t) && t.Key == d.Key || WriteApproval.IsActiveBoard(t) && t.BoardDisk == d.Key)).Select(d => d.Title).ToList();
        lines.Add(written.Count == 0 ? "Aucun fichier de test écrit." : $"Écritures de test à autoriser avant le départ : {string.Join(", ", written)}.");
        if (run > 0) lines.Add(tests.Any(t => t.Id == "power") ? "Charge combinée : processeur, mémoire et carte graphique ensemble." : tests.Any(WriteApproval.IsActiveBoard) ? "Charge combinée : les chemins de la carte mère, ensemble." : "Aucune charge combinée.");
        if (Preparation(tests) is > 0 and var p) lines.Add($"En plus, jusqu'à {Length(p)} pour préparer le fichier du parcours carte mère.");
        return lines;
    }

    /// Ce qui a été retiré de la campagne par rapport au choix de l'utilisateur, avec la raison.
    public static List<string> Dropped(IReadOnlyList<TestDef> asked, CampaignPlan plan)
    {
        var lines = asked.Where(a => plan.Tests.All(t => t.Id != a.Id)).Select(a => $"{a.Title} : écarté, {WriteApproval.Declined}.").ToList();
        foreach (var a in asked.Where(a => a.BoardDisk != null && WriteApproval.IsActiveBoard(a)))
            if (plan.Tests.FirstOrDefault(t => t.Id == a.Id) is { BoardDisk: null } b) lines.Add($"{a.Title} : fait sans le SSD, {b.BoardDiskWhy}.");
        lines.AddRange(asked.Where(a => WriteApproval.IsSsd(a) && plan.Refused.ContainsKey(a.Key)).Select(a => $"{a.Title} : aucune écriture ne sera faite, {plan.Refused[a.Key]}."));
        return lines;
    }
}

/// Test précis proposé par un conseil : la cible, l'opération et la durée affichées sont celles qui seront lancées.
/// Préparer ne donne aucun droit : l'autorisation d'écriture reste demandée au lancement.
public sealed record Targeted(string Id, IReadOnlyList<TestDef> Tests, string Label, string Title, IReadOnlyList<string> Facts)
{
    /// Raison pour laquelle le test demandé est remplacé par une simple consultation ; vide sinon.
    public string Unavailable { get; init; } = "";

    /// null : rien à lancer pour cette cible sur cette machine.
    public static Targeted? For(SystemInfo sys, string id, Func<string, string?>? folder = null)
    {
        if (sys.Disks.FirstOrDefault(d => d.Key == id) is { } d) return Disk(sys, d, folder?.Invoke(d.Key) ?? "");
        var tests = TestDef.Plan(sys, Depth.Deep).Where(t => t.Id == id || id == "gpu" && t.Key.StartsWith("gpu:", StringComparison.Ordinal)).ToList();
        if (tests.Count == 0) return null;
        int each = tests[0].Seconds;
        string time = tests.Count > 1 ? $"{tests.Count} × {PlanText.Length(each)}" : PlanText.Length(each);
        string what = id switch { "cpu" => "le test du processeur", "ram" => "le test de la mémoire vive", "power" => "le test sous charge combinée", _ when tests.Count > 1 => "le test de toutes les cartes", _ => "le test de cette carte graphique" };
        return new(id, tests, $"Préparer {what} · {time}", $"{char.ToUpperInvariant(what[0])}{what[1..]} · {time}",
        [
            $"Cible : {string.Join(" ; ", tests.Select(t => t.Title))}.",
            $"Ce qui sera fait : {tests[0].Description}.",
            $"Durée : environ {PlanText.Length(tests.Sum(t => t.Seconds))}" + (tests.Count > 1 ? $" en tout, une carte après l'autre." : "."),
            "Aucun fichier de test écrit.",
            "Le PC sera poussé à fond : un composant instable peut provoquer un écran bleu. Enregistrez votre travail avant de lancer.",
        ]);
    }

    static Targeted Disk(SystemInfo sys, DiskInfo d, string folder)
    {
        string target = $"Cible : {d.Title}, disque n° {d.Number} de Windows, {(d.Size > 0 ? $"{d.Size / 1e9:0} Go" : "capacité inconnue")}, {d.BusName}.";
        TestDef One(DiskLevel level) => TestDef.Plan(sys, Depth.Deep, diskLevels: new Dictionary<string, DiskLevel> { [d.Key] = level }).Single(t => t.Id == d.Key) with { Folder = folder };
        if (DiskSafety.WriteBlock(d, d.Nvme, d.Nvme) is { } why)
        {
            var read = One(DiskLevel.State);
            return new(d.Key, [read], $"Consulter l'état de ce disque · {PlanText.Length(read.Seconds)}", $"Consulter l'état du disque {d.Title}",
                [target, "Ce qui sera fait : lecture de la santé déclarée par le disque et par Windows.", $"Durée : environ {PlanText.Length(read.Seconds)}.", "Aucun fichier de test écrit. Ce n'est pas un test d'intégrité."])
            { Unavailable = $"Le test d'intégrité n'est pas possible sur ce disque : {why}." };
        }
        var test = One(DiskLevel.File);
        return new(d.Key, [test], $"Préparer le test d'intégrité de ce disque · {PlanText.Length(test.Seconds)}", $"Test d'intégrité du disque {d.Title} · {PlanText.Length(test.Seconds)}",
        [
            target,
            $"Ce qui sera fait : un fichier temporaire neuf est écrit dans {(folder == "" ? d.TestPath : folder)}, relu, comparé, puis supprimé. Vos fichiers ne sont ni lus ni modifiés.",
            $"Durée : environ {PlanText.Length(test.Seconds)}.",
            $"Écritures : au plus {DiskSummary.Size(DiskProfile.For(test.Seconds).Cap)}, moins si l'espace libre est réduit. Le nombre exact vous sera donné, puis votre accord demandé, avant toute écriture.",
            "D'abord, sauvegardez vos fichiers importants sur un autre disque : un disque défaillant peut lâcher pendant le test.",
        ]);
    }
}
