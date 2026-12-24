// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

namespace Saumon.Core;

/// Tests lancés ensemble, tels que gardés dans l'historique.
public sealed record Campaign(DateTime At, IReadOnlyList<TestResult> Tests)
{
    public string Title => $"{At:dd/MM/yyyy à HH:mm} · {Diagnosis.Plural(Tests.Count, "test")}";
    public MachineContext? Machine => Tests.Select(t => t.Machine).LastOrDefault(m => m != null);
}

/// Différences entre deux relevés des pièces. Changed : relevé des deux côtés, et différent. Unknown : information absente ou identité incertaine, ce qui n'est pas un changement.
/// App : version de l'application, qui n'est ni une pièce ni un réglage du PC ; vide si elle n'a pas changé.
public sealed record PartsDiff(List<string> Same, List<string> Changed, List<string> Unknown, string App)
{
    public List<string> All => [.. Changed, .. Unknown, .. App == "" ? Array.Empty<string>() : [App]];
}

/// Avant et après une intervention : ce qui est resté pareil, ce qui a changé, ce qu'on ignore, ce qui diffère dans les essais eux-mêmes, et ce que les tests ont donné.
/// Une description, jamais une réparation déclarée ni une cause démontrée.
public sealed record Comparison(IReadOnlyList<string> Same, IReadOnlyList<string> Changed, IReadOnlyList<string> Unknown, IReadOnlyList<string> Protocol, IReadOnlyList<string> Results, string Conclusion)
{
    public static List<Campaign> Campaigns(IEnumerable<TestResult> results) => [.. results.Where(r => r.Status != TestStatus.Inventory && !Proofs.Simulated(r))
        .GroupBy(r => r.Campaign ?? r.Start).Select(g => new Campaign(g.Key, [.. g.OrderBy(r => r.Start)])).OrderByDescending(c => c.At)];

    /// L'égalité d'un nom ne prouve pas que c'est la même pièce.
    public static PartsDiff Parts(MachineContext a, MachineContext b)
    {
        List<string> same = [], changed = [], unknown = [];
        void One(string what, string x, string y)
        {
            if (x == "" && y == "") return;
            if (x == "" || y == "") unknown.Add($"{what} : non relevé {(x == "" ? "avant" : "après")}, impossible de dire s'il y a eu un changement");
            else if (x == y) same.Add($"{what} : {x}");
            else changed.Add($"{what} : {x} → {y}");
        }
        static string List(List<string> l) => string.Join(", ", l.Order(StringComparer.Ordinal)); // l'ordre donné par le pilote ne compte pas
        One("Processeur", a.Cpu, b.Cpu);
        One("Microcode du processeur", a.Microcode == 0 ? "" : $"0x{a.Microcode:X}", b.Microcode == 0 ? "" : $"0x{b.Microcode:X}");
        One("Mémoire vive", a.Ram, b.Ram);
        One("Carte mère", a.Board, b.Board);
        One("BIOS", a.Bios, b.Bios);
        One("Cartes graphiques et pilotes", List(a.Gpus), List(b.Gpus));
        // Un disque sans numéro fiable peut être n'importe lequel : il interdit de conclure à un départ ou à une arrivée en face de lui.
        bool loose(MachineContext m) => m.Disks.Any(d => !d.Stable);
        var (da, db) = (a.Disks.Where(d => d.Stable).Select(d => d.Tag).ToHashSet(), b.Disks.Where(d => d.Stable).Select(d => d.Tag).ToHashSet());
        if (a.Disks.Count == 0 != (b.Disks.Count == 0)) unknown.Add($"Disques : non relevés {(a.Disks.Count == 0 ? "avant" : "après")}, impossible de dire s'il y a eu un changement");
        else
        {
            int gone = loose(b) ? 0 : da.Except(db).Count(), added = loose(a) ? 0 : db.Except(da).Count();
            if (gone + added > 0) changed.Add($"Disques : {string.Join(", ", new[] { gone > 0 ? $"{gone} en moins" : "", added > 0 ? $"{added} en plus" : "" }.Where(s => s != ""))}");
            else if (da.Count > 0 && da.SetEquals(db)) same.Add($"Disques identifiés : les mêmes ({da.Count})");
            if (loose(a) || loose(b)) unknown.Add("Disque sans numéro de série fiable : impossible de dire si c'est le même");
        }
        return new(same, changed, unknown, a.App != b.App && a.App != "" && b.App != "" ? $"Version de l'application : {a.App} → {b.App}. Ce n'est ni une pièce ni un réglage du PC, mais les tests ont pu changer" : "");
    }

    enum Outcome { Clean, Bad, Open }
    static Outcome Of(TestResult r) => r.Errors.Any(Proofs.Real) || r.Status is TestStatus.PcCrash || r.Windows is { Count: > 0 } ? Outcome.Bad
        : Diagnosis.Counted(r) > 0 || Isolation.Pair(r.Id) && r is { Status: TestStatus.Ok, Errors.Count: 0, Load: { Complete: true, Format: LoadSummary.Version, Halt: "" } } ? Outcome.Clean : Outcome.Open;

    /// Nature d'un problème, pour ne pas prendre un défaut pour un autre.
    static string Nature(TestResult r)
    {
        var real = r.Errors.Where(Proofs.Real).ToList();
        return real.Where(Proofs.Verified).Select(e => e.Key).Distinct().Order().ToList() is { Count: > 0 } wrong ? "écart vérifié " + string.Join(" ", wrong)
            : r.Status == TestStatus.PcCrash ? "arrêt du PC" : real.Any(Proofs.Halted) || r.Status == TestStatus.Crashed ? "plantage du test" : real.Count > 0 ? "erreur " + string.Join(" ", real.Select(e => e.Key + e.Kind).Distinct().Order()) : "incident Windows";
    }

    static string? Engine(TestResult r) => r.Key switch { "cpu" => r.Cpu?.Engine, "ram" => r.Ram?.Engine, _ when r.Key.StartsWith("gpu", StringComparison.Ordinal) => r.Gpus?.FirstOrDefault()?.Engine, _ => null } is { Length: > 0 } e ? e : null;
    /// Le contenu de l'essai est-il décrit ? Null : ce type d'essai n'a pas de bilan comparable.
    static bool? Described(TestResult r) => r.Key switch { "cpu" => r.Cpu != null, "ram" => r.Ram is { Format: RamSummary.Version }, "power" => r.Load is { Format: LoadSummary.Version }, _ when r.Key.StartsWith("disk:", StringComparison.Ordinal) => r.Disk != null, _ when r.Key.StartsWith("gpu", StringComparison.Ordinal) => r.Gpus is { Count: > 0 } g && g.All(x => x.Format == GpuSummary.Version), _ => null };
    static double Length(TestResult r) => Math.Max(r.Planned ?? 0, r.Seconds); // un essai arrêté par une erreur est comparé par sa durée prévue
    static bool Apart(double x, double y) => Math.Abs(x - y) > Math.Max(x, y) / 10;

    /// Ce qui diffère entre deux essais qui portent le même nom. Vide : ils sont comparables.
    static List<string> Uneven(TestResult a, TestResult b)
    {
        var diff = new List<string>();
        if (a.Profile != b.Profile) diff.Add($"profil {a.Profile ?? "inconnu"} → {b.Profile ?? "inconnu"}");
        if (Apart(Length(a), Length(b))) diff.Add($"durée {PlanText.Length(Length(a))} → {PlanText.Length(Length(b))}");
        // Mené au bout, mais plus court que l'autre : seule sa durée réelle compte.
        else if (Of(b) == Outcome.Clean && b.Seconds < Length(a) * 0.9) diff.Add("essai d'après plus court");
        else if (Of(a) == Outcome.Clean && a.Seconds < Length(b) * 0.9) diff.Add("essai d'avant plus court");
        if (Described(a) != Described(b)) diff.Add($"contenu de l'essai {(Described(a) == false ? "d'avant" : "d'après")} inconnu");
        if (Engine(a) is { } e && Engine(b) is { } f && e != f) diff.Add("moteur de test différent");
        if (a.Ram?.Memory.Available is { } x && b.Ram?.Memory.Available is { } y && Math.Abs(x - y) > x / 10) diff.Add($"mémoire disponible {DiskSummary.Size(x)} → {DiskSummary.Size(y)}");
        if (a.Key == "ram" && a.Ram?.Committed is > 0 and var p && b.Ram?.Committed is > 0 and var q && Apart(p, q)) diff.Add($"mémoire vérifiée {DiskSummary.Size(p)} → {DiskSummary.Size(q)}");
        if (a.Disk?.Planned is > 0 and var s && b.Disk?.Planned is > 0 and var t && Apart(s, t)) diff.Add($"fichier d'essai {DiskSummary.Size(s)} → {DiskSummary.Size(t)}");
        if (a.Disk?.Path is { Length: > 0 } from && b.Disk?.Path is { Length: > 0 } to && from != to) diff.Add("disque branché ailleurs");
        if (a.Load != null && b.Load != null && !a.Load.Paths.Select(l => l.Kind).Order().SequenceEqual(b.Load.Paths.Select(l => l.Kind).Order())) diff.Add("pièces sollicitées différentes");
        return diff;
    }

    public static Comparison Of(Campaign before, Campaign after)
    {
        var parts = before.Machine is { } m && after.Machine is { } n ? Parts(m, n)
            : new([], [], [$"Pièces présentes {(before.Machine == null ? after.Machine == null ? "avant et après" : "avant" : "après")} : inconnues, la version utilisée alors ne les notait pas"], "");
        List<string> same = [.. parts.Same], protocol = [], lines = [];
        if (parts.App != "") protocol.Add(parts.App);
        List<string> gone = [], came = [], still = [], other = [], openAfter = [], openBefore = [];
        int common = 0, uneven = 0, shorter = 0;
        bool fair = true; // tous les essais dont l'issue a changé sont comparables
        foreach (var a in before.Tests.GroupBy(r => r.Id).Select(g => g.Last()))
        {
            if (after.Tests.LastOrDefault(r => r.Id == a.Id) is not { } b) { lines.Add($"{a.Name} : fait seulement avant ({Report.StatusInline(a)})"); continue; }
            common++;
            var diff = Uneven(a, b);
            if (diff.Count > 0) { uneven++; protocol.Add($"{a.Name} : {string.Join(", ", diff)}"); } else same.Add($"{a.Name} : même profil, même durée");
            lines.Add($"{a.Name} : avant, {Report.StatusInline(a)}, {Checked(a)} ; après, {Report.StatusInline(b)}, {Checked(b)}");
            var (was, now) = (Of(a), Of(b));
            string name = $"« {a.Name} »";
            if (was == now && was != Outcome.Bad || (was, now) is (Outcome.Open, Outcome.Clean) or (Outcome.Clean, Outcome.Open)) continue;
            if (diff.Count > 0) fair = false;
            if (was == Outcome.Bad && now == Outcome.Clean) { gone.Add(name); if (b.Seconds < Length(a) * 0.9) shorter++; }
            else if (was == Outcome.Clean) came.Add(name);
            else if (was == Outcome.Bad && now == Outcome.Bad) (Nature(a) == Nature(b) ? still : other).Add(name);
            else (now == Outcome.Open ? openAfter : openBefore).Add(name);
        }
        foreach (var b in after.Tests.Where(b => before.Tests.All(a => a.Id != b.Id))) lines.Add($"{b.Name} : fait seulement après ({Report.StatusInline(b)})");

        static string Names(List<string> l) => string.Join(", ", l);
        var say = new List<string>();
        if (gone.Count > 0 && came.Count + other.Count > 0) say.Add("Résultats contradictoires, à regarder séparément.");
        if (gone.Count > 0) say.Add($"Un problème vu avant ne s'est pas reproduit après, dans {Names(gone)}.{(shorter > 0 ? " L'essai d'après est plus court." : "")}");
        if (came.Count > 0) say.Add($"Un problème absent avant est apparu après, dans {Names(came)}.");
        if (still.Count > 0) say.Add($"Le même problème est toujours là, dans {Names(still)}.");
        if (other.Count > 0) say.Add($"Dans {Names(other)}, le problème d'après n'est pas le même que celui d'avant : les deux sont à examiner séparément, sans leur supposer une cause commune.");
        if (openAfter.Count > 0) say.Add($"L'essai d'après n'est pas concluant pour {Names(openAfter)} : rien ne dit si le problème vu avant a disparu.");
        if (openBefore.Count > 0) say.Add($"L'essai d'avant n'était pas concluant pour {Names(openBefore)} : rien ne dit que le problème vu après est nouveau.");
        if (common == 0) say.Add("Rien de comparable : aucun test n'a été fait dans les deux campagnes.");
        else if (say.Count == 0) say.Add("Aucune différence nette entre les deux campagnes." + (parts.All.Count + uneven > 0 ? " Les conditions n'étaient pas toutes les mêmes, ou pas toutes connues : cette ressemblance ne prouve rien de plus." : ""));
        else if (gone.Count + came.Count > 0) say.Add(Cause(parts, fair, mixed: gone.Count > 0 && came.Count > 0 || other.Count > 0));
        if (gone.Count > 0) say.Add("Ce n'est pas la preuve d'une réparation : un défaut rare peut revenir.");
        return new(same, parts.Changed, parts.Unknown, protocol, lines, string.Join(" ", say));
    }

    /// Ce qu'on peut dire de l'origine d'une différence : une piste seulement si une seule chose a changé, que tout est connu et que les essais se valent.
    static string Cause(PartsDiff p, bool fair, bool mixed)
    {
        string changed = p.Changed.Count == 0 ? "" : $"{Diagnosis.Plural(p.Changed.Count, "changement relevé", "changements relevés")} : {string.Join(" ; ", p.Changed)}. ";
        if (!fair) return $"Les essais ne sont pas comparables (voir « Différences entre les essais ») : la différence peut venir de là. {changed}Refaites le même essai, avec le même profil et la même durée.";
        if (p.Unknown.Count > 0) return $"{changed}Des informations manquent (voir « Ce qu'on ne sait pas ») : {(p.Changed.Count == 0 ? "impossible de dire si quelque chose a changé" : "d'autres changements ont pu avoir lieu, aucun n'est désigné")}.";
        if (p.Changed.Count > 1) return $"{p.Changed.Count} changements ont été relevés en même temps : impossible de dire lequel compte. {string.Join(" ; ", p.Changed)}.";
        if (p.Changed.Count == 0)
            return "Aucun changement de pièce ou de réglage n'a été relevé : la différence peut venir du hasard ou d'un geste que l'application ne voit pas."
                + (p.App != "" ? " La version de l'application a changé entre les deux : les tests ont pu changer eux aussi." : "");
        if (mixed) return $"{changed}Il n'explique pas à lui seul des résultats qui vont dans des sens différents.";
        return p.App != "" ? $"{changed}La version de l'application a changé aussi : les tests ont pu changer, ce changement n'est pas isolé."
            : $"Un seul changement a été relevé : {p.Changed[0]}. C'est une piste à confirmer, en refaisant plusieurs fois le même essai sans rien changer d'autre.";
    }

    static string Checked(TestResult r) => Diagnosis.Counted(r) is > 0 and var c ? $"{PlanText.Length(c)} validées" : r.Load is { Format: LoadSummary.Version } l ? $"{LoadText.Time(l.Common)} de travail commun" : "aucune durée validée";
}
