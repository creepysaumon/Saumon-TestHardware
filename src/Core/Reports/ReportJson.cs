// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Saumon.Core.Reports;

/// Rapport pour les outils et les IA. Contrat public, décrit par schemas/report.schema.json : il ne suit pas les fichiers internes de l'application.
/// Codes stables en anglais, libellés en français à côté. null : inconnu ; champ absent : sans objet ; zéro : mesuré à zéro.
/// Rien n'est coupé : ce que la page abrège est ici en entier.
public static class ReportJson
{
    public const int SchemaVersion = 1;
    static readonly JsonSerializerOptions Opt = new() { WriteIndented = true, Encoder = JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All) };

    /// Octets UTF-8 sans marque d'ordre, prêts à écrire.
    public static byte[] Bytes(ReportSnapshot s) => Encoding.UTF8.GetBytes(Build(s).ToJsonString(Opt) + "\n");

    // ---- Valeurs

    const long Safe = (1L << 53) - 1;
    /// Au-delà de ce que tous les outils savent lire sans arrondi, un entier devient un texte de chiffres.
    static JsonNode Int(Int128 v) => v <= Safe && v >= -Safe ? JsonValue.Create((long)v) : JsonValue.Create(v.ToString(CultureInfo.InvariantCulture))!;
    static JsonNode? Int(UInt128? v) => v is not { } x ? null : x <= (UInt128)Safe ? JsonValue.Create((long)x) : JsonValue.Create(x.ToString(CultureInfo.InvariantCulture));
    static JsonNode? Num(double? v) => v is { } x && double.IsFinite(x) ? JsonValue.Create(Math.Round(x, 3)) : null;
    static JsonNode Hex(ulong v) => JsonValue.Create($"0x{v:X16}")!;
    static JsonNode? Utc(DateTime? t) => t is { } x && x.Year > 1 ? JsonValue.Create(Period.ToUtc(x).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)) : null;
    static JsonNode? Str(string? s) => string.IsNullOrEmpty(s) ? null : JsonValue.Create(s);
    static JsonArray List(IEnumerable<string>? l) => new([.. (l ?? []).Where(x => !string.IsNullOrEmpty(x)).Select(x => (JsonNode?)JsonValue.Create(x))]);
    static JsonArray Many<T>(IEnumerable<T>? l, Func<T, JsonNode?> f) => new([.. (l ?? []).Select(f)]);
    static JsonObject Code(string code, string label) => new() { ["code"] = code, ["label"] = label };

    // ---- Codes stables

    static JsonObject State(string s) => Code(s switch
    {
        CpuSummary.Clean => "clean", CpuSummary.Wrong => "mismatch", CpuSummary.NotRun or "non lancée" => "not-run", CpuSummary.NotSupported => "not-supported", CpuSummary.NotApplicable => "not-applicable",
        GpuSummary.Partial => "partial", GpuSummary.Optional => "optional-not-run", _ => "other",
    }, s);

    static JsonObject End(string s) => Code(s switch
    {
        "" => "unknown", "plan terminé" or GpuSummary.Done => "completed", "arrêté avant la fin" or GpuSummary.Stopped => "stopped", "écart de calcul relevé" or GpuSummary.Diverged => "mismatch", DiskSummary.Integrity => "stopped-on-false-data",
        "couverture incomplète" or GpuSummary.Incomplete => "incomplete-coverage", GpuSummary.Deadline or DiskSummary.Deadline or RamSummary.Deadline => "deadline-reached", GpuSummary.Lost or DiskSummary.Removed => "device-lost", GpuSummary.Api => "api-error",
        GpuSummary.Resource or RamSummary.Reserve => "resource-unavailable", GpuSummary.Build => "kernel-build-refused", GpuSummary.BadReference or DiskSummary.HostDoubt => "unreliable-reference", GpuSummary.Timeout => "timeout", GpuSummary.NoDevice => "device-not-found",
        RamSummary.Pressure => "memory-pressure", DiskSummary.IoError => "io-error", DiskSummary.Denied => "access-denied", DiskSummary.Full => "insufficient-space", DiskSummary.Refused => "refused", "consultation" => "state-read-only", _ => "other",
    }, s);

    public static string StatusCode(TestStatus s) => s switch
    {
        TestStatus.Ok => "passed", TestStatus.Errors => "errors", TestStatus.Crashed => "worker-crashed", TestStatus.PcCrash or TestStatus.AppCrash => "interrupted", TestStatus.Stopped => "stopped", TestStatus.Inventory => "state-read-only", _ => "inconclusive",
    };

    /// Pourquoi l'essai a pris fin. Une coupure n'est jamais une cause matérielle.
    static string EndCause(TestResult r) => r.Cut?.Cause ?? r.Status switch
    {
        TestStatus.PcCrash => Interruption.Restart, TestStatus.AppCrash => Interruption.Vanished, TestStatus.Stopped => "stop-requested", TestStatus.Crashed => "worker-lost",
        TestStatus.Ok or TestStatus.Errors or TestStatus.Inventory => "completed", _ => r.Disk?.End == DiskSummary.Refused || r.Notes.Any(n => n.StartsWith("Non lancé", StringComparison.Ordinal)) ? "not-started" : "ended-without-conclusion",
    };

    static readonly Dictionary<Confirmation, (string Code, string Label)> Confirmed = new()
    {
        [Confirmation.Unknown] = ("unknown", "on ne sait pas s'il a été retrouvé"), [Confirmation.NotTried] = ("not-attempted", "confirmation non tentée"), [Confirmation.Negative] = ("not-reproduced", "non retrouvé en recommençant"),
        [Confirmation.Confirmed] = ("reproduced", "retrouvé en recommençant"), [Confirmation.Independent] = ("independently-confirmed", "retrouvé par un contrôle indépendant"),
    };
    static JsonObject Again(Confirmation c) => Code(Confirmed[c].Code, Confirmed[c].Label);

    /// Solidité d'une attribution, et nature de ce qui la fonde : fait mesuré, événement relevé, ou simple hypothèse.
    static (string Code, string Nature) Confidence(string solidity) => solidity switch
    {
        Core.Proofs.Independent => ("independently-confirmed", "measured"), Correlation.Reproduced => ("reproduced", "measured"), Core.Proofs.Once or "Écarts vérifiés, non reproduits à la relecture" => ("verified-not-reproduced", "measured"),
        Core.Proofs.Untried or Core.Proofs.Several => ("verified-unconfirmed", "measured"), Correlation.Lead => ("lead", "hypothesis"), Correlation.Undetermined => ("undetermined", "hypothesis"), Correlation.Secondary => ("possible-side-effect", "hypothesis"),
        "Attribution incertaine" => ("uncertain-attribution", "hypothesis"), "État déclaré par le disque" => ("device-reported", "reported"), "État déclaré par Windows" or "Compteur de Windows" => ("windows-reported", "reported"), "" => ("direct-sign", "reported"), _ => ("other", "reported"),
    };
    static JsonObject Solidity(string s) => Code(Confidence(s).Code, s == "" ? "Signe direct du composant" : s);

    static string Kind(TestResult r) => r.Id switch
    {
        "cpu" => "cpu", "ram" => "ram", "board" => r.Status == TestStatus.Inventory ? "board-inventory" : "board", "power" => "combined-load", _ when r.Id.StartsWith("pair-", StringComparison.Ordinal) => "paired-load",
        _ when r.Id.StartsWith("disk", StringComparison.Ordinal) => r.Status == TestStatus.Inventory ? "disk-state" : "disk", _ when r.Id.StartsWith("gpu", StringComparison.Ordinal) => "gpu", _ => "other",
    };
    static string Family(string id) => id.Split('-')[0] switch { "combined" => "combined-load", "software" => "software", var f => f };

    // ---- Rapport

    public static JsonObject Build(ReportSnapshot s)
    {
        var d = s.D;
        string C(string key) => ReportSnapshot.Component(key);
        var proofs = s.AllProofs;
        var ids = new Dictionary<object, string>(ReferenceEqualityComparer.Instance);
        foreach (var p in proofs) ids[p.Error] = p.Id;
        string[] Of(TestResult r, Func<TestError, bool>? keep = null) => [.. r.Errors.Where(e => ids.ContainsKey(e) && (keep == null || keep(e))).Select(e => ids[e])];
        TestResult? By(string? session) => session == null ? null : s.Results.FirstOrDefault(r => session == $"{r.Id}@{Period.ToUtc(r.Start):yyyyMMddHHmmssfff}");
        var campaigns = s.Results.Select(r => r.Campaign).OfType<DateTime>().Distinct().Order().ToList();
        string Campaign(DateTime t) => $"campaign-{campaigns.IndexOf(t) + 1}";
        var cut = s.Results.Where(r => RecoveredText.Cut(r) || r.Cut != null).ToList();

        // Recommandations : dites une fois, citées par leur repère.
        var advice = new List<(string Text, List<string> Components, List<int> Incidents, bool First)>();
        string Advise(string text, string? component = null, int? incident = null, bool first = false)
        {
            int i = advice.FindIndex(a => a.Text == text);
            if (i < 0) { advice.Add((text, [], [], first)); i = advice.Count - 1; }
            if (component != null && !advice[i].Components.Contains(component)) advice[i].Components.Add(component);
            if (incident is { } n && !advice[i].Incidents.Contains(n)) advice[i].Incidents.Add(n);
            return $"advice-{i + 1}";
        }
        if (s.Top.First != "") Advise(s.Top.First, s.Top.Top is { } f ? C(f.Component) : null, first: true);

        var incidents = Many(d.Incidents, i => (JsonNode)new JsonObject
        {
            ["id"] = $"incident-{i.Id}", ["startedAtUtc"] = Utc(i.Start), ["endedAtUtc"] = Utc(i.End), ["label"] = IncidentText.What(i), ["underLoad"] = i.UnderLoad,
            ["attribution"] = Solidity(i.Attribution), ["nature"] = Confidence(i.Attribution).Nature, ["confirmation"] = Again(i.Confirmed), ["mismatchedComparisons"] = Int(i.Comparisons), ["falseDataBlocks"] = Int(i.Falsified),
            ["componentIds"] = List(i.Targets.Select(C)), ["proofIds"] = List(i.Members.Where(m => m.Proof).SelectMany(m => By(m.Session) is { } r ? Of(r, e => e.Key == m.Target && Core.Proofs.Verified(e)) : []).Distinct()),
            ["observations"] = Many(i.Members, m => (JsonNode)new JsonObject
            {
                ["id"] = $"observation-{m.Id}", ["source"] = m.Source switch { ObservationSource.Test => "test", ObservationSource.Windows => "windows-log", ObservationSource.BlueScreen => "blue-screen-report", _ => "windows-restart" }, ["kind"] = Observed(m.Kind), ["label"] = m.Text,
                ["atUtc"] = Utc(m.Time), ["endedAtUtc"] = Utc(m.End), ["testId"] = By(m.Session) is { } t ? s.Test(t) : null, ["step"] = Str(m.Phase), ["componentId"] = m.Target == null ? null : C(m.Target), ["componentCertain"] = m.Target != null && m.TargetReliable,
                ["candidateComponentIds"] = List(m.Candidates.Select(C)), ["provider"] = Str(m.Provider), ["eventCode"] = m.Provider == null ? null : m.Code, ["eventRecord"] = m.Record == 0 ? null : Int(m.Record), ["stopCode"] = m.BugCheck == 0 ? null : $"0x{m.BugCheck:X8}",
                ["verifiedMismatch"] = m.Proof, ["severity"] = m.Weight, ["possibleSideEffect"] = i.Role(m) != "", ["limitedIdentity"] = m.Limited,
            }),
            ["groupingReasons"] = List(IncidentText.Why(i)), ["dataRisk"] = IncidentText.Risk(i), ["adviceIds"] = List(IncidentText.Checks(i).Select(x => Advise(x, incident: i.Id)).ToList()),
        });
        var components = Many(d.Components, c => (JsonNode)new JsonObject
        {
            ["id"] = C(c.Key), ["kind"] = Family(C(c.Key)), ["label"] = c.Title,
            ["verdict"] = Code(c.Verdict switch { Verdict.Faulty => "errors-found", Verdict.Suspect => "suspect", Verdict.Watch => "watch", Verdict.Clean => c.Proven ? "clean-target-reached" : "no-error-found", _ => "not-tested" }, c.VerdictText),
            ["signs"] = Many(c.Evidence, e => (JsonNode)new JsonObject
            {
                ["label"] = e.Text, ["nature"] = Confidence(e.Solidity).Nature, ["confidence"] = Solidity(e.Solidity), ["severity"] = e.Weight, ["effectiveSeverity"] = e.Effective, ["reliefReason"] = Str(e.Relief), ["lastSeenAtUtc"] = Utc(e.Last), ["incidentIds"] = List(e.Incidents.Select(x => $"incident-{x}")),
            }),
            ["coverageNotes"] = List((c.Cpu is { } cover ? cover.Lines().Prepend(cover.Headline) : []).Concat(c.Passed).Concat(c.Paths)),
            ["ignoredBeforeUtc"] = Utc(c.Since), ["nextStep"] = Str(c.Next), ["adviceIds"] = List(c.Advice.Select(a => Advise(a.Text, C(c.Key))).ToList()),
        });

        var o = new JsonObject
        {
            ["format"] = "saumon-testhardware-report", ["schemaVersion"] = SchemaVersion, ["reportId"] = s.Id, ["appVersion"] = s.App, ["generatedAtUtc"] = Utc(s.Utc), ["demonstration"] = s.Demo != null, ["language"] = "fr",
            ["scope"] = new JsonObject
            {
                ["code"] = s.ScopeCode, ["label"] = s.ScopeText, ["fromUtc"] = Utc(s.FromUtc), ["toUtc"] = Utc(s.Utc), ["activePeriodFromUtc"] = Utc(d.ResetAt), ["archivedItemCount"] = d.Archived,
            },
            ["completeness"] = Completeness(s, cut),
            ["summary"] = new JsonObject
            {
                ["headline"] = s.Top.Fact, ["detail"] = Str(s.Top.Detail), ["alsoWatch"] = List(s.Top.Also), ["execution"] = s.Top.Execution, ["coverage"] = s.Top.Coverage, ["proof"] = s.Top.Proof, ["scope"] = s.Top.Scope,
                ["testCount"] = s.Results.Count, ["interruptedTestCount"] = s.Results.Count(RecoveredText.Cut), ["mismatchedComparisons"] = Int(d.FalseComparisons), ["falseDataBlocks"] = Int(d.FalseData), ["incidentCount"] = d.Incidents.Count, ["proofCount"] = proofs.Count,
                ["conclusions"] = Conclusions(s, C, r => Of(r, Core.Proofs.Verified)),
                ["limits"] = List(["Un test réussi ne prouve pas qu'un composant est sain : certaines pannes n'apparaissent qu'après des heures ou dans des conditions précises.", .. cut.Count > 0 ? new[] { "Une coupure seule ne prouve aucune panne matérielle, et un écart de calcul conservé ne désigne pas à lui seul la pièce en cause." } : [], .. d.Coverage == "" ? Array.Empty<string>() : [d.Coverage]]),
            },
            ["hardware"] = Hardware(s),
            ["components"] = components,
            ["campaigns"] = Many(campaigns, t => (JsonNode)new JsonObject { ["id"] = Campaign(t), ["startedAtUtc"] = Utc(t), ["testIds"] = List(s.Results.Where(r => r.Campaign == t).Select(s.Test)) }),
            ["tests"] = Many(s.Results, r => (JsonNode)One(s, r, C, r.Campaign is { } t ? Campaign(t) : null, Of(r))),
            ["proofs"] = Many(proofs, p => (JsonNode)Proof(p.Id, s.Test(p.Test), p.Error, C)),
            ["incidents"] = incidents,
            ["warnings"] = Warnings(s),
        };
        if (s.Plan is { } plan) o["requestedPlan"] = Plan(s, plan, C);
        o["recommendations"] = Many(advice, a => (JsonNode)new JsonObject { ["id"] = $"advice-{advice.IndexOf(a) + 1}", ["label"] = a.Text, ["first"] = a.First, ["componentIds"] = List(a.Components), ["incidentIds"] = List(a.Incidents.Select(i => $"incident-{i}")) });
        return o;
    }

    static string Observed(string kind) => kind switch
    {
        "calcul" => "wrong-calculation", "donnees" => "wrong-data", "arret-pc" => "test-cut-then-restart", "reference" => "unreliable-reference", "test-plante" => "worker-crashed", "appli-plantee" => "app-vanished", "ralentissement" => "disk-stall", "erreurs" => "test-errors", "session" => "test-session",
        "graphique" => "graphics-error", "stockage" => "storage-error", "systeme-fichiers" => "file-system-error", "processeur" => "processor-error", "memoire" => "memory-error", "liaison" => "link-error", "arret-brutal" => "unexpected-shutdown", "ecran-bleu" => "blue-screen", "redemarrage" => "restart-after-blue-screen", _ => "other",
    };

    static JsonArray Conclusions(ReportSnapshot s, Func<string, string> C, Func<TestResult, string[]> proofs)
    {
        var l = new JsonArray();
        void Add(string code, string nature, string label, IEnumerable<TestResult> tests, IEnumerable<string>? components = null, bool cite = false) => l.Add(new JsonObject { ["code"] = code, ["nature"] = nature, ["label"] = label, ["testIds"] = List(tests.Select(s.Test)), ["componentIds"] = List((components ?? tests.Select(r => r.Key).Distinct()).Select(C)), ["proofIds"] = List(cite ? tests.SelectMany(proofs) : []) });
        var active = s.Results.Where(r => !s.Archived(r) && !Core.Proofs.Simulated(r)).ToList();
        if (active.Where(r => r.Errors.Any(Core.Proofs.Calculation)).ToList() is { Count: > 0 } wrong) Add("wrong-calculation", "measured", "Un calcul ou un contenu de mémoire différent de la valeur attendue a été vérifié.", wrong, wrong.SelectMany(r => r.Errors.Where(Core.Proofs.Calculation).Select(e => e.Key)).Distinct(), true);
        if (active.Where(r => r.Errors.Any(Core.Proofs.Data)).ToList() is { Count: > 0 } data) Add("wrong-data", "measured", "Une donnée relue sur un support est différente de celle écrite.", data, data.SelectMany(r => r.Errors.Where(Core.Proofs.Data).Select(e => e.Key)).Distinct(), true);
        if (active.Where(RecoveredText.Cut).ToList() is { Count: > 0 } cut) Add("interrupted-test", "measured", "Un test a été coupé avant sa fin. Cela ne désigne aucune cause.", cut);
        if (active.Where(r => r.Status == TestStatus.Crashed).ToList() is { Count: > 0 } lost) Add("worker-crashed", "measured", "Un processus de test s'est arrêté anormalement ou s'est figé.", lost);
        if (active.Where(r => r.Status is TestStatus.Skipped).ToList() is { Count: > 0 } open) Add("inconclusive-test", "measured", "Un test n'a pas permis de conclure.", open);
        if (s.D.Components.Where(c => c.Verdict == Verdict.Suspect).ToList() is { Count: > 0 } lead) Add("component-to-check", "hypothesis", "Des signes orientent vers ces composants, sans preuve suffisante.", [], lead.Select(c => c.Key));
        if (active.Where(r => r.Status == TestStatus.Ok).ToList() is { Count: > 0 } ok) Add("test-passed", "measured", "Aucun écart sur la partie réellement testée.", ok);
        if (active.Count == 0) Add("no-test", "measured", "Aucun test dans ce périmètre.", []);
        return l;
    }

    static JsonObject Completeness(ReportSnapshot s, List<TestResult> cut)
    {
        var d = s.D;
        var gone = new JsonArray();
        foreach (var x in d.History.Sources.Where(x => !x.Whole)) gone.Add(new JsonObject { ["code"] = x.State switch { EventSource.Partial => "partly-read", EventSource.Denied => "access-denied", _ => "unreadable" }, ["source"] = "windows-log", ["label"] = $"{x.Name} : {x.State}" });
        if (!d.History.Readable && gone.Count == 0) gone.Add(new JsonObject { ["code"] = "unreadable", ["source"] = "windows-log", ["label"] = "Journal de Windows illisible" });
        if (!d.History.ProgramsReadable) gone.Add(new JsonObject { ["code"] = "unreadable", ["source"] = "program-crash-log", ["label"] = "Plantages de programmes notés par Windows illisibles" });
        if (s.Sys.GpuCards == null) gone.Add(new JsonObject { ["code"] = "not-read", ["source"] = "gpu-inventory", ["label"] = s.Sys.GpuNote != "" ? s.Sys.GpuNote : "Inventaire des cartes graphiques non reçu" });
        var missing = new JsonArray();
        void Lack(string code, string label) => missing.Add(Code(code, label));
        if (s.Missing != "") Lack("history-incomplete", s.Missing);
        if (d.PeriodWarning != "") Lack("reset-file-ignored", d.PeriodWarning);
        if (d.History.Short) Lack("windows-log-too-short", $"Le journal de Windows ne remonte qu'au {d.History.Oldest:dd/MM/yyyy}.");
        if (cut.Any(r => r.Cut?.Damaged == true)) Lack("trace-damaged", "La trace d'un essai coupé était abîmée : des écarts peuvent manquer.");
        if (cut.Count > 0) Lack("lost-before-interruption", "Ce qui s'est passé entre la dernière écriture et la coupure d'un essai est inconnu.");
        if (cut.Any(r => r.Cut?.NotStarted == null)) Lack("plan-unknown", "Tests prévus après un essai coupé : plan inconnu.");
        if (s.TraceNote != "") Lack("current-trace", s.TraceNote);
        // Preuves que les processus de test ont comptées sans les détailler : elles manquent partout, pas seulement ici.
        var omitted = s.Results.Select(r => (Test: r, N: Omitted(r))).Where(x => x.N > 0).ToList();
        return new JsonObject
        {
            ["complete"] = gone.Count == 0 && missing.Count == 0 && omitted.Count == 0, ["runningTest"] = s.Trace switch { TraceState.Active => "active", TraceState.Interrupted => "interrupted", TraceState.Doubtful => "undetermined", _ => "none" },
            ["unavailableSources"] = gone, ["missing"] = missing, ["truncations"] = Many(omitted, x => (JsonNode)new JsonObject { ["code"] = "mismatch-details-not-recorded", ["testId"] = s.Test(x.Test), ["omittedCount"] = Int(x.N), ["label"] = "Écarts comptés pendant l'essai sans être détaillés, au-delà de la limite d'enregistrement." }),
            ["testsWithoutWindowsLog"] = List(s.Results.Where(r => r.WindowsReadable != true).Select(s.Test)),
        };
    }

    static long Omitted(TestResult r) => Math.Max(r.Cut?.Omitted ?? 0, (r.Cpu?.Omitted ?? 0) + (r.Gpus ?? []).Sum(g => g.Omitted) + (r.Ram?.Omitted ?? 0));

    static JsonArray Warnings(ReportSnapshot s)
    {
        var l = new JsonArray();
        if (s.Demo != null) l.Add(Code("demonstration", "Données fictives : aucun matériel réel n'est décrit."));
        if (s.TraceNote != "") l.Add(Code(s.Trace switch { TraceState.Active => "test-running", TraceState.Interrupted => "interrupted-test-not-saved", _ => "test-state-undetermined" }, s.TraceNote));
        if (s.Results.Any(Core.Proofs.Simulated)) l.Add(Code("simulated-tests", "Des essais simulés ou des rejeux figurent dans ce rapport : ils ne disent rien de la santé du matériel."));
        if (s.Results.Any(r => r.Cut?.ClockMoved == true)) l.Add(Code("clock-changed", "L'heure de Windows a reculé pendant ou après un essai : les dates de cet essai sont incertaines, sa durée vient d'un chronomètre."));
        return l;
    }

    static JsonObject Hardware(ReportSnapshot s)
    {
        var y = s.Sys;
        return new JsonObject
        {
            ["processor"] = new JsonObject { ["componentId"] = "cpu", ["name"] = Str(y.Cpu), ["coreCount"] = y.Cores.Count == 0 ? null : y.Cores.Count, ["family"] = y.CpuFamily == 0 ? null : y.CpuFamily, ["model"] = y.CpuModel == 0 ? null : y.CpuModel, ["microcode"] = y.Microcode == 0 ? null : $"0x{y.Microcode:X}" },
            ["memory"] = new JsonObject { ["componentId"] = "ram", ["usableBytes"] = y.RamBytes == 0 ? null : Int((UInt128)y.RamBytes), ["modules"] = Str(y.Ram) },
            ["board"] = new JsonObject { ["componentId"] = "board", ["name"] = Str(y.Board), ["bios"] = Str(y.Bios) },
            ["graphicsCards"] = y.GpuCards == null ? null : Many(y.GpuCards, g => (JsonNode)new JsonObject
            {
                ["componentId"] = ReportSnapshot.Component(g.Key), ["name"] = Str(g.Name), ["vendor"] = Str(g.Vendor), ["driver"] = Str(g.Driver), ["openCl"] = Str(g.OpenCl), ["memoryBytes"] = g.GlobalBytes == 0 ? null : Int(g.GlobalBytes),
                ["type"] = g.Kind switch { "dédiée" => "dedicated", "intégrée" => "integrated", _ => "unknown" }, ["testable"] = g.Available, ["reason"] = Str(g.Reason), ["identityReliable"] = g.Reliable,
            }),
            ["disks"] = Many(y.Disks, k => (JsonNode)new JsonObject
            {
                ["componentId"] = ReportSnapshot.Component(k.Key), ["model"] = Str(k.Model), ["firmware"] = Str(k.Firmware), ["sizeBytes"] = k.Size == 0 ? null : Int(k.Size), ["letters"] = List(k.Letters.Select(c => $"{c}:")), ["bus"] = k.BusName == "inconnu" ? null : k.BusName,
                ["media"] = k.Media switch { "SSD" => "ssd", "HDD" => "hdd", _ => "unknown" }, ["testable"] = k.Testable, ["reason"] = Str(k.Untestable), ["identityReliable"] = !s.Passing.Contains(k.Key), ["health"] = Health(k.Nvme), ["healthNote"] = Str(k.HealthNote),
            }),
            ["windowsVersion"] = Str(y.Windows),
            ["notes"] = List(s.Config.Where(c => c.Name is "Liaisons (lecture passive)" or "Détection des cartes graphiques").Select(c => c.Value)),
        };
    }

    static JsonNode? Health(Native.NvmeHealth? n) => n == null ? null : new JsonObject
    {
        ["criticalWarnings"] = List(n.Warnings), ["temperatureCelsius"] = n.TemperatureC, ["usedPercent"] = n.UsedPct, ["sparePercent"] = n.SparePct, ["spareThresholdPercent"] = n.SpareThreshold, ["mediaErrors"] = Int(n.MediaErrors), ["unsafeShutdowns"] = Int(n.UnsafeShutdowns),
        ["powerOnHours"] = Int(n.PowerOnHours), ["bytesWritten"] = Int(n.BytesWritten), ["bytesRead"] = Int(n.BytesRead),
    };

    // ---- Essais

    static JsonObject One(ReportSnapshot s, TestResult r, Func<string, string> C, string? campaign, string[] proofs)
    {
        bool cut = RecoveredText.Cut(r);
        var o = new JsonObject
        {
            ["id"] = s.Test(r), ["campaignId"] = campaign, ["kind"] = Kind(r), ["componentId"] = C(r.Key), ["title"] = r.Title, ["profile"] = Str(r.Profile), ["startedAtUtc"] = Utc(r.Start), ["archived"] = s.Archived(r), ["simulated"] = Core.Proofs.Simulated(r),
            ["plannedSeconds"] = Num(r.Planned), ["observedSeconds"] = Num(r.Seconds), ["validatedSeconds"] = Num(cut ? 0 : r.Credit),
            ["execution"] = new JsonObject { ["status"] = Code(StatusCode(r.Status), Report.StatusText(r)), ["endCause"] = EndCause(r), ["lastStep"] = Str(r.LastStep), ["windowsRestartedAfter"] = r.Status == TestStatus.PcCrash ? true : cut && r.Cut?.Cause != Interruption.Unknown ? false : cut ? null : false },
        };
        if (cut || r.Cut != null)
        {
            var c = r.Cut;
            o["interruption"] = new JsonObject
            {
                ["label"] = RecoveredText.Cause(r), ["hardwareCauseEstablished"] = false, ["lastActivityAtUtc"] = Utc(c?.ActivityUtc), ["lastActivityAfterSeconds"] = Num(c?.ActivityAt), ["lastActivityWorker"] = Str(c?.Role), ["lastStepStartedAtUtc"] = Utc(c?.StepUtc), ["lastSavedAtUtc"] = Utc(c?.WrittenUtc),
                ["saveIntervalSeconds"] = c == null ? null : Num(RunTrace.Every), ["reportedMismatches"] = c?.Reported, ["mismatchesWithoutDetail"] = c?.Omitted, ["traceDamaged"] = c?.Damaged, ["clockMovedBack"] = c?.ClockMoved,
                ["notStarted"] = c?.NotStarted == null ? null : Many(c.NotStarted, p => (JsonNode)new JsonObject { ["title"] = p.Title, ["profile"] = Str(p.Profile), ["plannedSeconds"] = Num(p.Seconds) }),
            };
        }
        o["proofIds"] = List(proofs);
        o["errors"] = Many(r.Errors.Where(e => e.Fault == null && e.Gpu == null && e.Ram == null && e.Disk == null), e => (JsonNode)new JsonObject { ["code"] = e.Kind switch { TestRunner.NeverStarted => "never-started", TestRunner.Stuck => "frozen", TestRunner.TooLong => "too-long", "stall" => "disk-stall", "io" => "io-error", "data" => "wrong-data", _ => Core.Proofs.Halted(e) ? "worker-crashed" : "unspecified" }, ["componentId"] = C(e.Key), ["label"] = e.Text });
        o["notes"] = List(r.Notes);
        o["windowsLogReadable"] = r.WindowsReadable;
        o["windowsEvents"] = Many(r.Windows, w => (JsonNode)new JsonObject { ["atUtc"] = Utc(w.Time), ["componentId"] = C(w.Key), ["candidateComponentIds"] = List((w.Candidates ?? []).Select(C)), ["provider"] = Str(w.Provider), ["eventCode"] = w.Provider == null ? null : w.Code, ["severity"] = w.Weight, ["label"] = w.Text });
        if (r.Cpu is { } cpu) o["cpu"] = Cpu(cpu);
        if (r.Ram is { } ram) o["ram"] = Ram(ram);
        if (r.Gpus is { Count: > 0 } g) o["gpus"] = Many(g, x => (JsonNode)Gpu(x));
        if (r.Sensors is { } n) o["gpuSensors"] = new JsonObject { ["sampleCount"] = n.Samples, ["source"] = n.Source, ["maxTemperatureCelsius"] = n.MaxTempC, ["maxPowerWatts"] = Num(n.MaxWatts), ["minClockMhz"] = n.MinMhz, ["maxClockMhz"] = n.MaxMhz, ["maxLoadPercent"] = n.MaxLoad };
        if (r.Disk is { } k) o["disk"] = Disk(k);
        if (r.Load is { } l) o["combinedLoad"] = new JsonObject
        {
            ["complete"] = l.Complete, ["plannedSeconds"] = Num(l.Planned), ["elapsedSeconds"] = Num(l.Elapsed), ["requiredCommonSeconds"] = Num(l.Required), ["commonSeconds"] = Num(l.Common), ["toleranceSeconds"] = Num(l.Tolerance),
            ["participants"] = Many(l.Paths, p => (JsonNode)new JsonObject { ["kind"] = p.Kind, ["firstWorkAfterSeconds"] = Num(p.First), ["activeSeconds"] = Num(p.Active), ["finished"] = p.Finished, ["note"] = Str(p.Detail) }),
            ["expectedGraphicsCards"] = List(l.Expected.Select(x => C("gpu:" + x))), ["observedGraphicsCards"] = List(l.Seen.Select(x => C("gpu:" + x))), ["excluded"] = Str(l.Excluded), ["haltReason"] = Str(l.Halt), ["missing"] = List(l.Missing),
        };
        if (r.Board is { } b) o["board"] = Board(b);
        return o;
    }

    static JsonObject Cpu(CpuSummary c) => new()
    {
        ["engine"] = Str(c.Engine), ["mode"] = Str(c.Mode), ["seed"] = Hex(c.Seed), ["complete"] = c.Complete, ["technical"] = c.Technical, ["simulated"] = c.Simulated, ["end"] = End(c.End), ["plannedSeconds"] = Num(c.Planned), ["elapsedSeconds"] = Num(c.Elapsed), ["validatedSeconds"] = Num(c.Credit),
        ["verifiedBlocks"] = Int(c.Blocks), ["mismatches"] = Int(c.Faults), ["mismatchesWithoutDetail"] = Int(c.Omitted), ["cycles"] = Int(c.Cycles), ["bufferBytes"] = Int(c.BufferBytes), ["peakProcessBytes"] = Int(c.PeakBytes),
        ["phases"] = Many(c.Phases, p => (JsonNode)new JsonObject { ["label"] = p.Name, ["plannedSeconds"] = Num(p.Planned), ["actualSeconds"] = Num(p.Actual), ["verifiedBlocks"] = Int(p.Blocks), ["mismatches"] = Int(p.Faults), ["state"] = State(p.State) }),
        ["calculations"] = Many(c.Families, f => (JsonNode)new JsonObject { ["label"] = f.Name, ["verifiedBlocks"] = Int(f.Blocks), ["codePaths"] = Str(f.Paths), ["state"] = State(f.State) }),
        ["cores"] = Many(c.Cores, k => (JsonNode)new JsonObject { ["index"] = k.Index, ["label"] = k.Label, ["aloneBlocks"] = Int(k.Solo), ["togetherBlocks"] = Int(k.Together), ["afterLoadBlocks"] = Int(k.Return), ["mismatches"] = Int(k.Faults), ["state"] = State(k.State) }),
        ["missing"] = List(c.Missing), ["limits"] = List(c.Limits),
    };

    static JsonObject Ram(RamSummary r) => new()
    {
        ["engine"] = Str(r.Engine), ["mode"] = Str(r.Mode), ["seed"] = Hex(r.Seed), ["complete"] = r.Complete, ["technical"] = r.Technical, ["simulated"] = r.Simulated, ["end"] = End(r.End), ["plannedSeconds"] = Num(r.Planned), ["elapsedSeconds"] = Num(r.Elapsed), ["restSeconds"] = Num(r.Rest), ["validatedSeconds"] = Num(r.Credit),
        ["installedBytes"] = r.Memory.Installed is { } i ? Int(i) : null, ["usableBytes"] = Int(r.Memory.Usable), ["availableBytes"] = Int(r.Memory.Available), ["targetBytes"] = Int(r.Memory.Target), ["allocatedBytes"] = Int(r.Memory.Allocated), ["lockedBytes"] = Int(r.Memory.Locked), ["lowestAvailableBytes"] = r.Memory.Lowest is { } w ? Int(w) : null,
        ["committedBytes"] = Int(r.Committed), ["writtenBytes"] = Int(r.Filled), ["comparedBytes"] = Int(r.Compared), ["distinctComparedBytes"] = Int(r.Distinct), ["fullyVerifiedBytes"] = Int(r.Full), ["crossCheckedBytes"] = Int(r.Crossed), ["retentionCheckedBytes"] = Int(r.Retained), ["shortestRetentionSeconds"] = Num(r.RetainedFor),
        ["walkingBitPositions"] = r.WalkPositions, ["walkingBitBytes"] = Int(r.WalkBytes), ["mandatoryCycles"] = r.Cycles, ["extraCycles"] = r.ExtraCycles, ["mismatches"] = Int(r.Faults), ["mismatchedBits"] = Int(r.FaultBits), ["mismatchesWithoutDetail"] = Int(r.Omitted), ["unreliableReferenceMismatches"] = Int(r.ReferenceFaults), ["injectedMismatches"] = Int(r.Injected), ["readerMigrations"] = Int(r.Migrations),
        ["patterns"] = Many(r.Slots, x => (JsonNode)new JsonObject { ["label"] = x.Label, ["mandatory"] = x.Mandatory, ["plannedSegments"] = x.Planned, ["comparedSegments"] = x.Done, ["mismatches"] = Int(x.Faults) }),
        ["readers"] = Many(r.Readers, x => (JsonNode)new JsonObject { ["coreIndex"] = x.Verified ? x.Core : null, ["placementVerified"] = x.Verified, ["label"] = x.Label, ["comparedSegments"] = Int(x.Segments), ["mismatches"] = Int(x.Faults) }),
        ["missing"] = List(r.Missing), ["limits"] = List(r.Limits),
    };

    static JsonObject Gpu(GpuSummary g) => new()
    {
        ["componentId"] = ReportSnapshot.Component(g.Target.Key), ["name"] = Str(g.Target.Name), ["driver"] = Str(g.Target.Driver), ["engine"] = Str(g.Engine), ["mode"] = Str(g.Mode), ["seed"] = Hex(g.Seed), ["complete"] = g.Complete, ["technical"] = g.Technical, ["simulated"] = g.Simulated, ["end"] = End(g.End), ["lastStep"] = Str(g.LastStep),
        ["plannedSeconds"] = Num(g.Planned), ["elapsedSeconds"] = Num(g.Elapsed), ["validatedSeconds"] = Num(g.Credit), ["detectionSeconds"] = Num(g.Detect), ["compileSeconds"] = Num(g.Compile), ["closeSeconds"] = Num(g.Close), ["stopLatencySeconds"] = Num(g.StopLatency),
        ["mismatches"] = Int(g.Faults), ["mismatchedBits"] = Int(g.FaultBits), ["mismatchesWithoutDetail"] = Int(g.Omitted), ["apiErrors"] = Int(g.ApiErrors), ["processorReferenceDisagreements"] = Int(g.CpuDisagreements), ["transferredBytes"] = Int(g.TransferBytes), ["roundTrips"] = Int(g.RoundTrips),
        ["memory"] = new JsonObject { ["targetBytes"] = Int(g.Memory.TargetBytes), ["peakBytes"] = Int(g.Memory.PeakBytes), ["distinctVerifiedBytes"] = Int(g.Memory.DistinctBytes), ["checkedBytes"] = Int(g.Memory.CheckedBytes), ["processorCheckedBytes"] = Int(g.Memory.CpuCheckedBytes), ["passes"] = g.Memory.Passes, ["bitPositions"] = g.Memory.BitPositions, ["budget"] = Str(g.Memory.Budget) },
        ["phases"] = Many(g.Phases, p => (JsonNode)new JsonObject { ["label"] = p.Name, ["plannedSeconds"] = Num(p.Planned), ["actualSeconds"] = Num(p.Actual), ["verifiedOperations"] = Int(p.Work), ["mismatches"] = Int(p.Faults), ["state"] = State(p.State), ["note"] = Str(p.Detail) }),
        ["calculations"] = Many(g.Families, f => (JsonNode)new JsonObject { ["label"] = f.Name, ["verifiedBatches"] = Int(f.Blocks), ["state"] = State(f.State) }), ["missing"] = List(g.Missing), ["limits"] = List(g.Limits),
    };

    static JsonObject Latency(LatencyStat l) => new()
    {
        ["operation"] = l.Op, ["sizeBytes"] = l.Size, ["depth"] = l.Depth, ["count"] = Int(l.Count), ["bytes"] = Int(l.Bytes), ["seconds"] = Num(l.Seconds), ["wallSeconds"] = Num(l.WallSeconds), ["medianMilliseconds"] = Num(l.MedianMs), ["p95Milliseconds"] = Num(l.P95Ms), ["p99Milliseconds"] = Num(l.P99Ms), ["maxMilliseconds"] = Num(l.MaxMs), ["fewSamples"] = l.Small,
    };

    static JsonObject Disk(DiskSummary d) => new()
    {
        ["volume"] = Str(d.Target), ["mode"] = Str(d.Mode), ["pattern"] = Str(d.Pattern), ["seed"] = d.Pattern == "" ? null : Hex(d.Seed), ["complete"] = d.Complete, ["simulated"] = d.Simulated, ["end"] = End(d.End), ["ioMode"] = Str(d.IoMode), ["writeBudgetBytes"] = Int(d.Budget), ["plannedFileBytes"] = Int(d.Planned), ["plannedWriteBytes"] = Int(d.WritesPlanned),
        ["submittedWriteBytes"] = d.SubmittedKnown ? Int(d.Submitted) : null, ["writtenBytes"] = Int(d.Written), ["distinctVerifiedBytes"] = Int(d.Verified), ["readBytes"] = Int(d.ReadTotal), ["completePasses"] = d.Passes, ["falseDataBlocks"] = d.DataFaults, ["unreliableReferenceMismatches"] = d.ReferenceFaults, ["shortReads"] = d.ShortReads, ["ioErrors"] = d.IoErrors,
        ["stalls"] = d.Stalls, ["slowestMilliseconds"] = Num(d.SlowestMs), ["maxTemperatureCelsius"] = d.MaxTempC, ["healthBefore"] = Health(d.Before), ["healthAfter"] = Health(d.After), ["latencies"] = Many(d.Latency, l => (JsonNode)Latency(l)), ["missing"] = List(d.Missing), ["limits"] = List(d.Limits),
    };

    static JsonObject Board(BoardSummary b) => new()
    {
        ["complete"] = b.Complete, ["simulated"] = b.Simulated, ["anomalyObserved"] = b.Anomaly, ["verdict"] = Str(b.Verdict), ["plannedSeconds"] = b.Planned, ["actualSeconds"] = Num(b.Actual), ["haltReason"] = Str(b.Halt),
        ["phases"] = Many(b.Phases, p => (JsonNode)new JsonObject
        {
            ["code"] = p.Key, ["label"] = p.Name, ["plannedSeconds"] = p.Planned, ["actualSeconds"] = Num(p.Actual), ["commonSeconds"] = Num(p.Overlap), ["state"] = State(p.State), ["note"] = Str(p.Detail), ["paths"] = List(p.Paths), ["startedAfterSeconds"] = Num(p.From), ["diskMegabytesPerSecond"] = Num(p.DiskRate), ["gpuMegabytesPerSecond"] = Num(p.GpuRate),
            ["diskLatency"] = p.DiskLatency == null ? null : Latency(p.DiskLatency), ["work"] = Many(p.Work, w => (JsonNode)new JsonObject { ["path"] = w.Path, ["startedAfterSeconds"] = Num(w.From), ["seconds"] = Num(w.Seconds), ["done"] = w.Done }),
        }),
        ["paths"] = Many(b.Paths, p => (JsonNode)new JsonObject { ["label"] = p.Name, ["state"] = p.State, ["note"] = Str(p.Detail) }), ["links"] = List(b.Links.Select(l => l.Text)), ["lostDevices"] = List(b.Lost), ["hypotheses"] = List(b.Hypotheses), ["inventory"] = List(b.Topology),
        ["abnormalExits"] = Many(b.Exits, x => (JsonNode)new JsonObject { ["path"] = x.Path, ["phase"] = x.Phase, ["atSeconds"] = Num(x.At), ["kind"] = x.Kind, ["exitCode"] = x.Code is { } c ? $"0x{(uint)c:X8}" : null, ["note"] = Str(x.Why) }), ["limits"] = List(b.Limits),
    };

    // ---- Preuves

    static JsonObject Proof(string id, string test, TestError e, Func<string, string> C)
    {
        var o = new JsonObject
        {
            ["id"] = id, ["testId"] = test, ["componentId"] = C(e.Key), ["kind"] = e.Fault != null ? "calculation" : e.Gpu != null ? e.Gpu.Kind == "référence" ? "gpu-reference" : "gpu" : e.Ram != null ? "memory" : e.Disk!.Kind switch { DiskFault.Data => "disk-data", DiskFault.Short => "disk-short-read", DiskFault.Io => "disk-io-error", DiskFault.Stall => "disk-stall", DiskFault.Removed => "disk-removed", _ => "disk-reference" },
            ["origin"] = Core.Proofs.Injected(e) ? "injected" : Core.Proofs.Doubtful(e) ? "unreliable-reference" : "observed", ["verifiedMismatch"] = Core.Proofs.Verified(e), ["label"] = e.Text, ["confirmation"] = Again(Core.Proofs.State(e)),
        };
        void Values(string expected, string obtained, string xor) { o["expected"] = Str(expected); o["obtained"] = Str(obtained); o["xor"] = Str(xor); }
        if (e.Fault is { } f)
        {
            (o["engine"], o["profile"], o["seed"], o["step"], o["atSeconds"]) = (Str(f.Engine), Str(f.Profile), Hex(f.Seed), Str(f.Phase), Num(f.At));
            Values(f.Expected, f.Obtained, f.Xor);
            // Un fil d'exécution n'est jamais donné pour un cœur : sans placement vérifié, le cœur reste inconnu.
            o["location"] = new JsonObject { ["coreVerified"] = f.Located, ["coreIndex"] = f.Located && f.Core >= 0 ? f.Core : null, ["label"] = Str(f.Where), ["processorGroup"] = f.Group, ["requestedLogicalProcessor"] = f.Logical, ["observedProcessorGroup"] = f.SeenGroup, ["observedLogicalProcessor"] = f.SeenLogical, ["partnerLogicalProcessor"] = Str(f.Partner) };
            o["calculation"] = new JsonObject { ["kernel"] = Str(f.Kernel), ["label"] = Str(f.Name), ["codePath"] = Str(f.Path), ["block"] = Int(f.Block), ["valueType"] = Str(f.Kind), ["position"] = Str(f.Place) };
            o["rereads"] = new JsonArray(Repeat("same-core", f.Same, null), Repeat("other-core", f.Witness, f.WitnessWhere));
        }
        else if (e.Gpu is { } g)
        {
            (o["profile"], o["seed"], o["step"], o["atSeconds"]) = (null, Hex(g.Seed), Str(g.Phase), Num(g.At));
            Values(g.Expected, g.Obtained, g.Xor);
            o["graphics"] = new JsonObject
            {
                ["operation"] = g.Kind switch { "mémoire" => "memory", "transfert" => "transfer", "copie" => "copy", "calcul" => "calculation", "référence" => "reference", _ => "other" }, ["kernel"] = Str(g.Kernel), ["options"] = Str(g.Options), ["driver"] = Str(g.Driver), ["pattern"] = Str(g.Pattern), ["pass"] = g.Pass, ["inverted"] = g.Inverted, ["direction"] = Str(g.Direction),
                ["block"] = Int(g.Block), ["globalSize"] = Int(g.Global), ["localSize"] = g.Local, ["bufferIndex"] = g.Buffer < 0 ? null : g.Buffer, ["offsetBytes"] = g.Offset < 0 ? null : Int(g.Offset), ["sizeBytes"] = Int(g.Size), ["mismatchedBits"] = g.Bits, ["mismatchesInBatch"] = Int(g.Count),
            };
        }
        else if (e.Ram is { } r)
        {
            (o["engine"], o["profile"], o["seed"], o["step"], o["atSeconds"]) = (Str(r.Engine), Str(r.Profile), Hex(r.Seed), Str(r.Phase), Num(r.At));
            Values(r.Expected, r.Obtained, r.Xor);
            o["location"] = new JsonObject { ["coreVerified"] = r.Located, ["coreIndex"] = r.Located && r.Core >= 0 ? r.Core : null, ["label"] = Str(r.Where), ["observedProcessorGroup"] = r.SeenGroup < 0 ? null : r.SeenGroup, ["observedLogicalProcessor"] = r.SeenLogical < 0 ? null : r.SeenLogical };
            o["memory"] = new JsonObject { ["pattern"] = Str(r.Motif), ["pass"] = r.Pass, ["descending"] = r.Down, ["inverted"] = r.Inverted, ["segment"] = r.Segment, ["logicalOffsetBytes"] = r.Word < 0 ? null : Int(r.Offset), ["mismatchedBits"] = r.Bits, ["vanishedBeforeDetail"] = r.Vanished, ["nature"] = Str(r.Nature), ["referenceValid"] = r.ReferenceValid };
            static JsonObject Seen(string by, Reread x, string? where) => new() { ["by"] = by, ["result"] = x switch { Reread.SameWrong => "same-wrong-value", Reread.Correct => "correct", Reread.OtherWrong => "other-wrong-value", _ => "not-attempted" }, ["label"] = null, ["where"] = Str(where) };
            o["rereads"] = new JsonArray(Seen("same-core", r.Same, null), Seen("other-core", r.Witness, r.WitnessWhere));
        }
        else if (e.Disk is { } d)
        {
            o["seed"] = Hex(d.Seed);
            if (d.Kind == DiskFault.Data || d.Kind == DiskFault.Reference) Values($"0x{d.Expected:X2}", $"0x{d.Read:X2}", $"0x{d.Xor:X2}");
            o["storage"] = new JsonObject
            {
                ["volume"] = Str(d.Target), ["pattern"] = Str(d.Pattern), ["block"] = Int(d.Block), ["offsetBytes"] = Int(d.Offset), ["requestedBytes"] = d.Requested, ["receivedBytes"] = d.Received, ["firstWrongByteOffset"] = d.ByteOffset < 0 ? null : Int(d.ByteOffset), ["wrongBytes"] = Int(d.BytesDiffering), ["wrongBits"] = Int(d.BitsDiffering),
                ["foundBlock"] = d.FoundBlock < 0 ? null : Int(d.FoundBlock), ["milliseconds"] = Num(d.Ms), ["note"] = Str(d.Note),
            };
            o["rereads"] = new JsonArray(new JsonObject { ["by"] = "same-disk", ["result"] = d.Reread.StartsWith("identique", StringComparison.Ordinal) ? "same-wrong-value" : d.Reread.StartsWith("correcte", StringComparison.Ordinal) ? "correct" : d.Reread.StartsWith("différente", StringComparison.Ordinal) ? "other-wrong-value" : d.Reread.StartsWith("impossible", StringComparison.Ordinal) ? "impossible" : "not-attempted", ["label"] = Str(d.Reread), ["where"] = null });
        }
        return o;
    }

    static JsonObject Repeat(string by, string text, string? where) => new() { ["by"] = by, ["result"] = text.StartsWith("échec", StringComparison.Ordinal) ? "same-wrong-value" : text.StartsWith("réussi", StringComparison.Ordinal) ? "correct" : text == CpuFault.NotTried || text == "" ? "not-attempted" : "other", ["label"] = Str(text), ["where"] = Str(where) };

    static JsonObject Plan(ReportSnapshot s, AppliedPlan p, Func<string, string> C) => new()
    {
        ["startedAtUtc"] = Utc(p.StartUtc), ["endedAtUtc"] = Utc(p.EndUtc), ["timeoutSeconds"] = Num(p.TimeoutSeconds), ["stopOnVerifiedError"] = p.StopOnVerified, ["diskTestWritesAllowed"] = p.DiskWrites, ["combinedLoadAllowed"] = p.CombinedLoad, ["ending"] = Code(p.Ending, p.EndingText),
        ["writeCaps"] = Many(p.WriteCaps, w => (JsonNode)new JsonObject { ["componentId"] = C(w.Key), ["bytes"] = Int(w.Bytes) }),
        ["steps"] = Many(p.Steps, x => (JsonNode)new JsonObject { ["rank"] = x.Rank, ["kind"] = x.Kind, ["profile"] = Str(x.Profile), ["title"] = x.Title, ["plannedSeconds"] = Num(x.Seconds), ["componentId"] = Str(x.Target == "" ? "" : C(x.Target)), ["testId"] = x.Run != null && s.Results.FirstOrDefault(r => r.Run == x.Run) is { } r ? s.Test(r) : null, ["notRunReason"] = Str(x.Why) }),
    };
}
