// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using Saumon.Workers;

namespace Saumon.Core;

/// Durées annoncées : une seule règle pour la liste, le total, les profils, la fiche de réception et le temps restant.
/// Temps de charge vraiment prévu (phases exclues retirées), plus la mise en route et la fin, observées sur les tests précédents de ce PC.
public sealed class Timing
{
    public static readonly Timing Default = new([]);

    /// Sans test précédent : relevé sur un PC réel, hors charge et sur la chronologie de deux parcours carte mère. Remplacé par les durées de ce PC dès le premier test fini.
    static readonly Dictionary<string, double> Start = new() { ["cpu"] = 2, ["ram"] = 3, ["gpu"] = 5, ["disk"] = 3, ["power"] = 4, ["board"] = 6 };
    /// Lecture d'un état ; inventaire de la carte mère ; relecture du PC et du journal de Windows après le dernier test ; préparation du fichier de la carte mère.
    const double Look = 0.5, Inventory = 1.5, Closing = 3, Prepare = 30;
    /// Au-delà, ce n'est plus une mise en route : un essai gêné par autre chose ne doit pas fausser les suivants.
    const double MaxMargin = 120;

    readonly Dictionary<string, double> _margins = [];
    readonly double? _prepare;

    public Timing(IEnumerable<TestResult> results)
    {
        var done = results.Where(r => r.Status == TestStatus.Ok && !Proofs.Simulated(r) && r.Seconds > 0).OrderBy(r => r.Start).ToList();
        foreach (var g in done.Where(r => Load(r) > 0).GroupBy(r => Kind(r.Id)))
        {
            // Médiane des cinq derniers : un essai ralenti par hasard ne change pas l'annonce.
            var last = g.TakeLast(5).Select(r => Math.Clamp((r.Took ?? r.Seconds + 1) - Load(r), 0, MaxMargin)).Order().ToList();
            _margins[g.Key] = last.Count % 2 == 1 ? last[last.Count / 2] : (last[last.Count / 2 - 1] + last[last.Count / 2]) / 2;
        }
        _prepare = done.LastOrDefault(r => r.Board is { Preparation: "terminée", PreparationSeconds: > 0 })?.Board!.PreparationSeconds;
    }

    static string Kind(string id) => id.StartsWith("disk", StringComparison.Ordinal) ? "disk" : id.StartsWith("gpu", StringComparison.Ordinal) ? "gpu" : id.StartsWith("pair-", StringComparison.Ordinal) ? "power" : id;

    /// Temps de charge prévu d'un résultat enregistré ; 0 : inconnu.
    static double Load(TestResult r) => r.Board is { } b ? b.Phases.Where(p => p.Actual > 0).Sum(p => p.Planned) + (b.Phases.Any(p => p.Actual > 0) ? b.PreparationSeconds : 0) : r.Planned ?? 0;

    /// Temps de charge d'un test, sans mise en route : les phases du parcours carte mère privées de SSD ou de carte graphique n'ont pas lieu.
    public static double Load(TestDef t) => PlanText.Passive(t) ? 0
        : WriteApproval.IsActiveBoard(t) ? BoardPlan.Build(t.Seconds, t.BoardGpu == null ? "absente" : null, t.BoardDisk == null ? "absent" : null).Where(p => p.Excluded == "").Sum(p => p.Seconds)
        : t.Seconds;

    /// Préparation du fichier du parcours carte mère, en temps habituel ; BoardCampaign.PrepareMax reste la limite.
    public double Preparation(TestDef t) => PlanText.Prepares(t) ? Math.Min(_prepare ?? Prepare, BoardCampaign.PrepareMax) : 0;

    /// Du début du test à son résultat, préparation à part.
    public double Run(TestDef t) => PlanText.Passive(t) ? t.Id == "board" ? Inventory : Look : Load(t) + (_margins.TryGetValue(Kind(t.Id), out var m) ? m : Start.GetValueOrDefault(Kind(t.Id), 3));

    public double Of(TestDef t) => Preparation(t) + Run(t);

    /// Tous les tests, un par un, et la lecture finale.
    public double Total(IEnumerable<TestDef> tests) { double s = tests.Sum(Of); return s > 0 ? s + Closing : 0; }

    /// Une estimation, avec une précision honnête : 5 s sous une minute, 10 s sous cinq minutes, la minute ensuite.
    public static string About(double s)
    {
        if (s < 52.5) return $"{Math.Max(5, Math.Round(s / 5, MidpointRounding.AwayFromZero) * 5):0} s";
        if (s >= 295) return PlanText.Length(s);
        int t = (int)Math.Round(s / 10, MidpointRounding.AwayFromZero) * 10;
        t = Math.Max(60, t);
        return t % 60 == 0 ? $"{t / 60} min" : $"{t / 60} min {t % 60:00} s";
    }

    /// Ligne d'un test dans la liste.
    public string Row(TestDef t) => PlanText.Passive(t) ? "< 5 s" : About(Of(t));

    /// Parcours raccourci : pourquoi la durée annoncée est inférieure au profil choisi ; vide sinon.
    public string Shortened(TestDef t)
    {
        if (!WriteApproval.IsActiveBoard(t) || Load(t) >= t.Seconds) return "";
        string[] without = [.. new[] { t.BoardDisk == null ? "SSD" : "", t.BoardGpu == null ? "carte graphique" : "" }.Where(x => x != "")];
        return $"Sans {string.Join(" ni ", without)}, certaines phases n'ont pas lieu : environ {About(Of(t))} au lieu de {PlanText.Length(t.Seconds)}.";
    }
}
