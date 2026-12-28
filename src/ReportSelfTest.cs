// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Saumon.Core;
using Saumon.Core.Reports;
using Saumon.Workers;
using Period = Saumon.Core.Period;

namespace Saumon;

/// Recette des rapports : une photo, deux formats qui disent la même chose, rien de privé, et jamais une moitié d'export. Données fictives, dossier temporaire privé.
public static class ReportSelfTest
{
    static string _dir = "";
    static readonly DateTime At = new(2026, 11, 5, 20, 15, 0, DateTimeKind.Local);

    public static void Run(Action<string, bool> check, Action<string> info)
    {
        void C(string name, bool ok) => check("Rapports : " + name, ok);
        string? saved = Environment.GetEnvironmentVariable("SAUMON_DATA");
        var (names, gather) = (Shareable.Names, ReportCommand.Gather);
        _dir = Path.Combine(Path.GetTempPath(), "saumon-rapports-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_dir);
        try { Rules(C); Demos(C, info); Agree(C); Interrupted(C); Nothing(C); Whole(C); Exact(C); Private(C); Frozen(C); Old(C); Pair(C); Leftovers(C); Command(C); }
        finally
        {
            (Shareable.Names, ReportCommand.Gather) = (names, gather);
            ReportFiles.Fault = null;
            Environment.SetEnvironmentVariable("SAUMON_DATA", saved);
            try { Directory.Delete(_dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    static string Folder(string name) { string d = Path.Combine(_dir, name); Directory.CreateDirectory(d); return d; }
    static EventHistory Quiet => new() { Since = At.AddDays(-60) };

    static ReportSnapshot Shot(SystemInfo sys, List<TestResult> results, EventHistory? h = null, bool full = true, AppliedPlan? plan = null, TraceState trace = TraceState.None, string note = "", string? id = null, Period? period = null, string missing = "") =>
        ReportSnapshot.Take(sys, Diagnosis.Build(sys, h ?? Quiet, results, [], At, period ?? Period.Empty), results, full, missing, null, plan, trace, note, At, id);

    static JsonElement Json(ReportSnapshot s) { using var d = JsonDocument.Parse(ReportJson.Bytes(s)); return d.RootElement.Clone(); }
    static string Problem(JsonElement j) => ReportFiles.Problems(j).FirstOrDefault()?.ToString() ?? "";
    static string S(JsonElement e, params string[] path) => path.Aggregate(e, (x, p) => x.GetProperty(p)) is var v && v.ValueKind == JsonValueKind.String ? v.GetString()! : v.GetRawText();
    static List<JsonElement> L(JsonElement e, params string[] path) => [.. path.Aggregate(e, (x, p) => x.GetProperty(p)).EnumerateArray()];
    static bool Has(JsonElement e, string conclusion) => L(e, "summary", "conclusions").Any(c => S(c, "code") == conclusion);

    /// Le contrôleur lui-même : ce qu'il refuse, et où il le dit.
    static void Rules(Action<string, bool> C)
    {
        List<JsonProblem> Try(string schema, string doc) { var (d, p) = JsonRules.Read(Encoding.UTF8.GetBytes(doc)); return d == null || p.Count > 0 ? p : new JsonRules(schema).Check(d.RootElement); }
        const string s = """{"type":"object","properties":{"a":{"type":"integer","minimum":1,"maximum":5},"b":{"type":"array","minItems":1,"uniqueItems":true,"items":{"enum":["x","y"]}},"c":{"$ref":"#/$defs/t"}},"required":["a"],"additionalProperties":false,"$defs":{"t":{"type":"string","pattern":"^[a-z]+$","maxLength":4}}}""";
        C("schéma : document juste accepté", Try(s, """{"a":3,"b":["x","y"],"c":"abc"}""").Count == 0);
        C("schéma : champ absent, champ inconnu, borne, type, répétition et forme refusés, chacun à sa place",
            Try(s, "{}") is [{ Path: "$.a" }] && Try(s, """{"a":1,"z":2}""") is [{ Path: "$.z" }] && Try(s, """{"a":9}""") is [{ Path: "$.a" }] && Try(s, """{"a":"3"}""") is [{ Path: "$.a" }] && Try(s, """{"a":1.5}""").Count == 1 && Try(s, """{"a":1,"b":["x","x"]}""") is [{ Path: "$.b[1]" }] && Try(s, """{"a":1,"b":[]}""").Count == 1 && Try(s, """{"a":1,"c":"abc\n"}""") is [{ Path: "$.c" }] && Try(s, """{"a":1,"c":"abcde"}""").Count == 1);
        C("lecture : clé répétée, commentaire, virgule en trop et octets hors UTF-8 refusés", Try(s, """{"a":1,"a":2}""") is [{ Path: "$.a" }] && Try(s, "{\"a\":1/*x*/}").Count == 1 && Try(s, """{"a":1,}""").Count == 1 && JsonRules.Read((byte[])[.. "{\"a\":\""u8, 0xE9, .. "\"}"u8]) is { Doc: null, Problems: [{ Text: var why }] } && why.Contains("UTF-8"));
        C("lecture : marque d'ordre en tête acceptée", JsonRules.Read((byte[])[0xEF, 0xBB, 0xBF, .. "{}"u8]).Doc != null);
        bool refused = false;
        try { _ = new JsonRules("""{"type":"object","maxProperties":3}"""); } catch (InvalidOperationException) { refused = true; }
        C("schéma : une règle inconnue du contrôleur empêche le chargement, elle n'est jamais ignorée", refused);
    }

    /// Toutes les situations de démonstration, dans les deux formats.
    static void Demos(Action<string, bool> C, Action<string> info)
    {
        var bad = new List<string>();
        int n = 0;
        foreach (var c in DemoReports.Cases(At).Append(DemoReports.Reference(At)))
        {
            var h = EventHistory.Classify(c.Raw, c.Sys.Disks);
            h.Since = c.At.AddDays(-60);
            var s = ReportSnapshot.Take(c.Sys, Diagnosis.Build(c.Sys, h, c.Results, [], c.At, c.Period), c.Results, true, demo: c.Label, at: c.At);
            var j = Json(s);
            string why = Problem(j) is { Length: > 0 } p ? p : Differs(s, j, Report.Html(s));
            if (why != "") bad.Add($"{c.Name} : {why}");
            n++;
        }
        foreach (var b in bad.Take(8)) info(b);
        C($"{n} situations fictives : JSON conforme au schéma, et d'accord avec la page", n > 12 && bad.Count == 0);
        var examples = DemoReports.Examples();
        C("exemples livrés : conformes, un terminé et un coupé avec sa preuve", examples.All(e => Problem(Json(e.Shot)) == "") && Has(Json(examples[0].Shot), "test-passed") && Json(examples[1].Shot) is var cut && Has(cut, "interrupted-test") && Has(cut, "wrong-calculation") && !Has(cut, "test-passed"));
        C("exemples livrés : deux générations donnent les mêmes octets", DemoReports.Examples().Zip(examples).All(x => ReportJson.Bytes(x.First.Shot).AsSpan().SequenceEqual(ReportJson.Bytes(x.Second.Shot)) && Report.Html(x.First.Shot) == Report.Html(x.Second.Shot)));
    }

    /// Ce que la page et le JSON doivent dire pareil ; vide : d'accord.
    static string Differs(ReportSnapshot s, JsonElement j, string html)
    {
        bool In(string t) => html.Contains(t, StringComparison.Ordinal);
        html = WebUtility.HtmlDecode(html);
        if (S(j, "reportId") != s.Id || !In(s.Id)) return "identifiant";
        if (!In(S(j, "scope", "label"))) return "périmètre";
        if (!In(S(j, "summary", "headline"))) return "fait principal";
        foreach (string part in (string[])["execution", "coverage", "proof", "scope"]) if (!In(S(j, "summary", part))) return "bilan " + part;
        if (!In(DateTime.Parse(S(j, "generatedAtUtc"), null, System.Globalization.DateTimeStyles.AdjustToUniversal).ToLocalTime().ToString("dd/MM/yyyy HH:mm"))) return "date";
        if (L(j, "tests").Count != s.Results.Count || !In(Diagnosis.Plural(s.Results.Count, "test"))) return "nombre de tests";
        foreach (var t in L(j, "tests")) if (!In(S(t, "execution", "status", "label"))) return "état de " + S(t, "id");
        if (L(j, "incidents").Count != s.D.Incidents.Count) return "nombre d'incidents";
        foreach (var c in L(j, "components")) if (!In(S(c, "verdict", "label")) || !In(S(c, "label"))) return "composant " + S(c, "id");
        if (L(j, "proofs").Count != s.Results.Sum(r => r.Errors.Count(e => e.Fault != null || e.Gpu != null || e.Ram != null || e.Disk != null))) return "nombre de preuves";
        return "";
    }

    static void Agree(Action<string, bool> C)
    {
        var sys = DemoReports.Machine();
        var full = Shot(sys, [DemoReports.FullCpu(At.AddHours(-1))]);
        var j = Json(full);
        string html = Report.Html(full);
        C("test terminé : mêmes faits dans les deux formats", Problem(j) == "" && Differs(full, j, html) == "");
        C("test terminé : durées prévue, observée et validée séparées", L(j, "tests")[0] is var t && t.GetProperty("plannedSeconds").GetDouble() == 1800 && t.GetProperty("observedSeconds").GetDouble() == 1800.4 && t.GetProperty("validatedSeconds").GetDouble() == 1800 && S(t, "execution", "endCause") == "completed");
        C("aucun écart : zéro écrit, et pas « inconnu »", S(j, "summary", "mismatchedComparisons") == "0" && L(j, "proofs").Count == 0);
        C("page seule : ni script, ni image, ni police, ni feuille ou adresse extérieure chargée", !Regex.IsMatch(html, @"<script|<img|<link|<iframe|@import|url\(|\bsrc\s*=|\son\w+\s*=", RegexOptions.IgnoreCase) && html.Contains("default-src 'none'"));
        C("page : encodage déclaré, langue, impression prévue", html.Contains("<meta charset=\"utf-8\">") && html.Contains("lang=\"fr\"") && html.Contains("@media print"));
        C("dates du JSON en temps universel", S(j, "generatedAtUtc") == Period.ToUtc(At).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'"));
        var two = Shot(sys, [DemoReports.FullCpu(At.AddHours(-1))]);
        C("deux photos : deux identifiants", two.Id != full.Id);
        var session = Shot(sys, [DemoReports.FullCpu(At.AddHours(-1))], full: false);
        C("session et historique complet : périmètre dit dans les deux formats", S(Json(session), "scope", "code") == "session" && S(j, "scope", "code") == "full" && Report.Html(session).Contains("session en cours") && html.Contains("historique complet"));
        var both = Shot(sys, []);
        C("aucun test : rapport valide, qui le dit", Problem(Json(both)) == "" && Has(Json(both), "no-test"));
    }

    static void Interrupted(Action<string, bool> C)
    {
        var sys = DemoReports.Machine();
        var raw = EventHistory.Classify([new(At.AddMinutes(-46), "Microsoft-Windows-Kernel-Power", 41, 1, [], new() { ["BugcheckCode"] = "0", ["PowerButtonTimestamp"] = "0", ["SleepInProgress"] = "0" }, 41001)], sys.Disks);
        raw.Since = At.AddDays(-60);
        var s = Shot(sys, [DemoReports.CutCpu(At.AddHours(-1))], raw);
        var j = Json(s);
        string html = Report.Html(s), words = WebUtility.HtmlDecode(html);
        var t = L(j, "tests")[0];
        C("test coupé : reconnu par des codes, sans lire de phrase", Problem(j) == "" && Has(j, "interrupted-test") && Has(j, "wrong-calculation") && S(t, "execution", "status", "code") == "interrupted" && S(t, "execution", "endCause") == Interruption.Restart);
        C("test coupé : jamais une réussite, aucune durée validée", !Has(j, "test-passed") && t.GetProperty("validatedSeconds").GetDouble() == 0 && t.GetProperty("observedSeconds").GetDouble() == 728.4 && t.GetProperty("plannedSeconds").GetDouble() == 1800);
        C("test coupé : dernière activité, relance absente et tests non lancés", S(t, "interruption", "lastActivityAtUtc") != "null" && L(t, "interruption", "notStarted") is [var n] && S(n, "title") == "Mémoire vive" && !t.GetProperty("interruption").GetProperty("hardwareCauseEstablished").GetBoolean());
        C("test coupé : la page donne le point, la preuve et ce qui reste inconnu, avant le détail", words.IndexOf("Test interrompu : Processeur", StringComparison.Ordinal) is > 0 and var p && p < words.IndexOf("Détail des tests du processeur", StringComparison.Ordinal) && words.Contains("12 min 08 s") && words.Contains("Écarts retrouvés") && words.Contains("une coupure ne prouve aucune panne") && words.Contains("Test prévu et jamais lancé : Mémoire vive"));
        C("test coupé : aucune formule qui accuse le matériel", !Regex.IsMatch(words, "est en panne|est défectueux|processeur défaillant", RegexOptions.IgnoreCase));
        var proof = L(j, "proofs") is [var one] ? one : default;
        C("preuve : comparée, non tentée à la relecture, cœur donné seulement s'il est vérifié", S(proof, "confirmation", "code") == "not-attempted" && proof.GetProperty("verifiedMismatch").GetBoolean() && S(proof, "location", "coreIndex") == "3" && L(proof, "rereads").Count == 2);
        C("incidents : la preuve est citée par son repère, jamais recopiée", L(j, "incidents").Sum(i => L(i, "proofIds").Count(x => x.GetString() == "proof-1")) >= 1 && Regex.Matches(j.GetRawText(), "0x2CE354E216947B81").Count == 1);
        C("ce qui manque est dit", !j.GetProperty("completeness").GetProperty("complete").GetBoolean() && L(j, "completeness", "missing").Any(m => S(m, "code") == "lost-before-interruption"));
        var lost = DemoReports.CutCpu(At.AddHours(-1));
        lost.Errors[0] = lost.Errors[0] with { Fault = new CpuFault { Id = 1, Session = "exemple", Located = false, Core = 3, Expected = "1", Obtained = "2" } };
        C("cœur non vérifié : inconnu dans le JSON, même si un numéro traînait", L(Json(Shot(sys, [lost])), "proofs")[0].GetProperty("location").GetProperty("coreIndex").ValueKind == JsonValueKind.Null);
        // Le même écart vu dans deux essais voisins : deux incidents peuvent le citer, il n'est écrit qu'une fois.
        var pair = Shot(sys, [DemoReports.CutCpu(At.AddHours(-30)), DemoReports.CutCpu(At.AddHours(-1))], raw);
        C("deux essais coupés : deux preuves, repères uniques", L(Json(pair), "proofs").Select(x => S(x, "id")).Distinct().Count() == 2 && Problem(Json(pair)) == "");
    }

    /// Essai en cours ou douteux au moment du rapport.
    static void Nothing(Action<string, bool> C)
    {
        var sys = DemoReports.Machine();
        foreach (var (state, code) in new[] { (TraceState.Active, "active"), (TraceState.Interrupted, "interrupted"), (TraceState.Doubtful, "undetermined"), (TraceState.None, "none") })
        {
            var s = Shot(sys, [], trace: state, note: state == TraceState.None ? "" : "Une note sur ce test.");
            C($"état du test en cours : {code}", S(Json(s), "completeness", "runningTest") == code && Report.Html(s).Contains("Une note sur ce test.") == (state != TraceState.None) && Problem(Json(s)) == "");
        }
    }

    /// Ce que la page abrège, le JSON le garde.
    static void Whole(Action<string, bool> C)
    {
        var sys = DemoReports.Machine();
        var results = Enumerable.Range(0, 14).Select(i => DemoReports.FullCpu(At.AddDays(-20 + i))).ToList();
        var last = DemoReports.CutCpu(At.AddHours(-1));
        last.Errors = [.. Enumerable.Range(1, 60).Select(i => new TestError("cpu", $"écart {i}", 3) { Fault = new CpuFault { Id = i, Session = "exemple", Seed = 1, Located = true, Core = 3, Expected = $"0x{i:X16}", Obtained = "0x0000000000000000", Xor = $"0x{i:X16}" } })];
        last.Cut!.Reported = 75; last.Cut.Omitted = 15;
        results.Add(last);
        var s = Shot(sys, results);
        var j = Json(s);
        string words = WebUtility.HtmlDecode(Report.Html(s));
        C("60 écarts : tous dans le JSON", L(j, "proofs").Count == 60 && L(j, "tests")[14] is var t && L(t, "proofIds").Count == 60 && Problem(j) == "");
        C("page abrégée : le nombre de détails restants est dit, avec l'endroit où les lire", words.Contains("autres écarts, en détail dans le rapport JSON") && words.Contains("5 tests plus anciens, en détail dans le rapport JSON"));
        C("écarts comptés sans détail : signalés comme manquants partout", L(j, "completeness", "truncations") is [var cut] && S(cut, "omittedCount") == "15" && S(cut, "testId") == "test-15");
    }

    /// Motifs de bits et grands entiers sans arrondi.
    static void Exact(Action<string, bool> C)
    {
        var sys = DemoReports.Machine();
        var r = DemoReports.FullCpu(At.AddHours(-1));
        r.Cpu!.Blocks = 9_007_199_254_740_993; r.Cpu.Seed = ulong.MaxValue;
        var t = L(Json(Shot(sys, [r])), "tests")[0].GetProperty("cpu");
        C("entier trop grand pour un lecteur JavaScript : écrit en chiffres exacts", t.GetProperty("verifiedBlocks") is { ValueKind: JsonValueKind.String } b && b.GetString() == "9007199254740993" && S(t, "seed") == "0xFFFFFFFFFFFFFFFF");
        r.Cpu.Blocks = 9_007_199_254_740_991; r.Cpu.Elapsed = double.NaN;
        t = L(Json(Shot(sys, [r])), "tests")[0].GetProperty("cpu");
        C("entier sûr : resté un nombre ; durée impossible : inconnue, pas inventée", t.GetProperty("verifiedBlocks").TryGetInt64(out long n) && n == 9_007_199_254_740_991 && t.GetProperty("elapsedSeconds").ValueKind == JsonValueKind.Null);
    }

    /// Rien de privé, et aucun texte actif, dans aucun des deux formats.
    static void Private(Action<string, bool> C)
    {
        Shareable.Names = () => ["Zébulon", "PC-ZEBULON"];
        var sys = DemoReports.Machine();
        sys.Disks[0] = sys.Disks[0] with { Serial = "S5GXNX0T123456" };
        const string evil = "<script>alert('x')</script> \"guillemets\" & 'accents' éàü </style><img src=x onerror=alert(1)>", secret = @"C:\Users\Zébulon\Documents\Compte bancaire.pdf";
        string[] leaks = ["Zébulon", "ZEBULON", "S5GXNX0T123456", "Compte bancaire", "zebulon@exemple.fr", "S-1-5-21-1111111111-2222222222-3333333333-1001", "0f8fad5b-d9cb-469f-a165-70867728950e", "\\\\serveur-prive\\partage", "00:1A:2B:3C:4D:5E", "standalone", "mode=replay"];
        var r = DemoReports.CutCpu(At.AddHours(-1));
        r.Notes = [evil, $"Ouvert depuis {secret} sur PC-ZEBULON par zebulon@exemple.fr", "Compte S-1-5-21-1111111111-2222222222-3333333333-1001", @"Copie sur \\serveur-prive\partage\essai.bin", "Volume {0f8fad5b-d9cb-469f-a165-70867728950e}, carte 00:1A:2B:3C:4D:5E", "Disque S5GXNX0T123456", "Saumon-TestHardware.exe --worker cpu mode=replay seed=1 standalone"];
        r.Title = "Processeur <b>gras</b>"; r.LastStep = evil;
        r.Errors[0] = r.Errors[0] with { Text = $"écart {evil} {secret}" };
        r.Windows = [new(At.AddMinutes(-50), sys.Disks[0].Key, 2, "Erreur du disque S5GXNX0T123456 " + evil)];
        var s = Shot(sys, [r], missing: "Manque " + secret, trace: TraceState.Doubtful, note: "Trace dans " + secret);
        string html = Report.Html(s), json = Encoding.UTF8.GetString(ReportJson.Bytes(s)), plain = Json(s) is var j ? string.Join("\n", Texts(j)) : "", words = WebUtility.HtmlDecode(html);
        string found = leaks.FirstOrDefault(x => words.Contains(x, StringComparison.OrdinalIgnoreCase) || plain.Contains(x, StringComparison.OrdinalIgnoreCase) || json.Contains(x, StringComparison.OrdinalIgnoreCase)) ?? "";
        C($"aucune donnée privée dans les deux formats{(found == "" ? "" : " : " + found)}", found == "");
        C("texte hostile : échappé dans la page, aucune balise active", !Regex.IsMatch(html, "<script|<img|<b>gras", RegexOptions.IgnoreCase) && words.Contains("<script>") && Regex.Matches(html, "</style>").Count == 1);
        C("texte hostile : intact et accentué dans le JSON, qui reste valide", plain.Contains("éàü") && plain.Contains("<script>alert('x')</script>") && Problem(j) == "");
        C("même pièce, même repère : l'essai et l'inventaire se répondent", S(L(j, "tests")[0].GetProperty("windowsEvents")[0], "componentId") == S(L(j, "hardware", "disks")[0], "componentId"));
        sys.Disks.Add(sys.Disks[0] with { Number = 7, Serial = "" });
        var bare = Json(Shot(sys, []));
        C("disque sans numéro de série : un repère à lui, et son identité donnée pour peu sûre", L(bare, "hardware", "disks").Select(x => S(x, "componentId")).Distinct().Count() == 3 && !L(bare, "hardware", "disks")[2].GetProperty("identityReliable").GetBoolean() && L(bare, "hardware", "disks")[0].GetProperty("identityReliable").GetBoolean() && Problem(bare) == "");
        C("nettoyage : la copie seule est modifiée, pas l'historique", r.Notes[1].Contains("Zébulon") && sys.Disks[0].Serial == "S5GXNX0T123456");
    }
    static IEnumerable<string> Texts(JsonElement e) => e.ValueKind switch { JsonValueKind.String => [e.GetString()!], JsonValueKind.Array => e.EnumerateArray().SelectMany(Texts), JsonValueKind.Object => e.EnumerateObject().SelectMany(p => Texts(p.Value).Prepend(p.Name)), _ => [] };

    /// La photo ne bouge plus une fois prise, même si un essai continue derrière elle.
    static void Frozen(Action<string, bool> C)
    {
        var sys = DemoReports.Machine();
        var results = new List<TestResult> { DemoReports.CutCpu(At.AddHours(-1)) };
        var s = Shot(sys, results, id: "fixe");
        var (json, html) = (ReportJson.Bytes(s), Report.Html(s));
        results[0].Errors.Clear(); results[0].Title = "changé"; results.Add(DemoReports.FullCpu(At)); sys.Cpu = "autre"; sys.Disks.Clear();
        C("export pendant un test : la photo ne change plus", ReportJson.Bytes(s).AsSpan().SequenceEqual(json) && Report.Html(s) == html);
    }

    /// Historique d'une version précédente : lisible, et l'inconnu reste inconnu.
    static void Old(Action<string, bool> C)
    {
        Environment.SetEnvironmentVariable("SAUMON_DATA", Folder("ancien"));
        File.WriteAllText(Path.Combine(Store.Dir, "resultats.json"), """[{"Id":"cpu","Key":"cpu","Title":"Processeur","Status":0,"Start":"2026-10-01T10:00:00","Seconds":120,"Errors":[],"Notes":[]},{"Id":"gpu","Key":"gpu","Title":"Carte graphique","Status":3,"Start":"2026-10-02T10:00:00","Seconds":30,"LastStep":"Calcul","Errors":[],"Notes":[]}]""");
        var s = Shot(DemoReports.Machine(), Store.LoadResults());
        var j = Json(s);
        C("ancien historique : rapport valide", L(j, "tests").Count == 2 && Problem(j) == "" && Differs(s, j, Report.Html(s)) == "");
        var (cpu, gpu) = (L(j, "tests")[0], L(j, "tests")[1]);
        C("ancien historique : durée validée, journal et plan inconnus, jamais zéro", cpu.GetProperty("validatedSeconds").ValueKind == JsonValueKind.Null && cpu.GetProperty("windowsLogReadable").ValueKind == JsonValueKind.Null && !cpu.TryGetProperty("cpu", out _) && gpu.GetProperty("interruption").GetProperty("notStarted").ValueKind == JsonValueKind.Null && gpu.GetProperty("interruption").GetProperty("reportedMismatches").ValueKind == JsonValueKind.Null);
        C("ancien historique : la page dit que le plan est inconnu", WebUtility.HtmlDecode(Report.Html(s)).Contains("plan inconnu"));
    }

    static string[] Visible(string dir) => [.. Directory.GetFileSystemEntries(dir).Select(p => Path.GetFileName(p)!).Order(StringComparer.Ordinal)];

    /// Une paire entière, ou rien ; un ancien rapport n'est jamais touché.
    static void Pair(Action<string, bool> C)
    {
        var s = Shot(DemoReports.Machine(), [DemoReports.CutCpu(At.AddHours(-1))], id: "20261105-191500-abcdef01");
        string dir = Folder("Mes rapports é à");
        var one = ReportFiles.SavePair(s, dir);
        C("paire : un dossier neuf, deux fichiers de même nom", one.Ok && Visible(dir).Length == 1 && Path.GetFileNameWithoutExtension(one.Html) == Path.GetFileNameWithoutExtension(one.Json) && Visible(one.Folder!).Length == 2);
        C("paire : UTF-8 sans marque d'ordre, même identifiant relu sur le disque", File.ReadAllBytes(one.Json!) is [(byte)'{', ..] && File.ReadAllText(one.Html!).Contains(s.Id) && JsonDocument.Parse(File.ReadAllText(one.Json!)).RootElement.GetProperty("reportId").GetString() == s.Id);
        byte[] before = File.ReadAllBytes(one.Html!);
        var two = ReportFiles.SavePair(s, dir);
        C("nom déjà pris : un autre dossier, l'ancien rapport intact", two.Ok && two.Folder != one.Folder && File.ReadAllBytes(one.Html!).AsSpan().SequenceEqual(before) && Visible(dir).Length == 2);
        foreach (var (op, ext) in new[] { ("écrire", ".html"), ("écrire", ".json"), ("contrôler", ".json"), ("publier", "") })
        {
            ReportFiles.Fault = (o, f) => { if (o == op && f.EndsWith(ext, StringComparison.Ordinal)) throw new IOException("Espace insuffisant sur le disque."); };
            var bad = ReportFiles.SavePair(s, dir);
            C($"échec au moment de {op} {(ext == "" ? "le dossier" : ext)} : rien n'est publié, la raison est donnée", bad is { Ok: false, Html: null, Json: null, Folder: null } && bad.Problem!.Contains("Espace insuffisant") && Visible(dir).Length == 2);
        }
        ReportFiles.Fault = (o, f) => { if (o == "contrôler" && f.EndsWith(".json", StringComparison.Ordinal)) File.WriteAllText(f, "{}"); };
        C("fichier abîmé entre l'écriture et le contrôle : refusé", !ReportFiles.SavePair(s, dir).Ok && Visible(dir).Length == 2);
        ReportFiles.Fault = null;

        string file = Path.Combine(dir, "ancien.html");
        File.WriteAllText(file, "ancien rapport");
        ReportFiles.Fault = (o, _) => { if (o == "publier") throw new IOException("coupé"); };
        C("un seul format, échec avant le remplacement : l'ancien fichier est intact", !ReportFiles.SaveOne(s, file, ReportFormats.Html).Ok && File.ReadAllText(file) == "ancien rapport" && Visible(dir).Length == 3);
        ReportFiles.Fault = null;
        C("un seul format : remplacé seulement une fois écrit", ReportFiles.SaveOne(s, file, ReportFormats.Html).Ok && File.ReadAllText(file).Contains(s.Id));
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None)) C("fichier tenu par un autre programme : échec dit, aucun reste", !ReportFiles.SaveOne(s, file, ReportFormats.Html).Ok && Visible(dir).Length == 3);
        C("destination impossible : un fichier porte le nom du dossier", !ReportFiles.SavePair(s, file).Ok);
        C("campagne : JSON seul sous un nom neuf, sans rien remplacer", ReportFiles.Save(s, dir, ReportFormats.Json) is { Ok: true, Html: null } a && ReportFiles.Save(s, dir, ReportFormats.Json) is { Ok: true } b && a.Json != b.Json);
    }

    /// Export coupé avant la publication : le reste est nettoyé plus tard, et lui seul.
    static void Leftovers(Action<string, bool> C)
    {
        string dir = Folder("restes");
        string Name(int pid, long at) => $".saumon-rapport-{pid}-{at}-{Guid.NewGuid():N}.tmp";
        using var me = System.Diagnostics.Process.GetCurrentProcess();
        string Make(string name, params string[] files) { string d = Path.Combine(dir, name); Directory.CreateDirectory(d); foreach (var f in files) File.WriteAllText(Path.Combine(d, f), "x"); return d; }
        // Même numéro de programme que le nôtre, mais une autre heure de départ : ce n'est pas nous.
        string dead = Make(Name(Environment.ProcessId, 5), "rapport-a.html"), alive = Make(Name(Environment.ProcessId, me.StartTime.ToUniversalTime().Ticks), "rapport-b.html"), mixed = Make(Name(Environment.ProcessId, 6), "photo.jpg"), other = Make(".saumon-rapport-perso.tmp", "rapport-c.html");
        C("reste d'un export coupé : jamais présenté comme un rapport", Path.GetFileName(dead).StartsWith('.') && dead.EndsWith(".tmp"));
        var ok = ReportFiles.SavePair(Shot(DemoReports.Machine(), []), dir);
        C("export suivant : le reste d'un programme disparu est retiré", ok.Ok && !Directory.Exists(dead));
        C("export suivant : celui d'un programme vivant, un fichier étranger et un nom voisin sont laissés", Directory.Exists(alive) && File.Exists(Path.Combine(mixed, "photo.jpg")) && File.Exists(Path.Combine(other, "rapport-c.html")));
    }

    /// « --report » et « --report-both » : codes de sortie, et trace regardée sans y toucher.
    static void Command(Action<string, bool> C)
    {
        Environment.SetEnvironmentVariable("SAUMON_DATA", Folder("commande"));
        ReportCommand.Gather = () => { var results = Store.LoadResults(); var (state, note) = ReportCommand.Look(results); return new(DemoReports.Machine(), Quiet, results, [], Period.Empty, state, note, Store.ResultsNote); };
        (int Code, string Out, string Err) Go(params string[] args) { var (o, e) = (new StringWriter(), new StringWriter()); int code = ReportCommand.Run(args, o, e); return (code, o.ToString(), e.ToString()); }
        string dir = Folder("sortie"), html = Path.Combine(dir, "r.html"), json = Path.Combine(dir, "r.json");
        C("--report fichier.html : page écrite, résumé gardé", Go("--report", html) is { Code: 0 } h && h.Out.Contains("Exécution :") && h.Out.Contains(html) && File.ReadAllText(html).StartsWith("<!DOCTYPE html>"));
        C("--report fichier.json : du JSON, jamais une page", Go("--report", json).Code == 0 && JsonRules.Read(File.ReadAllBytes(json)).Doc is { } d && ReportFiles.Problems(d.RootElement).Count == 0);
        C("--report : fichier absent, autre type ou option à la place refusés, rien d'écrit", Go("--report").Code == 2 && Go("--report", Path.Combine(dir, "r.pdf")) is { Code: 2 } bad && bad.Err.Contains(".pdf") && Go("--report", "--json").Code == 2 && Go("--report", html, "x").Code == 2 && Visible(dir).Length == 2);
        C("--report-both : un sous-dossier neuf, les deux fichiers", Go("--report-both", dir).Code == 0 && Directory.GetDirectories(dir) is [var pair] && Visible(pair).Length == 2);
        C("--report : écriture impossible, code 5 et raison", Go("--report", Path.Combine(html, "dedans.html")) is { Code: 5 } no && no.Err.Contains("Rapport non écrit"));

        using (var t = new RunTrace(new RunningTest { Run = "essai1", Id = "cpu", Key = "cpu", Title = "Processeur", Step = "Tous les cœurs", Start = DateTime.Now.AddMinutes(-13), Planned = 1800 })) { t.See("cpu", "cpu", TraceSelfTest.Received(TraceSelfTest.Fault())); t.Flush(2); }
        string running = Path.Combine(Store.Dir, "en-cours.json");
        byte[] trace = File.ReadAllBytes(running);
        DateTime stamp = File.GetLastWriteTimeUtc(running);
        string cut = Path.Combine(dir, "coupe.json");
        C("--report avec un test coupé : il figure au rapport, avec sa preuve", Go("--report", cut).Code == 0 && Json(cut) is var j && S(j, "completeness", "runningTest") == "interrupted" && Has(j, "interrupted-test") && L(j, "proofs").Count == 1);
        using (CampaignPlace.Enter()) C("--report pendant un test : il n'est pas pris pour une coupure", Go("--report", cut).Code == 0 && Json(cut) is var k && S(k, "completeness", "runningTest") == "active" && L(k, "tests").Count == 0 && !Has(k, "interrupted-test"));
        C("--report ne range, n'efface et ne modifie aucune trace, ni l'historique", File.ReadAllBytes(running).AsSpan().SequenceEqual(trace) && File.GetLastWriteTimeUtc(running) == stamp && !File.Exists(Path.Combine(Store.Dir, "resultats.json")));
        File.WriteAllText(running, "{");
        C("--report avec une trace illisible : l'incertitude est dite", Go("--report", cut) is { Code: 0 } u && u.Out.Contains("on ne peut pas savoir") && S(Json(cut), "completeness", "runningTest") == "undetermined");
    }
    static JsonElement Json(string file) { using var d = JsonDocument.Parse(File.ReadAllBytes(file)); return d.RootElement.Clone(); }
}
