// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Text.RegularExpressions;
using Saumon.Workers;

namespace Saumon.Core;

/// Ce que les tests réussis du processeur ont vraiment couvert depuis le dernier incident qui le concerne.
/// Le cumul, la plus longue session et la couverture sont trois informations distinctes : trente tests de 2 min ne valent pas un passage de 60 min.
public sealed class CpuCoverage
{
    /// Durée d'un passage « Approfondi », en secondes.
    public const double Full = 3600;
    public const string NotTested = "non testé", Unknown = "historique incomplet";

    static readonly Phase[] Expected = [Phase.Solo, Phase.Physical, Phase.Logical, Phase.Mixed, Phase.Transitions, Phase.Return];

    public int Sessions { get; private init; }
    /// Secondes validées, au total et pour la plus longue session complète.
    public double Total { get; private init; }
    public double Longest { get; private init; }
    /// Début du dernier passage complet de 60 min dont la couverture est connue.
    public DateTime? Deep { get; private init; }
    public DateTime? Since { get; private init; }
    /// Secondes validées par une version qui ne notait pas sa couverture.
    public double Legacy { get; private init; }
    /// Un élément absent n'est « non testé » que si tout l'historique utile est connu.
    public bool Partial { get; private init; }
    /// État de chaque phase, cœur et calcul : vérifié, non testé, non pris en charge ou historique incomplet.
    public List<(string Name, string State)> Phases { get; } = [];
    public List<(string Name, string State)> Calculations { get; } = [];
    public List<CpuCore> Cores { get; } = [];

    /// passes : tests validés postérieurs à since. truncated : des tests plus anciens de la période ne sont plus conservés.
    public static CpuCoverage? Of(IReadOnlyList<TestResult> passes, Func<TestResult, double> earned, DateTime? since, bool truncated)
    {
        if (passes.Count == 0) return null;
        var known = passes.Where(p => p.Cpu != null).ToList();
        double legacy = passes.Where(p => p.Cpu == null).Sum(earned);
        var c = new CpuCoverage
        {
            Sessions = passes.Count, Total = passes.Sum(earned), Longest = passes.Max(earned), Since = since, Legacy = legacy, Partial = legacy > 0 || truncated,
            Deep = known.LastOrDefault(p => p.Cpu is { Complete: true, Mode: "full" } && earned(p) >= Full)?.Start,
        };
        string absent = c.Partial ? Unknown : NotTested;
        var sums = known.Select(p => p.Cpu!).ToList();

        foreach (var name in Expected.Select(CpuPlan.PhaseName))
            c.Phases.Add((name, sums.Any(s => s.Phases.Any(p => p.Name == name && p.Blocks > 0)) ? CpuSummary.Clean : absent));

        // Une ligne par famille et par jeu d'instructions : les profils courts n'exécutent pas tous les chemins vectoriels.
        var missing = sums.SelectMany(s => s.Limits).Select(l => Regex.Match(l, $@"^Jeu d'instructions (\S+) {CpuSummary.NotSupported}")).Where(m => m.Success).Select(m => m.Groups[1].Value).ToHashSet();
        foreach (var family in CpuKernels.All.GroupBy(k => k.Family))
        {
            string name = CpuKernels.FamilyName(family.Key);
            var seen = sums.SelectMany(s => s.Families).Where(f => f.Name == name).ToList();
            var ran = seen.Where(f => f.Blocks > 0).SelectMany(f => f.Paths.Split(", ")).ToHashSet();
            var paths = family.Select(k => k.Path).Distinct().ToList();
            bool alone = ran.Count == 0 && seen.Count > 0 && seen.All(f => f.State == CpuSummary.NotApplicable);
            foreach (var path in paths)
                c.Calculations.Add((paths.Count > 1 ? $"{name} ({path})" : name,
                    ran.Contains(path) ? CpuSummary.Clean : alone ? CpuSummary.NotApplicable : missing.Contains(path) ? CpuSummary.NotSupported : absent));
        }

        foreach (var g in sums.SelectMany(s => s.Cores).GroupBy(x => x.Label).OrderBy(g => g.First().Index))
            c.Cores.Add(new(g.First().Index, g.Key, g.Sum(x => x.Solo), g.Sum(x => x.Together), g.Sum(x => x.Return), 0, CpuSummary.Clean));
        return c;
    }

    /// Une seule phrase à retenir : cumul et plus longue session, jamais l'un pour l'autre.
    public string Headline => (Since is { } s ? $"Depuis le {s:dd/MM/yyyy à HH:mm} : " : "")
        + $"{Diagnosis.Duration(Total)} validées au total en {Diagnosis.Plural(Sessions, "test")}, plus longue session complète {Diagnosis.Duration(Longest)}"
        + (Deep is { } d ? $". Profil approfondi réussi le {d:dd/MM/yyyy}" : "");

    /// Couverture détaillée, mêmes lignes à l'écran et dans le rapport.
    public IEnumerable<string> Lines()
    {
        static string Group(string title, List<(string Name, string State)> all)
        {
            var parts = all.GroupBy(x => x.State).OrderBy(g => g.Key != CpuSummary.Clean).Select(g => $"{(g.Key == CpuSummary.Clean ? "vérifié" : g.Key)} : {string.Join(" · ", g.Select(x => x.Name))}");
            return $"{title}, {string.Join(" ; ", parts)}";
        }
        yield return Group("Phases", Phases);
        if (Cores.Count == 0) yield return $"Cœurs : {Unknown}";
        else
        {
            string Part(string what, Func<CpuCore, long> blocks)
            {
                var no = Cores.Where(x => blocks(x) == 0).Select(x => x.Label).ToList();
                return $"{Cores.Count - no.Count} sur {Cores.Count} {what}" + (no.Count == 0 ? "" : $" ({(Partial ? Unknown : NotTested)} : {string.Join(", ", no.Take(8))}{(no.Count > 8 ? $" et {no.Count - 8} autres" : "")})");
            }
            yield return $"Cœurs : {Part("vérifiés seuls", x => x.Solo)}, {Part("en charge commune", x => x.Together)}, {Part("revus seuls après la charge", x => x.Return)}";
        }
        yield return Group("Calculs", Calculations);
        if (Legacy > 0) yield return $"Historique incomplet : {Diagnosis.Duration(Legacy)} viennent d'une version qui ne notait pas sa couverture";
        else if (Partial) yield return "Historique incomplet : seuls les tests les plus récents sont conservés";
    }
}
