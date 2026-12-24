// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Text.Json;
using Saumon.Core;
using Saumon.Workers;

namespace Saumon;

/// Recette de la charge combinée : recouvrement mesuré, cible exacte, bilan de chaque participant. Horloge simulée, puis vrais processus factices qui ne calculent rien.
public static class LoadSelfTest
{
    static GpuDevice Card(string id, string name = "Carte test", bool ok = true) => new() { Id = id, Name = name, Available = ok, Reason = ok ? "" : "pilote absent" };
    static CpuSummary Cpu(bool complete = true, string mode = "all") => new() { Complete = complete, Mode = mode };
    static RamSummary Ram(bool complete = true, string mode = "load") => new() { Mode = mode, Complete = complete };
    static GpuSummary Gpu(string id, bool complete = true, string mode = "burn", long trips = 9) => new() { Target = Card(id), Mode = mode, Complete = complete, RoundTrips = trips, End = GpuSummary.Done };

    /// Charge combinée fictive, de la même forme qu'un résultat enregistré : bilans des participants, bilan commun, statut et crédit donnés par le vrai coordinateur.
    /// installed, available : mémoire de la machine sys, au départ de l'essai.
    internal static TestResult Recorded(SystemInfo sys, DateTime at, LoadMeter meter, double elapsed = 360, bool stopped = false, string? card = null, long installed = 32L << 30, long available = 20L << 30)
    {
        var def = TestDef.Plan(sys, Depth.Standard, gpuCard: card).First(t => t.Id == "power");
        const long zone = 8L << 30, seg = 64L << 20;
        const int all = (int)(zone / seg);
        var r = new TestResult
        {
            Id = def.Id, Key = def.Key, Title = def.Title, Profile = def.Profile, Start = at, Seconds = elapsed, Planned = def.Seconds, Machine = MachineContext.Of(sys, at), Campaign = at,
            Cpu = new() { Engine = CpuTest.Engine, Complete = !stopped, Mode = "all", Profile = "Charge soutenue", Planned = def.Seconds, Elapsed = elapsed, End = stopped ? "arrêté" : "terminé" },
            Ram = new() { Engine = MemoryTest.EngineName, Mode = "load", Profile = "Charge combinée", Planned = def.Seconds, Elapsed = elapsed, Complete = !stopped, End = stopped ? RamSummary.Stopped : RamSummary.Done, SegmentBytes = seg, Committed = zone, Technical = true,
                Filled = zone * 24, Compared = zone * 16, Distinct = zone, Full = zone, Memory = new() { Installed = installed, Usable = installed, Available = available, Margin = MemoryTest.Margin, Floor = MemoryTest.Floor, Target = zone, Allocated = zone, Locked = zone },
                Slots = RamSelfTest.Slots(RamPlan.Build("load", def.Seconds, 0), all), Readers = RamSelfTest.Readers(16 * all) },
        };
        if (def.LoadGpus.Length > 0) r.Gpus = [.. def.LoadGpus.Select(id => new GpuSummary { Engine = GpuTest.EngineName, Target = sys.GpuCards!.First(c => c.Id == id), Mode = "burn", Profile = GpuPlan.ProfileName(def.Seconds, true), Planned = def.Seconds, Elapsed = meter.Of("gpu"), Complete = !stopped, RoundTrips = 9, End = stopped ? GpuSummary.Stopped : GpuSummary.Done })];
        List<TestRunner.Outcome> codes = [.. def.Workers.Select(_ => stopped ? TestRunner.Outcome.Skipped : TestRunner.Outcome.Finished)];
        r.Load = TestRunner.Combined(def, r, codes, meter, "");
        TestRunner.Conclude(def, r, codes, stopped, new() { Since = at }, at.AddSeconds(elapsed));
        return r;
    }

    /// Travail terminé toutes les secondes entre deux dates.
    internal static LoadMeter Meter(params (string Path, double From, double To)[] work)
    {
        var m = new LoadMeter();
        foreach (var (path, from, to) in work) { long beat = 0; for (double t = from; t <= to + 1e-9; t++) m.See(path, ++beat, t); }
        return m;
    }

    public static void Run(Action<string, bool> check)
    {
        void C(string name, bool ok) => check("Charge combinée : " + name, ok);
        string[] all = ["cpu", "ram", "gpu"];
        const string A = "aaaaa1111", B = "bbbbb2222";

        // C01 et propriétés de l'intersection.
        C("C01 : processeur 0 à 60 s, carte 50 à 60 s, mémoire 5 à 55 s, 5 s communes", Meter(("cpu", 0, 60), ("gpu", 50, 60), ("ram", 5, 55)).Common(all) == 5);
        var rnd = new Random(20261224);
        C("propriété : le temps commun ne dépasse jamais le plus court, ne dépend pas de l'ordre et égale un calcul seconde par seconde", Enumerable.Range(0, 500).All(_ =>
        {
            var m = new LoadMeter();
            var on = new bool[3][];
            for (int p = 0; p < 3; p++)
            {
                on[p] = [.. Enumerable.Range(0, 80).Select(_ => rnd.Next(4) > 0)];
                long beat = 0;
                for (int t = 0; t < 80; t++) if (on[p][t]) m.See(all[p], ++beat, t * 10); // un trou d'une case dépasse déjà la tolérance : rien n'est relié
            }
            return m.Common(all) == 0;
        }) && Enumerable.Range(0, 500).All(_ =>
        {
            var m = new LoadMeter();
            var ends = new (int From, int To)[3];
            for (int p = 0; p < 3; p++) { int a = rnd.Next(0, 90), b = rnd.Next(a, 100); ends[p] = (a, b); long beat = 0; for (int t = a; t <= b; t++) m.See(all[p], ++beat, t); }
            double want = Math.Max(0, ends.Min(e => e.To) - ends.Max(e => e.From)), got = m.Common(all);
            return Math.Abs(got - want) < 1e-9 && got <= all.Min(m.Of) + 1e-9 && got == m.Common(["gpu", "cpu", "ram"]);
        }));
        var stuck = new LoadMeter();
        for (int t = 0; t <= 60; t++) { stuck.See("cpu", t + 1, t); stuck.See("ram", t + 1, t); stuck.See("gpu", 0, t); }
        C("C02 : carte qui compile sans rien calculer, aucune charge commune", stuck.Common(all) == 0 && stuck.First("gpu") == null);
        var frozen = new LoadMeter();
        for (int t = 0; t <= 60; t++) { frozen.See("cpu", t + 1, t); frozen.See("gpu", Math.Min(t + 1, 11), t); }
        C("C02 : minuteur vivant mais compteur arrêté, le temps s'arrête avec le dernier travail", frozen.Common(["cpu", "gpu"]) == 10);
        var gap = new LoadMeter();
        gap.See("gpu", 1, 0); gap.See("gpu", 2, 4.9); gap.See("gpu", 3, 20); gap.See("gpu", 4, 22); gap.See("gpu", 1, 23); gap.See("gpu", 2, 24);
        C("silence trop long ou compteur revenu en arrière : rien n'est supposé", Math.Abs(gap.Of("gpu") - (4.9 + 2 + 1)) < 1e-9);
        C("part exigée fixée avant l'essai : 30 s sur 1 min, 4 min 48 s sur 6 min, 24 min sur 30 min", (LoadSummary.Needed(60), LoadSummary.Needed(360), LoadSummary.Needed(1800)) == (30, 288, 1440));

        // Bilan complet : chaque participant, puis le recouvrement.
        LoadSummary Sum(LoadMeter m, double planned = 360, string[]? expected = null, string[]? seen = null, string excluded = "", string halt = "", bool finished = true) =>
            LoadSummary.Of(m, planned, planned, [.. all.Select(k => (k, finished))], expected ?? [A], seen ?? [A], excluded, halt);
        var late = Sum(Meter(("cpu", 0, 360), ("ram", 5, 360), ("gpu", 215, 360)));
        C("exemple du cahier des charges : carte partie tard, 2 min 25 s communes, charge incomplète", late is { Complete: false, Common: 145 } && LoadText.Conclusion(late, true) ==
            "Charge combinée incomplète. Le test a duré 6 min. Le processeur, la mémoire et la carte graphique ont travaillé ensemble pendant environ 2 min 25 s. La carte graphique a démarré tard. Aucun écart détecté pendant la partie vérifiée. La stabilité sur la durée prévue reste à vérifier.");
        var full = Sum(Meter(("cpu", 0, 360), ("ram", 5, 358), ("gpu", 20, 359)));
        C("recouvrement suffisant : charge menée au bout, sans valider ni l'alimentation ni la carte mère", full.Complete && LoadText.Conclusion(full, true).Contains("ne valide ni l'alimentation, ni la carte mère"));
        C("arrêt coordonné : jamais complet, cause dite", Sum(Meter(("cpu", 0, 360), ("ram", 0, 360), ("gpu", 0, 360)), halt: "écart vérifié") is { Complete: false } h && LoadText.Conclusion(h, false).Contains("Tout a été arrêté : écart vérifié"));

        // C03 : la carte choisie, et elle seule.
        SystemInfo Pc(params GpuDevice[] cards) => new() { GpuCards = [.. cards] };
        TestDef Power(SystemInfo sys, string? card = null) => TestDef.Plan(sys, Depth.Standard, gpuCard: card).First(t => t.Id == "power");
        var twins = Pc(Card(A), Card(B));
        C("C03 : seule la carte B est demandée, seule la carte B est lancée et annoncée", Power(twins, B) is var pb && pb.Workers.Any(w => w == ("gpu", $"mode=burn device={B}")) && pb.LoadGpus.SequenceEqual([B]) && pb.Description.Contains("Carte graphique 2"));
        var gone = Power(Pc(Card(A), Card(B, ok: false)), B);
        C("C03 : carte B indisponible, aucune autre à sa place, limite annoncée avant et essai non validé après", gone.Workers.All(w => w.Kind != "gpu") && gone.LoadWhy.Contains("aucune autre") && !gone.LoadWithoutGpu && gone.Description.Contains("sans carte graphique")
            && TestRunner.Combined(gone, new() { Cpu = Cpu(), Ram = Ram(), Seconds = 360 }, [TestRunner.Outcome.Finished, TestRunner.Outcome.Finished], Meter(("cpu", 0, 360), ("ram", 0, 360)), "") is { Complete: false } gs && LoadText.Conclusion(gs, true).Contains("aucune autre"));
        C("C03 : une autre carte a travaillé à la place, essai non validé", Sum(Meter(("cpu", 0, 360), ("ram", 0, 360), ("gpu", 0, 360)), expected: [B], seen: [A]) is { Complete: false } wrong && wrong.Missing.Count(x => x.Contains("carte")) == 2);
        C("PC sans carte exploitable : processeur et mémoire suffisent, et c'est dit", Power(Pc()) is { LoadWithoutGpu: true } none && none.Workers.Length == 2 && none.Description.Contains("sans carte graphique"));
        C("test ciblé proposé par un conseil : même carte que le choix de gauche", Targeted.For(twins, "power", null, B)!.Tests.Single().LoadGpus.SequenceEqual([B]));

        // D05 : le SSD du parcours carte mère est toujours celui qu'on a choisi.
        DiskInfo Ssd(int n) => new(n, "SSD", "", 1_000_000_000_000, ((char)('C' + n)).ToString(), (char)('C' + n) + @":\", 4, 0, null, "S" + n) { Bus = 17 };
        var disks = new SystemInfo(); disks.Disks.AddRange([Ssd(0), Ssd(1)]);
        TestDef Board(string? key, params int[] files) => TestDef.Plan(disks, Depth.Standard, boardSeconds: 480, boardDiskKey: key, diskLevels: files.ToDictionary(i => disks.Disks[i].Key, _ => DiskLevel.File)).First(t => t.Id == "board");
        if (disks.Disks.All(d => d.Testable))
        {
            C("D05 : SSD écarté, aucune écriture par le parcours carte mère même s'il était réglé sur fichier", Board(TestDef.NoBoardDisk, 0) is { BoardDisk: null } nb && nb.BoardDiskWhy.Contains("à votre demande") && !PlanText.Writes(nb));
            C("D05 : le SSD nommé est utilisé, pas le premier trouvé", Board(disks.Disks[1].Key, 0).BoardDisk == disks.Disks[1].Key && Board(disks.Disks[1].Key, 0).Description.Contains(disks.Disks[1].Title));
            C("D05 : SSD choisi puis disparu, aucun autre à sa place", Board("disk:absent", 0) is { BoardDisk: null } ab && ab.BoardDiskWhy.Contains("aucun autre"));
        }
        else C("D05 : disques simulés testables", false);

        // C04 : deux écarts distincts dans une même campagne.
        var two = new TestResult { Id = "power", Key = "power", Title = "Charge combinée", Start = DateTime.Now, Seconds = 100, Planned = 360, Status = TestStatus.Errors, Load = Sum(Meter(("cpu", 0, 90)), halt: "écart vérifié"),
            Errors = [new("cpu", "écart", 3) { Fault = new() { Core = 3 } }, new("gpu:" + A, "écart") { Gpu = new() { Count = 2, Target = A } }] };
        var d = Diagnosis.Build(twins, new(), [two]);
        C("C04 : deux preuves, deux cibles, trois comparaisons fausses comptées une seule fois", d.FalseComparisons == 3 && d.Incidents.SelectMany(i => i.Members).Where(m => m.Proof).Select(m => m.Target).Order().SequenceEqual(["cpu", "gpu:" + A]) && d.Components.First(c => c.Key == "power").Verdict != Verdict.Faulty);
        C("C04 : le bloc d'alimentation n'est jamais accusé par un écart de calcul", d.Components.First(c => c.Key == "power").Evidence.All(e => !e.Text.Contains("écart", StringComparison.OrdinalIgnoreCase) || e.Weight < 5));

        // Bilans des participants : le bon mode, sinon rien.
        LoadSummary Whole(TestResult r) => TestRunner.Combined(Power(Pc(Card(A))), r, [TestRunner.Outcome.Finished, TestRunner.Outcome.Finished, TestRunner.Outcome.Finished], Meter(("cpu", 0, 360), ("ram", 0, 360), ("gpu", 0, 360)), "");
        TestResult With(CpuSummary? c, RamSummary? m, GpuSummary? g) => new() { Cpu = c, Ram = m, Gpus = g == null ? null : [g], Seconds = 360 };
        C("bilans des trois participants reçus et complets : charge validée", Whole(With(Cpu(), Ram(), Gpu(A))).Complete);
        C("bilan absent, incomplet ou d'un autre mode : charge non validée", new[] { With(null, Ram(), Gpu(A)), With(Cpu(false), Ram(), Gpu(A)), With(Cpu(mode: "full"), Ram(), Gpu(A)), With(Cpu(), null, Gpu(A)), With(Cpu(), Ram(mode: "full"), Gpu(A)), With(Cpu(), Ram(), null), With(Cpu(), Ram(), Gpu(A, mode: "full")), With(Cpu(), Ram(), Gpu(B)), With(Cpu(), Ram(), Gpu(A, trips: 0)) }.All(r => !Whole(r).Complete));

        Processes(C, Pc(Card(A)));
    }

    /// Vrais processus enfants et vrai lanceur. Seul le travail est factice.
    static void Processes(Action<string, bool> C, SystemInfo sys)
    {
        string? saved = Environment.GetEnvironmentVariable("SAUMON_DATA");
        string dir = Path.Combine(Path.GetTempPath(), "saumon-charge-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        Environment.SetEnvironmentVariable("SAUMON_DATA", Path.Combine(dir, "donnees"));
        try
        {
            static DateTime In(double s) => DateTime.UtcNow.AddSeconds(s);
            string Final(string kind) => (kind switch { "cpu" => new Msg { T = "done", Cpu = Cpu() }, "ram" => new Msg { T = "skip", Text = "incomplet" }, _ => new Msg { T = "done", Gpus = [Gpu("aaaaa1111")] } }).ToJson();
            var test = TestDef.Plan(sys, Depth.Quick).First(t => t.Id == "power") with { Seconds = 6 };
            TestResult Go(Func<string, FakeScript> script)
            {
                var results = new List<TestResult>();
                new TestRunner([]) { Host = new ProcessSelfTest.ScriptHost(dir, script) }.RunAsync(new CampaignPlan { Id = "recette", Tests = [test] }, results, CancellationToken.None).GetAwaiter().GetResult();
                return results.Single();
            }
            var slow = Go(k => new() { Compile = k == "gpu" ? 4 : 0.1, DoneAt = In(6), Final = Final(k) });
            C("vrais processus : carte partie tard, seul le temps commun observé est compté", slow is { Status: TestStatus.Skipped, Credit: 0, Load.Common: > 0.5 and < 3 } && slow.Load!.Paths.Single(p => p.Kind == "gpu").First > 3.5);
            var broken = Go(k => k == "cpu" ? new() { ExitAt = In(1.5) } : new() { DoneAt = In(6), Final = Final(k) });
            C("vrais processus : un plantage arrête les autres proprement et reste la seule cause notée", broken is { Status: TestStatus.Crashed, Credit: 0, Seconds: < 5, Errors: [{ Key: "cpu" }] } && broken.Load!.Halt.Contains("processeur"));
            C("vrais processus : l'arrêt coordonné n'est pas noté comme une demande de l'utilisateur", Chronicle.Of(broken.Run!).Where(l => l.What == "arrêt demandé").ToList() is { Count: 2 } asked && asked.All(l => l.Why.Contains("coordonné")));
        }
        finally
        {
            Environment.SetEnvironmentVariable("SAUMON_DATA", saved);
            try { Directory.Delete(dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
