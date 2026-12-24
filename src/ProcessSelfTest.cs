// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Diagnostics;
using System.Text.Json;
using Saumon.Core;
using Saumon.Workers;

namespace Saumon;

/// Vrais processus enfants, vrais flux, vrais codes de sortie, mais aucun travail : seul le comportement de l'application est éprouvé.
public static class ProcessSelfTest
{
    /// Lance un scénario factice à la place de chaque processus de test. Aucun moteur réel ne peut démarrer d'ici.
    internal sealed class ScriptHost(string dir, Func<string, FakeScript> script) : RunnerHost
    {
        int _n;
        public string? Missing;
        public override (string File, IReadOnlyList<string> Args) Command(IReadOnlyList<string> args)
        {
            string file = Path.Combine(dir, $"consigne-{Interlocked.Increment(ref _n)}-{Guid.NewGuid():N}.json");
            File.WriteAllText(file, JsonSerializer.Serialize(new FakeSpec { Script = script(args[1]) }));
            return (Missing ?? Environment.ProcessPath!, ["--faux-worker", file, args[1], .. args.Skip(2)]);
        }
        public override EventHistory Events(DateTime since, List<DiskInfo> disks) => new();
        public override int JournalDelayMs => 0;
        public override double StopSeconds => 1;
    }

    sealed record Outcome(BoardSummary Sum, BoardCampaign Camp, List<(double At, BoardStep Step)> Steps, double Took, List<(int Pid, long Born)> Pids);

    static Outcome Board(string dir, Func<string, FakeScript> script, double? stopAt = null, double grace = 1.5, double stall = 90, int seconds = 3)
    {
        using var cts = new CancellationTokenSource();
        if (stopAt is { } s) cts.CancelAfter(TimeSpan.FromSeconds(s));
        var steps = new List<(double, BoardStep)>();
        var pids = new List<(int, long)>();
        var sw = Stopwatch.StartNew();
        IBoardLauncher launcher = new TestRunner.ProcessLauncher(new ScriptHost(dir, script), _ => { });
        using (launcher)
        {
            var camp = new BoardCampaign(launcher, new TestRunner.RealClock(cts.Token)) { Tick = 0.1, Grace = grace, StallSeconds = stall, Trace = t => { steps.Add((sw.Elapsed.TotalSeconds, t)); Note(pids, t); } };
            var sum = camp.Run([new("cpu", "Processeur et mémoire", seconds, ["cpu", "ram"]), new("gpu", "Carte graphique", 3, ["gpu"])], "recette");
            return new(sum, camp, steps, sw.Elapsed.TotalSeconds, pids);
        }
    }

    /// Heure de départ du processus qui porte ce numéro ; 0 s'il est fini ou si Windows en refuse l'accès, ce qu'il ne fait pas pour les nôtres.
    static long Born(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return p.HasExited ? 0 : p.StartTime.ToUniversalTime().Ticks; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return 0; }
    }
    /// Relevé au lancement : ensuite, Windows peut redonner le même numéro à un autre programme.
    static void Note(List<(int Pid, long Born)> to, BoardStep t) { if (t.What == "lancé") to.Add((t.Pid, Born(t.Pid))); }
    static bool Living((int Pid, long Born) p) => p.Born != 0 && Born(p.Pid) == p.Born;

    public static void Run(Action<string, bool> check, Action<string> info)
    {
        void C(string name, bool ok) => check("Processus : " + name, ok);
        string? saved = Environment.GetEnvironmentVariable("SAUMON_DATA");
        string dir = Path.Combine(Path.GetTempPath(), "saumon-processus-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        Environment.SetEnvironmentVariable("SAUMON_DATA", Path.Combine(dir, "donnees"));
        try { Boards(C, info, dir); Singles(C, dir); }
        finally
        {
            Environment.SetEnvironmentVariable("SAUMON_DATA", saved);
            try { Directory.Delete(dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    static void Boards(Action<string, bool> C, Action<string> info, string dir)
    {
        const int av = unchecked((int)0xC0000005);
        FakeScript On(string kind, string want, Func<FakeScript> s) => kind == want ? s() : new FakeScript();
        static DateTime In(double s) => DateTime.UtcNow.AddSeconds(s);
        // Une phase dure 3 s ; l'heure de disparition est comptée depuis la demande de lancement.
        var cases = new Dictionary<string, Func<Outcome>>
        {
            ["normal"] = () => Board(dir, _ => new()),
            ["cpu 1,1 s avant la fin"] = () => Board(dir, k => On(k, "cpu", () => new() { ExitAt = In(1.9) })),
            ["cpu 0,9 s avant la fin"] = () => Board(dir, k => On(k, "cpu", () => new() { ExitAt = In(2.1) })),
            ["cpu 0,1 s avant la fin"] = () => Board(dir, k => On(k, "cpu", () => new() { ExitAt = In(2.9) })),
            ["gpu 1,1 s avant la fin"] = () => Board(dir, k => On(k, "gpu", () => new() { ExitAt = In(1.9), StdErr = "Fatal error. Internal CLR error." })),
            ["gpu 0,1 s avant la fin"] = () => Board(dir, k => On(k, "gpu", () => new() { ExitAt = In(2.9) })),
            ["gpu pendant son arrêt"] = () => Board(dir, k => On(k, "gpu", () => new() { CrashOnStop = true })),
            ["dernier message tardif"] = () => Board(dir, k => On(k, "cpu", () => new() { StopDelay = 0.7, LateError = true })),
            ["compilation lente"] = () => Board(dir, k => On(k, "gpu", () => new() { Compile = 60 })),
            ["flux coupé"] = () => Board(dir, k => On(k, "ram", () => new() { CutAt = In(1) })),
            ["message abîmé"] = () => Board(dir, k => On(k, "ram", () => new() { Raw = "{\"T\":\"step\",\"Text\":null}\n{\"T\":null}\n{\"T\":\"progress\",\n\u0000\u0001" })),
            ["sourd à l'arrêt"] = () => Board(dir, k => On(k, "gpu", () => new() { IgnoreStop = true })),
            ["figé"] = () => Board(dir, k => On(k, "cpu", () => new() { FreezeAfter = 0.3, IgnoreStop = true }), stall: 1, seconds: 8),
            ["arrêt au changement de phase"] = () => Board(dir, _ => new(), stopAt: 3.0),
            ["arrêt pendant un processus sourd"] = () => Board(dir, _ => new() { IgnoreStop = true }, stopAt: 1.5),
        };
        int Handles() { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); using var me = Process.GetCurrentProcess(); return me.HandleCount; }
        // Scénarios indépendants, lancés ensemble : ils attendent surtout.
        var tasks = cases.ToDictionary(c => c.Key, c => Task.Factory.StartNew(c.Value, TaskCreationOptions.LongRunning));
        Task.WaitAll([.. tasks.Values]);
        var r = tasks.ToDictionary(t => t.Key, t => t.Value.Result);
        int all = r.Values.Sum(o => o.Pids.Count);
        // Le premier passage charge aussi ce que .NET garde une fois pour toutes. Une fuite, elle, grandit à chaque passage : deux passages identiques de plus la montrent.
        var held = new List<int> { Handles() };
        for (int round = 0; round < 2; round++)
        {
            Task.WaitAll([.. Enumerable.Range(0, 7).Select(_ => Task.Factory.StartNew(() => Board(dir, _ => new()), TaskCreationOptions.LongRunning))]);
            held.Add(Handles());
        }

        var ok = r["normal"];
        C("déroulement normal : meilleur constat, trois processus lancés et terminés à la demande", ok.Sum is { Complete: true, Verdict: BoardSummary.Best, Exits.Count: 0 } && ok.Pids.Count == 3 && ok.Steps.Count(s => s.Step.What == "terminé" && s.Step.Code == 0) == 3);
        foreach (var (name, o) in r.Where(x => x.Key.Contains("avant la fin") || x.Key == "gpu pendant son arrêt"))
            C($"{name}, code C0000005 : jamais au vert, plantage nommé, aucun composant accusé", o.Sum is { Complete: false, Anomaly: true } && o.Sum.Exits.Any(e => e.Kind == BoardCampaign.Crashed && e.Code == av) && o.Sum.Verdict.Contains("ne prouve aucune panne") && o.Camp.Errors.Count == 0);
        C("plantage avant la fin : les dernières lignes de la sortie d'erreur sont gardées", r["gpu 1,1 s avant la fin"].Sum.CrashLogs.Any(l => l.Contains("Internal CLR error")));
        C("plantage du processus du processeur : la carte graphique, chemin indépendant, est quand même vérifiée", r["cpu 1,1 s avant la fin"].Sum.Phases.Single(p => p.Key == "gpu").State == "terminée");
        C("message d'erreur arrivé après la demande d'arrêt : gardé, parcours arrêté", r["dernier message tardif"] is { Camp.Errors.Count: 1 } late && late.Sum.Halt.Contains("processeur"));
        C("compilation plus longue que la phase : carte non exercée, sans anomalie", r["compilation lente"].Sum is { Complete: false, Anomaly: false } slow && slow.Paths.Single(p => p.Name == "Carte graphique").State == "non exercé");
        C("flux coupé pendant la charge : couverture partielle, pas au vert", r["flux coupé"].Sum is { Complete: false } cut && cut.Exits.Any(e => e.Path == "ram" && e.Kind == BoardCampaign.Silent));
        C("messages abîmés : ignorés, l'application continue", r["message abîmé"].Sum is { Complete: true });
        C("processus sourd : arrêté de force après le délai, sans être pris pour un plantage", r["sourd à l'arrêt"].Sum is { Complete: false, Anomaly: false } deaf && deaf.Exits.Single().Kind == BoardCampaign.Forced);
        C("processus figé : arrêté, chemin en défaut", r["figé"].Sum is { Complete: false, Anomaly: true } ice && ice.Phases[0].Detail.Contains("figé"));
        C("arrêt demandé au changement de phase : interrompu proprement", r["arrêt au changement de phase"].Sum is { Stopped: true, Complete: false, Anomaly: false });
        C("arrêt demandé pendant que des processus sont sourds : rendu en moins de 10 s", r["arrêt pendant un processus sourd"] is { Took: < 10, Sum.Stopped: true });
        var me = (Pid: Environment.ProcessId, Born: Born(Environment.ProcessId));
        C("processus reconnu à son numéro et à son heure de départ : un numéro redonné à un autre programme ne compte pas", Living(me) && !Living((me.Pid, me.Born - 1)));
        C($"aucun processus restant sur {all} lancés, dans aucun scénario", all > 30 && r.Values.All(o => o.Sum.Orphans == 0 && o.Pids.Count == o.Camp.Started.Count) && r.Values.SelectMany(o => o.Pids).All(p => p.Born != 0 && !Living(p)));
        info($"numéros de processus déjà redonnés à d'autres programmes : {r.Values.SelectMany(o => o.Pids).Count(p => Born(p.Pid) != 0 && !Living(p))}");
        info($"poignées ouvertes après chaque passage : {string.Join(", ", held)}");
        C("poignées rendues : 21 processus de plus n'en laissent pas une par processus", held[2] - held[1] <= 5);

        // Le coordinateur lui-même échoue en plein parcours : les processus voient leur entrée se fermer et s'arrêtent d'eux-mêmes.
        var left = new List<(int Pid, long Born)>();
        bool threw = false;
        IBoardLauncher owner = new TestRunner.ProcessLauncher(new ScriptHost(dir, _ => new()), _ => { });
        using (owner)
        {
            var camp = new BoardCampaign(owner, new TestRunner.RealClock(CancellationToken.None)) { Tick = 0.1, Trace = t => Note(left, t), Watch = () => throw new FormatException("défaut simulé du coordinateur") };
            try { camp.Run([new("cpu", "Processeur et mémoire", 3, ["cpu", "ram"])], "recette"); } catch (FormatException) { threw = true; }
        }
        C("défaut du coordinateur en plein parcours, aucun processus laissé derrière", threw && left.Count == 2 && left.All(p => p.Born != 0) && SpinWait.SpinUntil(() => left.All(p => !Living(p)), 5000));

        double Delay(string path, string from, string to) => ok.Steps.First(s => s.Step.Path == path && s.Step.What == to).At - ok.Steps.First(s => s.Step.Path == path && s.Step.What == from).At;
        double swap = ok.Steps.First(s => s.Step is { Path: "gpu", What: "lancé" }).At - ok.Steps.First(s => s.Step.What == BoardCampaign.Requested).At;
        info($"passage processeur et mémoire → carte graphique, processus factices : {swap:0.00} s entre la demande d'arrêt et le lancement suivant ; réponse à l'arrêt : cpu {Delay("cpu", BoardCampaign.Requested, "terminé"):0.00} s, ram {Delay("ram", BoardCampaign.Requested, "terminé"):0.00} s, gpu {Delay("gpu", BoardCampaign.Requested, "terminé"):0.00} s");
    }

    /// Tests individuels, par le vrai lanceur.
    static void Singles(Action<string, bool> C, string dir)
    {
        TestDef Ram(int seconds = 2) => new("ram", "ram", "Mémoire vive", "", seconds, [("ram", "")]);
        (List<TestResult> Results, string? Halt, double Took) Go(ScriptHost host, TestDef[] tests, double? stopAt = null)
        {
            using var cts = new CancellationTokenSource();
            if (stopAt is { } s) cts.CancelAfter(TimeSpan.FromSeconds(s));
            var results = new List<TestResult>();
            string? halt = null;
            var runner = new TestRunner([]) { Host = host };
            runner.Halted += h => halt = h;
            var sw = Stopwatch.StartNew();
            runner.RunAsync(new CampaignPlan { Id = "recette", Tests = tests }, results, cts.Token).GetAwaiter().GetResult();
            return (results, halt, sw.Elapsed.TotalSeconds);
        }
        var crash = Go(new(dir, _ => new() { ExitAt = DateTime.UtcNow.AddSeconds(0.6), StdErr = "Fatal error. Internal CLR error." }), [Ram(), Ram()]);
        C("test individuel qui plante : plantage relevé avec sa trace, suite non lancée", crash is { Results: [{ Status: TestStatus.Crashed }], Halt: not null } && crash.Results[0].Notes.Any(n => n.Contains("Internal CLR error")));
        var blocked = Go(new(dir, _ => new() { IgnoreStop = true }), [Ram(3600)], stopAt: 0.6);
        C("régression : test individuel sourd à l'arrêt de l'utilisateur, fermé après un délai borné et non à la fin de sa durée",
            blocked is { Took: < 10, Results: [{ Status: TestStatus.Stopped, Errors.Count: 0 }] } && blocked.Results[0].Notes.Any(n => n.Contains("fermé de force")));
        var absent = Go(new(dir, _ => new()) { Missing = Path.Combine(dir, "absent.exe") }, [Ram(), Ram()]);
        C("régression : processus impossible à lancer, dit et non concluant, l'application continue", absent.Results is [{ Status: TestStatus.Skipped }, { Status: TestStatus.Skipped }] && absent.Results[0].Notes.Any(n => n.Contains("n'a pas pu démarrer")));
        var broken = Go(new(dir, _ => throw new FormatException("x")), [Ram(), Ram()]);
        C("erreur interne pendant un essai : dite, campagne arrêtée, composant non accusé", broken is { Results: [{ Status: TestStatus.Skipped, Errors.Count: 0 }], Halt: not null } && broken.Results[0].Notes.Any(n => n.Contains("FormatException")));

        // Chronologie : transitions seulement, bornée, sans chemin.
        string file = Path.Combine(Store.Dir, "chronologie.jsonl"), text = File.ReadAllText(file);
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonSerializer.Deserialize<ChronicleLine>(l)!).ToList();
        C("chronologie : lancement, demande d'arrêt et sa cause, arrêt forcé et code de sortie, par essai", lines.Any(l => l is { What: "lancé", Role: "ram", Pid: > 0 }) && lines.Any(l => l.What == "arrêt demandé" && l.Why.Contains("utilisateur")) && lines.Any(l => l.What == "arrêt forcé") && lines.Any(l => l.Code == "C0000005") && lines.All(l => l.Run != ""));
        C("chronologie : aucun chemin, aucun nom d'utilisateur, rien pour l'avancement", !text.Contains(":\\") && !text.Contains(Environment.UserName, StringComparison.OrdinalIgnoreCase) && lines.Count < 40);
        var log = new Chronicle("borne");
        for (int i = 0; i < 1000; i++) log.Add("relevé", max: 24);
        for (int i = 0; i < 600; i++) log.Add("autre" + i % 3);
        C("chronologie : bornée par sorte et par essai", Chronicle.Of("borne").Count(l => l.What == "relevé") == 24 && Chronicle.Of("borne").Count == 400);
        for (int i = 0; i < 4; i++) { var l = new Chronicle("tour" + i); for (int j = 0; j < 400; j++) l.Add("x"); }
        C("chronologie : les plus anciennes lignes sont retirées, le fichier reste petit", File.ReadAllLines(file).Length <= 1600 && Chronicle.Of("tour3").Count == 400 && Chronicle.Of("borne").Count == 0);
        File.AppendAllText(file, "{\"Run\":\"tour3\",\"What\":\"cou");
        C("chronologie : une dernière ligne coupée par un arrêt brutal est ignorée", Chronicle.Of("tour3").Count == 400);
        var t = new RunningTest { Run = "tour3", Id = "board", Key = "platform", Title = "Carte mère", Start = DateTime.Now, Updated = DateTime.Now, Step = "Carte graphique" };
        C("après une fermeture brutale : les dernières transitions sont jointes à la trace, sans cause inventée", Store.Recover(t, DateTime.Now.AddDays(-1))!.Notes.Any(n => n.Contains("Dernières transitions notées") && n.Contains("n'en disent pas la cause")));
    }
}
