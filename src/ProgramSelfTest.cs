// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using Saumon.Core;

namespace Saumon;

/// Plantages d'autres programmes (journal Application) : quand ils orientent vers le processeur ou la mémoire, et quand ils n'orientent vers rien.
public static class ProgramSelfTest
{
    public static void Run(Action<string, bool> Check)
    {
        var now = new DateTime(2026, 12, 23, 12, 0, 0);
        long record = 0;
        RawEvent Crash(string app, string module, string offset, double daysAgo, string code = "c0000005", string? folder = null) => new(now.AddDays(-daysAgo), "Application Error", 1000, 2,
            [app, "1.0", "0", module, "1.0", "0", code, offset, "0x1", "0x1", $@"C:\Program Files\{folder ?? app}\{app}", module, "id"], [], ++record);
        RawEvent Blue(string code, double daysAgo) => new(now.AddDays(-daysAgo), "Microsoft-Windows-WER-SystemErrorReporting", 1001, 2,
            [$"{code} (0x0000000000000000, 0x0000000000000000, 0x0000000000000000, 0x0000000000000000)"], [], ++record);
        Diagnosis D(IEnumerable<RawEvent> e, Dictionary<string, DateTime>? repairs = null, params TestResult[] r) =>
            Diagnosis.Build(new SystemInfo(), EventHistory.Classify(e, []), [.. r], repairs, now);
        static Verdict V(Diagnosis d, string key) => d.Components.FirstOrDefault(c => c.Key == key)?.Verdict ?? Verdict.Untested;
        bool Quiet(params RawEvent[] e) => D(e) is var d && V(d, "cpu") == Verdict.Untested && V(d, "ram") == Verdict.Untested;

        RawEvent[] three = [Crash("a.exe", "ntdll.dll", "10", 1), Crash("b.exe", "unknown", "1", 3), Crash("c.exe", "coreclr.dll", "20", 6)];
        RawEvent[] five = [.. three, Crash("d.exe", "ucrtbase.dll", "30", 8), Crash("e.exe", "e.exe", "40", 9)];
        Check("Programmes : trois sans rapport, endroits variés : processeur et mémoire à surveiller, pas suspects", V(D(three), "cpu") == Verdict.Watch && V(D(three), "ram") == Verdict.Watch);
        Check("Programmes : cinq sans rapport : processeur et mémoire suspects", V(D(five), "cpu") == Verdict.Suspect && V(D(five), "ram") == Verdict.Suspect);
        Check("Programmes : trois sans rapport et écrans bleus variés : suspects", V(D([.. three, Blue("0x0000003d", 2), Blue("0x0000000a", 4)]), "cpu") == Verdict.Suspect);
        Check("Programmes : jamais « erreurs constatées », et la mémoire reste citée à côté du processeur", D(five).Components.All(c => c.Verdict != Verdict.Faulty)
            && D(five).Components.First(c => c.Key == "cpu").Evidence.Any(e => e.Text.Contains("mémoire") && e.Solidity == "Piste à vérifier"));
        Check("Programmes : un ou deux programmes ne disent rien", Quiet(three[0], three[1]) && Quiet([.. Enumerable.Range(0, 9).Select(i => Crash("jeu.exe", "jeu.exe", $"{i:x}00", i))]));
        Check("Programmes : même éditeur, plusieurs exécutables : un seul programme", Quiet([.. Enumerable.Range(0, 6).Select(i => Crash($"vpn{i}.exe", $"vpn{i}.exe", $"{i:x}1", i, folder: "VPN"))]));
        Check("Programmes : même endroit d'un même module, bug logiciel : rien contre le matériel", Quiet([.. Enumerable.Range(0, 6).Select(i => Crash($"p{i}.exe", "coreclr.dll", "1d4560", i))]));
        var overlay = D([.. Enumerable.Range(0, 6).Select(i => Crash($"p{i}.exe", "surcouche.dll", $"{i:x}7", i))]);
        Check("Programmes : même module étranger dans plusieurs programmes : piste logicielle, matériel épargné", V(overlay, "cpu") == Verdict.Untested && overlay.Components.Any(c => c.Key == "software" && c.Evidence.Any(e => e.Text.Contains("surcouche.dll"))));
        Check("Programmes : arrêt volontaire (c0000409) et exception ordinaire ignorés", Quiet([.. Enumerable.Range(0, 6).Select(i => Crash($"p{i}.exe", $"m{i}.dll", $"{i}", i, i % 2 == 0 ? "c0000409" : "e0434352"))]));
        Check("Programmes : l'application elle-même ne compte pas", Quiet(three[0], three[1], Crash("Saumon-TestHardware.exe", "ntdll.dll", "99", 2)));
        Check("Programmes : étalés sur plus de 30 jours, rien n'est rapproché", Quiet(Crash("a.exe", "ntdll.dll", "10", 1), Crash("b.exe", "unknown", "1", 25), Crash("c.exe", "coreclr.dll", "20", 50)));
        Check("Programmes : plantages d'avant la réparation ignorés", V(D(five, new() { ["cpu"] = now.AddHours(-1) }), "cpu") == Verdict.Untested && V(D(five, new() { ["cpu"] = now.AddHours(-1) }), "ram") == Verdict.Suspect);
        // Plantages de l'application elle-même, vus par Windows et par la trace de l'essai : jamais un troisième programme, ni pour le matériel, ni pour un module partagé.
        TestResult own = new() { Id = "board", Key = "platform", Title = "Carte mère", Status = TestStatus.AppCrash, Start = now.AddDays(-2), Seconds = 84, LastStep = "Carte graphique" };
        TestResult lost = new() { Id = "gpu", Key = "gpu:x", Title = "Carte graphique", Status = TestStatus.Crashed, Start = now.AddDays(-2), Seconds = 5 };
        RawEvent Mine(string module, string offset, double ago) => Crash("Saumon-TestHardware.exe", module, offset, ago);
        foreach (var (what, e, r) in new (string, RawEvent[], TestResult[])[] { ("la fenêtre", [Mine("Saumon-TestHardware.exe", "40d81c", 2)], [own]), ("un processus de test", [Mine("ntdll.dll", "77", 2)], [lost]), ("les deux", [Mine("coreclr.dll", "40d81c", 2), Mine("ntdll.dll", "77", 2.1)], [own, lost]) })
        {
            var d = D([three[0], three[1], .. e], null, r);
            Check($"Programmes : deux programmes tiers et un plantage de Saumon ({what}) : toujours deux", V(d, "cpu") == Verdict.Untested && V(d, "ram") == Verdict.Untested && d.Components.All(c => c.Evidence.All(x => !x.Text.Contains("programmes sans rapport"))));
        }
        var shared = D([Crash("a.exe", "surcouche.dll", "17", 1), Crash("b.exe", "surcouche.dll", "27", 3), Mine("surcouche.dll", "37", 2)], null, own);
        Check("régression : Programmes : module étranger dans deux programmes tiers et dans Saumon : pas trois programmes", shared.Components.All(c => c.Evidence.All(x => !x.Text.Contains("surcouche.dll"))));
        Check("Programmes : témoin, trois vrais programmes tiers en plus de Saumon : toujours signalés", V(D([.. three, Mine("ntdll.dll", "77", 2)], null, own), "cpu") == Verdict.Watch
            && D([.. Enumerable.Range(0, 3).Select(i => Crash($"p{i}.exe", "surcouche.dll", $"{i:x}7", i)), Mine("surcouche.dll", "37", 2)]).Components.Any(c => c.Key == "software" && c.Evidence.Any(x => x.Text.Contains("3 programmes"))));

        // Un événement archivé ne change plus rien au verdict actif, même au même endroit qu'un plantage récent.
        string Active(Diagnosis d) => string.Join("|", d.Components.Select(c => $"{c.Key}:{c.Verdict}:{string.Join(";", c.Evidence.Select(x => x.Text))}"));
        Diagnosis Since(IEnumerable<RawEvent> e, double days) => Diagnosis.Build(new SystemInfo(), EventHistory.Classify(e, []), [], null, now,
            Period.Resolve(new PeriodFile { Resets = [new ResetEntry { Id = "r", At = Period.ToUtc(now.AddDays(-days)) }] }, PeriodState.Active, Period.ToUtc(now)));
        RawEvent twin = Crash("vieux.exe", "ntdll.dll", "10", 9), foreign = Crash("vieux.exe", "x.dll", "3", 9);
        Check("régression : Programmes : même endroit avant la réinitialisation : verdict actif identique, et l'ancien reste compté comme archivé",
            V(Since(three, 8), "cpu") == Verdict.Watch && Active(Since(three, 8)) == Active(Since([.. three, twin], 8)) && Since([.. three, twin], 8).Archived == 1);
        RawEvent[] own3 = [three[0], three[1], Crash("c.exe", "x.dll", "20", 6)];
        Check("régression : Programmes : même module étranger avant la réinitialisation : verdict actif identique", V(Since(own3, 8), "ram") == Verdict.Watch && Active(Since(own3, 8)) == Active(Since([.. own3, foreign], 8)));
        var fixedCpu = D([.. three, twin], new() { ["cpu"] = now.AddDays(-8) });
        Check("régression : Programmes : processeur seul réparé : son verdict ignore l'ancien plantage, la mémoire en tient encore compte", V(fixedCpu, "cpu") == Verdict.Watch && V(fixedCpu, "ram") == Verdict.Untested && V(D(three, new() { ["cpu"] = now.AddDays(-8) }), "ram") == Verdict.Watch);
        Check("régression : Programmes : même endroit plus de 30 jours avant : sans influence", Active(D(three)) == Active(D([.. three, Crash("vieux.exe", "ntdll.dll", "10", 45)])));
        Check("Programmes : même endroit revenu dans les 30 jours, avant ou après : toujours un défaut logiciel", Quiet([.. three, Crash("vieux.exe", "ntdll.dll", "10", 20)]) && Quiet([.. three, Crash("neuf.exe", "coreclr.dll", "20", 0.5)]));

        TestResult Pass(double minutes) => new() { Id = "cpu", Key = "cpu", Status = TestStatus.Ok, Seconds = minutes * 60, Start = now.AddHours(-3) };
        Check("Programmes : longs tests réussis depuis : soupçon levé pour ce composant seulement", V(D(five, null, Pass(60)), "cpu") == Verdict.Clean && V(D(five, null, Pass(60)), "ram") == Verdict.Suspect);
        Check("Programmes : session « Maintenant » : les anciens plantages ne comptent pas", EventHistory.Classify(five, []).After(now.AddDays(-4)).Faults.Count == 2);
        var (_, html, text) = SelfTest.Compose(new SystemInfo(), EventHistory.Classify([.. five, Crash("<b>.exe", "x.dll", "5", 2, folder: @"..\Users\prenom")], []), [], [], Period.Empty, now);
        Check("Programmes : rapport sans chemin ni nom d'utilisateur, noms protégés", html.Contains("a.exe") && text.Contains("a.exe") && !html.Contains("prenom") && !text.Contains("prenom") && !html.Contains("<b>.exe"));
    }
}
