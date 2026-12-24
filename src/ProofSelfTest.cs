// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Net;
using Saumon.Core;

namespace Saumon;

/// Recette de la lecture des preuves : blocages, confirmation, références douteuses, simulations, et même réponse sur tous les écrans.
public static class ProofSelfTest
{
    static readonly DiskInfo Disk = new(1, "SSD", "", 1_000_000_000_000, "D", @"D:\", 4, 0, null, "S1") { Bus = 17 };

    public static void Run(Action<string, bool> check)
    {
        void C(string name, bool ok) => check("Preuves : " + name, ok);
        var sys = new SystemInfo { GpuCards = [new() { Id = "abcde1", Name = "Carte test", Available = true }] };
        sys.Disks.Add(Disk);
        string gpu = sys.GpuCards[0].Key;
        var now = DateTime.Now.AddHours(-1);
        TestResult R(string id, TestStatus status, params TestError[] errors) => new() { Id = id, Key = id, Title = "Essai " + id, Status = status, Start = now, Seconds = 100, Planned = 100, Credit = 0, Errors = [.. errors], WindowsReadable = true };
        Diagnosis D(params TestResult[] r) => Diagnosis.Build(sys, new(), [.. r]);
        ComponentReport Of(Diagnosis d, string key) => d.Components.First(c => c.Key == key);

        // D01 : blocages.
        TestResult Froze(string kind, string key, bool started, bool stalled)
        {
            var r = R(key, TestStatus.Crashed);
            TestRunner.Assess(kind, key, -1, true, false, false, 0, "étape", r, stalled: stalled, started: started);
            return r;
        }
        var disk = Froze("disk", Disk.Key, true, true);
        C("D01 : disque bloqué, la carte graphique et son pilote ne sont pas cités", disk.Errors.Single().Text.Contains("disque") && !disk.Errors[0].Text.Contains("graphique") && !string.Concat(D(disk).Components.Where(c => c.Key != Disk.Key).SelectMany(c => c.Evidence).Select(e => e.Text)).Contains("ne répond plus"));
        C("D01 : carte bloquée après du travail, son chemin est nommé", Froze("gpu", gpu, true, true).Errors.Single() is { Kind: TestRunner.Stuck } g1 && g1.Text.Contains("carte graphique"));
        C("D01 : blocage au démarrage, cause inconnue et rien de vérifié", Froze("gpu", gpu, false, true).Errors.Single() is { Kind: TestRunner.NeverStarted } g2 && g2.Text.Contains("Cause inconnue"));
        C("D01 : durée dépassée, ni blocage ni panne annoncés", Froze("cpu", "cpu", true, false).Errors.Single() is { Kind: TestRunner.TooLong });
        C("D01 : un blocage seul ne met jamais un composant en faute", new[] { ("disk", Disk.Key), ("gpu", gpu), ("cpu", "cpu"), ("ram", "ram") }.All(k => Of(D(Froze(k.Item1, k.Item2, false, true)), k.Item2).Verdict < Verdict.Faulty));

        // D02 : mots employés selon ce qui a été refait.
        TestError Cpu(string same, string witness) => new("cpu", "écart", 1) { Fault = new() { Core = 1, Same = same, Witness = witness } };
        string Solid(TestError e) => string.Join(" ", Of(D(R("cpu", TestStatus.Errors, e)), "cpu").Evidence.Select(x => x.Solidity));
        C("D02 : écart unique, second calcul correct, jamais dit reproduit", Solid(Cpu("réussi 3 fois", "réussi 3 fois")) == Proofs.Once);
        C("D02 : rejeu non tenté, dit tel quel", Solid(Cpu("", "")) == Proofs.Untried);
        C("D02 : retrouvé sur le même cœur, reproduit", Solid(Cpu("échec reproduit 3 fois sur 3", "réussi 3 fois")) == Correlation.Reproduced);
        C("D02 : retrouvé par un autre cœur, confirmation indépendante", Solid(Cpu("échec reproduit 3 fois sur 3", "échec reproduit 3 fois sur 3")) == Proofs.Independent);
        C("D02 : une carte graphique n'est jamais dite reproduite pendant l'essai", Proofs.State(new(gpu, "") { Gpu = new() { Count = 500 } }) == Confirmation.NotTried);
        C("D02 : ancien enregistrement sans détail, état inconnu", Proofs.State(new("cpu", "écart")) == Confirmation.Unknown);
        foreach (var (reread, want) in ((string, Confirmation)[])[("identique : même donnée fausse", Confirmation.Confirmed), ("non faite : arrêt demandé", Confirmation.NotTried), ("impossible : fichier fermé", Confirmation.NotTried), ("correcte cette fois", Confirmation.Negative)])
            C($"D02 : seconde lecture « {reread} »", Proofs.State(new(Disk.Key, "") { Disk = new() { Kind = DiskFault.Data, Reread = reread } }) == want);

        // D03 : référence douteuse, injection, donnée authentique.
        TestError Data(string origin, string reread = "identique : même donnée fausse") => new(Disk.Key, "donnée") { Kind = DiskFault.Data, Disk = new() { Kind = DiskFault.Data, Origin = origin, Reread = reread } };
        var mixed = D(R("disk1", TestStatus.Errors, Data(DiskFault.Reference)), R("disk2", TestStatus.Errors, Data(CpuFault.Injection)), R("disk3", TestStatus.Errors, Data(CpuFault.Divergence)));
        C("D03 : seule la donnée authentique compte, une fois", mixed.FalseData == 1 && mixed.FalseComparisons == 0 && Of(mixed, Disk.Key).Verdict == Verdict.Faulty);
        C("D03 : la même protection des écritures s'applique", DiskSafety.HistoryBlock([R(Disk.Key, TestStatus.Errors, Data(CpuFault.Divergence))], Disk.Key, null) != null && DiskSafety.HistoryBlock([R(Disk.Key, TestStatus.Errors, Data(CpuFault.Injection))], Disk.Key, null) == null);
        TestError[] fake = [new("cpu", "") { Fault = new() { Origin = CpuFault.Injection } }, new(gpu, "") { Gpu = new() { Origin = CpuFault.Injection, Count = 9 } }, Data(CpuFault.Injection), new("ram", "") { Ram = new() { Origin = CpuFault.Injection } }];
        C("D03 : simulations et références douteuses n'atteignent ni l'état des pièces, ni l'arrêt de sécurité", fake.All(e => D(R(e.Key, TestStatus.Errors, e)) is { FalseComparisons: 0, FalseData: 0 } x && x.Components.All(c => c.Verdict < Verdict.Watch) && TestRunner.SafetyStop(new() { Status = TestStatus.Ok, Errors = [e] }, []) == null));

        // Plusieurs preuves dans un même essai : aucune ne disparaît.
        var board = R("platform", TestStatus.Errors, new("cpu", "écart", 2) { Fault = new() { Core = 2 } }, new(gpu, "écart") { Gpu = new() { Count = 4 } }, Data(CpuFault.Divergence), new("ram", "écart") { Ram = new() { Located = false, Core = -1 } });
        var many = D(board);
        var proofs = many.Incidents.SelectMany(i => i.Members).Where(m => m.Proof).ToList();
        C("quatre composants en écart dans un essai : quatre preuves, chacune sous sa cible", proofs.Select(p => p.Target).Order().SequenceEqual(new[] { "cpu", gpu, Disk.Key, "ram" }.Order()));
        C("calculs faux et données fausses comptés à part", many.FalseComparisons == 6 && many.FalseData == 1);
        var lone = D(R(Disk.Key, TestStatus.Errors, Data(CpuFault.Divergence)));
        var li = lone.Incidents.Single();
        C("donnée de disque fausse : une preuve, jamais « aucun écart vérifié »", li.HasProof && !string.Join(" ", IncidentText.Known(li, "")).Contains("Aucun calcul faux"));
        string advice = string.Join(" ", IncidentText.Checks(li));
        C("donnée de disque fausse : sauvegarde d'abord, bouton qui existe, pas de « Refaire ce calcul »", advice.Contains("sauvegarde") && advice.Contains("Refaire ce motif") && !advice.Contains("Refaire ce calcul"));
        var ramOnly = D(R("ram", TestStatus.Errors, new TestError("ram", "écart") { Ram = new() })).Incidents.Single();
        C("écart de mémoire : aucun bouton de rejeu promis", !string.Join(" ", IncidentText.Checks(ramOnly)).Contains("bouton"));

        // Propriétés : retirer une preuve de couverture n'améliore jamais rien ; changer les mots ne change aucun verdict.
        var full = RamSelfTest.Passed(90, now);
        Action<RamSummary>[] cuts = [s => s.Slots.Clear(), s => s.Slots.RemoveAt(0), s => s.Slots[^1] = s.Slots[^1] with { Done = 0 }, s => s.Distinct = 0, s => s.Full = 0, s => s.Compared = 0, s => s.Readers.Clear(), s => s.Engine = "", s => s.Format = "ram-99", s => s.Memory.Allocated = 0, s => s.Retained = 0, s => s.WalkPositions = 0];
        double Gained(Action<RamSummary>? cut)
        {
            var r = RamSelfTest.Passed(90, now);
            cut?.Invoke(r.Ram!);
            var t = new TestDef("ram", "ram", "", "", 5400, [("ram", "")]);
            (r.Status, r.Credit) = (TestStatus.Ok, null);
            TestRunner.Conclude(t, r, [TestRunner.Assess("ram", "ram", 0, false, false, true, 0, "", r, seconds: 5400)], false, new(), now.AddSeconds(5400));
            return r.Credit ?? 0;
        }
        double whole = Gained(null);
        C("propriété : retirer une preuve de couverture ne donne jamais plus de durée", whole > 0 && cuts.All(c => Gained(c) <= whole) && cuts.Where(c => c != cuts[6]).All(c => Gained(c) == 0));
        TestResult Worded(string words) { var r = R("cpu", TestStatus.Errors, new TestError("cpu", words, 1) { Fault = new() { Core = 1 } }); r.Title = words; r.Notes = [words]; r.LastStep = words; return r; }
        string Verdicts(string words) { var d = D(Worded(words)); return string.Join("|", d.Components.Select(c => $"{c.Key}={c.Verdict}")) + d.FalseComparisons; }
        C("propriété : la traduction ou la formulation ne change aucun verdict", new[] { "mismatch", "reproduit 3 fois sur 3", "aucune erreur", "s'est figé", "" }.Select(Verdicts).Distinct().Count() == 1);

        // Coût : 200 résultats de chaque sorte restent un petit fichier, et le suivi de la charge ne garde rien par instant.
        var json = new System.Text.Json.JsonSerializerOptions { WriteIndented = true, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
        long Size(TestResult r) => System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(r, json).Length;
        var plain = RamSelfTest.Passed(90, now); plain.Ram = null; plain.Credit = null;
        full.Machine = MachineContext.Of(sys, now);
        long before = Size(plain), after = Size(full);
        C($"taille : un essai de mémoire passe de {before / 1024.0:0.0} à {after / 1024.0:0.0} Kio, 200 essais tiennent en {after * 200 / 1048576.0:0.0} Mio", after < 32 << 10);
        var meter = new LoadMeter();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        long kept = GC.GetTotalMemory(true);
        for (int i = 0; i < 300_000; i++) meter.See(i % 3 == 0 ? "cpu" : i % 3 == 1 ? "gpu" : "ram", i / 3 + 1, i / 30.0);
        double micro = watch.Elapsed.TotalMilliseconds * 1000 / 300_000;
        kept = GC.GetTotalMemory(true) - kept;
        C($"coût du suivi : {micro:0.00} µs par signe de vie, {Math.Max(0, kept) / 1024} Kio gardés après 300 000 signes", micro < 50 && kept < 256 << 10 && meter.Common(["cpu", "gpu", "ram"]) > 9000);

        // Démonstrations : même moteur que l'application, aucune réussite tirée d'un essai incomplet ou d'une ancienne pièce.
        ComponentReport Demo(string page, string key)
        {
            var c = DemoReports.Cases(DateTime.Now).Single(x => x.Name.StartsWith(page, StringComparison.Ordinal));
            return Diagnosis.Build(c.Sys, EventHistory.Classify(c.Raw, c.Sys.Disks), c.Results, [], c.At, c.Period).Components.First(x => x.Key == key || x.Key.EndsWith(key, StringComparison.Ordinal));
        }
        C("démonstrations 10 et 12 : mémoire et charge incomplètes, rien de validé", Demo("10-", "ram").Verdict == Verdict.Untested && Demo("12-", "power").Verdict == Verdict.Untested);
        C("démonstration 11 : écart de mémoire établi", Demo("11-", "ram").Verdict == Verdict.Faulty);
        C("démonstration 13 : le disque neuf n'hérite ni de la réussite ni de l'erreur", Demo("13-", "DEMO-NEUF") is { Verdict: Verdict.Untested, Evidence.Count: 0 });
        var sheet = DemoReports.Reception(DateTime.Now).Html();
        C("démonstration 14 : aucun numéro de série, aucune note, aucun « PC sain »", !sheet.Contains("DEMO-") && !sheet.Contains("PC sain") && !System.Text.RegularExpressions.Regex.IsMatch(sheet, @"\d+ ?/ ?(20|100)\b"));

        // U01 : même degré de preuve partout.
        foreach (var (name, e, want) in ((string, TestError, string)[])[("retrouvé", Cpu("échec reproduit 3 fois sur 3", "réussi 3 fois"), Correlation.Reproduced), ("unique", Cpu("réussi 3 fois", "réussi 3 fois"), Proofs.Once), ("non rejoué", Cpu("", ""), Proofs.Untried)])
        {
            var r = R("cpu", TestStatus.Errors, e);
            var dg = D(r);
            string html = WebUtility.HtmlDecode(Report.Html(sys, dg, [r]));
            C($"U01 : écart {name}, même degré de preuve dans la fiche, l'incident et le rapport", Of(dg, "cpu").Evidence.Single(x => x.Weight >= 10).Solidity == want && dg.Incidents.Single().Attribution == want && html.Contains(want, StringComparison.OrdinalIgnoreCase) && (want == Correlation.Reproduced || !html.Contains(Correlation.Reproduced, StringComparison.OrdinalIgnoreCase)));
        }
    }
}
