// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Diagnostics;
using System.Text.Json;
using Saumon.Core;
using Saumon.Workers;

namespace Saumon;

/// Recette de la trace pendant l'essai : ce qui est déjà connu survit à la disparition de l'application, et rien n'est inventé.
/// Processus factices seulement, dans un dossier temporaire privé.
public static partial class TraceSelfTest
{
    static string _dir = "";

    /// Un écart du processeur tel qu'un vrai processus l'enverrait.
    internal static CpuFault Fault(int id = 1, string session = "recette", string kernel = "int-v1") => new()
    {
        Id = id, Engine = "cpu-2", Profile = "Étendu · 30 min", Session = session, Seed = 0xFEDCBA9876543210, Phase = "Tous les cœurs", At = 728, Located = true, Core = 3, Where = "Cœur 3 (P)", Logical = 6, SeenLogical = 6,
        Kernel = kernel, Name = "Entiers scalaires", Path = "scalaire", Block = 42, Kind = "entier", Expected = "0x00000000000000FF", Obtained = "0x00000000000000FE", Place = "mot 7", Xor = "0x0000000000000001",
    };
    internal static string Line(CpuFault f, string t = "error") => new Msg { T = t, Component = "cpu", Core = f.Core, Text = $"{f.Where} : calcul divergent", Fault = f }.ToJson();
    static TestDef Cpu(int seconds = 1800) => new("cpu", "cpu", "Processeur", "", seconds, [("cpu", "")]) { Profile = CpuPlan.ProfileName(seconds) };

    public static void Run(Action<string, bool> check, Action<string> info)
    {
        void C(string name, bool ok) => check("Trace : " + name, ok);
        string? saved = Environment.GetEnvironmentVariable("SAUMON_DATA");
        _dir = Path.Combine(Path.GetTempPath(), "saumon-trace-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_dir);
        (double every, double grace) = (RunTrace.Every, RunTrace.Grace);
        try { Lost(C); Cuts(C); Activity(C); Mixed(C); Limits(C, info); Damage(C); Clock(C); Look(C); Exposed(C); Early(C); }
        finally
        {
            (RunTrace.Every, RunTrace.Grace) = (every, grace);
            Store.Fault = null;
            Environment.SetEnvironmentVariable("SAUMON_DATA", saved);
            try { Directory.Delete(_dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    static string Data(string name) { string d = Path.Combine(_dir, name); Directory.CreateDirectory(d); Environment.SetEnvironmentVariable("SAUMON_DATA", d); return d; }

    /// Caractérisation : l'application a reçu un écart, puis disparaît avant la fin de l'essai. Ses fichiers sont copiés à cet instant, et seuls eux servent à la réouverture.
    static void Lost(Action<string, bool> C)
    {
        string live = Data("vivant"), dead = Path.Combine(_dir, "mort");
        Directory.CreateDirectory(dead);
        using var cts = new CancellationTokenSource();
        var runner = new TestRunner([]) { Host = new ProcessSelfTest.ScriptHost(_dir, _ => new() { Raw = Line(Fault()) }) };
        bool received = false;
        runner.Message += (_, m) =>
        {
            if (m.T == "error") received = true;
            if (!received || m.T != "progress" || cts.IsCancellationRequested) return;
            // Deux secondes au plus pour que l'écriture aboutisse : c'est la seule attente, et elle s'arrête dès que la preuve est sur le disque.
            SpinWait.SpinUntil(() => Read(live).Contains("FEDCBA9876543210", StringComparison.OrdinalIgnoreCase) || Read(live).Contains("18364758544493064720"), 2000);
            foreach (var f in Directory.GetFiles(live, "*.json*")) File.Copy(f, Path.Combine(dead, Path.GetFileName(f)), true);
            cts.Cancel();
        };
        var whole = new List<TestResult>();
        runner.RunAsync(new CampaignPlan { Id = "recette", Tests = [Cpu()] }, whole, cts.Token).GetAwaiter().GetResult();
        C("essai mené jusqu'au bout : l'écart est dans le résultat", received && whole is [{ Errors.Count: 1 }]);
        Data("mort");
        var results = Store.LoadResults();
        var rec = Store.RecoverInterrupted(results, DateTime.Now.AddDays(-1));
        C("régression : application disparue après la réception d'un écart et avant la fin, l'écart est retrouvé avec sa preuve",
            rec.Added is { Errors: [{ Fault: { Seed: 0xFEDCBA9876543210, Kernel: "int-v1", Core: 3, Expected: "0x00000000000000FF", Obtained: "0x00000000000000FE" } }] });
        C("essai coupé avec un écart : incomplet, sans durée acquise ni réussite", rec is { Problem: null, Warning: "", Added: { Status: TestStatus.AppCrash, Credit: 0, Cut: { Reported: 1, Omitted: 0, Cause: Interruption.Vanished, ActivityUtc: not null, NotStarted: [] } } });
        string kept = File.ReadAllText(Path.Combine(dead, "resultats.json"));
        var again = Store.LoadResults();
        var second = Store.RecoverInterrupted(again, DateTime.Now.AddDays(-1));
        C("deuxième ouverture : ni double, ni changement", second is { Added: null, Problem: null } && again is [{ Errors.Count: 1 }] && File.ReadAllText(Path.Combine(dead, "resultats.json")) == kept && !Store.TracePending);
        var d = Diagnosis.Build(new SystemInfo(), new(), again);
        C("diagnostic : l'écart compte, l'arrêt ne désigne aucune cause, et la pièce n'est pas dite saine", d.FalseComparisons == 1 && d.Components.First(c => c.Key == "cpu") is { Verdict: >= Verdict.Suspect, Proven: false } && RecoveredText.Lines(again[0]).Any(l => l.Contains("1 écart vérifié")));
    }

    static RunningTest Test(string run = "essai1", string id = "cpu") => new() { Run = run, Id = id, Key = id, Title = id == "cpu" ? "Processeur" : "Mémoire vive", Step = "Tous les cœurs", Start = DateTime.Now, Planned = 1800, Plan = [new(id, "Premier", "Étendu", 1800), new("ram", "Mémoire vive", null, 720)] };
    static Msg Beat(long n) => new() { T = "progress", Beat = n };
    internal static Msg Received(CpuFault f) => Wrong(f);
    static Msg Wrong(CpuFault f, string t = "error") => new() { T = t, Component = "cpu", Core = f.Core, Text = "calcul divergent", Fault = f };
    static string Running => Path.Combine(Store.Dir, "en-cours.json");
    static (List<TestResult> Results, Recovery Rec) Open(DateTime? boot = null) { var r = Store.LoadResults(); return (r, Store.RecoverInterrupted(r, boot ?? DateTime.Now.AddDays(-1))); }

    /// Arrêt avant l'écriture, pendant le remplacement, ou entre la fin de l'essai et le nettoyage : seul le dernier état valide compte.
    static void Cuts(Action<string, bool> C)
    {
        Data("remplacement");
        RunTrace.Grace = 60;
        using (var t = new RunTrace(Test()))
        {
            t.See("cpu", "cpu", Beat(1));
            Store.Fault = (op, f) => { if (op == "remplacer" && f == Running) throw new IOException("remplacement coupé"); };
            t.See("cpu", "cpu", Wrong(Fault()));
            bool done = t.Flush(0.3);
            t.Close();
            Store.Fault = null;
            C("arrêt pendant le remplacement : l'ancienne version reste entière, l'écart jamais écrit n'est pas inventé", !done && Open() is { Rec: { Added: { Errors.Count: 0, Status: TestStatus.AppCrash, Cut.Reported: 0 } cut, Warning: "" } } && RecoveredText.Proof(cut).Contains("ne prouve pas"));
        }
        Data("fini");
        using (var t = new RunTrace(Test()))
        {
            t.See("cpu", "cpu", Wrong(Fault()));
            t.Flush(2);
            t.Close();
            var final = new TestResult { Run = "essai1", Id = "cpu", Key = "cpu", Title = "Processeur", Start = t.Start, Status = TestStatus.Errors, Seconds = 1800, LastStep = "Fin", Errors = [Proofs.Read("cpu", Wrong(Fault()))] };
            C("résultat final posé dans la trace", Store.SaveEnded(final) == null);
            string before = File.ReadAllText(Running);
            t.See("cpu", "cpu", Wrong(Fault(2)));
            t.Enter("étape en retard");
            C("mise à jour en retard : elle ne remplace pas un résultat final", !t.Flush(0.2) && Store.SaveTrace(Test(), () => false) == null && File.ReadAllText(Running) == before);
            C("arrêt après la fin et avant le nettoyage : le résultat final a la priorité", Open() is { Rec.Added: { Status: TestStatus.Errors, Seconds: 1800, Cut: null, Errors.Count: 1 } });
            t.Enter("encore plus tard");
            C("trace nettoyée : une ancienne mise à jour ne la fait pas revenir", !t.Flush(0.2) && !Store.TracePending && Open() is { Rec.Added: null, Results.Count: 1 });
        }
    }

    /// La dernière activité est celle du travail, pas celle d'un minuteur ni de la fenêtre.
    static void Activity(Action<string, bool> C)
    {
        Data("activite");
        (RunTrace.Every, RunTrace.Grace) = (0.05, 60);
        using var t = new RunTrace(Test());
        var seen = new List<RunningTest>();
        t.Saved += s => { lock (seen) seen.Add(s); };
        int n = 0;
        bool Until(Func<bool> ok, Action? each = null) { var sw = Stopwatch.StartNew(); while (!ok()) { if (sw.Elapsed.TotalSeconds > 10) return false; each?.Invoke(); Thread.Sleep(10); } return true; }
        int Count() { lock (seen) return seen.Count; }
        C("longue étape sans changement : l'avancement réel est écrit quand même", Until(() => Count() >= 3, () => t.See("cpu", "cpu", Beat(++n))));
        t.Flush(2);
        RunningTest last; lock (seen) last = seen[^1];
        int writes = Count();
        long at = n;
        // Le processus est figé : son minuteur envoie toujours le même compteur. L'attente couvre plusieurs périodes d'écriture.
        for (int i = 0; i < 30; i++) { t.See("cpu", "cpu", Beat(at)); Thread.Sleep(10); }
        C("processus figé : ni écriture, ni activité inventée par son minuteur", Count() == writes && Store.Peek([]).Trace is { } still && still.ActiveUtc == last.ActiveUtc && still.ActiveAt == last.ActiveAt);
        t.Enter("Tous les cœurs");
        t.Flush(2);
        C("la fenêtre ou une étape répétée ne changent pas la dernière activité", Store.Peek([]).Trace is { } same && same.ActiveUtc == last.ActiveUtc && same.Elapsed > last.ActiveAt);
        t.Close();
        var cut = Open().Rec.Added!;
        C("reprise : date et durée de la dernière activité, jamais présentées comme l'heure de l'arrêt", cut.Cut?.ActivityUtc == last.ActiveUtc && cut.Seconds == last.ActiveAt && RecoveredText.Last(cut).StartsWith("Dernière activité enregistrée") && RecoveredText.Lines(cut).Any(l => l.Contains("est inconnu")));
        C("reprise : tests prévus et jamais lancés, nommés", RecoveredText.Rest(cut).Contains("Mémoire vive"));
    }

    /// Deux processus en même temps, relecture tardive, puis arrêt.
    static void Mixed(Action<string, bool> C)
    {
        Data("deux");
        RunTrace.Every = 60;
        using var t = new RunTrace(Test(id: "power"));
        var seqs = new List<long>();
        t.Saved += s => { lock (seqs) seqs.Add(s.Seq); };
        RamFault Ram(Reread same = Reread.NotTried, string origin = CpuFault.Divergence) => new() { Id = 1, Session = "b", Motif = "damier", Expected = "0xAAAAAAAAAAAAAAAA", Obtained = "0xAAAAAAAAAAAAAAAB", Same = same, Origin = origin };
        t.See("cpu", "cpu", Wrong(Fault(1, "a")));
        t.See("ram", "ram", new Msg { T = "error", Component = "ram", Text = "écart de mémoire", RamFault = Ram() });
        t.See("cpu", "cpu", Wrong(Fault(2, "a", "avx2-v1")));
        t.Flush(2);
        var late = Fault(1, "a"); late.Same = "échec 3 fois sur 3";
        t.See("cpu", "cpu", Wrong(late, "replay"));
        t.See("ram", "ram", new Msg { T = "replay", Component = "ram", Text = "référence douteuse", RamFault = Ram(Reread.Correct, DiskFault.Reference) });
        t.Flush(2);
        t.Close();
        C("deux processus : numéros d'écriture toujours croissants", seqs.Count > 0 && seqs.SequenceEqual(seqs.Order()) && seqs.Distinct().Count() == seqs.Count);
        var r = Open().Rec.Added!;
        C("deux processus : chaque preuve garde son composant, et la relecture tardive la bonne preuve", r.Errors is [{ Key: "cpu", Fault: { Id: 1, Same: "échec 3 fois sur 3" } }, { Key: "ram", Ram: { Id: 1 } }, { Key: "cpu", Fault: { Id: 2, Same: CpuFault.NotTried } }]);
        C("relecture qui montre une référence douteuse : elle survit aussi, et l'écart n'est plus attribué à la mémoire", Proofs.Doubtful(r.Errors[1]) && !Proofs.Verified(r.Errors[1]) && Proofs.Verified(r.Errors[0]));
        Data("injection");
        using (var i = new RunTrace(Test()))
        {
            var f = Fault(); f.Origin = CpuFault.Injection;
            i.See("cpu", "cpu", Wrong(f));
            i.Flush(2);
        }
        C("erreur injectée : reprise, mais jamais comptée comme un écart", Open().Rec.Added is { Errors: [{ } inj] } hurt && Proofs.Injected(inj) && Diagnosis.Build(new SystemInfo(), new(), [hurt]).FalseComparisons == 0);
    }

    /// Rafale d'écarts et disque lent : la mémoire reste bornée, la lecture des messages n'attend pas.
    static void Limits(Action<string, bool> C, Action<string> info)
    {
        Data("rafale");
        (RunTrace.Every, RunTrace.Grace) = (0.2, 60);
        using var t = new RunTrace(Test());
        Store.Fault = (op, f) => { if (op == "écrire" && f == Running) Thread.Sleep(30); };
        var sw = Stopwatch.StartNew();
        double worst = 0;
        for (int i = 1; i <= 5000; i++)
        {
            double from = sw.Elapsed.TotalMilliseconds;
            t.See("cpu", "cpu", Wrong(Fault(i)));
            t.See("cpu", "cpu", Beat(i));
            worst = Math.Max(worst, sw.Elapsed.TotalMilliseconds - from);
        }
        t.See("cpu", "cpu", Wrong(Fault(5001, kernel: "avx2-v1")));
        double took = sw.Elapsed.TotalSeconds;
        int writes = t.Writes;
        bool kept = t.Flush(5);
        Store.Fault = null;
        t.Close();
        var r = Open().Rec.Added!;
        C("5 001 écarts d'un coup : 200 détaillés, la première preuve d'une autre sorte gardée, le reste compté", kept && r.Errors.Count == RunTrace.MaxErrors + 1 && r.Errors[^1].Fault!.Kernel == "avx2-v1" && r.Cut is { Reported: 5001 } cut && cut.Omitted == 5001 - r.Errors.Count && RecoveredText.Proof(r).Contains("sans détail"));
        C("disque lent : les messages n'attendent pas l'écriture, et les écritures se regroupent", took < 5 && writes <= took / 0.03 + 3);
        info($"5 001 écarts reçus en {took * 1000:0} ms avec un disque ralenti à 30 ms, {writes} écriture(s) pendant ce temps, attente la plus longue {worst:0.0} ms");
        Data("cadence");
        RunTrace.Every = 0.5;
        using var slow = new RunTrace(Test());
        for (int i = 1; i <= 150; i++) { slow.See("cpu", "cpu", Beat(i)); Thread.Sleep(10); }
        C("avancement ordinaire : une écriture par période, pas une par message", slow.Writes is >= 2 and <= 6);
        info($"avancement ordinaire : {slow.Writes} écritures pour 150 messages, période réglée à 0,5 s ({RunTrace.Every:0.0}) pour la recette, 5 s dans l'application");
    }

    /// Trace tronquée, historique verrouillé, disque plein.
    static void Damage(Action<string, bool> C)
    {
        Data("tronquee");
        RunTrace.Every = 60;
        using (var t = new RunTrace(Test())) { t.See("cpu", "cpu", Wrong(Fault())); t.See("cpu", "cpu", Wrong(Fault(2, kernel: "avx2-v1"))); t.Flush(2); }
        string whole = File.ReadAllText(Running);
        int at = whole.IndexOf("avx2-v1", StringComparison.Ordinal);
        File.WriteAllText(Running, whole[..at]);
        var (_, rec) = Open();
        C("trace tronquée : l'essai et la première preuve sont relus, l'avertissement est donné, l'original est gardé", rec is { Added: { Run: "essai1", Errors.Count: >= 1, Cut.Damaged: true }, Problem: null } && rec.Warning.Contains("abîmée") && Directory.GetFiles(Store.Dir, "en-cours.illisible-*-relu.json") is [var copy] && File.ReadAllText(copy) == whole[..at]);
        File.WriteAllText(Running, "{\"Ru");
        rec = Open().Rec;
        C("trace entièrement illisible : mise de côté, dite, et le trou reste visible dans les rapports", rec is { Added: null, Problem: null } && rec.Warning.Contains("Il manque à l'historique") && !File.Exists(Running) && Store.ResultsNote.Contains("Un essai interrompu manque"));

        Data("verrou");
        using (var t = new RunTrace(Test())) { t.See("cpu", "cpu", Wrong(Fault())); t.Flush(2); }
        string trace = File.ReadAllText(Running);
        Store.Fault = (op, f) => { if (op == "écrire" && f.EndsWith("resultats.json", StringComparison.Ordinal)) throw new IOException("Espace insuffisant sur le disque."); };
        var results = Store.LoadResults();
        var full = Store.RecoverInterrupted(results, DateTime.Now.AddDays(-1));
        C("disque plein à la réouverture : raison donnée, trace intacte", full.Problem?.Contains("Espace insuffisant") == true && File.ReadAllText(Running) == trace);
        Store.Fault = null;
        var retry = Store.RecoverInterrupted(results, DateTime.Now.AddDays(-1));
        C("place libérée : la reprise se réessaie sans lancer de test, un seul résultat", retry.Problem == null && results.Count == 1 && !Store.TracePending && Store.LoadResults() is [{ Errors.Count: 1 }]);
    }

    /// Heure de Windows reculée : la durée vient du chronomètre, et la cause n'est pas devinée.
    static void Clock(Action<string, bool> C)
    {
        Data("heure");
        var t = Test();
        (t.Seq, t.StartUtc, t.Updated, t.ActiveAt, t.ActiveUtc, t.Uptime, t.Elapsed) = (4, DateTime.UtcNow, DateTime.Now.AddHours(3), 728, DateTime.UtcNow.AddHours(3), 1000, 731);
        var moved = Store.Recover(t, DateTime.Now.AddDays(-1), uptime: 5000)!;
        C("heure reculée, Windows pas redémarré d'après son compteur : cause inconnue, durée intacte, et c'est dit", moved is { Status: TestStatus.AppCrash, Seconds: 728, Cut: { Cause: Interruption.Unknown, ClockMoved: true } } && RecoveredText.Cause(moved).Contains("On ne sait pas"));
        C("compteur de Windows revenu en arrière : redémarrage observé, même si l'heure dit le contraire", Store.Recover(t, DateTime.Now.AddDays(-1), uptime: 500) is { Status: TestStatus.PcCrash, Cut.Cause: Interruption.Restart } back && RecoveredText.Cause(back).Contains("ne dit pas si c'était un écran bleu"));
        var old = new RunningTest { Run = "vieux", Id = "cpu", Key = "cpu", Title = "Processeur", Step = "Chaque cœur seul", Start = DateTime.Now.AddMinutes(-30), Updated = DateTime.Now.AddMinutes(-20) };
        var past = Store.Recover(old, DateTime.Now.AddDays(-1))!;
        C("ancienne trace : lisible, plan inconnu dit, dernier changement d'étape jamais pris pour l'heure de l'arrêt", past is { Cut: null, Status: TestStatus.AppCrash } && RecoveredText.Last(past).StartsWith("Dernier changement d'étape") && RecoveredText.Rest(past).Contains("plan inconnu") && RecoveredText.Proof(past).Contains("ne gardait pas les écarts"));
    }

    /// Regarder sans toucher : essai en cours, coupé ou impossible à dire.
    static void Look(Action<string, bool> C)
    {
        string dir = Data("regard");
        C("aucune trace : rien à dire", Store.Peek([]).State == TraceState.None);
        using (var t = new RunTrace(Test())) { t.See("cpu", "cpu", Wrong(Fault())); t.Flush(2); }
        string before = File.ReadAllText(Running);
        using (var seat = CampaignPlace.Enter())
        {
            C("essai en cours ailleurs : jamais pris pour une coupure", seat != null && Store.Peek([]) is { State: TraceState.Active, Found: null });
            C("place prise : une deuxième campagne n'entre pas", CampaignPlace.Enter() == null);
        }
        C("place libre et trace présente : essai coupé, avec sa preuve", Store.Peek([]) is { State: TraceState.Interrupted, Found: { Errors.Count: 1, Status: TestStatus.AppCrash } });
        File.WriteAllText(Running, "{");
        C("trace illisible : état impossible à dire", Store.Peek([]).State == TraceState.Doubtful);
        File.WriteAllText(Running, before);
        _ = Store.Peek([]);
        C("regarder ne change aucun fichier", File.ReadAllText(Running) == before && Directory.GetFiles(dir).Select(Path.GetFileName).SequenceEqual(["en-cours.json"]));
    }

    /// Preuve impossible à écrire : la campagne s'arrête, et la mémoire garde ce qui est connu.
    static void Exposed(Action<string, bool> C)
    {
        Data("expose");
        (RunTrace.Every, RunTrace.Grace) = (0.1, 0.4);
        var said = new List<string>();
        string halted = "";
        var runner = new TestRunner([]) { Host = new ProcessSelfTest.ScriptHost(_dir, _ => new() { Raw = Line(Fault()) }) };
        runner.Unsaved += w => { lock (said) said.Add(w); };
        runner.Halted += w => halted = w;
        // Seule la première trace passe, comme sur un disque qui se remplit pendant l'essai.
        int n = 0;
        Store.Fault = (op, f) => { if (op == "écrire" && Path.GetFileName(f) == "en-cours.json" && Interlocked.Increment(ref n) > 1) throw new IOException("Espace insuffisant sur le disque."); };
        var results = new List<TestResult>();
        var sw = Stopwatch.StartNew();
        runner.RunAsync(new CampaignPlan { Id = "expose", Tests = [Cpu(60), Cpu(60)] }, results, CancellationToken.None).GetAwaiter().GetResult();
        Store.Fault = null;
        C("preuve impossible à écrire : dit tout de suite, essai arrêté, suite non lancée", said.Count > 0 && said[0].Contains("Espace insuffisant") && halted != "" && runner.Ending == TestRunner.Halt.Persistence && results.Count == 1 && sw.Elapsed.TotalSeconds < 30);
        C("preuve impossible à écrire : elle reste en mémoire, donc exportable", results is [{ Errors: [{ Fault.Seed: 0xFEDCBA9876543210 }, ..], Credit: 0 or null }]);
    }

    /// Arrêt au premier écart vérifié, quand la campagne le demande.
    static void Early(Action<string, bool> C)
    {
        Data("premier");
        (RunTrace.Every, RunTrace.Grace) = (0.1, 5);
        (TestRunner Runner, List<TestResult> Results, double Took) Go(bool stop, CpuFault f, double after)
        {
            using var cts = new CancellationTokenSource();
            var runner = new TestRunner([]) { StopOnVerified = stop, Host = new ProcessSelfTest.ScriptHost(_dir, _ => new() { Raw = new Msg { T = "error", Component = "ram", Text = "écart", RamFault = new RamFault { Id = 1, Session = "s", Motif = "damier", Origin = f.Origin } }.ToJson() }) };
            var results = new List<TestResult>();
            cts.CancelAfter(TimeSpan.FromSeconds(after));
            var sw = Stopwatch.StartNew();
            var ram = new TestDef("ram", "ram", "Mémoire vive", "", 60, [("ram", "")]);
            runner.RunAsync(new CampaignPlan { Id = Guid.NewGuid().ToString("N"), Tests = [ram, ram] }, results, cts.Token).GetAwaiter().GetResult();
            return (runner, results, sw.Elapsed.TotalSeconds);
        }
        var early = Go(true, Fault(), 30);
        C("arrêt au premier écart vérifié : après le délai laissé aux relectures, suite non lancée", early.Took is > 4.5 and < 25 && early.Results is [{ Errors.Count: >= 1, Credit: 0 }] && early.Runner.Ending == TestRunner.Halt.Safety);
        var injected = Fault(); injected.Origin = CpuFault.Injection;
        C("erreur injectée : elle n'arrête rien", Go(true, injected, 7).Took >= 6.5);
        C("arrêt au premier écart non demandé : l'essai continue", Go(false, Fault(), 7).Took >= 6.5);
    }

    static string Read(string dir)
    {
        try { using var f = new FileStream(Path.Combine(dir, "en-cours.json"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); using var r = new StreamReader(f); return r.ReadToEnd(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }
}
