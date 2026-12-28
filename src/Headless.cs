// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Saumon.Core;
using Saumon.Core.Headless;
using Saumon.Core.Reports;
using Saumon.Workers;
using Period = Saumon.Core.Period;

namespace Saumon;

/// Campagne sans interface : « --no-gui --config fichier.json » et une seule action. Aucune fenêtre, aucune question, aucun réseau, aucune élévation.
/// Même moteur, mêmes protections, même reprise et mêmes rapports que la fenêtre. Sortie : événements JSON, un par ligne ; messages : flux d'erreur.
public static class Headless
{
    /// Codes de sortie, stables.
    public const int Done = 0, Mismatch = 1, Invalid = 2, Refused = 3, Incomplete = 4, Failed = 5;

    static readonly string[] Actions = ["--validate", "--dry-run", "--run", "--recover-only"];
    public static bool Asked(string[] args) => args.Any(a => a is "--no-gui" or "--config" || Actions.Contains(a));

    /// Accès au système. La recette le remplace par une machine fictive et des processus factices ; aucun fichier de campagne ne peut le faire.
    internal sealed class Site
    {
        public RunnerHost Host { get; init; } = RunnerHost.Real;
        public double ProgressSeconds { get; init; } = 5;
        /// Délai de campagne raccourci par la recette.
        public double? Timeout { get; init; }
        /// Annulation demandée par la recette, comme le ferait Ctrl+C.
        public Func<bool> Cancelled { get; init; } = () => false;
        /// Délais bornés, après les tests : lecture du journal de Windows, puis écriture des rapports.
        public double ReadSeconds { get; init; } = 60;
        public double ExportSeconds { get; init; } = 120;
        public bool Attach { get; init; } = true;
    }

    public static int Run(string[] args) => Run(args, new Site());

    internal static int Run(string[] args, Site site)
    {
        // Les sorties redirigées d'abord : rejoindre la console du parent, pour Ctrl+C, ne doit pas les changer.
        Stream o = Console.OpenStandardOutput(), e = Console.OpenStandardError();
        if (site.Attach && Native.AttachConsole(-1) != 0) { if (o == Stream.Null) o = Console.OpenStandardOutput(); if (e == Stream.Null) e = Console.OpenStandardError(); }
        // Redirigé : toujours UTF-8. Affiché dans une console : son propre jeu de caractères, sinon les accents seraient illisibles. Le réglage de la console n'est pas changé.
        return Run(args, site, o, e, Console.IsOutputRedirected ? null : Console.OutputEncoding, Console.IsErrorRedirected ? null : Console.OutputEncoding);
    }

    internal static int Run(string[] args, Site site, Stream stdout, Stream stderr, System.Text.Encoding? events = null, System.Text.Encoding? words = null)
    {
        var stream = new EventStream(stdout, stderr, events, words);
        try { return new Call(site, stream).Go(args); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Défaut de l'application : dit, jamais présenté comme un défaut du PC. Une trace en cours reste sur le disque.
            stream.Event("error", new() { ["code"] = "internal-error", ["message"] = $"Erreur interne de l'application : {e.GetType().Name}, {Mask.Paths(e.Message)}" });
            stream.Finish(new() { ["action"] = null, ["state"] = "failed", ["exitCode"] = Failed, ["reports"] = new JsonArray() }, $"Erreur interne de l'application ({e.GetType().Name}). Cela ne dit rien du PC. Si un test tournait, relancez avec --recover-only.");
            return Failed;
        }
    }

    public const string Usage = """
        Campagne sans interface :
          Saumon-TestHardware.exe --no-gui --config "campagne.json" ACTION

          --validate       contrôle le fichier seul ; aucun accès au matériel, rien n'est écrit
          --dry-run        montre le plan résolu et les repères des pièces ; aucune charge, rien n'est écrit
          --run            lance les tests dans l'ordre, puis écrit les rapports
          --recover-only   range un test interrompu et écrit son rapport ; aucun test n'est lancé

          Codes de sortie : 0 action réussie, sans écart vérifié ; 1 écart vérifié ; 2 demande ou fichier invalide ;
          3 lancement refusé ; 4 campagne incomplète, annulée ou interrompue ; 5 erreur interne ou rapport non écrit.
          Sortie : un événement JSON par ligne. Messages : flux d'erreur.
        """;

    /// Fichier de référence livré avec l'application : le programme seul suffit pour écrire une campagne.
    static string Example() { using var s = typeof(Headless).Assembly.GetManifestResourceStream("cpu-30min.json")!; using var r = new StreamReader(s); return r.ReadToEnd().TrimEnd(); }

    /// Un appel, du contrôle des arguments au dernier événement.
    sealed class Call(Site site, EventStream stream)
    {
        readonly RunnerHost _host = site.Host;
        readonly DateTime _began = DateTime.UtcNow;
        string _action = "";
        CampaignConfig _config = null!;

        public int Go(string[] args)
        {
            if (args is ["--no-gui", "--help" or "-h" or "/?"]) { stream.Say(Usage + "\n\nExemple de fichier, processeur seul pendant 30 min :\n\n" + Example()); return End("help", Done, ""); }
            string? file = null;
            var problems = new List<string>();
            int gui = 0, configs = 0;
            var actions = new List<string>();
            for (int i = 0; i < args.Length; i++)
                if (args[i] == "--no-gui") gui++;
                else if (args[i] == "--config")
                {
                    configs++;
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) && args[i + 1].Trim() != "") file = args[++i]; else problems.Add("--config attend un fichier");
                }
                else if (Actions.Contains(args[i])) actions.Add(args[i]);
                else problems.Add($"argument inconnu : {args[i]}");
            if (gui != 1) problems.Insert(0, gui == 0 ? "--no-gui manque" : "--no-gui est donné plusieurs fois");
            if (configs == 0) problems.Add("--config \"fichier.json\" manque"); else if (configs > 1) problems.Add("un seul fichier de campagne est accepté");
            if (actions.Count != 1) problems.Add(actions.Count == 0 ? $"une action manque : {string.Join(", ", Actions)}" : $"une seule action est acceptée, pas {string.Join(" et ", actions)}");
            if (problems.Count > 0)
            {
                foreach (var p in problems) Error("invalid-arguments", p);
                stream.Say(Usage);
                return End("invalid", Invalid, "Arguments invalides : rien n'a été lancé.");
            }

            _action = actions[0][2..];
            var (config, wrong) = CampaignConfig.Load(file!);
            if (config == null)
            {
                foreach (var p in wrong.Take(50)) Error("invalid-config", p.Text, p.Path);
                return End("invalid", Invalid, $"Fichier de campagne refusé, {Diagnosis.Plural(wrong.Count, "erreur")} : rien n'a été lancé.");
            }
            _config = config;
            stream.Event("started", new() { ["action"] = _action, ["appVersion"] = typeof(Headless).Assembly.GetName().Version?.ToString(3), ["configVersion"] = 1, ["processId"] = Environment.ProcessId });
            return _action switch { "validate" => Validate(), "dry-run" => DryRun(), "run" => RunTests(), _ => Recover() };
        }

        // ---- Sorties

        void Error(string code, string text, string? path = null)
        {
            var o = new JsonObject { ["code"] = code, ["message"] = text };
            if (path != null) o["path"] = path;
            stream.Event("error", o);
            stream.Say(path is null or "$" ? $"Erreur : {text}." : $"Erreur, {path} : {text}.");
        }
        void Warn(string code, string text) { stream.Event("warning", new() { ["code"] = code, ["message"] = text }); stream.Say(text); }

        /// Le seul dernier événement. Toutes les dimensions y sont, même si une seule décide du code.
        int End(string state, int code, string words, JsonObject? more = null, ReportOutcome? saved = null, string? reportId = null)
        {
            var o = new JsonObject { ["action"] = _action == "" ? null : _action, ["state"] = state, ["exitCode"] = code, ["message"] = words };
            foreach (var (k, v) in (more ?? []).ToList()) { more!.Remove(k); o[k] = v; }
            o["reportId"] = saved?.Ok == true ? reportId : null;
            var files = new JsonArray();
            if (saved?.Html is { } html) files.Add(new JsonObject { ["format"] = "html", ["path"] = html });
            if (saved?.Json is { } json) files.Add(new JsonObject { ["format"] = "json", ["path"] = json });
            o["reports"] = files;
            o["elapsedSeconds"] = Math.Round((DateTime.UtcNow - _began).TotalSeconds, 1);
            stream.Finish(o, words + string.Concat((saved?.Files ?? []).Select(f => $"\nRapport : {f}")));
            return code;
        }

        static JsonArray List(IEnumerable<string> l) => new([.. l.Select(x => (JsonNode?)JsonValue.Create(x))]);

        JsonObject Protections() => new() { ["stopOnVerifiedError"] = _config.StopOnVerified, ["diskTestWritesAllowed"] = _config.DiskWrites, ["combinedLoadAllowed"] = _config.CombinedLoad };
        JsonObject Output() => new() { ["scope"] = _config.Full ? "full" : "session", ["formats"] = List(Formats()), ["directory"] = _config.Directory };
        IEnumerable<string> Formats() { if (_config.Formats.HasFlag(ReportFormats.Html)) yield return "html"; if (_config.Formats.HasFlag(ReportFormats.Json)) yield return "json"; }

        // ---- Actions

        int Validate()
        {
            stream.Event("validated", new()
            {
                ["tests"] = new JsonArray([.. _config.Tests.Select(t => (JsonNode)new JsonObject { ["index"] = t.Index, ["kind"] = t.Kind, ["profile"] = t.Profile == "" ? null : t.Profile, ["target"] = t.Kind == "disk-write" ? t.Write!.Target : t.Target == "" ? null : t.Target, ["plannedSeconds"] = t.Seconds })]),
                ["timeoutSeconds"] = _config.TimeoutSeconds, ["protections"] = Protections(), ["report"] = Output(), ["hardwareChecked"] = false,
            });
            return End("valid", Done, "Fichier de campagne valide. Aucun matériel n'a été lu et aucun test n'a été lancé : ce n'est pas un résultat de test.");
        }

        /// Matériel lu sans charge, historique tel qu'il est.
        (SystemInfo Sys, List<TestResult> Results, Dictionary<string, DateTime> Repairs) Read()
        {
            var sys = _host.ReadSystem();
            (sys.GpuCards, sys.GpuNote) = _host.CardsAsync().GetAwaiter().GetResult();
            var results = Store.LoadResults();
            Store.MigrateDiskKeys(results, sys.Disks);
            Store.MigrateWindowsErrors(results);
            return (sys, results, Store.LoadRepairs());
        }

        JsonObject Describe(ResolvedPlan p, SystemInfo sys)
        {
            string Target(string key) => sys.Disks.FirstOrDefault(d => d.Key == key) is { } d ? ResolvedPlan.DiskTarget(d) : sys.GpuCards?.FirstOrDefault(c => c.Key == key) is { } c ? ResolvedPlan.GpuTarget(c) : key;
            return new()
            {
                ["tests"] = new JsonArray([.. p.Tests.Select((t, i) => (JsonNode)new JsonObject { ["index"] = i, ["kind"] = t.Asked.Kind, ["profile"] = t.Asked.Profile == "" ? null : t.Asked.Profile, ["title"] = t.Test.Title, ["target"] = t.Target is "" or "platform" or "power" ? null : Target(t.Target), ["plannedSeconds"] = t.Test.Seconds, ["load"] = t.Test.Workers.Length > 0 || WriteApproval.IsActiveBoard(t.Test) })]),
                ["plannedSeconds"] = p.Planned, ["timeoutSeconds"] = p.Timeout(_config), ["protections"] = Protections(), ["report"] = Output(),
                ["diskWrites"] = new JsonArray([.. (p.Campaign?.Consents.Values ?? []).Select(w => (JsonNode)new JsonObject { ["target"] = Target(w.Disk), ["volume"] = w.Root, ["maxBytes"] = w.Cap, ["folder"] = w.Folder == "" ? null : w.Folder })]),
            };
        }

        int DryRun()
        {
            var (sys, results, repairs) = Read();
            var plan = ResolvedPlan.Of(_config, sys, results, Since(repairs), _host);
            var refused = plan.Refused.ToList();
            var (state, _, _) = Store.Peek(results);
            if (state == TraceState.Active) refused.Add(new("history-busy", "", $"un test tourne déjà : {CampaignPlace.Taken}"));
            else if (state != TraceState.None) refused.Add(new("recovery-required", "", "un test interrompu attend d'être récupéré. Lancez d'abord --recover-only"));
            else if (CampaignPlace.Busy) refused.Add(new("history-busy", "", CampaignPlace.Taken));
            var o = Describe(plan, sys);
            o["targets"] = new JsonArray([.. sys.Disks.Select(d => (JsonNode)new JsonObject { ["kind"] = "disk", ["target"] = ResolvedPlan.DiskTarget(d), ["name"] = d.Model, ["volumes"] = List(d.Letters.Select(l => $"{l}:")), ["testVolume"] = d.TestPath == "" ? null : d.TestPath, ["usable"] = d.Testable, ["reason"] = d.Testable ? null : d.Untestable, ["identityReliable"] = d.Stable }),
                .. (sys.GpuCards ?? []).Select(c => (JsonNode)new JsonObject { ["kind"] = "gpu", ["target"] = ResolvedPlan.GpuTarget(c), ["name"] = c.Name, ["usable"] = c.Available, ["reason"] = c.Available ? null : c.Reason, ["identityReliable"] = c.Reliable })]);
            // Vérifier un droit d'écriture demande d'écrire : c'est dit, pas supposé.
            string[] open = ["écriture dans le dossier des rapports", "écriture de la trace et de l'historique", "place libre au moment du lancement", .. plan.Writes.Count > 0 ? ["création du fichier d'essai sur le disque"] : Array.Empty<string>()];
            o["notChecked"] = List(open);
            stream.Event("plan", o);
            stream.Say("Plan résolu :" + string.Concat(plan.Tests.Select((t, i) => $"\n  {i + 1}. {t.Test.Title}, {Diagnosis.Duration(t.Test.Seconds)}")) + $"\nDurée maximale : {Diagnosis.Duration(plan.Timeout(_config))}. Rapports : {_config.Directory}\nImpossible à vérifier sans écrire : {string.Join(" ; ", open)}.");
            foreach (var r in refused) Error(r.Code, r.Text, r.Path == "" ? null : r.Path);
            return refused.Count > 0 ? End("refused", Refused, "Cette campagne ne pourrait pas être lancée maintenant. Rien n'a été lancé ni écrit.")
                : End("planned", Done, "Cette campagne peut être lancée. Aucun test n'a été lancé et rien n'a été écrit : ce n'est pas un résultat de test.");
        }

        static Func<string, DateTime?> Since(Dictionary<string, DateTime> repairs) => k => repairs.TryGetValue(k, out var t) ? t : null;

        int Refuse(string code, string text, string? path = null) { Error(code, text, path); return End("refused", Refused, "Aucun test lancé."); }

        // Fin demandée, et pourquoi : annulation ou délai dépassé.
        readonly CancellationTokenSource _stop = new();
        volatile string _why = "";
        void Halt(string why) { lock (_stop) { if (_why != "") return; _why = why; } _stop.Cancel(); }

        int RunTests()
        {
            // Une mise à jour ne peut pas remplacer l'application pendant la campagne, et une seule campagne écrit dans cet historique, toutes sessions de Windows confondues.
            using var app = UpdateProgram.EnterTest();
            if (app == null) return Refuse("update-running", "une mise à jour de l'application est en cours. Réessayez dans un instant");
            using var place = CampaignPlace.Enter();
            if (place == null) return Refuse("history-busy", CampaignPlace.Taken);
            using var signals = Signals();
            using var watch = new Timer(_ => { if (site.Cancelled()) Halt("cancelled"); }, null, 100, 100);

            var (sys, results, repairs) = Read();
            if (Store.ResultsState == FileState.Denied || Store.RepairsState == FileState.Denied) return Refuse("history-locked", "Windows refuse la lecture de l'historique des tests. Fermez le programme qui l'utilise");
            if (Store.Peek(results, held: true).State != TraceState.None) return Refuse("recovery-required", "un test interrompu attend d'être récupéré. Sa trace est conservée. Lancez d'abord --recover-only avec ce même fichier");
            var plan = ResolvedPlan.Of(_config, sys, results, Since(repairs), _host);
            if (plan.Refused.Count > 0 || plan.Campaign == null)
            {
                foreach (var r in plan.Refused) Error(r.Code, r.Text, r.Path);
                return End("refused", Refused, "Aucun test lancé : le plan demandé ne peut pas être suivi tel quel, et il n'est pas remplacé par un autre.");
            }
            if (ReportFiles.Probe(_config.Directory) is { } blocked) return Refuse("report-directory", $"le dossier des rapports ne peut pas recevoir de fichier : {blocked}", "$.report.directory");

            double limit = site.Timeout ?? plan.Timeout(_config), left = limit - (DateTime.UtcNow - _began).TotalSeconds;
            if (left <= 0) Halt("timed-out");
            using var clock = new Timer(_ => Halt("timed-out"), null, left <= 0 ? Timeout.Infinite : (long)(left * 1000), Timeout.Infinite);
            stream.Event("plan", Describe(plan, sys));
            stream.Say($"Campagne : {Diagnosis.Plural(plan.Tests.Count, "test")}, {Diagnosis.Duration(plan.Planned)} prévues, {Diagnosis.Duration(limit)} au plus. Ces tests poussent le PC à fond : un composant instable peut provoquer un écran bleu ou un arrêt brutal.");

            var session = Session.Open(DateTime.UtcNow.AddMilliseconds(-1), sys.Disks);
            var startUtc = DateTime.UtcNow;
            var runs = new List<TestResult>();
            string halted = "";
            var progress = new Progress();
            var runner = new TestRunner(sys.Disks) { Since = Since(repairs), Host = _host, Machine = sys, PlaceHeld = true, StopOnVerified = _config.StopOnVerified };
            runner.Started += (t, i) =>
            {
                progress.Begin(i, t.Title);
                stream.Event("test-started", new() { ["index"] = i, ["count"] = plan.Tests.Count, ["kind"] = plan.Tests[i].Asked.Kind, ["title"] = t.Title, ["plannedSeconds"] = t.Seconds });
                stream.Say($"Test {i + 1} sur {plan.Tests.Count} : {t.Title}, {Diagnosis.Duration(t.Seconds)}.");
            };
            runner.Message += (_, m) => progress.See(m);
            // Ce que la trace contient déjà survit à un arrêt brutal : c'est ce moment qui compte, pas celui où l'écart a été reçu.
            runner.Traced += t =>
            {
                int n = t.Errors.Count(Proofs.Verified);
                if (progress.Saved(n)) { stream.Event("mismatch-saved", new() { ["index"] = progress.Index, ["verifiedMismatches"] = n, ["step"] = t.Step }); stream.Say($"Écart vérifié enregistré ({Diagnosis.Plural(n, "écart")}). Il ne désigne pas à lui seul une pièce."); }
            };
            runner.Unsaved += w => { if (w != "") Warn("trace-not-saved", $"La trace du test ne peut plus être enregistrée ({w})."); else stream.Event("trace-saved-again", new()); };
            runner.Halted += w => { halted = w; Warn("campaign-halted", w); };
            runner.Finished += r =>
            {
                lock (runs) runs.Add(r);
                stream.Event("test-finished", new() { ["index"] = progress.Index, ["title"] = r.Title, ["status"] = ReportJson.StatusCode(r.Status), ["label"] = Report.StatusText(r), ["plannedSeconds"] = r.Planned, ["observedSeconds"] = Math.Round(r.Seconds, 1), ["validatedSeconds"] = r.Credit, ["verifiedMismatches"] = r.Errors.Count(Proofs.Verified), ["errors"] = r.Errors.Count });
                stream.Say($"{r.Name} : {Report.StatusInline(r)}.");
            };
            using var ticker = new Timer(_ => { if (progress.Now() is { } p) stream.Progress(p); }, null, (long)(site.ProgressSeconds * 1000), (long)(site.ProgressSeconds * 1000));

            Native.SetThreadExecutionState(0x80000001); // pas de mise en veille pendant les tests
            var ending = TestRunner.Halt.None;
            try
            {
                var run = Task.Run(() => runner.RunAsync(plan.Campaign, results, _stop.Token));
                // Après une demande d'arrêt, les processus ont un temps borné pour rendre la main ; le moteur les arrête ensuite lui-même.
                while (!run.Wait(500)) if (_stop.IsCancellationRequested && !run.Wait(TimeSpan.FromSeconds(180))) { Warn("engine-stuck", "Les processus de test ne se sont pas arrêtés à temps. La trace du test est conservée : utilisez --recover-only."); ending = TestRunner.Halt.Internal; break; }
                if (ending == TestRunner.Halt.None) ending = runner.Ending;
            }
            finally { progress.End(); Native.SetThreadExecutionState(0x80000000); }

            List<TestResult> mine;
            lock (runs) mine = [.. runs];
            bool whole = mine.Count == plan.Tests.Count && mine.All(Whole);
            // Tout était déjà fini : un arrêt demandé après coup n'enlève rien au résultat.
            string why = whole ? "" : _why;
            var steps = plan.Tests.Select((t, i) => new PlanStep(i + 1, t.Asked.Kind, t.Asked.Profile, t.Test.Title, t.Test.Seconds, t.Target, i < mine.Count ? "" : why == "timed-out" ? "délai de la campagne dépassé avant ce test" : why != "" ? "campagne annulée avant ce test" : halted != "" ? "campagne arrêtée avant ce test" : "non lancé", i < mine.Count ? mine[i].Run : null) { Label = t.Test.Profile ?? "" }).ToList();
            bool wrong = mine.Any(r => !Proofs.Simulated(r) && r.Errors.Any(Proofs.Verified));
            if (mine.Count == 0 && ending is TestRunner.Halt.Refused or TestRunner.Halt.Recovery) return End("refused", Refused, "Aucun test lancé. " + halted);

            string state = ending == TestRunner.Halt.Persistence ? "persistence-error" : ending == TestRunner.Halt.Internal ? "internal-error" : wrong ? "verified-error" : why != "" ? why : whole ? "completed" : "incomplete";
            string text = state switch
            {
                "completed" => "Tous les tests demandés sont allés au bout, sans écart vérifié sur la partie testée.", "verified-error" => "Un écart a été vérifié. Il ne désigne pas à lui seul la pièce en cause." + (why == "timed-out" ? " Le délai de la campagne a aussi été dépassé." : why != "" ? " La campagne a aussi été annulée." : ""),
                "timed-out" => $"Délai de la campagne dépassé ({Diagnosis.Duration(limit)}) : bilan partiel.", "cancelled" => "Campagne annulée : bilan partiel.", "persistence-error" => "Campagne arrêtée : un résultat ou une trace n'a pas pu être enregistré.", "internal-error" => "Campagne arrêtée par une erreur interne de l'application. Cela ne dit rien du PC.",
                _ => "Campagne incomplète : au moins un test n'est pas allé au bout ou ne permet pas de conclure.",
            };
            var applied = new AppliedPlan
            {
                Steps = steps, StopOnVerified = _config.StopOnVerified, TimeoutSeconds = limit, DiskWrites = _config.DiskWrites, CombinedLoad = _config.CombinedLoad, StartUtc = startUtc, EndUtc = DateTime.UtcNow, Ending = state, EndingText = text,
                WriteCaps = [.. plan.Campaign.Consents.Values.Select(w => (w.Disk, w.Cap))],
            };
            var (shot, saved) = Publish(sys, results, mine, repairs, session, applied);
            int code = ending is TestRunner.Halt.Persistence or TestRunner.Halt.Internal || !saved.Ok ? Failed : wrong ? Mismatch : whole ? Done : Incomplete;
            // Après un écart, la raison de l'arrêt est déjà dite : il reste à dire que la suite n'a pas eu lieu.
            string rest = state == "verified-error" ? mine.Count < plan.Tests.Count ? " Les tests suivants n'ont pas été lancés." : "" : halted == "" ? "" : " " + halted;
            return End(state, code, text + rest + (saved.Ok ? "" : $" Rapport non écrit : {saved.Problem}. Les résultats restent dans l'historique de l'application."), Balance(shot, mine, plan.Tests.Count, why), saved, shot?.Id);
        }

        /// Essai mené au bout : une charge doit aussi avoir couvert ce qu'elle promet ; une consultation n'a rien à couvrir. Le parcours carte mère n'accorde jamais de durée.
        static bool Whole(TestResult r) => r.Status == TestStatus.Inventory || r.Status == TestStatus.Ok && (r.Id == "board" ? r.Board?.Complete == true : r.Credit > 0);

        static JsonObject Balance(ReportSnapshot? s, List<TestResult> mine, int planned, string why)
        {
            var o = new JsonObject
            {
                ["execution"] = new JsonObject { ["planned"] = planned, ["started"] = mine.Count, ["completed"] = mine.Count(Whole), ["interrupted"] = mine.Count(RecoveredText.Cut), ["cancelled"] = why == "cancelled", ["timedOut"] = why == "timed-out" },
                ["tests"] = new JsonArray([.. mine.Select(r => (JsonNode)new JsonObject { ["reportTestId"] = s?.Results.FirstOrDefault(x => x.Id == r.Id && x.Start == r.Start) is { } x ? s.Test(x) : null, ["title"] = r.Title, ["status"] = ReportJson.StatusCode(r.Status) })]),
                ["verifiedMismatches"] = mine.Sum(r => r.Errors.Count(x => Proofs.Verified(x) && !Proofs.Simulated(r))),
            };
            o["diagnosis"] = s == null ? null : new JsonObject { ["headline"] = s.Top.Fact, ["firstAction"] = s.Top.First == "" ? null : s.Top.First, ["execution"] = s.Top.Execution, ["coverage"] = s.Top.Coverage, ["proof"] = s.Top.Proof, ["scope"] = s.ScopeText };
            return o;
        }

        /// Diagnostic puis rapports, chacun dans un temps borné. Une lecture trop longue du journal de Windows laisse un rapport qui le dit, pas une campagne perdue.
        (ReportSnapshot? Shot, ReportOutcome Saved) Publish(SystemInfo sys, List<TestResult> results, List<TestResult> mine, Dictionary<string, DateTime> repairs, Session session, AppliedPlan? plan)
        {
            var since = DateTime.Now.AddDays(-60);
            var read = Task.Run(() => { try { sys.RefreshHealth(_host.Health); return _host.History(since, sys.Disks); } catch (Exception e) when (e is not OutOfMemoryException) { return null; } });
            var history = (read.Wait(TimeSpan.FromSeconds(site.ReadSeconds)) ? read.Result : null) ?? new EventHistory { Since = since, Readable = false };
            try
            {
                var d = _config.Full ? Diagnosis.Build(sys, history, results, repairs, null, Store.LoadPeriod()) : Diagnosis.Now(sys, history, mine, session);
                var shot = ReportSnapshot.Take(sys, d, _config.Full ? [.. results] : mine, _config.Full, _config.Full ? Store.ResultsNote : "", plan: plan, single: true);
                var write = Task.Run(() => ReportFiles.Save(shot, _config.Directory, _config.Formats));
                var saved = write.Wait(TimeSpan.FromSeconds(site.ExportSeconds)) ? write.Result : new(null, null, null, "l'écriture a pris trop de temps");
                if (saved.Ok) stream.Event("report", new() { ["reportId"] = shot.Id, ["paths"] = List(saved.Files) }); else Error("report-not-saved", $"rapport non écrit : {saved.Problem}");
                return (shot, saved);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Error("report-not-saved", $"rapport non composé, erreur interne ({e.GetType().Name})");
                return (null, new(null, null, null, "erreur interne pendant la composition du rapport"));
            }
        }

        /// Seuls les réglages de rapport du fichier servent ici : le plan fourni n'est ni lancé, ni confondu avec celui qui a été coupé.
        int Recover()
        {
            using var place = CampaignPlace.Enter();
            if (place == null) return Refuse("history-busy", CampaignPlace.Taken);
            var results = Store.LoadResults();
            if (Store.ResultsState == FileState.Denied) return Refuse("history-locked", "Windows refuse la lecture de l'historique des tests. Fermez le programme qui l'utilise");
            var (state, trace, _) = Store.Peek(results, held: true);
            if (state == TraceState.Doubtful && trace != null) return Refuse("state-undetermined", "une fenêtre d'une ancienne version est ouverte : ce test tourne peut-être encore. Fermez-la, puis recommencez");
            if (state == TraceState.None) { _ = Store.RecoverInterrupted(results); return End("nothingToRecover", Done, "Aucun test interrompu à récupérer. Aucun rapport n'a été créé, et cela ne dit rien de l'état du PC."); }

            var recovery = Store.RecoverInterrupted(results);
            if (recovery.Warning != "") Warn("trace-damaged", recovery.Warning);
            if (recovery.Added is null && recovery.Problem is { } kept) { Error("trace-not-recovered", kept.TrimEnd('.')); return End("failed", Failed, "La trace du test interrompu n'a pas pu être reprise. Elle est conservée : recommencez plus tard."); }
            if (recovery.Added is not { } found) return End("unreadable", Incomplete, "Un test a été interrompu, mais sa trace était illisible. Elle est gardée à part, et aucun rapport n'a été créé.");
            // Toute la campagne coupée : les essais finis avant la coupure en font partie.
            var mine = results.Where(r => ReferenceEquals(r, found) || found.Campaign is { } c && r.Campaign == c).ToList();
            bool wrong = mine.Any(r => !Proofs.Simulated(r) && r.Errors.Any(Proofs.Verified)), cut = RecoveredText.Cut(found);
            stream.Event("recovered", new() { ["title"] = found.Title, ["status"] = ReportJson.StatusCode(found.Status), ["cause"] = found.Cut?.Cause, ["lastStep"] = found.LastStep, ["observedSeconds"] = Math.Round(found.Seconds, 1), ["verifiedMismatches"] = found.Errors.Count(Proofs.Verified), ["saved"] = recovery.Problem == null });
            stream.Say(string.Join("\n", RecoveredText.Lines(found).Prepend(RecoveredText.Fact(found) + ".")));
            if (recovery.Problem is { } lost) Error("history-not-saved", $"l'historique n'a pas pu être enregistré ({lost.TrimEnd('.')}). La trace est conservée");

            var sys = _host.ReadSystem();
            (sys.GpuCards, sys.GpuNote) = _host.CardsAsync().GetAwaiter().GetResult();
            Store.MigrateWindowsErrors(results);
            var session = Session.Open(Period.ToUtc(mine.Min(r => r.Start)).AddSeconds(-1), sys.Disks);
            var (shot, saved) = Publish(sys, results, mine, Store.LoadRepairs(), session, null);
            int code = recovery.Problem != null || !saved.Ok ? Failed : wrong ? Mismatch : cut || !mine.All(Whole) ? Incomplete : Done;
            return End("recovered", code, $"Test interrompu récupéré{(wrong ? ", avec un écart vérifié avant l'arrêt" : "")}. Aucun test n'a été lancé." + (saved.Ok ? "" : $" Rapport non écrit : {saved.Problem}."), Balance(shot, mine, mine.Count + (found.Cut?.NotStarted?.Count ?? 0), ""), saved, shot?.Id);
        }

        /// Ctrl+C, Ctrl+Pause, fermeture de la console, fin de session : arrêt propre, bilan partiel.
        IDisposable Signals()
        {
            var l = new List<IDisposable>();
            foreach (var s in new[] { PosixSignal.SIGINT, PosixSignal.SIGQUIT, PosixSignal.SIGHUP, PosixSignal.SIGTERM })
                try
                {
                    l.Add(PosixSignalRegistration.Create(s, c =>
                    {
                        c.Cancel = true;
                        Halt("cancelled");
                        // Windows termine le programme peu après le retour de cet appel : il attend le plus longtemps possible. La trace est déjà sur le disque.
                        if (s is PosixSignal.SIGHUP or PosixSignal.SIGTERM) Thread.Sleep(30_000);
                    }));
                }
                catch (Exception e) when (e is IOException or PlatformNotSupportedException) { }
            return new Several(l);
        }
        sealed class Several(List<IDisposable> l) : IDisposable { public void Dispose() { foreach (var x in l) x.Dispose(); } }
    }

    /// Avancement, tenu par les fils des processus de test et lu par un minuteur : rien ne s'y écrit, donc rien n'y attend.
    sealed class Progress
    {
        readonly object _gate = new();
        readonly System.Diagnostics.Stopwatch _clock = new();
        string _title = "", _step = "";
        int _errors, _saved;
        bool _on;
        public int Index { get; private set; }
        public void Begin(int index, string title) { lock (_gate) { (Index, _title, _step, _errors, _saved, _on) = (index, title, "", 0, 0, true); _clock.Restart(); } }
        public void End() { lock (_gate) _on = false; }
        public void See(Msg m) { lock (_gate) { if (m.T == "step" && m.Text != "") _step = m.Text; else if (m.T == "error") _errors++; } }
        public bool Saved(int n) { lock (_gate) { if (n <= _saved) return false; _saved = n; return true; } }
        public JsonObject? Now() { lock (_gate) return !_on ? null : new() { ["index"] = Index, ["title"] = _title, ["elapsedSeconds"] = Math.Round(_clock.Elapsed.TotalSeconds, 1), ["step"] = _step == "" ? null : _step, ["reportedMismatches"] = _errors, ["savedMismatches"] = _saved }; }
    }
}
