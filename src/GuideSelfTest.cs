// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Text.RegularExpressions;
using Saumon.Core;
using Saumon.Workers;
using Period = Saumon.Core.Period;

namespace Saumon;

/// Recette des guides : prochain essai proposé, comparaison de deux campagnes, barrettes, fiche de réception, disque à plateaux et relectures par phase.
public static class GuideSelfTest
{
    static readonly DateTime Now = DateTime.Now;

    internal static SystemInfo Machine()
    {
        var s = new SystemInfo { Cpu = "Processeur A", Ram = "2 × 16 Go Marque X à 6000 MT/s", Board = "Carte mère A", Bios = "1.0",
            GpuCards = [new() { Id = "abcde1", Name = "Carte graphique A", Driver = "100", Available = true }] };
        s.Disks.Add(new(0, "SSD A", "", 1_000_000_000_000, "C", @"C:\", 0, 0, null, "SECRET-SERIE-1") { Bus = 17, Media = "SSD" });
        return s;
    }

    static string Card => "gpu:abcde1";

    /// Essai fini, comme le moteur l'enregistre.
    internal static TestResult Done(SystemInfo sys, string id, double hours, TestStatus status = TestStatus.Ok, params TestError[] errors)
    {
        string key = Isolation.Pair(id) ? "power" : id;
        var r = new TestResult { Id = id, Key = key, Title = "Essai " + id, Profile = "8 min", Start = Now.AddHours(-hours), Seconds = 480, Planned = 480, Credit = status == TestStatus.Ok && key != "power" ? 480 : 0, Status = status, WindowsReadable = true, Errors = [.. errors],
            Machine = MachineContext.Of(sys, Now.AddHours(-hours)), Campaign = Now.AddHours(-hours) };
        if (key == "power") r.Load = new LoadSummary { Planned = 480, Elapsed = 480, Required = 384, Common = 460, Complete = status == TestStatus.Ok, Expected = ["abcde1"], Seen = ["abcde1"] };
        return r;
    }
    static TestError Wrong(string key) => key == "ram" ? new("ram", "écart") { Ram = new() { Located = true, Core = 3 } } : key == "cpu" ? new("cpu", "écart", 3) { Fault = new() { Core = 3 } } : new(key, "écart") { Gpu = new() };

    public static void Run(Action<string, bool> check)
    {
        void C(string name, bool ok) => check("Guides : " + name, ok);
        Isolate(C);
        Compare(C);
        Modules(C);
        Reception(C);
        Chronology(C);
        Storage(C);
    }

    static void Isolate(Action<string, bool> C)
    {
        var sys = Machine();
        IsolationPlan P(Symptom s, params TestResult[] r) => Isolation.For(s, Diagnosis.Build(sys, new(), [.. r]), r, sys, null, sys.Disks[0].Key);
        TestResult D(string id, double h, TestStatus st = TestStatus.Ok, params TestError[] e) => Done(sys, id, h, st, e);

        C("gel : le processeur seul d'abord, jamais la charge combinée", P(Symptom.Freeze).Next?.Id == "cpu");
        C("gel : essais séparés passés, puis processeur et carte ensemble", P(Symptom.Freeze, D("cpu", 5), D(Card, 4)).Next?.Id == TestDef.CpuGpu);
        C("gel : mémoire et carte seulement en dernier", P(Symptom.Freeze, D("cpu", 5), D(Card, 4), D(TestDef.CpuGpu, 3)).Next?.Id == TestDef.RamGpu);
        var both = P(Symptom.Freeze, D("cpu", 5), D(Card, 4), D(TestDef.CpuGpu, 3, TestStatus.Crashed, new TestError("power", "plantage")));
        C("défaut seulement ensemble : plusieurs pistes gardées, aucune pièce à remplacer, aucun essai de plus", both.Next == null && both.Conclusion.Contains("alimentation") && both.Conclusion.Contains("refroidissement") && both.Conclusion.Contains("Ne remplacez aucune pièce"));
        C("écart vérifié sur le processeur seul : aucune charge plus forte", P(Symptom.Freeze, D("cpu", 5, TestStatus.Errors, Wrong("cpu"))) is { Next: null } f && f.Conclusion.Contains("Aucune charge plus forte"));
        C("erreurs de mémoire : le contraste utile est le processeur seul", P(Symptom.RamErrors, D("ram", 5, TestStatus.Errors, Wrong("ram"), Wrong("ram"))) is { Next.Id: "cpu" } m && m.Conclusion.Contains("un seul cœur lecteur"));
        C("tout est passé : pas de promesse, intérêt de refaire expliqué", P(Symptom.SharedGpu, D("ram", 5), D(Card, 4), D(TestDef.RamGpu, 3)) is { Next: null } t && t.Conclusion.Contains("ne prouve pas"));
        var crash = D("cpu", 1, TestStatus.PcCrash);
        C("PC arrêté pendant un essai : ni le même essai, ni une charge combinée", P(Symptom.Reboot, crash) is { Next: { } n } c1 && n.Id != "cpu" && !Isolation.Pair(n.Id) && c1.Facts.Any(x => x.Contains("s'est arrêté")));
        C("PC arrêté pendant la charge combinée : elle n'est pas reproposée", P(Symptom.Reboot, D("cpu", 5), D(Card, 4), D("ram", 3), D(TestDef.CpuGpu, 1, TestStatus.PcCrash)).Next == null);
        var data = D(sys.Disks[0].Key, 2, TestStatus.Errors, new TestError(sys.Disks[0].Key, "donnée") { Kind = DiskFault.Data, Disk = new() { Kind = DiskFault.Data } });
        C("donnée de disque fausse : aucune charge pour aucun symptôme, sauvegarde d'abord", Enum.GetValues<Symptom>().All(s => P(s, data) is { Next: null } x && x.Conclusion.Contains("auvegard")));
        var other = Machine(); other.Ram = "2 × 8 Go Marque Y à 3200 MT/s";
        C("essai fait avec d'autres barrettes : il ne compte pas comme étape faite", Isolation.For(Symptom.RamErrors, Diagnosis.Build(sys, new(), []), [Done(other, "ram", 5)], sys).Next?.Id == "ram");
        C("essai incomplet : l'étape reste à faire, c'est dit", P(Symptom.RamErrors, D("ram", 5, TestStatus.Skipped)) is { Next.State: StepState.Partial } i && i.Why.Contains("pas allé au bout"));
        C("carte demandée absente : ses étapes sont retirées, aucune autre ne la remplace", Isolation.For(Symptom.Freeze, Diagnosis.Build(sys, new(), []), [], sys, "zzzzz") is { } z && z.Steps.All(x => x.Id is not ("gpu" or TestDef.CpuGpu or TestDef.RamGpu)) && z.Facts.Any(x => x.Contains("aucune autre")));

        // Les essais préparés.
        var prepared = new[] { "cpu", "ram", "gpu", TestDef.CpuGpu, TestDef.RamGpu, TestDef.CpuRam }.Select(id => Isolation.Prepare(sys, id)!).ToList();
        C("essais préparés : un seul test, même durée, même graine, aucune écriture", prepared.All(p => p.Tests is [{ Seconds: Isolation.Seconds } t] && t.Workers.All(w => w.Args.EndsWith($"seed={Isolation.Seed}", StringComparison.Ordinal) && w.Kind != "disk") && p.Facts.Any(x => x.Contains("aucun autre ne s'enchaîne"))));
        C("essais à deux : la carte nommée, et elle seule", prepared.Where(p => p.Tests[0].Workers.Any(w => w.Kind == "gpu")).All(p => TestRunner.Target(p.Tests[0]) == "abcde1"));
        var pair = prepared[3].Tests[0];
        var res = Done(sys, TestDef.CpuGpu, 0);
        TestRunner.Conclude(pair, res, [TestRunner.Outcome.Finished, TestRunner.Outcome.Finished], false, new(), Now);
        C("essai à deux réussi : aucune minute de charge combinée complète", res is { Status: TestStatus.Ok, Credit: 0 } && Diagnosis.Build(sys, new(), [res]).Components.First(x => x.Key == "power").Verdict != Verdict.Clean);
        var half = Done(sys, TestDef.CpuGpu, 0); half.Load!.Complete = false;
        TestRunner.Conclude(pair, half, [TestRunner.Outcome.Finished, TestRunner.Outcome.Finished], false, new(), Now);
        C("essai à deux sans recouvrement suffisant : non concluant", half.Status == TestStatus.Skipped);
    }

    static void Compare(Action<string, bool> C)
    {
        var sys = Machine();
        var fast = Machine(); fast.Ram = "2 × 16 Go Marque X à 4800 MT/s";
        var many = Machine(); many.Ram = fast.Ram; many.Bios = "2.0"; many.GpuCards![0].Driver = "200";
        Comparison Of(TestResult a, TestResult b) => Comparison.Of(new(a.Start, [a]), new(b.Start, [b]));
        var bad = Done(sys, "ram", 9, TestStatus.Errors, Wrong("ram"));
        C("comparaison : un seul changement, piste sérieuse sans réparation déclarée", Of(bad, Done(fast, "ram", 1)) is var one && one.Changed.Count == 1 && one.Conclusion.Contains("Un seul changement") && one.Conclusion.Contains("pas la preuve d'une réparation"));
        C("comparaison : plusieurs changements à la fois, aucun n'est désigné", Of(bad, Done(many, "ram", 1)) is var x && x.Changed.Count == 3 && x.Conclusion.Contains("impossible de dire lequel"));
        C("comparaison : rien n'a changé, le hasard reste possible", Of(bad, Done(sys, "ram", 1)).Conclusion.Contains("hasard"));
        var brief = Done(fast, "ram", 1); brief.Seconds = 60;
        C("comparaison : essai d'après plus court, dit", Of(bad, brief).Conclusion.Contains("plus court"));
        C("comparaison : aucun test commun, rien de conclu", Of(bad, Done(sys, "cpu", 1)).Conclusion.StartsWith("Rien de comparable"));
        var old = Done(sys, "ram", 9); old.Machine = null;
        C("comparaison : ancienne campagne, pièces dites inconnues", Of(old, Done(sys, "ram", 1)).Changed.Any(s => s.Contains("inconnues")));
        C("comparaison : aucune série dans les textes", string.Join(" ", Of(bad, Done(many, "ram", 1)) is var t ? [.. t.Same, .. t.Changed, .. t.Results] : Array.Empty<string>()) is var all && !all.Contains("SECRET"));
        C("campagnes : regroupées, consultations et simulations écartées", Comparison.Campaigns([bad, Done(sys, "ram", 1), Done(sys, "ram", 2, TestStatus.Inventory)]).Count == 2);
    }

    static void Modules(Action<string, bool> C)
    {
        const string A1 = ModuleTrial.A1, B1 = ModuleTrial.B1, A2 = ModuleTrial.A2, B2 = ModuleTrial.B2, Both = ModuleTrial.Both;
        (string Finding, string Next) T(params (string, bool)[] o) => ModuleTrial.Conclude(o.Select(x => new NoteEntry { Kind = NoteEntry.Module, Subject = x.Item1, Outcome = x.Item2 ? NoteEntry.Bad : NoteEntry.Good }));
        C("barrettes : l'erreur suit la barrette A", T((A1, true), (A2, true), (B1, false)).Finding.Contains("suivent la barrette A"));
        C("barrettes : l'erreur reste sur l'emplacement, quatre pistes gardées", T((A2, true), (B2, true), (A1, false)).Finding is var s && s.Contains("emplacement 2") && s.Contains("canal") && s.Contains("carte mère") && s.Contains("contrôleur"));
        C("barrettes : seulement à deux, configuration commune", T((Both, true), (A1, false), (B1, false)).Finding.Contains("configuration commune"));
        C("barrettes : observations contradictoires gardées, rien de départagé", T((A1, true), (A1, false), (B1, false)).Finding.Contains("contradictoires"));
        C("barrettes : pas assez d'essais, prochain essai proposé", T((Both, true), (A1, true)) is var n && n.Finding.Contains("ne départagent pas") && n.Next.Contains(B1));
        C("barrettes : tout en erreur, pas deux barrettes accusées", T((A1, true), (B1, true), (A2, true), (B2, true)).Finding.Contains("plus probables"));
        C("barrettes : aucune réparation déclarée, PC éteint et débranché", !T((A1, true), (A2, true), (B1, false)).Finding.Contains("réparé") && ModuleTrial.Safety.Contains("éteint") && ModuleTrial.Safety.Contains("débranchée"));
        // Toutes les combinaisons possibles : jamais d'exception, et jamais une barrette désignée sans contraste.
        string[] order = ModuleTrial.Order;
        C("barrettes : 243 combinaisons, aucune barrette désignée sans que l'autre soit passée", Enumerable.Range(0, 243).All(k =>
        {
            var o = order.Select((c, i) => (c, v: k / (int)Math.Pow(3, i) % 3)).Where(x => x.v > 0).Select(x => (x.c, x.v == 2)).ToArray();
            var f = T(o).Finding;
            return f != "" && (!f.Contains("suivent la barrette A") || o.Any(x => x.c is B1 or B2 && !x.Item2)) && (!f.Contains("suivent la barrette B") || o.Any(x => x.c is A1 or A2 && !x.Item2));
        }));
        string? saved = Environment.GetEnvironmentVariable("SAUMON_DATA");
        string dir = Path.Combine(Path.GetTempPath(), "saumon-carnet-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Environment.SetEnvironmentVariable("SAUMON_DATA", dir);
            Store.SaveNotes([new() { Kind = NoteEntry.External, Subject = "MemTest86", Outcome = NoteEntry.Good }]);
            C("test fait ailleurs : gardé, dit noté par vous, aucune minute", Store.LoadNotes() is [{ Subject: "MemTest86" } e] && ExternalTests.Line(e).Contains("Noté par vous") && ExternalTests.Line(e).Contains("aucune minute"));
        }
        finally { Environment.SetEnvironmentVariable("SAUMON_DATA", saved); if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    static void Reception(Action<string, bool> C)
    {
        var sys = Machine();
        ReceptionSheet S(List<NoteEntry> notes, params TestResult[] r) => ReceptionSheet.Of(sys, Diagnosis.Build(sys, new(), [.. r]), r, notes);
        var empty = S([]);
        C("fiche : rien testé, tout reste à vérifier", empty.Rows.All(r => r.Mark == "") && empty.Humans.All(r => r.Mark == "") && empty.Headline.Contains("restent à vérifier"));
        var cpu = Done(sys, "cpu", 2); var gpu = Done(sys, Card, 1);
        var s1 = S([new() { Kind = NoteEntry.Check, Subject = "Écran", Outcome = NoteEntry.Good }, new() { Kind = NoteEntry.Check, Subject = "Prises USB avant", Outcome = NoteEntry.Bad }], cpu, gpu);
        C("fiche : qui a constaté quoi", s1.Humans.First(r => r.Element == "Écran") is { By: ReceptionSheet.ByYou, Mark: "ok" } && s1.Humans.First(r => r.Element == "Prises USB avant").Mark == "bad" && s1.Humans.First(r => r.Element == "Wi-Fi").By == ReceptionSheet.ByNobody);
        C("fiche : carte graphique testée, rendu 3D dit non exercé", s1.Rows.First(r => r.Element.StartsWith("Carte graphique", StringComparison.Ordinal)).Conclusion.Contains("Rendu 3D non exercé"));
        var partial = RamSelfTest.Passed(90, Now.AddHours(-1)); partial.Machine = MachineContext.Of(sys); partial.Status = TestStatus.Skipped; partial.Credit = 0; partial.Ram!.Complete = false; partial.Ram.Memory.Allocated = 40L << 30; partial.Ram.Distinct = 40L << 30; partial.Ram.Full = 32L << 30;
        C("fiche : mémoire partielle, 32 Gio complets, 8 Gio partiels, aucune minute", S([], partial).Rows.First(r => r.Element.StartsWith("Mémoire", StringComparison.Ordinal)) is { Mark: "" } m && m.Work.Contains("40 Gio alloués") && m.Work.Contains("32 Gio comparés") && m.Work.Contains("8 Gio partiels") && m.Conclusion.Contains("aucune minute validée"));
        var faulty = S([], Done(sys, "cpu", 2, TestStatus.Errors, Wrong("cpu")));
        C("fiche : écart relevé, alerte avant toute charge", faulty.Alerts.Count > 0 && faulty.Headline.StartsWith("À traiter", StringComparison.Ordinal) && faulty.Rows.First(r => r.Element.StartsWith("Processeur", StringComparison.Ordinal)).Mark == "bad");
        string html = s1.Html() + faulty.Html();
        C("fiche : aucune série, aucun compte, ni note ni « sain »", !html.Contains("SECRET") && !html.Contains(Environment.UserName, StringComparison.OrdinalIgnoreCase) && !html.Contains(Environment.MachineName, StringComparison.OrdinalIgnoreCase) && !Regex.IsMatch(html, @"PC sain|\d+ ?/ ?100|certifié"));
        var levels = ReceptionSheet.Levels(sys);
        C("fiche : trois niveaux au temps réel, essais séparés, aucune écriture", levels.Count == 3 && levels.All(l => l.Tests.All(t => t.Id is not ("power" or "board") && !PlanText.Writes(t))) && levels[0].Tests.Sum(t => t.Seconds) < levels[2].Tests.Sum(t => t.Seconds));
        var swapped = Machine(); swapped.Bios = "2.0";
        C("fiche : changement depuis la dernière campagne", ReceptionSheet.Of(swapped, Diagnosis.Build(swapped, new(), [cpu]), [cpu], []).Changes is [var ch] && ch.StartsWith("BIOS", StringComparison.Ordinal));
    }

    /// D08 et D09 : chronologie stable, alerte indépendante gardée, fichiers inattendus.
    static void Chronology(Action<string, bool> C)
    {
        var sys = Machine();
        var crash = Done(sys, "cpu", 5, TestStatus.PcCrash);
        RawEvent[] raw = [new(Now.AddHours(-4.8), "Microsoft-Windows-Kernel-Power", 41, 1, [], new() { ["BugcheckCode"] = "0", ["PowerButtonTimestamp"] = "134416464194168074", ["SleepInProgress"] = "0" }, 1),
            new(Now.AddHours(-1), "Microsoft-Windows-WHEA-Logger", 47, 3, [], [], 2)];
        string Shape(IEnumerable<RawEvent> e, Period? p = null) { var d = Diagnosis.Build(sys, EventHistory.Classify(e, sys.Disks), [crash], [], null, p); return string.Join("|", d.Incidents.Select(i => $"{i.Start:O}:{IncidentText.What(i)}:{string.Join(",", IncidentText.Timeline(i))}")) + "#" + string.Join("|", d.Components.Select(c => $"{c.Key}={c.Verdict}")); }
        C("D08 : arrêt au bouton, événement 41 et alerte indépendante : même chronologie quel que soit l'ordre de lecture", Shape(raw) == Shape(raw.Reverse()));
        C("D08 : l'alerte indépendante reste une piste à part", Diagnosis.Build(sys, EventHistory.Classify(raw, sys.Disks), [crash]).Components.First(c => c.Key == "ram").Verdict == Verdict.Suspect);
        var file = Period.Empty.WithReset(Period.ToUtc(Now.AddMinutes(-10)), sys.Disks, "recette");
        var reset = Period.Resolve(file, PeriodState.Active, Period.ToUtc(Now));
        C("D08 : réinitialisation puis retour : la chronologie d'origine revient", Shape(raw, reset) != Shape(raw) && Shape(raw, Period.Empty) == Shape(raw));
        C("D09 : version inconnue et champs inconnus : relus sans crédit inventé", Store.Decode("""[{"Id":"ram","Key":"ram","Title":"Mémoire vive","Status":0,"Start":"2026-12-20T10:00:00+01:00","Seconds":5400,"Errors":[],"Notes":[],"Futur":{"x":1},"Ram":{"Format":"ram-99","Mode":"full"}}]""") is [{ Ram.Format: "ram-99" } r]
            && Diagnosis.Build(sys, new(), [r]).Components.First(c => c.Key == "ram").Verdict != Verdict.Clean);
    }

    static void Storage(Action<string, bool> C)
    {
        C("disque à plateaux : dit au processus de test", DiskProfile.Spin(new(0, "HDD", "", 1, "D", @"D:\", 0, 0, null, "H1") { Media = "HDD" }) == " media=hdd" && DiskProfile.Spin(Machine().Disks[0]) == "");
        DiskSummary Go(bool rotating, Func<bool>? paused = null)
        {
            var clock = new DiskSelfTest.Clock();
            return DiskEngine.Run(new DiskSelfTest.SimIo(clock), new DiskOptions { Target = @"T:\", Size = 32L << 20, Seconds = 60, Seed = 7, Budget = 1L << 30, Rotating = rotating, Depth = 4, Paused = paused }, clock, new DiskSelfTest.Sink());
        }
        double Scattered(DiskSummary s) => s.Latency.Where(l => l.Op != "lecture séquentielle" && l.Op != "écriture séquentielle").Sum(l => l.Count) / (double)Math.Max(1, s.Passes);
        var (hdd, ssd) = (Go(true), Go(false));
        C("disque à plateaux : test complet, au plus 32 accès dispersés par passe, limite dite", hdd.Complete && Scattered(hdd) <= 33 && Scattered(ssd) > 33 && hdd.Limits.Any(l => l.Contains("plateaux")));
        int asked = 0;
        var served = Go(false, () => ++asked % 40 == 0);
        C("relectures par phase : une mesure par reprise, sur le même fichier, au total exact", served.Rounds is { Count: > 1 } rounds && rounds.Sum(x => x.Bytes) == served.Latency.Where(l => l.Op == "lecture séquentielle").Sum(l => l.Bytes) && ssd.Rounds == null);
        BoardSummary B(int n) { var b = new BoardSummary { Phases = [.. Enumerable.Range(0, 3).Select(i => new BoardPhaseResult { Key = "p" + i, Name = "phase " + i, From = i * 10, Actual = 9, Paths = ["disk"], DiskRate = 100 })] }; TestRunner.BoardDiskCheck(b, new DiskSummary { Target = @"T:\", Written = 8, Rounds = [.. Enumerable.Range(0, n).Select(i => new LatencyStat { Count = 50, Bytes = 1L << 30, Seconds = 1, MedianMs = 2 + i, P95Ms = 3, MaxMs = 9 })] }, @"T:\"); return b; }
        C("vue comparative : même fichier avant, pendant, après, sans conclure à une donnée fausse", BoardText.SameFile(B(3)).Single() is var line && line.Contains("phase 0") && line.Contains("phase 2") && line.Contains("ne prouve pas une donnée fausse"));
        C("vue comparative : compte différent, aucune mesure attribuée", !BoardText.SameFile(B(2)).Any());
    }
}
