// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Text;
using Saumon.Core;

namespace Saumon;

/// Vérifie les règles de diagnostic sur des cas connus : « Saumon-TestHardware.exe --selftest ».
public static class SelfTest
{
    static readonly StreamWriter Out = new(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };

    public static int WriteReport(string path)
    {
        var sys = SystemInfo.Read();
        (sys.GpuCards, sys.GpuNote) = TestRunner.InventoryAsync().GetAwaiter().GetResult(); // même inventaire que l'application, dans un processus séparé
        var results = Store.LoadResults();
        Store.MigrateDiskKeys(results, sys.Disks);
        Store.MigrateWindowsErrors(results);
        // Même période et mêmes règles que l'application : rapport, ligne de commande et interface concordent.
        var (_, html, text) = Compose(sys, EventHistory.Read(DateTime.Now.AddDays(-60), sys.Disks, programs: true), results, Store.LoadRepairs(), Store.LoadPeriod(), missing: Store.ResultsNote);
        File.WriteAllText(path, html);
        Out.Write(text);
        return 0;
    }

    /// Diagnostic, page HTML et résumé texte de « --report », à partir de données fournies : la recette l'appelle avec des données synthétiques.
    public static (Diagnosis D, string Html, string Text) Compose(SystemInfo sys, EventHistory history, List<TestResult> results, Dictionary<string, DateTime> repairs, Period period, DateTime? at = null, string missing = "")
    {
        var d = Diagnosis.Build(sys, history, results, repairs, at, period);
        var t = new StringBuilder();
        if (missing != "") t.AppendLine("Rapport incomplet. " + missing);
        t.AppendLine(d.Headline);
        var top = Summary.Of(d, sys, results);
        if (top.First != "") t.AppendLine($"{top.Fact} {top.Detail} {top.First}");
        foreach (var a in top.Also) t.AppendLine("Aussi : " + a);
        t.AppendLine($"Exécution : {top.Execution}\nCouverture : {top.Coverage}\nPreuve : {top.Proof}\nPortée : {top.Scope}");
        if (d.ResetAt is { } reset) t.AppendLine($"Période active depuis le {reset:dd/MM/yyyy à HH:mm} ; {Diagnosis.Plural(d.Archived, "élément antérieur archivé", "éléments antérieurs archivés")}.");
        if (d.PeriodWarning != "") t.AppendLine(d.PeriodWarning);
        foreach (var i in d.Cascades)
        {
            t.AppendLine($"{IncidentText.Title(i)}, le {i.Start.ToLocalTime():dd/MM/yyyy à HH:mm} ({i.Attribution})");
            foreach (var l in IncidentText.Timeline(i)) t.AppendLine("   " + l);
            t.AppendLine("   Risque pour vos données : " + IncidentText.Risk(i));
            foreach (var l in IncidentText.Checks(i)) t.AppendLine("   À vérifier : " + l);
        }
        foreach (var c in d.Components)
        {
            t.AppendLine($"[{c.VerdictText}] {c.Title}");
            if (c.Cpu is { } cover) foreach (var l in cover.Lines().Prepend(cover.Headline)) t.AppendLine("   " + l);
            foreach (var e in c.Evidence) t.AppendLine($"   ({e.Weight}→{e.Effective}) {e.Display} {e.Relief}");
        }
        return (d, Report.Html(sys, d, results, missing: missing), Mask.Paths(t.ToString()));
    }

    public static int Run(string only = "")
    {
        int failed = 0;
        void Check(string name, bool ok) { Out.WriteLine($"{(ok ? "OK   " : "ÉCHEC")} {name}"); if (!ok) failed++; }
        // Chaque partie peut tourner seule ; sans nom, toutes s'enchaînent dans cet ordre.
        (string Name, Action Run)[] parts =
        [
            ("regles", () => Rules(Check)), ("programmes", () => ProgramSelfTest.Run(Check)), ("maintenant", () => SessionSelfTest.Run(Check)), ("periode", () => PeriodSelfTest.Run(Check)), ("incidents", () => IncidentSelfTest.Run(Check)),
            ("disque", () => DiskSelfTest.Run(Check, t => Out.WriteLine("NOTE  " + t))), ("campagnes", () => DiskSelfTest.RunCampaigns(Check, t => Out.WriteLine("NOTE  " + t))), ("carte-mere", () => BoardSelfTest.Run(Check)),
            ("processus", () => ProcessSelfTest.Run(Check, t => Out.WriteLine("NOTE  " + t))),
            ("demos", () => DemoSelfTest.Run(Check, t => Out.WriteLine("NOTE  " + t))), ("ram", () => RamSelfTest.Run(Check)), ("charge", () => LoadSelfTest.Run(Check)), ("preuves", () => ProofSelfTest.Run(Check)), ("identite", () => IdentitySelfTest.Run(Check)), ("durees", () => TimingSelfTest.Run(Check)), ("guides", () => GuideSelfTest.Run(Check)),
            ("reprise", () => RecoverySelfTest.Run(Check)), ("fenetre", () => WindowSelfTest.Run(Check)), ("parcours", () => WindowSelfTest.RunPaths(Check, t => Out.WriteLine("NOTE  " + t))),
            ("sauvegardes", () => WindowSelfTest.RunSaves(Check)), ("maj", () => UpdateSelfTest.Run(Check)), ("fenetre-maj", () => WindowSelfTest.RunUpdates(Check)),
            ("cpu", () => { CpuSelfTest.Run(Check); Out.WriteLine("\nExemple de restitution, sur une erreur simulée :\n" + CpuSelfTest.Example + "\n"); }), ("gpu", () => GpuSelfTest.Run(Check)),
        ];
        // Moitiés du groupe le plus long, pour les lancer en même temps ; elles ne s'ajoutent pas à la liste.
        if (only is "gpu-1" or "gpu-2") parts = [(only, () => GpuSelfTest.Run(Check, only[^1] - '0'))];
        if (only != "" && parts.All(p => p.Name != only)) { Out.WriteLine($"Partie inconnue : {only}. Parties : {string.Join(", ", parts.Select(p => p.Name))}."); return 3; }
        foreach (var p in parts) if (only == "" || p.Name == only) p.Run();
        Out.WriteLine(failed == 0 ? "Tout est bon." : $"{failed} échec(s).");
        return failed == 0 ? 0 : 1;
    }

    static void Rules(Action<string, bool> Check)
    {
        var now = DateTime.Now;
        List<DiskInfo> disks = [new(0, "A", "", 0, "C", @"C:\", 2, 0, null), new(1, "B", "", 0, "D", @"D:\", 3, 0, null)];
        RawEvent Ev(string p, int id, int level, params string[] v) => new(now, p, id, level, v, []);
        RawEvent Kp(string code, string button = "0", string sleep = "0") => new(now, "Microsoft-Windows-Kernel-Power", 41, 1, [],
            new() { ["BugcheckCode"] = code, ["PowerButtonTimestamp"] = button, ["SleepInProgress"] = sleep });
        RawEvent Bsod(string code, string a1 = "0x0000000000000000", string a2 = "0x0000000000000000") =>
            Ev("Microsoft-Windows-WER-SystemErrorReporting", 1001, 2, $"{code} ({a1}, {a2}, 0x0000000000000000, 0x0000000000000000)");
        Verdict V(string key, IEnumerable<RawEvent> e, params TestResult[] r) =>
            Diagnosis.Build(Blank(disks), EventHistory.Classify(e, disks), [.. r]).Components.FirstOrDefault(c => c.Key == key)?.Verdict ?? Verdict.Untested;

        Check("WHEA informatif ignoré", V("cpu", [Ev("Microsoft-Windows-WHEA-Logger", 3, 4)]) == Verdict.Untested);
        Check("WHEA 19 vise le processeur", V("cpu", [Ev("Microsoft-Windows-WHEA-Logger", 19, 3)]) == Verdict.Suspect);
        Check("WHEA 47 vise la mémoire", V("ram", [Ev("Microsoft-Windows-WHEA-Logger", 47, 3)]) == Verdict.Suspect);
        Check("RaidPort3 vise le disque 1", V("disk:1", [Ev("stornvme", 129, 3, @"\Device\RaidPort3")]) == Verdict.Suspect);
        Check("RaidPort3 épargne le disque 0", V("disk:0", [Ev("stornvme", 129, 3, @"\Device\RaidPort3")]) == Verdict.Untested);
        Check("Harddisk1 vise le disque 1", V("disk:1", [Ev("disk", 51, 3, @"\Device\Harddisk1\DR1")]) == Verdict.Suspect);
        Check("Disque retiré sans effet", V("disk:1", [Ev("disk", 51, 3, @"\Device\Harddisk7\DR9")]) == Verdict.Untested);
        // Révisé en 0.1.3 : un Kernel-Power 41 isolé ne suffit pas à conclure à une panne d'alimentation (Microsoft Learn). Répété, il reste une piste.
        Check("Arrêt brutal isolé : à surveiller, cause indéterminée (était : suspect)", V("power", [Kp("0")]) == Verdict.Watch);
        Check("Arrêts brutaux répétés (3 redémarrages) : piste alimentation, suspect", V("power", [Kp("0") with { Time = now.AddDays(-2) }, Kp("0") with { Time = now.AddDays(-1) }, Kp("0")]) == Verdict.Suspect);
        Check("Arrêt avec écran bleu non compté deux fois", V("power", [Kp("59")]) == Verdict.Untested);
        Check("Arrêt au bouton : à surveiller", V("power", [Kp("0", "134416464194168074")]) == Verdict.Watch);
        RawEvent[] varied = [Bsod("0x0000003d"), Bsod("0x00000050"), Bsod("0x0000000a")];
        Check("Écrans bleus variés : RAM et processeur", V("ram", varied) == Verdict.Suspect && V("cpu", varied) == Verdict.Suspect);
        RawEvent[] same = [Bsod("0x0000003b", "0x00000000c000001d", "0xfffff80242c3273e"), Bsod("0x0000003b", "0x00000000c000001d", "0xfffff806734e273e")];
        Check("Même endroit du code : piste logicielle", V("software", same) == Verdict.Suspect && V("ram", same) == Verdict.Untested);
        Check("Erreur en test : constatée", V("ram", [], new TestResult { Id = "ram", Key = "ram", Status = TestStatus.Errors, Errors = [new("ram", "x")] }) == Verdict.Faulty);
        // Réexaminé en 0.1.3 et maintenu : un seul composant était chargé, c'est une piste à vérifier (jamais « erreurs constatées » sans calcul faux vérifié).
        Check("Arrêt du PC en test : suspect", V("gpu", [], new TestResult { Id = "gpu", Key = "gpu", Status = TestStatus.PcCrash, Start = now }) == Verdict.Suspect);
        Check("Test réussi : aucune erreur", V("gpu", [], new TestResult { Id = "gpu", Key = "gpu", Status = TestStatus.Ok, Seconds = 60 }) == Verdict.Clean);
        Check("Test interrompu : pas blanchi", V("gpu", [], new TestResult { Id = "gpu", Key = "gpu", Status = TestStatus.Stopped }) == Verdict.Untested);
        // Historique : les tests réussis après un incident le lèvent, une rechute le ramène.
        // Mémoire (0.2.4) : une réussite ne compte que par son bilan ; ces essais en portent donc un vrai.
        TestResult Pass(string key, double minutes, double daysLater = 0.1) => key == "ram" && minutes is 1 or 12 or 90 ? RamSelfTest.Passed(minutes, now.AddDays(daysLater)) : new() { Id = key, Key = key, Status = TestStatus.Ok, Seconds = minutes * 60, Start = now.AddDays(daysLater) };
        TestResult Fail(string key) => new() { Id = key, Key = key, Status = TestStatus.Errors, Start = now, Errors = [new(key, "x")] };
        ComponentReport C(string key, IEnumerable<RawEvent> e, List<TestResult> r, Dictionary<string, DateTime>? rep = null, double atDay = 1) =>
            Diagnosis.Build(Blank(disks), EventHistory.Classify(e, disks), r, rep, now.AddDays(atDay)).Components.FirstOrDefault(c => c.Key == key) ?? new() { Key = key, Title = "" };
        RawEvent[] whea = [Ev("Microsoft-Windows-WHEA-Logger", 47, 3)];
        Check("Test rapide : soupçon maintenu", C("ram", whea, [Pass("ram", 1)]).Verdict == Verdict.Suspect);
        Check("Test standard : soupçon atténué", C("ram", whea, [Pass("ram", 12)]).Verdict == Verdict.Watch);
        Check("Test approfondi : sain", C("ram", whea, [Pass("ram", 90)]) is { Verdict: Verdict.Clean, Proven: true });
        // Révisé en 0.2.4 : deux passages au contenu inconnu ne remplacent pas un passage approfondi mené au bout (était : sain).
        Check("Tests cumulés de la mémoire : atténué, pas levé (était : sain)", C("ram", whea, [Pass("ram", 45), Pass("ram", 45, 0.2)]).Verdict == Verdict.Watch);
        Check("Réussite antérieure à l'incident : sans effet", C("ram", whea, [Pass("ram", 90, -1)]).Verdict == Verdict.Suspect);
        Check("Réussite d'un autre composant : sans effet", C("ram", whea, [Pass("cpu", 90)]).Verdict == Verdict.Suspect);
        Check("Erreur en test puis succès longs : à surveiller", C("ram", [], [Fail("ram"), Pass("ram", 90)]).Verdict == Verdict.Watch);
        Check("Erreur en test puis succès court : toujours en faute", C("ram", [], [Fail("ram"), Pass("ram", 1)]).Verdict == Verdict.Faulty);
        Check("Rechute après succès : en faute", C("ram", [], [Pass("ram", 90, -1), Fail("ram")]).Verdict == Verdict.Faulty);
        Check("Réparation : ardoise effacée", C("ram", whea, [Fail("ram")], new() { ["ram"] = now.AddHours(1) }).Verdict == Verdict.Untested);
        Check("Incident après réparation : suspect", C("ram", whea, [], new() { ["ram"] = now.AddHours(-1) }).Verdict == Verdict.Suspect);
        Check("Sans récidive depuis 40 jours : à surveiller", C("ram", whea, [], null, 40).Verdict == Verdict.Watch);
        Check("RAM et processeur innocentés : piste du pilote", C("software", varied, [Pass("ram", 90), Pass("cpu", 60)]).Verdict == Verdict.Suspect);
        Check("RAM seule innocentée : processeur encore suspect", C("cpu", varied, [Pass("ram", 90)]).Verdict == Verdict.Suspect && C("software", varied, [Pass("ram", 90)]).Evidence.Count == 0);
        List<DiskInfo> sick = [disks[0] with { Health = 2 }];
        Check("Santé du disque mauvaise : un test réussi ne l'efface pas", Diagnosis.Build(Blank(sick), new(), [Pass("disk:0", 60)]).Components.First(c => c.Key == "disk:0").Verdict == Verdict.Suspect);
        List<TestResult> old = [Fail("disk:1")];
        Store.MigrateDiskKeys(old, [disks[1] with { Serial = "S" }]);
        // Révisé en 0.1.4 : un numéro Windows peut être réutilisé par un autre disque. Sans identité vérifiée, l'ancien historique reste à part (était : repris).
        Check("Anciens résultats de disque : rien de transféré sur le seul numéro Windows (était : repris)", old[0].Key == "disk:1" && old[0].Errors[0].Key == "disk:1");
        // Régressions de la 0.1.1 (écrites avant correction).
        Check("Régression : un passage de zéro seconde ne blanchit pas", V("gpu", [], new TestResult { Id = "gpu", Key = "gpu", Status = TestStatus.Ok, Seconds = 0, Credit = 0 }) == Verdict.Untested);
        var bare = new TestResult();
        Check("Régression : GPU, sortie 0 sans résumé refusée", TestRunner.Assess("gpu", "gpu", 0, false, false, true, 0, "", bare) != TestRunner.Outcome.Finished);
    }

    static SystemInfo Blank(List<DiskInfo> disks) => new() { Disks = disks };
}
