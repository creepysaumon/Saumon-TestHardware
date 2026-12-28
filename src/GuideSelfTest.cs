// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Text.RegularExpressions;
using Saumon.Core;
using Saumon.Workers;
using Period = Saumon.Core.Period;

namespace Saumon;

/// Recette des guides : prochain essai proposé, comparaison de deux campagnes, barrettes, fiche de réception, disque à plateaux et relectures par phase.
public static partial class GuideSelfTest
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
        ReceptionLoad(C);
        ReceptionPassive(C);
        ReceptionHistory(C);
        Together(C);
        Credited(C);
        Weighing(C);
        Texts(C);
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
        C("PC arrêté pendant un essai : ni le même essai, ni une charge combinée", P(Symptom.Reboot, crash) is { Next: { } n } c1 && n.Id != "cpu" && !Isolation.Pair(n.Id) && c1.Facts.Any(x => x.Contains("a été coupé, puis Windows a redémarré")));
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
        // Révisé : « piste sérieuse » promettait trop. Un changement isolé, entre deux essais comparables, reste une piste à confirmer.
        C("comparaison : un seul changement, piste à confirmer sans réparation déclarée", Of(bad, Done(fast, "ram", 1)) is var one && one.Changed.Count == 1 && one.Conclusion.Contains("Un seul changement") && one.Conclusion.Contains("piste à confirmer") && one.Conclusion.Contains("pas la preuve d'une réparation"));
        C("comparaison : plusieurs changements à la fois, aucun n'est désigné", Of(bad, Done(many, "ram", 1)) is var x && x.Changed.Count == 3 && x.Conclusion.Contains("impossible de dire lequel"));
        C("comparaison : rien n'a changé, le hasard reste possible", Of(bad, Done(sys, "ram", 1)).Conclusion.Contains("hasard"));
        var brief = Done(fast, "ram", 1); brief.Seconds = 60;
        C("comparaison : essai d'après plus court, dit", Of(bad, brief).Conclusion.Contains("plus court"));
        C("comparaison : aucun test commun, rien de conclu", Of(bad, Done(sys, "cpu", 1)).Conclusion.StartsWith("Rien de comparable"));
        var old = Done(sys, "ram", 9); old.Machine = null;
        C("comparaison : ancienne campagne, pièces dites inconnues", Of(old, Done(sys, "ram", 1)) is { Changed.Count: 0 } blind && blind.Unknown.Any(s => s.Contains("inconnues"))); // révisé : une information absente n'est pas un changement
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

    static ReceptionSheet Sheet(SystemInfo sys, Period? period, Dictionary<string, DateTime>? repairs, params TestResult[] r) => ReceptionSheet.Of(sys, Diagnosis.Build(sys, new(), [.. r], repairs, null, period), r, []);
    static ReceptionRow Line(ReceptionSheet s, string element) => s.Rows.First(r => r.Element.StartsWith(element, StringComparison.Ordinal));
    /// La même ligne, lue dans la page enregistrée.
    internal static string Line(string html, string element) => Regex.Matches(html, "<tr><td>.*?</tr>").Select(m => System.Net.WebUtility.HtmlDecode(m.Value)).First(t => t.StartsWith("<tr><td>" + element, StringComparison.Ordinal));
    internal static LoadMeter Late(double from = 215) => LoadSelfTest.Meter(("cpu", 0, 360), ("ram", 0, 360), ("gpu", from, 360));
    /// Un texte de disque ou de mémoire n'a rien à faire sur la ligne de la charge.
    static bool Foreign(string t) => t.Contains("Gio") || t.Contains("alloués") || t.Contains("comparés") || t.Contains("ichier d'essai");

    /// La charge combinée garde les bilans de ses participants : la fiche doit parler du temps commun, jamais des Gio de la mémoire.
    static void ReceptionLoad(Action<string, bool> C)
    {
        const string Power = "Alimentation";
        var sys = Machine();
        string T(double s) => LoadText.Time(s);
        var late = LoadSelfTest.Recorded(sys, Now.AddHours(-1), Late());
        C("charge partie tard : résultat de même forme qu'un vrai, 145 s communes sur 288 exigées, non concluant, aucun crédit", late is { Status: TestStatus.Skipped, Credit: 0, Planned: 360, Seconds: 360, Cpu.Mode: "all", Ram.Mode: "load", Gpus: [{ Mode: "burn" }], Load: { Elapsed: 360, Common: 145, Required: 288, Complete: false } });
        bool Told(string t) => t.Contains(T(late.Load!.Elapsed)) && t.Contains(T(late.Load.Common)) && t.Contains(T(late.Load.Required)) && !Foreign(t) && late.Load.Names.All(t.Contains);
        var s = Sheet(sys, null, null, late);
        var row = Line(s, Power);
        C($"charge avec bilan de mémoire auxiliaire : « {row.Work}. {row.Conclusion} »", Told(row.Work + row.Conclusion));
        C("même ligne dans la page HTML", Told(Line(s.Html(), Power)));
        C("charge incomplète : pas de coche, l'application l'a constaté, aucune pièce désignée", row is { Mark: "", By: ReceptionSheet.ByApp } && row.Conclusion.Contains("incomplète") && row.Conclusion.Contains("reste à vérifier") && row.Conclusion.Contains("aucune pièce") && s.Alerts.Count == 0 && s.Rows.All(r => r.Mark != "bad"));
        C("la mémoire n'a pas été testée seule : sa ligne le dit toujours", Line(s, "Mémoire").Work.Contains("Aucun test"));
        string? saved = Environment.GetEnvironmentVariable("SAUMON_DATA");
        string dir = Path.Combine(Path.GetTempPath(), "saumon-fiche-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Environment.SetEnvironmentVariable("SAUMON_DATA", dir);
            C("après enregistrement et relecture : même ligne, bilan de mémoire toujours là", Store.SaveResults([late]) == null && Store.LoadResults() is [{ Ram.Mode: "load", Load.Common: 145 } back] && Line(Sheet(sys, null, null, back), Power) == row);
        }
        finally { Environment.SetEnvironmentVariable("SAUMON_DATA", saved); if (Directory.Exists(dir)) Directory.Delete(dir, true); }

        C("minimum inclusif : 287 s non, 288 et 289 s oui, la fiche suit la décision", new[] { (287d, false), (288, true), (289, true) }.All(x =>
        {
            var r = LoadSelfTest.Recorded(sys, Now.AddHours(-1), Late(360 - x.Item1));
            var l = Line(Sheet(sys, null, null, r), Power);
            return r.Load!.Complete == x.Item2 && r.Status == (x.Item2 ? TestStatus.Ok : TestStatus.Skipped) && l.Mark == (x.Item2 ? "ok" : "") && l.Conclusion.Contains("incomplète") != x.Item2 && l.Work.Contains(T(x.Item1));
        }));
        var full = LoadSelfTest.Recorded(sys, Now.AddHours(-2), Late(45));
        var done = Line(Sheet(sys, null, null, full), Power);
        C($"charge validée : « {done.Work}. {done.Conclusion} »", done.Mark == "ok" && done.Work.Contains("5 min 15 s") && done.Work.Contains("Sur 6 min") && !done.Conclusion.Contains("6 min validées") && !Foreign(done.Work + done.Conclusion));
        var cut = LoadSelfTest.Recorded(sys, Now.AddHours(-1), LoadSelfTest.Meter(("cpu", 0, 100), ("ram", 0, 100), ("gpu", 10, 100)), 100, true);
        C("arrêt demandé : durée écoulée et durée du profil distinctes, arrêt dit", cut.Status == TestStatus.Stopped && Line(Sheet(sys, null, null, cut), Power) is { Mark: "" } c && c.Work.Contains(T(100)) && c.Work.Contains(T(360)) && c.Work.Contains(T(90)) && c.Conclusion.Contains("interrompu"));

        // Bilan principal absent ou inconnu : rien n'est déduit du reste.
        TestResult Blind(Action<TestResult> change) { var r = LoadSelfTest.Recorded(sys, Now.AddHours(-1), Late(0)); change(r); return r; }
        C("bilan commun absent ou de version inconnue : travail commun inconnu, aucune durée ni mémoire à sa place", new[] { Blind(r => r.Load = null), Blind(r => r.Load!.Format = "load-9"), Blind(r => { r.Load = null; r.Machine = null; }) }.All(r =>
            Line(Sheet(sys, null, null, r), Power) is { Mark: "" } l && l.Work.Contains("inconnu") && !Foreign(l.Work + l.Conclusion) && !(l.Work + l.Conclusion).Contains("ensemble pendant") && !l.Conclusion.Contains("validées")));

        // Cartes : aucune, ou plusieurs l'une après l'autre.
        var bare = Machine(); bare.GpuCards = [];
        var two = Machine(); two.GpuCards!.Add(new() { Id = "abcde2", Name = "Carte graphique B", Driver = "100", Available = true });
        C("sans carte graphique : dit, et elle n'est pas citée parmi les participants", Line(Sheet(bare, null, null, LoadSelfTest.Recorded(bare, Now.AddHours(-1), LoadSelfTest.Meter(("cpu", 0, 360), ("ram", 0, 360)))), Power) is { Mark: "ok" } b && b.Work.Contains("le processeur et la mémoire ont") && b.Work.Contains("ucune carte graphique"));
        C("deux cartes : l'une après l'autre, le temps commun ne vaut pas pour chacune", Line(Sheet(two, null, null, LoadSelfTest.Recorded(two, Now.AddHours(-1), Late(0))), Power).Work.Contains("l'une après l'autre"));

        // Ce qui n'est pas une charge complète ne la remplace pas.
        var pair = Done(sys, TestDef.CpuRam, 0.5);
        C("charge complète puis comparaison à deux : la charge complète reste décrite", Line(Sheet(sys, null, null, full, pair), Power) == done && Line(Sheet(sys, null, null, pair), Power).Work.Contains("Aucun test"));
        var sim = LoadSelfTest.Recorded(sys, Now.AddHours(-1), Late(0)); sim.Load!.Simulated = true;
        C("charge simulée : jamais dans la fiche", Proofs.Simulated(sim) && Line(Sheet(sys, null, null, sim), Power) is { By: ReceptionSheet.ByNobody, Mark: "" });
        var wrong = LoadSelfTest.Recorded(sys, Now.AddHours(-1), Late()); wrong.Errors = [Wrong("cpu")]; wrong.Status = TestStatus.Errors;
        var w = Sheet(sys, null, null, wrong);
        C("écart vérifié pendant une charge incomplète : première précaution, preuve du processeur et temps commun visibles, aucune autre pièce accusée", w.Alerts.Count > 0 && w.Headline.StartsWith("À traiter", StringComparison.Ordinal) && Line(w, "Processeur").Mark == "bad" && w.Rows.Where(r => r.Mark == "bad").All(r => !r.Element.StartsWith("Mémoire", StringComparison.Ordinal) && !r.Element.StartsWith("Carte graphique", StringComparison.Ordinal))
            && Line(w, Power).Work.Contains(T(145)) && !Line(w, Power).Conclusion.Contains("aucune pièce"));
    }

    /// Consultation sans charge : la carte mère n'est pas un disque.
    static void ReceptionPassive(Action<string, bool> C)
    {
        const string Board = "Carte mère";
        var sys = Machine();
        var ssd = sys.Disks[0];
        TestResult Look(SystemInfo on, bool board, double hours, bool known = true) => new()
        {
            Id = board ? "board" : ssd.Key, Key = board ? "platform" : ssd.Key, Title = "Consultation", Status = TestStatus.Inventory, Credit = 0, Start = Now.AddHours(-hours), Seconds = 1, Machine = known ? MachineContext.Of(on, Now.AddHours(-hours)) : null,
            Board = board ? new BoardSummary { Profile = "analyse passive", Topology = ["…"], Paths = [new("Processeur, mémoire, carte graphique, SSD", "non exercés")], Limits = ["arbre des périphériques illisible"] } : null,
            Disk = board ? null : new DiskSummary { Target = @"C:\", Mode = "state", End = "consultation" },
        };
        var both = Sheet(sys, null, null, Look(sys, true, 2), Look(sys, false, 1));
        var (b, d) = (Line(both, Board), Line(both, "Disque"));
        C($"carte mère consultée : « {b.Work}. {b.Conclusion} »", b is { Mark: "", By: ReceptionSheet.ByApp } && b.Work.Contains("Inventaire") && b.Work.Contains("interconnexions") && b.Conclusion.Contains("Aucun chemin") && b.Conclusion.Contains("illisible") && !Regex.IsMatch(b.Work + b.Conclusion, "fichier|disque|ntégrité", RegexOptions.IgnoreCase));
        C($"disque consulté : « {d.Work}. {d.Conclusion} »", d is { Mark: "", By: ReceptionSheet.ByApp } && d.Work.Contains("État du disque") && d.Work.Contains("Aucun fichier de test écrit") && d.Conclusion.Contains("non testée") && !d.Work.Contains("carte mère"));
        C("mêmes lignes dans la page HTML", Line(both.Html(), Board).Contains(b.Conclusion) && Line(both.Html(), "Disque").Contains(d.Work));
        var other = Machine(); other.Board = "Carte mère B";
        C("consultation d'une autre carte mère : ne vaut pas pour celle d'aujourd'hui, et c'est dit", Line(Sheet(sys, null, null, Look(other, true, 2)), Board) is { By: ReceptionSheet.ByNobody, Mark: "" } o && !o.Work.Contains("Inventaire") && o.Conclusion.Contains("différente"));
        C("ancienne consultation sans relevé des pièces : ce qui manque est dit", Line(Sheet(sys, null, null, Look(sys, true, 2, false)), Board).Conclusion.Contains("non relevées"));
        var loose = Machine(); loose.Boot = Period.ToUtc(Now.AddHours(-1)); loose.Disks[0] = loose.Disks[0] with { Serial = "" };
        var before = Machine(); before.Boot = Period.ToUtc(Now.AddDays(-9)); before.Disks[0] = loose.Disks[0];
        var vague = Look(before, false, 24); (vague.Id, vague.Key) = (loose.Disks[0].Key, loose.Disks[0].Key);
        C("disque sans numéro de série consulté avant un redémarrage : non attribué", !loose.Disks[0].Stable && Line(Sheet(loose, null, null, vague), "Disque") is { By: ReceptionSheet.ByNobody } v && v.Conclusion.Contains("numéro de série"));
        C("consultation antérieure à une réparation ou à la réinitialisation : plus retenue", new[] { Sheet(sys, null, new() { ["platform"] = Now.AddHours(-1), [ssd.Key] = Now.AddHours(-1) }, Look(sys, true, 3), Look(sys, false, 2)), Sheet(sys, Reset(sys, 1), null, Look(sys, true, 3), Look(sys, false, 2)) }
            .All(s => Line(s, "Disque").By == ReceptionSheet.ByNobody && s.Rows.All(r => !r.Work.Contains("Inventaire"))));
        C("carte mère testée puis consultée : l'essai reste décrit", Line(Sheet(sys, null, null, Run(sys), Look(sys, true, 1)), Board).Work.Contains(BoardSummary.Partial));
        static TestResult Run(SystemInfo sys) => new() { Id = "board", Key = "platform", Title = "Parcours", Status = TestStatus.Ok, Credit = 0, Start = Now.AddHours(-3), Seconds = 120, Planned = 120, Machine = MachineContext.Of(sys), Board = new BoardSummary { Verdict = BoardSummary.Partial, Paths = [new("Processeur et mémoire", "exercé")] } };
    }

    static Period Reset(SystemInfo sys, double hours) => Period.Resolve(Period.Empty.WithReset(Period.ToUtc(Now.AddHours(-hours)), sys.Disks, "recette"), PeriodState.Active, Period.ToUtc(Now));

    /// La coche décrit l'essai affiché, pas un succès plus ancien ni une autre pièce.
    static void ReceptionHistory(Action<string, bool> C)
    {
        var sys = Machine();
        TestResult Cpu(double hours, TestStatus st = TestStatus.Ok, SystemInfo? on = null) { var r = Done(on ?? sys, "cpu", hours, st); r.Cpu = new() { Complete = st == TestStatus.Ok, Mode = "full", Credit = r.Credit ?? 0, Planned = 480, Elapsed = 480 }; return r; }
        ReceptionRow P(params TestResult[] r) => Line(Sheet(sys, null, null, r), "Processeur");
        var ok = P(Cpu(5));
        C("essai réussi : coche et minutes validées", ok is { Mark: "ok" } && ok.Conclusion.Contains("8 min validées"));
        foreach (var st in new[] { TestStatus.Stopped, TestStatus.Skipped })
        {
            TestResult[] r = [Cpu(5), Cpu(1, st)];
            var d = Diagnosis.Build(sys, new(), [.. r]);
            var now = P(r);
            C($"réussi puis « {Report.StatusText(st)} » : verdict toujours favorable, mais pas de coche sur l'essai incomplet, et le succès reste cité", d.Components.First(c => c.Key == "cpu") is { Verdict: Verdict.Clean, Passed.Count: 1 } && now.Mark == "" && now.Conclusion.Contains("aucune minute validée") && now.Conclusion.Contains("réussi"));
            int Open(params TestResult[] x) => int.Parse(Regex.Match(Sheet(sys, null, null, x).Headline, @"(\d+) points? reste").Groups[1].Value);
            C("le nombre de points à vérifier suit la coche", Open(r) == Open(Cpu(5)) + 1);
        }
        var back = P(Cpu(5, TestStatus.Stopped), Cpu(1));
        C("interrompu puis réussi : coche, l'essai interrompu reste cité", back.Mark == "ok" && back.Conclusion.Contains("8 min validées") && back.Conclusion.Contains("interrompu"));
        var load = LoadSelfTest.Recorded(sys, Now.AddHours(-3), Late(0)); var weak = LoadSelfTest.Recorded(sys, Now.AddHours(-1), Late());
        C("charge validée puis charge incomplète : pas de coche, le succès reste cité", Line(Sheet(sys, null, null, load, weak), "Alimentation") is { Mark: "" } l && l.Work.Contains("2 min 25 s") && l.Conclusion.Contains("réussi") && Line(Sheet(sys, null, null, weak, LoadSelfTest.Recorded(sys, Now.AddMinutes(-20), Late(0))), "Alimentation").Mark == "ok");
        C("ordre du fichier sans effet : le plus récent est décrit", P(Cpu(1, TestStatus.Stopped), Cpu(5)).Mark == "");

        // Réparation, réinitialisation, remplacement.
        C("succès antérieur à une réparation : ne réapparaît pas", Line(Sheet(sys, null, new() { ["cpu"] = Now.AddHours(-3) }, Cpu(5)), "Processeur") is { By: ReceptionSheet.ByNobody, Mark: "" } && Line(Sheet(sys, null, new() { ["cpu"] = Now.AddHours(-3) }, Cpu(5), Cpu(1, TestStatus.Stopped)), "Processeur") is { Mark: "" } rep && !rep.Conclusion.Contains("réussi"));
        C("réinitialisation puis annulation : retiré, puis identique à l'origine", Line(Sheet(sys, Reset(sys, 3), null, Cpu(5)), "Processeur").By == ReceptionSheet.ByNobody && Line(Sheet(sys, Period.Empty, null, Cpu(5)), "Processeur") == ok);
        var old = Machine(); old.Cpu = "Processeur B";
        var swapped = P(Cpu(5, on: old));
        C("processeur remplacé : aucun succès transféré, l'ancien essai est expliqué", swapped is { By: ReceptionSheet.ByNobody, Mark: "" } && swapped.Conclusion.Contains("processeur différent"));
        var tuned = Machine(); tuned.Ram = "2 × 16 Go Marque X à 4800 MT/s";
        var set = Done(tuned, "ram", 5, TestStatus.Stopped); set.Ram = RamSelfTest.Passed(8, set.Start).Ram;
        C("réglages de mémoire changés : l'ancien essai ne vaut plus, sans parler d'une réussite qui n'a pas eu lieu", Line(Sheet(sys, null, null, set), "Mémoire") is { By: ReceptionSheet.ByNobody, Mark: "" } t && t.Conclusion.Contains("réglages de la mémoire changés") && !t.Conclusion.Contains("réussite"));
        C("processeur ou carte graphique remplacés : la charge combinée ne vaut plus pour ce PC", new[] { old, new Func<SystemInfo>(() => { var g = Machine(); g.GpuCards = [new() { Id = "fffff9", Name = "Autre carte", Available = true }]; return g; })() }.All(on => Line(Sheet(sys, null, null, LoadSelfTest.Recorded(on, Now.AddHours(-2), Late(0))), "Alimentation") is { By: ReceptionSheet.ByNobody, Mark: "" } p && p.Conclusion.Contains("différent")));
        var gone = Done(sys, "gpu:zzzzz9", 2); gone.Gpus = [new() { Target = new() { Id = "zzzzz9", Name = "Carte retirée" }, Mode = "full", Complete = true }];
        C("carte graphique retirée : pas de coche pour une carte absente", Line(Sheet(sys, null, null, gone), "Carte graphique · Carte retirée").Mark == "");
        var legacy = Cpu(5); legacy.Machine = null;
        C("essai d'une ancienne version, sans relevé des pièces : décrit, limite dite, pas de coche", P(legacy) is { Mark: "", By: ReceptionSheet.ByApp } g && g.Conclusion.Contains("non relevées"));
        var ram = Done(sys, "ram", 2); ram.Ram = null;
        C("mémoire sans bilan : la zone vérifiée est dite inconnue, pas de coche", Line(Sheet(sys, null, null, ram), "Mémoire") is { Mark: "" } m && m.Work.Contains("sans bilan"));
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
