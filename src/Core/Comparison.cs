// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

namespace Saumon.Core;

/// Tests lancés ensemble, tels que gardés dans l'historique.
public sealed record Campaign(DateTime At, IReadOnlyList<TestResult> Tests)
{
    public string Title => $"{At:dd/MM/yyyy à HH:mm} · {Diagnosis.Plural(Tests.Count, "test")}";
    public MachineContext? Machine => Tests.Select(t => t.Machine).LastOrDefault(m => m != null);
}

/// Avant et après une intervention : ce qui est resté pareil, ce qui a changé, ce que les tests ont donné. Jamais une réparation déclarée.
public sealed record Comparison(IReadOnlyList<string> Same, IReadOnlyList<string> Changed, IReadOnlyList<string> Results, string Conclusion)
{
    public static List<Campaign> Campaigns(IEnumerable<TestResult> results) => [.. results.Where(r => r.Status != TestStatus.Inventory && !Proofs.Simulated(r))
        .GroupBy(r => r.Campaign ?? r.Start).Select(g => new Campaign(g.Key, [.. g.OrderBy(r => r.Start)])).OrderByDescending(c => c.At)];

    /// Différences entre deux relevés des pièces. L'égalité d'un nom ne prouve pas que c'est la même pièce.
    public static (List<string> Same, List<string> Changed) Parts(MachineContext a, MachineContext b)
    {
        List<string> same = [], changed = [];
        void One(string what, string x, string y) { if (x == "" || y == "") { if (x != y) changed.Add($"{what} : relevé dans une seule des deux campagnes"); } else if (x == y) same.Add($"{what} : {x}"); else changed.Add($"{what} : {x} → {y}"); }
        One("Processeur", a.Cpu, b.Cpu);
        One("Microcode du processeur", a.Microcode == 0 ? "" : $"0x{a.Microcode:X}", b.Microcode == 0 ? "" : $"0x{b.Microcode:X}");
        One("Mémoire vive", a.Ram, b.Ram);
        One("Carte mère", a.Board, b.Board);
        One("BIOS", a.Bios, b.Bios);
        One("Cartes graphiques et pilotes", string.Join(", ", a.Gpus), string.Join(", ", b.Gpus));
        One("Version de l'application", a.App, b.App);
        var (da, db) = (a.Disks.Where(d => d.Stable).Select(d => d.Tag).ToHashSet(), b.Disks.Where(d => d.Stable).Select(d => d.Tag).ToHashSet());
        int gone = da.Except(db).Count(), added = db.Except(da).Count();
        if (gone + added > 0) changed.Add($"Disques : {string.Join(", ", new[] { gone > 0 ? $"{gone} en moins" : "", added > 0 ? $"{added} en plus" : "" }.Where(s => s != ""))}");
        else if (da.Count > 0) same.Add($"Disques identifiés : les mêmes ({da.Count})");
        if (a.Disks.Concat(b.Disks).Any(d => !d.Stable)) changed.Add("Disque sans numéro de série fiable : impossible de dire si c'est le même");
        return (same, changed);
    }

    enum Outcome { Clean, Bad, Open }
    static Outcome Of(TestResult r) => r.Errors.Any(Proofs.Verified) || r.Status is TestStatus.PcCrash || r.Windows is { Count: > 0 } ? Outcome.Bad : r.Status == TestStatus.Ok && (r.Credit > 0 || r.Load is { Complete: true }) ? Outcome.Clean : Outcome.Open;

    public static Comparison Of(Campaign before, Campaign after)
    {
        List<string> same = [], changed = [], lines = [];
        if (before.Machine is { } m && after.Machine is { } n) (same, changed) = Parts(m, n);
        else changed.Add("Pièces inconnues : l'une des campagnes vient d'une version qui ne les notait pas");
        int parts = changed.Count, better = 0, worse = 0, shorter = 0, common = 0, uneven = 0;
        foreach (var a in before.Tests.GroupBy(r => r.Id).Select(g => g.Last()))
        {
            if (after.Tests.LastOrDefault(r => r.Id == a.Id) is not { } b) { lines.Add($"{a.Name} : fait seulement avant ({Report.StatusInline(a)})"); continue; }
            common++;
            var diff = new List<string>();
            if (a.Profile != b.Profile) diff.Add($"profil {a.Profile ?? "inconnu"} → {b.Profile ?? "inconnu"}");
            if (a.Ram?.Memory.Available is { } x && b.Ram?.Memory.Available is { } y && Math.Abs(x - y) > x / 10) diff.Add($"mémoire disponible {DiskSummary.Size(x)} → {DiskSummary.Size(y)}");
            if (a.Ram?.Engine is { } e && b.Ram?.Engine is { } f && e != f) diff.Add("moteur de test différent");
            if (a.Disk?.Path is { Length: > 0 } p && b.Disk?.Path is { Length: > 0 } q && p != q) diff.Add("disque branché ailleurs");
            if (diff.Count > 0) { uneven++; changed.Add($"{a.Name} : {string.Join(", ", diff)}"); } else same.Add($"{a.Name} : même profil");
            lines.Add($"{a.Name} : avant, {Report.StatusInline(a)}, {Checked(a)} ; après, {Report.StatusInline(b)}, {Checked(b)}");
            var (was, now) = (Of(a), Of(b));
            if (was == Outcome.Bad && now == Outcome.Clean) { better++; if (b.Seconds < a.Seconds * 0.9) shorter++; }
            if (was == Outcome.Clean && now == Outcome.Bad) worse++;
        }
        foreach (var b in after.Tests.Where(b => before.Tests.All(a => a.Id != b.Id))) lines.Add($"{b.Name} : fait seulement après ({Report.StatusInline(b)})");
        string cause = parts == 0 ? "Aucun changement de pièce ou de réglage n'a été relevé : la différence peut venir du hasard ou d'un geste que l'application ne voit pas."
            : parts == 1 ? "Un seul changement a été relevé : il devient une piste sérieuse. Revenir à l'ancien réglage et voir l'écart revenir la confirmerait."
            : $"{parts} changements ont été relevés en même temps : impossible de dire lequel compte.";
        string c = common == 0 ? "Rien de comparable : aucun test n'a été fait dans les deux campagnes."
            : better > 0 && worse > 0 ? $"Résultats contradictoires : un problème a disparu, un autre est apparu. {cause}"
            : better > 0 ? $"Un problème vu avant ne s'est pas reproduit après. {(shorter > 0 ? "L'essai d'après est plus court : cela ne suffit pas à conclure. " : "")}{cause} Ce n'est pas la preuve d'une réparation : un défaut rare peut revenir."
            : worse > 0 ? $"Un problème absent avant est apparu après. {cause}"
            : "Aucune différence nette entre les deux campagnes." + (parts + uneven > 0 ? " Les conditions n'étaient pas les mêmes : cette ressemblance ne prouve rien de plus." : "");
        return new(same, changed, lines, c);
    }

    static string Checked(TestResult r) => r.Credit is > 0 and var c ? $"{PlanText.Length(c)} validées" : r.Load is { } l ? $"{LoadText.Time(l.Common)} de travail commun" : "aucune durée validée";
}
