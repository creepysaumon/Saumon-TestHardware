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
        TestResult Pass(double minutes) => new() { Id = "cpu", Key = "cpu", Status = TestStatus.Ok, Seconds = minutes * 60, Start = now.AddHours(-3) };
        Check("Programmes : longs tests réussis depuis : soupçon levé pour ce composant seulement", V(D(five, null, Pass(60)), "cpu") == Verdict.Clean && V(D(five, null, Pass(60)), "ram") == Verdict.Suspect);
        Check("Programmes : session « Maintenant » : les anciens plantages ne comptent pas", EventHistory.Classify(five, []).After(now.AddDays(-4)).Faults.Count == 2);
        var (_, html, text) = SelfTest.Compose(new SystemInfo(), EventHistory.Classify([.. five, Crash("<b>.exe", "x.dll", "5", 2, folder: @"..\Users\prenom")], []), [], [], Period.Empty, now);
        Check("Programmes : rapport sans chemin ni nom d'utilisateur, noms protégés", html.Contains("a.exe") && text.Contains("a.exe") && !html.Contains("prenom") && !text.Contains("prenom") && !html.Contains("<b>.exe"));
    }
}
