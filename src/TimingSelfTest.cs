// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using Saumon.Core;

namespace Saumon;

/// Recette des durées annoncées : phases vraiment faites, mise en route, apprentissage sur ce PC, arrondis honnêtes.
public static class TimingSelfTest
{
    public static void Run(Action<string, bool> check)
    {
        void C(string name, bool ok) => check("Durées : " + name, ok);
        var sys = DemoReports.Reference(DateTime.Now).Sys;
        sys.GpuCards = DemoReports.ReferenceCards;
        var ssd = sys.Disks.First(d => d.Testable && d.Media != "HDD");
        List<TestDef> Plan(int board = 0, bool write = false, Depth d = Depth.Standard) => TestDef.Plan(sys, d, diskLevels: write ? new Dictionary<string, DiskLevel> { [ssd.Key] = DiskLevel.File } : null, boardSeconds: board);
        TestDef Board(int s, bool write = false) => Plan(s, write).Single(t => t.Id == "board");
        var none = Timing.Default;

        // Parcours carte mère : seules les phases faites comptent.
        C("parcours complet : durée du profil", BoardPlanAll(s => Timing.Load(Board(s, true)) == s));
        C("sans SSD : 75 s sur 120, 285 sur 480, 1 050 sur 1 800, 2 100 sur 3 600", new[] { 120, 480, 1800, 3600 }.Select(s => Timing.Load(Board(s))).SequenceEqual(new double[] { 75, 285, 1050, 2100 }));
        C("sans SSD ni carte graphique : 55 s sur 120", Timing.Load(Board(120) with { BoardGpu = null }) == 55);
        C("la durée raccourcie est expliquée", none.Shortened(Board(120)) is var why && why.Contains("Sans SSD") && why.Contains("au lieu de 2 min") && none.Shortened(Board(120, true)) == "" && none.Shortened(Plan()[0]) == "");
        C("annonce d'une phase égale au plan réellement lancé", BoardPlanAll(s => BoardPlan.Build(s, null, "refusé").Where(p => p.Excluded == "").Sum(p => p.Seconds) == Timing.Load(Board(s))));

        // Deux parcours réels de 2 min, sans SSD, relevés le 23/12/2026 : 78,1 s et 81,5 s, soit 82,7 s jusqu'au résultat pour le second.
        TestResult Real(double seconds, double? took, DateTime at, params int[] planned) => new() { Id = "board", Key = "platform", Status = TestStatus.Ok, Start = at, Seconds = seconds, Took = took, Planned = 120,
            Board = new() { Phases = [.. planned.Select(p => new BoardPhaseResult { Planned = p, Actual = p + 0.5 }), new() { Planned = 20 }, new() { Planned = 25 }] } };
        var now = DateTime.Now;
        var seen = new Timing([Real(78.1, null, now.AddDays(-1), 10, 20, 20, 15, 10), Real(81.5, null, now, 10, 20, 20, 15, 10)]);
        C($"parcours réels de 78 et 82 s : {none.Of(Board(120)):0} s annoncées avant, {seen.Of(Board(120)):0} s après, au lieu de 120", new[] { none, seen }.All(t => Math.Abs(t.Of(Board(120)) - 81) < 3) && seen.Row(Board(120)) == "1 min 20 s");

        // Apprentissage.
        TestResult Cpu(double took, int daysAgo, TestStatus status = TestStatus.Ok) => new() { Id = "cpu", Key = "cpu", Status = status, Start = now.AddDays(-daysAgo), Planned = 720, Seconds = took - 1, Took = took };
        var cpu = Plan().Single(t => t.Id == "cpu");
        C("mise en route apprise : médiane, un essai ralenti par hasard ne compte pas", new Timing([Cpu(725, 3), Cpu(800, 2), Cpu(726, 1)]).Of(cpu) == 726);
        C("cinq derniers essais seulement", new Timing([.. Enumerable.Range(1, 5).Select(i => Cpu(724, i)), .. Enumerable.Range(10, 9).Select(i => Cpu(790, i))]).Of(cpu) == 724);
        C("essais arrêtés, en erreur ou plantés ignorés", new Timing([Cpu(300, 1, TestStatus.Stopped), Cpu(900, 1, TestStatus.Crashed), Cpu(900, 1, TestStatus.Errors)]).Of(cpu) == none.Of(cpu));
        C("jamais moins que la durée du test, jamais plus de 2 min ajoutées", new Timing([Cpu(10, 1)]).Of(cpu) == 720 && new Timing([Cpu(9000, 1)]).Of(cpu) == 840);
        C("un ancien résultat sans durée prévue ne fausse rien", new Timing([new() { Id = "cpu", Key = "cpu", Status = TestStatus.Ok, Start = now, Seconds = 720.1 }]).Of(cpu) == none.Of(cpu));
        C("la mise en route apprise sur un profil sert aux autres", new Timing([Cpu(727, 1)]).Of(cpu with { Seconds = 3600 }) == 3607);

        // Préparation du fichier : comprise dans le total, sa limite est dite.
        var prepared = Real(125, 126, now, 10, 20, 20, 20, 25, 15, 10); (prepared.Board!.Preparation, prepared.Board.PreparationSeconds) = ("terminée", 12);
        C("préparation du fichier : 30 s d'abord, puis le temps observé, jamais au-delà de la limite", none.Preparation(Board(120, true)) == 30 && new Timing([prepared]).Preparation(Board(120, true)) == 12 && none.Preparation(Board(120)) == 0);
        var full = PlanSummary.Of([Board(120, true)], sys.Disks);
        C($"« {full.Time}, {full.Extra} »", full.Seconds > 150 && full.Extra.Contains("dont environ") && full.Extra.Contains("3\u00A0min au plus"));

        // Total : somme des tests et lecture finale, quel que soit le profil.
        C("total : tous les tests et la lecture finale", new[] { Depth.Quick, Depth.Standard, Depth.Deep }.All(d => Plan(480, true, d) is var p && Math.Abs(none.Total(p) - p.Sum(none.Of) - 3) < 1e-9) && none.Total([]) == 0);
        C("deux cartes graphiques : une mise en route par carte", Plan().Where(t => t.Key.StartsWith("gpu:", StringComparison.Ordinal)).Sum(none.Of) == 2 * (480 + 5));
        C("consultations : quelques secondes en tout, pas 5 s chacune", none.Total(Plan().Where(PlanText.Passive)) < 10 && none.Row(Plan().First(PlanText.Passive)) == "< 5 s");

        // Arrondis.
        C("arrondis : 5 s, puis 10 s, puis la minute", new (double, string)[] { (0.5, "5 s"), (12, "10 s"), (13, "15 s"), (52, "50 s"), (53, "1 min"), (62, "1 min"), (81, "1 min 20 s"), (126, "2 min 10 s"), (294, "4 min 50 s"), (296, "5 min"), (725, "12 min"), (5405, "1 h 30 min") }.All(x => Timing.About(x.Item1) == x.Item2));
        var rnd = new Random(7);
        C("propriété : l'arrondi ne s'écarte jamais de plus de 5 s sous 5 min, ni de 30 s au-delà", Enumerable.Range(0, 4000).Select(_ => 5 + rnd.NextDouble() * 9000).All(s => Math.Abs(Parse(Timing.About(s)) - s) <= (s < 52.5 ? 2.51 : s < 60 ? 7.51 : s < 295 ? 5.01 : 30.01)));

        static bool BoardPlanAll(Func<int, bool> ok) => BoardPlan.Durations.All(ok);
        static double Parse(string t) => System.Text.RegularExpressions.Regex.Matches(t, @"(\d+) (h|min|s)|(?<= h )(\d+)(?= min)").Sum(m => double.Parse(m.Groups[1].Value) * (m.Groups[2].Value switch { "h" => 3600, "min" => 60, _ => 1 }));
    }
}
