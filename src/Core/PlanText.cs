// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Text.RegularExpressions;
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
        return m < 60 ? $"{m} min" : m % 60 == 0 ? $"{m / 60} h" : $"{m / 60} h {m % 60:00} min";
    }

    /// Pour l'affichage : un nombre ne passe jamais à la ligne sans son unité.
    public static string Tie(string text) => Regex.Replace(text, @"(?<=\d) (?=(h|min|s|Gio|Mio|Go)\b)|(?<=\d h) (?=\d)", "\u00A0");

    /// Lecture d'un état, sans charge ni fichier d'essai.
    public static bool Passive(TestDef t) => t.Workers.Length == 0 && !WriteApproval.IsActiveBoard(t);
    public static bool Writes(TestDef t) => WriteApproval.IsSsd(t) || WriteApproval.IsActiveBoard(t) && t.BoardDisk != null;
    /// Parcours carte mère qui prépare d'abord un fichier, avant ses phases.
    public static bool Prepares(TestDef t) => WriteApproval.IsActiveBoard(t) && t.BoardDisk != null;

    public static (string Intent, string Limit) Profile(Depth d) => d switch
    {
        Depth.Quick => ("Rapide, premier tri", "Ne voit que les défauts francs."),
        Depth.Standard => ("Standard, recommandé", "Un défaut rare peut passer inaperçu."),
        _ => ("Approfondi, à lancer la nuit", "Même long, un essai réussi ne prouve pas qu'une pièce est saine."),
    };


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

/// Écriture de test prévue sur un disque : plafond du profil. L'espace libre peut le réduire au moment de l'accord, jamais l'augmenter.
public sealed record PlannedWrite(DiskInfo Disk, long Cap, string Folder)
{
    public string Text => PlanText.Tie($"{Disk.Title}, disque n° {Disk.Number} : au plus {DiskSummary.Size(Cap)} dans {(Folder == "" ? Disk.TestPath : Folder)}");
}

/// Seconds : durée estimée de bout en bout, préparation comprise (voir Timing).
/// Récapitulatif du prochain lancement, ou de la campagne en cours : des valeurs lues une seule fois sur le plan, et les textes construits dessus.
public sealed record PlanSummary(int Tests, int Reads, double Seconds, double Preparation, IReadOnlyList<PlannedWrite> Writes, bool Power, bool Board, bool Accepted)
{
    /// accepted : campagne en cours. Seules comptent alors les écritures autorisées, avec le nombre d'octets accepté.
    public static PlanSummary Of(IReadOnlyList<TestDef> tests, IReadOnlyList<DiskInfo> disks, CampaignPlan? accepted = null, Timing? timing = null)
    {
        timing ??= Timing.Default;
        var writes = new List<PlannedWrite>();
        foreach (var d in disks.DistinctBy(d => d.Key))
        {
            var ssd = tests.FirstOrDefault(t => WriteApproval.IsSsd(t) && t.Key == d.Key);
            var board = tests.FirstOrDefault(t => WriteApproval.IsActiveBoard(t) && t.BoardDisk == d.Key);
            if ((ssd ?? board) is not { } t) continue;
            if (accepted == null) writes.Add(new(d, WriteApproval.ProfileCap(ssd), t.Folder));
            else if (accepted.Consents.TryGetValue(d.Key, out var c)) writes.Add(new(d, c.Cap, c.Folder));
        }
        int reads = tests.Count(PlanText.Passive);
        return new(tests.Count - reads, reads, timing.Total(tests), tests.Sum(timing.Preparation), writes, tests.Any(t => t.Id == "power"), tests.Any(WriteApproval.IsActiveBoard), accepted != null);
    }

    public bool Empty => Tests + Reads == 0;
    public string Time => Seconds > 0 ? PlanText.Tie(Timing.About(Seconds)) : "inconnue";
    public string Counts => PlanText.Tie(string.Join(" et ", new[] { Tests > 0 ? Diagnosis.Plural(Tests, "test") : "", Reads > 0 ? Diagnosis.Plural(Reads, "consultation") : "" }.Where(s => s != "")));
    /// Préparation du fichier du parcours carte mère : comprise dans la durée estimée, avec sa limite. Vide si rien n'est à préparer.
    public string Extra => Preparation > 0 ? PlanText.Tie($"dont environ {Timing.About(Preparation)} pour préparer le fichier de la carte mère ({PlanText.Length(BoardCampaign.PrepareMax)} au plus)") : "";
    public string Load => Power || Board ? "Charge combinée · " + string.Join(" ; ", new[] { Power ? "processeur, mémoire et carte graphique" : "", Board ? "chemins de la carte mère" : "" }.Where(s => s != "")) : "";

    /// Toujours dit, dans un sens comme dans l'autre : cible, plafond et accord demandé.
    public string Written
    {
        get
        {
            if (Writes.Count == 0) return "Aucun fichier de test écrit";
            string cap = DiskSummary.Size(Writes.Sum(w => w.Cap));
            return PlanText.Tie(Writes is [var one] ? $"Écriture de test sur {one.Disk.Title}, au plus {cap}, " + (Accepted ? "autorisée" : "après votre accord")
                : $"Écritures de test sur {Writes.Count} disques ({string.Join(", ", Writes.Select(w => w.Disk.Letters == "" ? w.Disk.Model : string.Join(" ", w.Disk.Letters.Select(l => l + ":"))))}), au plus {cap} en tout, " + (Accepted ? "autorisées" : "après votre accord pour chacun"));
        }
    }

    /// Tout le récapitulatif en une phrase, pour un lecteur d'écran.
    public string Spoken => Empty ? "Aucun test sélectionné" : string.Join(". ", new[] { $"{(Accepted ? "Durée prévue" : "Durée totale estimée")} : {(Seconds > 0 ? "environ " : "")}{Time}", Extra, Counts, Written, Load }.Where(s => s != "")) + ".";
}

/// Test précis proposé par un conseil : la cible, l'opération et la durée affichées sont celles qui seront lancées.
/// Préparer ne donne aucun droit : l'autorisation d'écriture reste demandée au lancement.
public sealed record Targeted(string Id, IReadOnlyList<TestDef> Tests, string Label, string Title, IReadOnlyList<string> Facts)
{
    /// Raison pour laquelle le test demandé est remplacé par une simple consultation ; vide sinon.
    public string Unavailable { get; init; } = "";

    /// null : rien à lancer pour cette cible sur cette machine.
    public static Targeted? For(SystemInfo sys, string id, Func<string, string?>? folder = null, string? gpuCard = null)
    {
        if (sys.Disks.FirstOrDefault(d => d.Key == id) is { } d) return Disk(sys, d, folder?.Invoke(d.Key) ?? "");
        // Charge combinée : la carte choisie à gauche reste la carte testée, ici aussi.
        var tests = TestDef.Plan(sys, Depth.Deep, gpuCard: id == "power" ? gpuCard : null).Where(t => t.Id == id || id == "gpu" && t.Key.StartsWith("gpu:", StringComparison.Ordinal)).ToList();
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
