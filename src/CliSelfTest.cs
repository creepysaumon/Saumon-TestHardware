// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Saumon.Core;
using Saumon.Core.Headless;
using Saumon.Core.Reports;

namespace Saumon;

/// Recette du mode sans interface : fichier de campagne, quatre actions, six codes, événements, rapports, et le vrai exécutable avec des processus factices.
/// Aucun matériel, aucune charge, aucune fenêtre ; dossier temporaire privé.
public static class CliSelfTest
{
    static string _dir = "", _exe = Environment.ProcessPath!;
    static int _n;

    public static void Run(Action<string, bool> check, Action<string> info)
    {
        void C(string name, bool ok) => check("Sans interface : " + name, ok);
        string? saved = Environment.GetEnvironmentVariable("SAUMON_DATA");
        _dir = Path.Combine(Path.GetTempPath(), "saumon-cli-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_dir);
        try { Reference(C); Schema(C); Refusals(C); Paths(C); Arguments(C); Validate(C); DryRun(C); Targets(C); Campaign(C); Mismatch(C); Cuts(C); Blocked(C); Broken(C); Scopes(C); Writes(C); Recover(C); Output(C, info); Real(C); Two(C); Killed(C, info); }
        finally
        {
            Store.Fault = null; ReportFiles.Fault = null;
            Environment.SetEnvironmentVariable("SAUMON_DATA", saved);
            for (int i = 0; i < 20 && Directory.Exists(_dir); i++) try { Directory.Delete(_dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(100); }
        }
    }

    // ---- Outils

    static string Resource(string name) { using var s = typeof(CliSelfTest).Assembly.GetManifestResourceStream(name)!; using var r = new StreamReader(s, Encoding.UTF8); return r.ReadToEnd(); }
    static string Reference30 => Resource("cpu-30min.json");
    static (CampaignConfig? Config, List<JsonProblem> Problems) Parse(string json, string folder = @"C:\Campagnes") => CampaignConfig.Parse(Encoding.UTF8.GetBytes(json), folder);
    static string One(string test, string more = "") => $$"""{"schemaVersion":1,"tests":[{{test}}]{{(more == "" ? "" : "," + more)}}}""";
    const string Cpu = """{"kind":"cpu","profile":"extended"}""", Ram = """{"kind":"ram","profile":"standard"}""", Out = """ "report":{"directory":"./rapports"} """;

    /// Un essai de campagne dans son propre dossier : données, consignes, fichier de campagne, rapports.
    sealed class Bench
    {
        public readonly string Root = Path.Combine(_dir, $"banc {++_n} é");
        public readonly FakeCampaignSpec Spec;
        public string Data => Path.Combine(Root, "donnees");
        public string Config => Path.Combine(Root, "campagne d'essai.json");
        public string Reports => Path.Combine(Root, "rapports");
        public string SpecFile => Path.Combine(Root, "consigne.json");
        public Bench(string config, FakeCampaignSpec? spec = null)
        {
            Directory.CreateDirectory(Path.Combine(Root, "faux"));
            Spec = spec ?? new();
            Spec.Dir = Path.Combine(Root, "faux");
            File.WriteAllText(Config, config);
            Use();
        }
        public void Use() => Environment.SetEnvironmentVariable("SAUMON_DATA", Data);
        public List<string> Processes => File.Exists(Path.Combine(Spec.Dir, "processus.txt")) ? [.. File.ReadAllLines(Path.Combine(Spec.Dir, "processus.txt"))] : [];
        public List<string> Files(string pattern = "*") => Directory.Exists(Reports) ? [.. Directory.GetFiles(Reports, pattern, SearchOption.AllDirectories)] : [];
        public string Tree() => string.Join("|", Directory.GetFileSystemEntries(Root, "*", SearchOption.AllDirectories).Order().Select(f => File.Exists(f) ? $"{f}:{new FileInfo(f).Length}:{File.GetLastWriteTimeUtc(f).Ticks}" : f));
        public Trip Go(string action, Headless.Site? site = null) => Call(["--no-gui", "--config", Config, action], site ?? FakeCampaign.Site(Spec));
        public JsonElement Report() { using var d = JsonDocument.Parse(File.ReadAllBytes(Files("*.json").Single())); return d.RootElement.Clone(); }
    }

    sealed record Trip(int Code, List<JsonElement> Events, string Words)
    {
        public JsonElement Final => Events[^1];
        public string Type(int i) => Events[i].GetProperty("type").GetString()!;
        public List<JsonElement> Of(string type) => [.. Events.Where(e => e.GetProperty("type").GetString() == type)];
        public string State => Text(Final, "state");
        public bool Error(string code) => Of("error").Any(e => Text(e, "code") == code);
        /// Contrat de la sortie : un seul dernier événement, en dernière place, au même code ; rangs sans trou.
        public bool Sound => Events.Count > 0 && Type(Events.Count - 1) == "final" && Of("final").Count == 1 && Final.GetProperty("exitCode").GetInt32() == Code && Events.Select((e, i) => e.GetProperty("seq").GetInt32() == i + 1).All(x => x);
    }
    /// Champ absent : texte vide, pour que l'essai échoue sous son nom au lieu de tout arrêter.
    static string Text(JsonElement e, params string[] path)
    {
        foreach (var p in path) if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(p, out e)) return "";
        return e.ValueKind == JsonValueKind.String ? e.GetString()! : e.GetRawText();
    }
    static List<JsonElement> Read(string lines) => [.. lines.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => { using var d = JsonDocument.Parse(l); return d.RootElement.Clone(); })];
    static Trip Call(string[] args, Headless.Site site)
    {
        using MemoryStream o = new(), e = new();
        int code = Headless.Run(args, site, o, e);
        return new(code, Read(Encoding.UTF8.GetString(o.ToArray())), Encoding.UTF8.GetString(e.ToArray()));
    }

    /// Accès au système interdit : la moindre lecture de matériel fait échouer l'essai.
    sealed class NoHardware : RunnerHost
    {
        public override SystemInfo ReadSystem() => throw new InvalidOperationException("matériel lu");
        public override Task<(List<GpuDevice> Cards, string Note)> CardsAsync() => throw new InvalidOperationException("cartes lues");
        public override EventHistory History(DateTime since, List<DiskInfo> disks) => throw new InvalidOperationException("journal lu");
        public override (string File, IReadOnlyList<string> Args) Command(IReadOnlyList<string> args) => throw new InvalidOperationException("processus lancé");
    }
    static Headless.Site Closed => new() { Host = new NoHardware(), Attach = false };

    // ---- Fichier de campagne

    static void Reference(Action<string, bool> C)
    {
        var (c, p) = Parse(Reference30);
        C("fichier de référence : un seul test du processeur, 30 min, ni écriture sur disque ni charge combinée", p.Count == 0 && c is { Tests: [{ Kind: "cpu", Profile: "extended", Seconds: 1800 }], DiskWrites: false, CombinedLoad: false, StopOnVerified: true, TimeoutSeconds: 2400, Full: false, Formats: ReportFormats.Both });
        C("fichier de référence : rapports dans le dossier du fichier", c?.Directory == @"C:\Campagnes\rapports");
        var plan = ResolvedPlan.Of(c!, new SystemInfo(), [], _ => null, new NoHardware());
        var window = TestDef.Plan(new SystemInfo(), Depth.Deep, cpuSeconds: 1800).Single(t => t.Id == "cpu");
        C("fichier de référence : exactement le test « Étendu » de la fenêtre", plan is { Refused.Count: 0, Writes.Count: 0, Planned: 1800, Campaign.Consents.Count: 0 } && plan.Tests is [var one] && window != null && one.Test.Workers.SequenceEqual(window.Workers) && one.Test with { Workers = window.Workers } == window && one.Test.Profile?.StartsWith("Étendu", StringComparison.Ordinal) == true);
        var (m, q) = Parse(Resource("multi-tests.json"));
        C("exemple à plusieurs tests : accepté, sans écriture ni charge combinée", q.Count == 0 && m is { Tests.Count: 5, DiskWrites: false, CombinedLoad: false } && m.Tests.All(t => t.Write == null));
    }

    /// Le schéma livré et le lecteur disent la même chose : mêmes profils, mêmes durées, mêmes valeurs par défaut.
    static void Schema(Action<string, bool> C)
    {
        var defs = JsonNode.Parse(Resource("config.schema.json"))!;
        var said = new HashSet<(string, string)>();
        foreach (var (_, d) in defs["$defs"]!.AsObject())
            if (d!["properties"]?["kind"]?["const"]?.GetValue<string>() is { } kind && d["properties"]!["profile"]?["enum"] is JsonArray profiles) foreach (var x in profiles) said.Add((kind, x!.GetValue<string>()));
        C("schéma et lecteur : mêmes types de test et mêmes profils", said.SetEquals(CampaignConfig.Durations.Keys));
        // Chaque durée annoncée dans la description doit être celle du lecteur.
        C("schéma : durées écrites égales aux durées appliquées", defs["$defs"]!.AsObject().Where(d => d.Value!["properties"]?["profile"] != null).All(d =>
        {
            string kind = d.Value!["properties"]!["kind"]!["const"]!.GetValue<string>(), words = d.Value["description"]!.GetValue<string>();
            return d.Value["properties"]!["profile"]!["enum"]!.AsArray().All(x => words.Contains($"{x!.GetValue<string>()} {CampaignConfig.Durations[(kind, x.GetValue<string>())].ToString("#,0", new System.Globalization.NumberFormatInfo { NumberGroupSeparator = " " })} s"));
        }));
        var sys = new SystemInfo { GpuCards = [new() { Id = FakeCampaign.CardId("A"), Name = "A", Reliable = true }], Disks = [new DiskSelfTest.SimDisk(4, "S4", 'T').Info] };
        string all = One("""{"kind":"KIND","profile":"PROFILE"EXTRA}""", """ "safety":{"allowCombinedLoad":true,"allowDiskTestWrites":true} """);
        var bad = new List<string>();
        foreach (var ((kind, profile), seconds) in CampaignConfig.Durations)
        {
            string extra = kind switch { "gpu" => ",\"target\":\"all\"", "disk-write" => $",\"write\":{{\"target\":\"{ResolvedPlan.DiskTarget(sys.Disks[0])}\",\"volume\":\"T:\",\"maxBytes\":4294967296}}", _ => "" };
            var (c, p) = Parse(all.Replace("KIND", kind).Replace("PROFILE", profile).Replace("EXTRA", extra));
            var plan = c == null ? null : ResolvedPlan.Of(c, sys, [], _ => null, new FakeCampaign.Host(new() { Dir = _dir, Disks = [new(4, "S4", 'T')] }));
            if (p.Count > 0 || plan is not { Refused.Count: 0, Tests.Count: 1 } || plan.Planned != seconds) bad.Add($"{kind}/{profile} {p.FirstOrDefault()} {plan?.Refused.FirstOrDefault()}");
        }
        C("chaque profil du schéma donne un test de l'application, à la durée exacte" + (bad.Count > 0 ? " : " + string.Join(" ; ", bad) : ""), bad.Count == 0);
        var (d0, _) = Parse(One(Cpu));
        var props = defs["properties"]!;
        C("valeurs absentes : celles que le schéma annonce", d0 is { StopOnVerified: true, DiskWrites: false, CombinedLoad: false, Full: false, Formats: ReportFormats.Both, TimeoutSeconds: null, Directory: @"C:\Campagnes\rapports" }
            && props["execution"]!["properties"]!["stopOnVerifiedError"]!["default"]!.GetValue<bool>() && !props["safety"]!["properties"]!["allowDiskTestWrites"]!["default"]!.GetValue<bool>() && !props["safety"]!["properties"]!["allowCombinedLoad"]!["default"]!.GetValue<bool>()
            && props["report"]!["properties"]!["scope"]!["default"]!.GetValue<string>() == "session" && props["report"]!["properties"]!["directory"]!["default"]!.GetValue<string>() == "./rapports");
    }

    static void Refusals(Action<string, bool> C)
    {
        const string write = """ "write":{"target":"disk-0123456789","volume":"D:","maxBytes":1073741824} """, both = """ "safety":{"allowDiskTestWrites":true,"allowCombinedLoad":true} """;
        (string What, string Json, string Path)[] l =
        [
            ("version inconnue", """{"schemaVersion":2,"tests":[]}""", "$.schemaVersion"), ("version absente", """{"tests":[{"kind":"cpu","profile":"quick"}]}""", "$.schemaVersion"), ("version en texte", """{"schemaVersion":"1","tests":[{"kind":"cpu","profile":"quick"}]}""", "$.schemaVersion"),
            ("aucun test", One(""), "$.tests"), ("tests absents", """{"schemaVersion":1}""", "$.tests"), ("clé inconnue à la racine", One(Cpu, "\"extra\":1"), "$.extra"), ("clé inconnue dans un test", One("""{"kind":"cpu","profile":"quick","seconds":5}"""), "$.tests[0].seconds"),
            ("clé répétée", One("""{"kind":"cpu","profile":"quick","profile":"deep"}"""), "$.tests[0].profile"), ("type de test inconnu", One("""{"kind":"network","profile":"quick"}"""), "$.tests[0].kind"), ("profil inconnu", One("""{"kind":"cpu","profile":"30min"}"""), "$.tests[0].profile"),
            ("profil d'un autre test", One("""{"kind":"ram","profile":"extended"}"""), "$.tests[0].profile"), ("profil absent", One("""{"kind":"cpu"}"""), "$.tests[0].profile"), ("carte non désignée", One("""{"kind":"gpu","profile":"quick"}"""), "$.tests[0].target"),
            ("carte désignée par son rang", One("""{"kind":"gpu","profile":"quick","target":"0"}"""), "$.tests[0].target"), ("disque désigné par sa lettre", One("""{"kind":"disk-state","target":"C:"}"""), "$.tests[0].target"),
            ("délai trop court pour les tests", One(Cpu, """ "execution":{"timeoutSeconds":1799} """), "$.execution.timeoutSeconds"), ("délai sous la borne", One(Cpu, """ "execution":{"timeoutSeconds":0} """), "$.execution.timeoutSeconds"), ("délai démesuré", One(Cpu, """ "execution":{"timeoutSeconds":1e30} """), "$.execution.timeoutSeconds"),
            ("délai à virgule", One(Cpu, """ "execution":{"timeoutSeconds":2400.5} """), "$.execution.timeoutSeconds"), ("oui en texte", One(Cpu, """ "safety":{"allowCombinedLoad":"true"} """), "$.safety.allowCombinedLoad"),
            ("écriture sur disque sans l'autorisation générale", One($$"""{"kind":"disk-write","profile":"quick",{{write}}}"""), "$.tests[0].write"), ("autorisation générale seule, sans cible ni octets", One("""{"kind":"disk-write","profile":"quick"}""", both), "$.tests[0].write"),
            ("écriture sans limite d'octets", One("""{"kind":"disk-write","profile":"quick","write":{"target":"disk-0123456789","volume":"D:"}}""", both), "$.tests[0].write.maxBytes"), ("limite au-delà du plafond de l'application", One("""{"kind":"disk-write","profile":"quick","write":{"target":"disk-0123456789","volume":"D:","maxBytes":99999999999}}""", both), "$.tests[0].write.maxBytes"),
            ("dossier d'essai sur un autre volume", One("""{"kind":"disk-write","profile":"quick","write":{"target":"disk-0123456789","volume":"D:","maxBytes":1073741824,"folder":"C:\\Essais"}}""", both), "$.tests[0].write.folder"), ("dossier d'essai qui remonte", One("""{"kind":"disk-write","profile":"quick","write":{"target":"disk-0123456789","volume":"D:","maxBytes":1073741824,"folder":"D:\\a\\..\\b"}}""", both), "$.tests[0].write.folder"),
            ("charge combinée sans autorisation", One("""{"kind":"combined-load","profile":"quick"}"""), "$.tests[0].kind"), ("parcours carte mère sans autorisation", One("""{"kind":"board","profile":"quick"}"""), "$.tests[0].kind"), ("écriture indirecte par la carte mère", One($$"""{"kind":"board","profile":"quick",{{write}}}""", """ "safety":{"allowCombinedLoad":true} """), "$.tests[0].write"),
            ("même test demandé deux fois", One(Cpu + "," + """{"kind":"cpu","profile":"quick"}"""), "$.tests[1]"), ("une carte et toutes les cartes", One("""{"kind":"gpu","profile":"quick","target":"all"},{"kind":"gpu","profile":"quick","target":"gpu-u0123456789"}"""), "$.tests[1]"),
            ("ligne de commande d'un processus", One("""{"kind":"cpu","profile":"quick","args":"seconds=1"}"""), "$.tests[0].args"), ("programme à lancer", One(Cpu, "\"executable\":\"x.exe\""), "$.executable"), ("erreur volontaire", One("""{"kind":"cpu","profile":"quick","inject":true}"""), "$.tests[0].inject"), ("consigne de recette", One(Cpu, "\"fakeCampaign\":\"x\""), "$.fakeCampaign"),
            ("format inconnu", One(Cpu, """ "report":{"formats":["pdf"]} """), "$.report.formats[0]"), ("aucun format", One(Cpu, """ "report":{"formats":[]} """), "$.report.formats"), ("format répété", One(Cpu, """ "report":{"formats":["html","html"]} """), "$.report.formats[1]"), ("portée inconnue", One(Cpu, """ "report":{"scope":"all"} """), "$.report.scope"),
            ("dossier de périphérique", One(Cpu, """ "report":{"directory":"\\\\.\\PhysicalDrive0"} """), "$.report.directory"), ("dossier vide", One(Cpu, """ "report":{"directory":"  "} """), "$.report.directory"), ("lettre sans dossier", One(Cpu, """ "report":{"directory":"C:rapports"} """), "$.report.directory"),
            ("commentaire", One(Cpu) + "// fin", "$"), ("virgule en trop", """{"schemaVersion":1,"tests":[{"kind":"cpu","profile":"quick"},]}""", "$"), ("liste à la place d'un objet", "[]", "$"), ("fichier vide", "", "$"),
        ];
        var wrong = l.Select(x => (x.What, x.Path, Got: Parse(x.Json))).Where(x => x.Got.Config != null || x.Got.Problems.Count == 0 || x.Path != "$" && !x.Got.Problems.Any(p => p.Path == x.Path)).Select(x => $"{x.What} [{string.Join(", ", x.Got.Problems.Select(p => p.Path))}]").ToList();
        C($"fichier refusé, à l'endroit exact : {l.Length} erreurs" + (wrong.Count > 0 ? " ; manquées : " + string.Join(" ; ", wrong) : ""), wrong.Count == 0);
        C("plusieurs erreurs données ensemble", Parse(One("""{"kind":"cpu","profile":"x"}""", "\"extra\":1")).Problems.Count >= 2);
        C("octets hors UTF-8 et fichier trop gros refusés", CampaignConfig.Parse((byte[])[.. "{\"a\":\""u8, 0xFF, .. "\"}"u8], "C:\\").Config == null && Big());
        static bool Big() { string f = Path.Combine(_dir, "gros.json"); File.WriteAllText(f, One(Cpu) + new string(' ', 1 << 20)); return CampaignConfig.Load(f) is { Config: null, Problems.Count: 1 }; }
    }

    static void Paths(Action<string, bool> C)
    {
        string folder = Path.Combine(_dir, "dossier à espaces"), file = Path.Combine(folder, "ma campagne été.json");
        Directory.CreateDirectory(folder);
        File.WriteAllText(file, One(Cpu, """ "report":{"directory":"../sortie/é è"} """));
        byte[] before = File.ReadAllBytes(file);
        string cwd = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = Path.GetTempPath();
            C("chemin relatif : part du dossier du fichier, pas du dossier courant ; espaces et accents acceptés", CampaignConfig.Load(file).Config?.Directory == Path.Combine(_dir, "sortie", "é è"));
            C("fichier de campagne jamais modifié", File.ReadAllBytes(file).SequenceEqual(before));
        }
        finally { Environment.CurrentDirectory = cwd; }
        C("fichier absent ou dossier à sa place : dit, sans exception", CampaignConfig.Load(Path.Combine(folder, "absent.json")).Problems.Count == 1 && CampaignConfig.Load(folder).Problems.Count == 1);
    }

    // ---- Arguments et actions sans charge

    static void Arguments(Action<string, bool> C)
    {
        var b = new Bench(Reference30);
        string f = b.Config, before = b.Tree();
        string[][] wrong = [["--no-gui"], ["--no-gui", "--config", f], ["--no-gui", "--run"], ["--no-gui", "--config", "--run"], ["--no-gui", "--config", f, "--run", "--validate"], ["--no-gui", "--config", f, "--config", f, "--validate"], ["--config", f, "--run"], ["--run"],
            ["--no-gui", "--config", f, "--run", "--force"], ["--no-gui", "--no-gui", "--config", f, "--run"], ["--no-gui", "--config", "", "--run"], ["--no-gui", "--config", f, "--run", "--run"], ["--no-gui", "--config", f, "--run", "autre.json"]];
        var bad = wrong.Where(a => Call(a, Closed) is not { Code: 2, Sound: true, State: "invalid" } t || !t.Error("invalid-arguments") || !t.Words.Contains("--recover-only")).Select(a => string.Join(" ", a)).ToList();
        C($"arguments incomplets, contradictoires ou inconnus : aide et code 2, rien de lancé ({wrong.Length} cas)" + (bad.Count > 0 ? " ; manqués : " + string.Join(" ; ", bad) : ""), bad.Count == 0 && b.Tree() == before);
        C("ordre des arguments libre", Call(["--validate", "--config", f, "--no-gui"], Closed).Code == 0);
        C("aide demandée : code 0, avec un fichier d'exemple", Call(["--no-gui", "--help"], Closed) is { Code: 0, Sound: true } h && h.Words.Contains("\"timeoutSeconds\": 2400"));
        C("toute option de ce mode évite la fenêtre, même seule", new[] { "--no-gui", "--config", "--validate", "--dry-run", "--run", "--recover-only" }.All(a => Headless.Asked([a])) && !Headless.Asked([]) && !Headless.Asked(["--restart"]));
        File.WriteAllText(f, One("""{"kind":"cpu","profile":"x"}"""));
        C("fichier refusé : code 2 pour les quatre actions, avec le chemin", new[] { "--validate", "--dry-run", "--run", "--recover-only" }.All(a => b.Go(a, Closed) is { Code: 2, Sound: true } t && t.Of("error").Any(e => Text(e, "path") == "$.tests[0].profile")));
    }

    static void Validate(Action<string, bool> C)
    {
        var b = new Bench(Reference30);
        string before = b.Tree();
        var t = b.Go("--validate", Closed);
        C("--validate : code 0, sans lire le matériel ni rien écrire", t is { Code: 0, Sound: true, State: "valid" } && b.Tree() == before);
        C("--validate : ne se présente jamais comme un test réussi", !t.Final.TryGetProperty("diagnosis", out _) && t.Final.GetProperty("reports").GetArrayLength() == 0 && Text(t.Final, "reportId") == "null" && Text(t.Final, "message").Contains("pas un résultat de test") && Text(t.Of("validated")[0], "hardwareChecked") == "false");
    }

    static void DryRun(Action<string, bool> C)
    {
        var b = new Bench(Reference30, new() { Disks = [new(4, "SERIE-SECRETE-4", 'T')], Cards = ["Carte A"] });
        string before = b.Tree();
        var t = b.Go("--dry-run");
        var plan = t.Of("plan").Single();
        C("--dry-run : plan résolu, un test de 1 800 s, 2 400 s au plus, aucune écriture sur disque", t is { Code: 0, Sound: true, State: "planned" } && plan.GetProperty("tests").GetArrayLength() == 1 && Text(plan, "plannedSeconds") == "1800" && Text(plan, "timeoutSeconds") == "2400" && plan.GetProperty("diskWrites").GetArrayLength() == 0);
        C("--dry-run : aucun processus, aucun fichier, aucun dossier créé", b.Processes.Count == 0 && b.Tree() == before);
        C("--dry-run : repères des pièces donnés, sans numéro de série", plan.GetProperty("targets").GetArrayLength() == 2 && plan.GetProperty("targets").EnumerateArray().All(x => System.Text.RegularExpressions.Regex.IsMatch(Text(x, "target"), "^(disk-[0-9a-f]{10}|gpu-u[0-9a-f]{10})$")) && !(t.Words + string.Concat(t.Events)).Replace("SSD SERIE-SECRETE-4", "").Contains("SECRETE")); // la recette met ce numéro dans le nom du disque
        C("--dry-run : dit ce qu'il ne peut pas vérifier sans écrire", plan.GetProperty("notChecked").GetArrayLength() >= 3 && t.Words.Contains("sans écrire"));
        // Trace en attente et place prise : dites, sans y toucher.
        Interrupt(b);
        before = b.Tree();
        C("--dry-run : test interrompu en attente, code 3 et trace intacte", b.Go("--dry-run") is { Code: 3, State: "refused" } r && r.Error("recovery-required") && b.Tree() == before);
    }

    static void Targets(Action<string, bool> C)
    {
        var spec = new FakeCampaignSpec { Disks = [new(4, "S4", 'T'), new(5, "S5", 'U')], Cards = ["Carte A", "Carte B"] };
        string card = "gpu-" + FakeCampaign.CardId("Carte B");
        Trip Dry(string json) => new Bench(json, spec).Go("--dry-run");
        C("carte désignée : elle seule", Dry(One($$"""{"kind":"gpu","profile":"quick","target":"{{card}}"}""")) is { Code: 0 } a && a.Of("plan")[0].GetProperty("tests").EnumerateArray().Single() is var g && Text(g, "target") == card);
        C("toutes les cartes : un test chacune", Dry(One("""{"kind":"gpu","profile":"quick","target":"all"}""")) is { Code: 0 } b && b.Of("plan")[0].GetProperty("tests").GetArrayLength() == 2);
        C("carte absente : code 3, jamais remplacée par une autre", Dry(One("""{"kind":"gpu","profile":"quick","target":"gpu-u0123456789"}""")) is { Code: 3 } c && c.Error("target-not-found"));
        C("disque absent : code 3", Dry(One("""{"kind":"disk-state","target":"disk-0123456789"}""")) is { Code: 3 } d && d.Error("target-not-found"));
        C("aucune carte graphique : test demandé refusé, pas ignoré", new Bench(One("""{"kind":"gpu","profile":"quick","target":"all"}""")).Go("--run") is { Code: 3 } e && e.Error("target-not-found"));
        var many = new Bench(Resource("multi-tests.json"), new() { Disks = spec.Disks, Cards = spec.Cards });
        C("exemple à plusieurs tests : résolu dans l'ordre demandé", many.Go("--dry-run") is { Code: 0 } m && string.Join(",", m.Of("plan")[0].GetProperty("tests").EnumerateArray().Select(x => Text(x, "kind"))) == "disk-state,disk-state,board-inventory,cpu,ram,gpu,gpu");
    }

    // ---- Campagnes

    static List<TestResult> History() => Store.LoadResults();

    static void Campaign(Action<string, bool> C)
    {
        var b = new Bench(Reference30);
        var t = b.Go("--run");
        C("--run : fichier de référence, code 0", t is { Code: 0, Sound: true, State: "completed" });
        C("--run : un seul processus, le processeur, 1 800 s", b.Processes is [var only] && only.StartsWith("cpu\t", StringComparison.Ordinal) && only.Contains("seconds=1800"));
        C("--run : page et JSON publiés, seuls dans leur dossier", b.Files().Count == 2 && b.Files("*.html").Count == 1 && t.Final.GetProperty("reports").EnumerateArray().Select(x => Text(x, "path")).Order().SequenceEqual(b.Files().Order()));
        var j = b.Report();
        string id = Text(t.Final, "reportId");
        C("--run : même identifiant dans l'événement, la page et le JSON", id != "null" && Text(j, "reportId") == id && File.ReadAllText(b.Files("*.html")[0]).Contains(id));
        C("--run : rapport conforme à son schéma, limité à cette campagne", ReportFiles.Problems(j).Count == 0 && Text(j, "scope", "code") == "campaign");
        C("--run : plan appliqué gardé dans les deux formats", j.TryGetProperty("requestedPlan", out var p) && p.ValueKind == JsonValueKind.Object && p.GetRawText().Contains("\"extended\"") && System.Net.WebUtility.HtmlDecode(File.ReadAllText(b.Files("*.html")[0])) is var page && page.Contains("Campagne demandée") && page.Contains("Processeur (Étendu · 30 min)") && !page.Contains("(extended)"));
        C("--run : durées prévue, observée et validée séparées", t.Of("test-finished") is [var f] && Text(f, "plannedSeconds") == "1800" && f.GetProperty("observedSeconds").GetDouble() < 60 && f.TryGetProperty("validatedSeconds", out _));
        C("--run : un seul résultat dans l'historique, aucune trace en attente", History() is [{ Id: "cpu", Status: TestStatus.Ok }] && !File.Exists(Path.Combine(b.Data, "en-cours.json")));
        C("--run : événements dans l'ordre", string.Join(",", t.Events.Select(e => Text(e, "type")).Where(x => x != "progress")) == "started,plan,test-started,test-finished,report,final");
        C("--run : aucune réussite du PC annoncée, seulement la partie testée", Text(t.Final, "message").Contains("sur la partie testée"));
        // Même historique, mêmes conclusions que la fenêtre.
        var r = History();
        var d = Diagnosis.Now(new SystemInfo { Cpu = "Processeur fictif" }, new EventHistory { Since = DateTime.Now.AddDays(-60) }, r, Session.Open(DateTime.UtcNow.AddHours(-1), []));
        C("--run : même constat que la fenêtre sur les mêmes résultats", ReportSnapshot.Take(new SystemInfo { Cpu = "Processeur fictif" }, d, r, false).Top.Fact == Text(t.Final, "diagnosis", "headline"));

        var two = new Bench(One(Cpu + "," + Ram, Out));
        C("--run : deux tests, dans l'ordre demandé", two.Go("--run") is { Code: 0 } u && string.Join(",", two.Processes.Select(x => x.Split('\t')[0])) == "cpu,ram" && u.Of("test-finished").Count == 2);
        var state = new Bench(One("""{"kind":"disk-state","target":"all"}""", """ "report":{"formats":["json"]} """), new() { Disks = [new(4, "S4", 'T')] });
        C("--run : état d'un disque seul, aucun processus, aucun octet écrit ; un seul format demandé, un seul fichier", state.Go("--run") is { Code: 0 } && state.Processes.Count == 0 && !File.Exists(Path.Combine(state.Spec.Dir, "ecritures.txt")) && state.Files().Count == 1);
    }

    static void Mismatch(Action<string, bool> C)
    {
        var b = new Bench(One(Cpu + "," + Ram, Out), new() { Steps = { ["cpu"] = new(End: null, Faulty: true) } });
        var t = b.Go("--run");
        C("écart vérifié : code 1, test arrêté après confirmation, suivants non lancés", t is { Code: 1, Sound: true, State: "verified-error" } && b.Processes.Count == 1);
        C("écart vérifié : annoncé une fois écrit sur le disque, avant la fin du test", t.Events.FindIndex(e => Text(e, "type") == "mismatch-saved") is > 0 and var at && at < t.Events.FindIndex(e => Text(e, "type") == "test-finished"));
        C("écart vérifié : aucune pièce désignée", Text(t.Final, "message").Contains("ne désigne pas") && Text(t.Final, "verifiedMismatches") == "1");
        var j = b.Report();
        C("écart vérifié : dans le rapport, avec le test non lancé et sa raison", ReportFiles.Problems(j).Count == 0 && j.GetRawText().Contains("0x00000000000000FE") && j.GetProperty("requestedPlan").GetRawText().Contains("campagne arrêtée avant ce test"));
        var on = new Bench(One(Cpu, """ "execution":{"stopOnVerifiedError":false} """), new() { Steps = { ["cpu"] = new(End: 1.2, Faulty: true) } });
        var clock = Stopwatch.StartNew();
        C("arrêt sur écart désactivé : le test va au bout, code 1 quand même", on.Go("--run").Code == 1 && clock.Elapsed.TotalSeconds >= 1.1 && History() is [{ Status: TestStatus.Errors, Credit: 0 }]);
    }

    static void Cuts(Action<string, bool> C)
    {
        var late = new Bench(One(Cpu + "," + Ram, Out), new() { Steps = { ["cpu"] = new(End: null) }, Timeout = 1.5 });
        var t = late.Go("--run");
        C("délai dépassé : code 4, processus arrêté, rapport partiel, test suivant non lancé", t is { Code: 4, Sound: true, State: "timed-out" } && Text(t.Final, "execution", "timedOut") == "true" && late.Files().Count == 2 && late.Processes.Count == 1 && History() is [{ Status: TestStatus.Stopped, Credit: 0 }]);
        C("délai dépassé : raison écrite pour le test non lancé", late.Report().GetProperty("requestedPlan").GetRawText().Contains("délai de la campagne dépassé"));
        var stop = new Bench(One(Cpu), new() { Steps = { ["cpu"] = new(End: null) } });
        stop.Spec.CancelFile = Path.Combine(stop.Root, "stop");
        C("annulation : code 4, rapport partiel", StopWhenStarted(stop) is { Code: 4, State: "cancelled", Sound: true } && stop.Files().Count == 2 && History() is [{ Status: TestStatus.Stopped }]);
        var wrong = new Bench(One(Cpu), new() { Steps = { ["cpu"] = new(End: null, Faulty: true) }, Timeout = 1.5 });
        File.WriteAllText(wrong.Config, One(Cpu, """ "execution":{"stopOnVerifiedError":false} """));
        C("écart puis délai dépassé : code 1, les deux sont dits", wrong.Go("--run") is { Code: 1 } w && Text(w.Final, "execution", "timedOut") == "true" && Text(w.Final, "message").Contains("délai"));
        var crash = new Bench(One(Cpu + "," + Ram), new() { Steps = { ["cpu"] = new(End: null, Crash: 0.4) } });
        C("processus de test disparu : code 4, aucun écart inventé, suite non lancée", crash.Go("--run") is { Code: 4, State: "incomplete" } x && Text(x.Final, "verifiedMismatches") == "0" && crash.Processes.Count == 1);
    }
    static Trip StopWhenStarted(Bench b)
    {
        var host = new FakeCampaign.Host(b.Spec);
        // Demandée une fois le processus lancé, pas après un délai choisi au hasard.
        var site = new Headless.Site { Host = host, ProgressSeconds = 0.1, Cancelled = () => b.Processes.Count > 0, Attach = false };
        return b.Go("--run", site);
    }

    static void Blocked(Action<string, bool> C)
    {
        var b = new Bench(One(Cpu, Out));
        Directory.CreateDirectory(b.Data);
        using (var place = CampaignPlace.Enter())
        {
            C("historique déjà utilisé : code 3 pour --run et --recover-only, rien de lancé", place != null && b.Go("--run") is { Code: 3, Sound: true } t && t.Error("history-busy") && b.Go("--recover-only") is { Code: 3 } r && r.Error("history-busy") && b.Processes.Count == 0);
        }
        File.WriteAllText(b.Reports, "un fichier à la place du dossier");
        C("dossier des rapports inutilisable : code 3 avant tout test, fichier de l'utilisateur intact", b.Go("--run") is { Code: 3 } u && u.Error("report-directory") && b.Processes.Count == 0 && File.ReadAllText(b.Reports) == "un fichier à la place du dossier");
        var w = new Bench(One(Cpu));
        Interrupt(w);
        byte[] trace = File.ReadAllBytes(Path.Combine(w.Data, "en-cours.json"));
        C("test interrompu en attente : --run refusé avec le code 3, trace identique octet pour octet", w.Go("--run") is { Code: 3 } v && v.Error("recovery-required") && v.Words.Contains("--recover-only") && w.Processes.Count == 0 && File.ReadAllBytes(Path.Combine(w.Data, "en-cours.json")).SequenceEqual(trace));
    }

    static void Broken(Action<string, bool> C)
    {
        var b = new Bench(One(Cpu + "," + Ram, Out), new() { Steps = { ["cpu"] = new(End: null, Faulty: true) } });
        ReportFiles.Fault = (op, _) => { if (op == "publier") throw new IOException("disque plein"); };
        var t = b.Go("--run");
        ReportFiles.Fault = null;
        C("rapport impossible à publier : code 5 même avec un écart, aucun chemin annoncé, aucun reste", t is { Code: 5, Sound: true } && t.Error("report-not-saved") && t.Final.GetProperty("reports").GetArrayLength() == 0 && Text(t.Final, "reportId") == "null" && b.Files().Count == 0);
        C("rapport impossible à publier : l'écart reste compté et gardé dans l'historique", Text(t.Final, "verifiedMismatches") == "1" && History() is [{ Errors.Count: 1 }]);
        var s = new Bench(One(Cpu + "," + Ram, Out));
        Store.Fault = (op, f) => { if (op == "écrire" && Path.GetFileName(f).StartsWith("resultats", StringComparison.Ordinal)) throw new IOException("disque plein"); };
        var u = s.Go("--run");
        Store.Fault = null;
        C("historique impossible à écrire : code 5, suite non lancée, rapport quand même publié", u is { Code: 5, State: "persistence-error" } && s.Processes.Count == 1 && s.Files().Count == 2);
        var x = new Bench(One(Cpu));
        C("défaut interne : code 5, jamais présenté comme une panne du PC", x.Go("--run", Closed) is { Code: 5, Sound: true } v && v.Error("internal-error") && v.Words.Contains("ne dit rien du PC"));
    }

    static void Scopes(Action<string, bool> C)
    {
        (Trip, JsonElement) With(string scope)
        {
            var b = new Bench(One(Cpu, $$""" "report":{"scope":"{{scope}}"} """));
            Store.SaveResults([RamSelfTest.Passed(12, DateTime.Now.AddMinutes(-20))]);
            return (b.Go("--run"), b.Report());
        }
        var (a, session) = With("session");
        var (z, full) = With("full");
        C("portée session : cette campagne seulement, même avec un essai récent dans l'historique", a.Code == 0 && session.GetProperty("tests").GetArrayLength() == 1);
        C("portée complète : seulement sur demande, historique compris", z.Code == 0 && full.GetProperty("tests").GetArrayLength() == 2 && Text(full, "scope", "code") == "full" && ReportFiles.Problems(full).Count == 0);
        C("essai ancien jamais compté dans le code de sortie ni le bilan", Text(z.Final, "execution", "started") == "1");
    }

    static void Writes(Action<string, bool> C)
    {
        const long gio = 1L << 30;
        FakeCampaignSpec Two() => new() { Disks = [new(4, "S4", 'T'), new(5, "S5", 'U')] };
        string target = ResolvedPlan.DiskTarget(new DiskSelfTest.SimDisk(4, "S4", 'T').Info);
        string Ask(string volume = "T:", long max = gio, string to = "") => One($$"""{"kind":"disk-write","profile":"quick","write":{"target":"{{(to == "" ? target : to)}}","volume":"{{volume}}","maxBytes":{{max}} } }""", """ "safety":{"allowDiskTestWrites":true} """);
        long Sent(Bench b) => File.Exists(Path.Combine(b.Spec.Dir, "ecritures.txt")) ? File.ReadAllLines(Path.Combine(b.Spec.Dir, "ecritures.txt")).Select(l => l.Split('\t')).Where(p => p[0] == "envoyé").Sum(p => long.Parse(p[1])) : 0;
        string Opened(Bench b) => string.Join(",", File.ReadAllLines(Path.Combine(b.Spec.Dir, "ecritures.txt")).Select(l => l.Split('\t')).Where(p => p[0] == "ouvert").Select(p => p[1]).Distinct());
        var b = new Bench(Ask(), Two());
        var t = b.Go("--run");
        C("écriture déclarée : seulement ce disque, sans dépasser les octets déclarés", b.Processes is [var one] && one.StartsWith("disk\t", StringComparison.Ordinal) && Opened(b) == @"T:\" && Sent(b) is > 0 and <= gio && t.Code is 0 or 4);
        C("écriture déclarée : limite gardée dans le plan du rapport", b.Report().GetProperty("requestedPlan").GetRawText().Contains(gio.ToString()) && ReportFiles.Problems(b.Report()).Count == 0);
        foreach (var (what, json, code) in new[] { ("lettre d'un autre disque", Ask("U:"), "target-mismatch"), ("disque absent", Ask(to: "disk-0123456789"), "target-not-found") })
        {
            var n = new Bench(json, Two());
            C($"écriture refusée, {what} : code 3, aucun octet", n.Go("--run") is { Code: 3 } r && r.Error(code) && n.Processes.Count == 0 && Sent(n) == 0);
        }
        // Une donnée fausse déjà relevée sur ce disque demande une confirmation que ce fichier ne peut pas donner.
        var s = new Bench(Ask(), Two());
        string key = new DiskSelfTest.SimDisk(4, "S4", 'T').Info.Key;
        Store.SaveResults([new() { Id = key, Key = key, Title = "Disque", Status = TestStatus.Errors, Start = DateTime.Now.AddDays(-1), Errors = [new(key, "donnée fausse relue") { Kind = DiskFault.Data, Disk = new() { Kind = DiskFault.Data, Target = @"T:\" } }] }]);
        C("écriture refusée, sauvegardes à confirmer : renvoie vers la fenêtre, code 3, aucun octet", s.Go("--run") is { Code: 3 } v && v.Error("write-refused") && v.Words.Contains("sauvegardés") && s.Processes.Count == 0);
        // Au-delà du fichier : une autorisation déclarée ne vaut que pour ce qui est écrit.
        var disks = Two().Disks.Select(d => new DiskSelfTest.SimDisk(d.Number, d.Serial, d.Letter).Info).ToList();
        var def = TestDef.Plan(new SystemInfo { Disks = disks }, Depth.Quick, diskLevels: new Dictionary<string, DiskLevel> { [key] = DiskLevel.File }, diskSeconds: 60).Single(x => x.Id == key);
        var host = new FakeCampaign.Host(new() { Dir = _dir, Disks = Two().Disks });
        C("test d'écriture sans autorisation déclarée : refusé, même hors du fichier", WriteApproval.Declare([def], disks, [], _ => null, host, []) is { Plan: null, Refused.Count: 1 } && WriteApproval.Declare([def], disks, [], _ => null, host, [new(key, @"T:\", gio, @"T:\ailleurs")]) is { Plan: null });
    }

    // ---- Récupération

    /// Laisse la trace d'un test du processeur coupé, telle que l'application l'écrit pendant le test.
    static void Interrupt(Bench b, bool faulty = true)
    {
        b.Use();
        Directory.CreateDirectory(b.Data);
        var start = DateTime.Now.AddMinutes(-20);
        var t = new RunningTest { Id = "cpu", Key = "cpu", Title = "Processeur", Run = "coupe" + _n, Start = start, Step = "Tous les cœurs", Campaign = start, Profile = "Étendu · 30 min", Planned = 1800, Plan = [new("cpu", "Processeur", "Étendu · 30 min", 1800), new("ram", "Mémoire vive", "Standard · 12 min", 720)] };
        if (faulty) t.Errors.Add(Proofs.Read("cpu", TraceSelfTest.Received(TraceSelfTest.Fault())));
        using var trace = new RunTrace(t);
        trace.Close();
    }

    static void Recover(Action<string, bool> C)
    {
        var none = new Bench(Reference30);
        var t = none.Go("--recover-only", Closed);
        C("--recover-only sans trace : nothingToRecover, code 0, aucun rapport, matériel non lu", t is { Code: 0, Sound: true, State: "nothingToRecover" } && none.Files().Count == 0 && Text(t.Final, "message").Contains("ne dit rien"));
        // Le plan fourni vise une carte qui n'existe plus : il ne sert à rien ici.
        var b = new Bench(One("""{"kind":"gpu","profile":"quick","target":"gpu-u0123456789"}""", Out));
        Interrupt(b);
        var r = b.Go("--recover-only");
        C("--recover-only : écart retrouvé, code 1, deux formats, aucun processus lancé", r is { Code: 1, Sound: true, State: "recovered" } && b.Files().Count == 2 && b.Processes.Count == 0);
        var j = b.Report();
        C("--recover-only : c'est la campagne coupée qui est exportée, pas le plan fourni", ReportFiles.Problems(j).Count == 0 && j.GetProperty("tests").EnumerateArray().Single() is var one && Text(one, "kind") == "cpu" && !j.GetRawText().Contains("gpu-u0123456789") && !(j.TryGetProperty("requestedPlan", out var p) && p.ValueKind == JsonValueKind.Object) && Text(j, "scope", "code") == "campaign");
        C("--recover-only : test incomplet, aucune durée acquise", History() is [{ Credit: 0, Errors.Count: 1, Cut: not null }]);
        C("--recover-only : une seconde fois, plus rien à récupérer et aucun doublon", b.Go("--recover-only") is { Code: 0, State: "nothingToRecover" } && History().Count == 1 && b.Files().Count == 2);
        var quiet = new Bench(Reference30);
        Interrupt(quiet, false);
        C("--recover-only sans écart : code 4, jamais une réussite", quiet.Go("--recover-only") is { Code: 4, State: "recovered" } q && Text(q.Final, "verifiedMismatches") == "0");
        C("--run accepté une fois la récupération faite", quiet.Go("--run").Code == 0 && History().Count == 2);
        var full = new Bench(Reference30);
        Interrupt(full);
        ReportFiles.Fault = (op, _) => { if (op == "publier") throw new IOException("disque plein"); };
        var f = full.Go("--recover-only");
        ReportFiles.Fault = null;
        C("--recover-only, rapport non écrit : code 5, l'écart est dans l'historique", f.Code == 5 && History() is [{ Errors.Count: 1 }]);
        var torn = new Bench(Reference30);
        Directory.CreateDirectory(torn.Data);
        File.WriteAllText(Path.Combine(torn.Data, "en-cours.json"), "\0\0\0\0");
        C("--recover-only, trace illisible : code 4, gardée à part, aucun rapport inventé", torn.Go("--recover-only") is { Code: 4, State: "unreadable" } && torn.Files().Count == 0 && Directory.GetFiles(torn.Data).Any(x => new FileInfo(x).Length == 4));
    }

    // ---- Sortie

    /// Lecteur bloqué : il prend un premier morceau, puis plus rien.
    sealed class Stuck : MemoryStream { public readonly ManualResetEvent Go = new(false); public override void Write(ReadOnlySpan<byte> b) => Go.WaitOne(); public override void Write(byte[] b, int o, int n) => Go.WaitOne(); }
    sealed class Gone : MemoryStream { public override void Write(ReadOnlySpan<byte> b) => throw new IOException("lecteur parti"); }

    static void Output(Action<string, bool> C, Action<string> info)
    {
        using var stuck = new Stuck();
        var s = new EventStream(stuck, new MemoryStream());
        var clock = Stopwatch.StartNew();
        for (int i = 0; i < 100_000; i++) { s.Progress(new() { ["i"] = i }); if (i % 10 == 0) s.Event("x", new() { ["i"] = i }); }
        double took = clock.Elapsed.TotalSeconds;
        bool ended = s.Finish(new() { ["exitCode"] = 0 }, "", 0.3);
        C("lecteur bloqué : 110 000 événements sans attendre, et une fin bornée", took < 10 && !ended && clock.Elapsed.TotalSeconds < took + 5);
        info($"lecteur bloqué : 110 000 événements proposés en {took:0.00} s");
        stuck.Go.Set();
        using var slow = new MemoryStream();
        var l = new EventStream(slow, new MemoryStream());
        for (int i = 0; i < 20_000; i++) l.Progress(new() { ["i"] = i });
        l.Event("après", new());
        l.Finish(new() { ["exitCode"] = 0, ["texte"] = "é\r\n\"fin\"" }, "");
        var e = Read(Encoding.UTF8.GetString(slow.ToArray()));
        C("avancement regroupé : le plus récent seulement, dernier événement unique, une ligne par événement", e.Count < 20_000 && Text(e[^1], "type") == "final" && Text(e[^1], "texte") == "é\r\n\"fin\"" && e.Count(x => Text(x, "type") == "final") == 1);
        var b = new Bench(One(Cpu));
        C("lecteur parti : la campagne et ses rapports vont au bout", Headless.Run(["--no-gui", "--config", b.Config, "--run"], FakeCampaign.Site(b.Spec), new Gone(), new Gone()) == 0 && b.Files().Count == 2);
    }

    // ---- Vrai exécutable

    static Process Start(Bench b, string action, bool fake = true, string? cwd = null)
    {
        File.WriteAllText(b.SpecFile, JsonSerializer.Serialize(b.Spec));
        var i = new ProcessStartInfo(_exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = new UTF8Encoding(false), StandardErrorEncoding = new UTF8Encoding(false), WorkingDirectory = cwd ?? Path.GetTempPath() };
        i.Environment["SAUMON_DATA"] = b.Data;
        foreach (var a in (string[])[.. fake ? new[] { "--faux-campagne", b.SpecFile } : [], "--no-gui", "--config", b.Config, .. action == "" ? Array.Empty<string>() : [action]]) i.ArgumentList.Add(a);
        return Process.Start(i)!;
    }
    static Trip Wait(Process p)
    {
        using (p)
        {
            var err = p.StandardError.ReadToEndAsync();
            string o = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return new(p.ExitCode, Read(o), err.Result);
        }
    }

    static void Real(Action<string, bool> C)
    {
        var b = new Bench(Reference30);
        string before = b.Tree();
        var v = Wait(Start(b, "--validate", fake: false, cwd: Environment.SystemDirectory));
        File.Delete(b.SpecFile);
        C("vrai programme, --validate depuis un autre dossier : code 0, JSON sur la sortie, phrases à part, rien d'écrit", v is { Code: 0, Sound: true, State: "valid" } && v.Words.Contains("valide") && b.Tree() == before && Text(v.Of("validated")[0], "report", "directory") == b.Reports);
        var none = Wait(Start(b, "", fake: false));
        C("vrai programme sans action : aide et code 2, sans fenêtre", none is { Code: 2, Sound: true } && none.Words.Contains("--recover-only"));
        File.WriteAllText(b.Config, One("""{"kind":"cpu","profile":"quick","inject":true}"""));
        C("vrai programme, fichier refusé : code 2 avant toute charge", Wait(Start(b, "--run", fake: false)) is { Code: 2, Sound: true } x && x.Of("error").Any(e => Text(e, "path") == "$.tests[0].inject"));
        var run = new Bench(Reference30);
        var p = Start(run, "--run");
        bool window = false;
        using (var look = new Timer(_ => { try { p.Refresh(); if (p.MainWindowHandle != 0) window = true; } catch (InvalidOperationException) { } }, null, 0, 50))
        {
            var t = Wait(p);
            C("vrai programme, campagne factice entière : code 0, rapports publiés près du fichier, aucune fenêtre", t is { Code: 0, Sound: true, State: "completed" } && run.Files().Count == 2 && !window && run.Processes.Count == 1);
        }
        var bad = new Bench(One(Cpu), new() { Steps = { ["cpu"] = new(End: null, Faulty: true) } });
        C("vrai programme, écart vérifié : code 1", Wait(Start(bad, "--run")).Code == 1);
        var late = new Bench(One(Cpu), new() { Steps = { ["cpu"] = new(End: null) }, Timeout = 3 });
        C("vrai programme, délai dépassé : code 4", Wait(Start(late, "--run")).Code == 4);
        var i = new ProcessStartInfo(_exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true, ArgumentList = { "--no-gui-x" } };
        C("vrai programme, option mal écrite : aide et code 2, pas de fenêtre", Wait2(i) == 2);
        // Ni console, ni sortie : le cas du Planificateur de tâches.
        var alone = new Bench(One(Cpu));
        File.WriteAllText(alone.SpecFile, JsonSerializer.Serialize(alone.Spec));
        var bare = new ProcessStartInfo(_exe) { UseShellExecute = false, ArgumentList = { "--faux-campagne", alone.SpecFile, "--no-gui", "--config", alone.Config, "--run" } };
        bare.Environment["SAUMON_DATA"] = alone.Data;
        C("vrai programme sans console ni sortie redirigée : code 0, rapports publiés", Wait2(bare) == 0 && alone.Files().Count == 2);
        static int Wait2(ProcessStartInfo i) { using var p = Process.Start(i)!; if (i.RedirectStandardOutput) { p.StandardOutput.ReadToEndAsync(); p.StandardError.ReadToEndAsync(); } if (p.WaitForExit(20_000)) return p.ExitCode; p.Kill(true); return -1; }
    }

    /// Lit les événements d'un programme en marche jusqu'à celui demandé.
    static bool Until(Process p, string type, List<string> seen)
    {
        while (p.StandardOutput.ReadLine() is { } line) { seen.Add(line); if (line.Contains($"\"type\":\"{type}\"")) return true; }
        return false;
    }

    static void Two(Action<string, bool> C)
    {
        var a = new Bench(One(Cpu), new() { Steps = { ["cpu"] = new(End: null) } });
        a.Spec.CancelFile = Path.Combine(a.Root, "stop");
        var first = Start(a, "--run");
        first.ErrorDataReceived += (_, _) => { };
        first.BeginErrorReadLine();
        var seen = new List<string>();
        bool on = Until(first, "test-started", seen);
        var second = Wait(Start(a, "--run"));
        var third = Wait(Start(a, "--recover-only"));
        C("deux programmes sur le même historique : le second refuse, code 3, sans toucher au premier", on && second.Code == 3 && second.Error("history-busy") && third.Code == 3 && !first.HasExited);
        var other = new Bench(One(Cpu));
        C("autre historique : pas de blocage", Wait(Start(other, "--run")).Code == 0);
        File.WriteAllText(a.Spec.CancelFile, "");
        string rest = first.StandardOutput.ReadToEnd();
        first.WaitForExit();
        a.Use();
        C("premier programme annulé proprement ensuite : code 4, un seul résultat", first.ExitCode == 4 && Read(rest).Count(e => Text(e, "type") == "final") == 1 && History().Count == 1);
        first.Dispose();
    }

    /// Le cas de départ : un écart est reçu et écrit, puis le programme disparaît vraiment. Seul le programme lancé par cette recette est arrêté, par son propre identifiant.
    static void Killed(Action<string, bool> C, Action<string> info)
    {
        var b = new Bench(One(Cpu + "," + Ram, """ "execution":{"stopOnVerifiedError":false},"report":{"directory":"./rapports"} """), new() { Steps = { ["cpu"] = new(End: null, Faulty: true) } });
        var p = Start(b, "--run");
        p.ErrorDataReceived += (_, _) => { };
        p.BeginErrorReadLine();
        var seen = new List<string>();
        bool written = Until(p, "mismatch-saved", seen);
        p.Kill(); // sans ses enfants : comme un plantage de l'application
        p.WaitForExit();
        p.Dispose();
        b.Use();
        C("programme tué après l'écriture de l'écart : aucun dernier événement, aucun rapport", written && !seen.Any(l => l.Contains("\"type\":\"final\"")) && b.Files().Count == 0);
        var again = Wait(Start(b, "--run"));
        C("programme tué : --run refuse de repartir et demande la récupération", again.Code == 3 && again.Error("recovery-required") && b.Processes.Count == 1);
        var one = Wait(Start(b, "--recover-only"));
        C("programme tué : écart retrouvé, code 1, rapports publiés, aucun test relancé", one is { Code: 1, Sound: true, State: "recovered" } && b.Files().Count == 2 && b.Processes.Count == 1);
        var j = b.Report();
        string page = System.Net.WebUtility.HtmlDecode(File.ReadAllText(b.Files("*.html")[0])), wrong = ReportFiles.Problems(j).FirstOrDefault()?.ToString() ?? "";
        C("programme tué : même preuve dans le JSON et la page" + (wrong == "" ? "" : " : " + wrong), wrong == "" && j.GetRawText().Contains("0x00000000000000FE") && page.Contains("0x00000000000000FE"));
        C("programme tué : test incomplet, mémoire vive citée comme non lancée", page.Contains("Test interrompu") && System.Text.RegularExpressions.Regex.IsMatch(page, "jamais lancés? : Mémoire vive"));
        var two = Wait(Start(b, "--recover-only"));
        var h = History();
        C("programme tué, seconde réouverture : rien à récupérer, un seul résultat, jamais réussi", two is { Code: 0, State: "nothingToRecover" } && h is [{ Status: TestStatus.AppCrash, Credit: 0, Errors.Count: 1 }] && b.Files().Count == 2);
        // Le processus de test voit son parent disparaître et s'arrête seul.
        int pid = Chronicle.Of(h[0].Run!).FirstOrDefault(l => l.What == "lancé")?.Pid ?? 0;
        static bool Alive(int pid) { try { using var x = Process.GetProcessById(pid); return !x.HasExited && x.ProcessName == Path.GetFileNameWithoutExtension(_exe); } catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; } }
        C("programme tué : son processus de test s'est arrêté seul", pid > 0 && SpinWait.SpinUntil(() => !Alive(pid), 10_000));
        info($"programme tué : {seen.Count} événements lus avant l'arrêt");
    }
}
