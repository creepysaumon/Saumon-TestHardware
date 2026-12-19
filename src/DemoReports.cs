// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using Saumon.Core;

namespace Saumon;

/// Rapports de démonstration sur données fictives : « Saumon-TestHardware.exe --demo dossier ».
/// Rien n'est lu ni écrit dans les données de l'utilisateur ; le journal de Windows n'est pas lu.
public static class DemoReports
{
    static readonly DateTime T0 = new(2026, 11, 3, 20, 15, 0, DateTimeKind.Local);
    static readonly StreamWriter Out = new(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false)) { AutoFlush = true };

    public static int Write(string dir)
    {
        Directory.CreateDirectory(dir);
        var sys = Machine();
        long rec = 41000;
        RawEvent Ev(DateTime t, string p, int id, int level, params string[] v) => new(t, p, id, level, v, [], ++rec);
        RawEvent Kp(DateTime t, string code) => new(t, "Microsoft-Windows-Kernel-Power", 41, 1, [], new() { ["BugcheckCode"] = code, ["PowerButtonTimestamp"] = "0", ["SleepInProgress"] = "0" }, ++rec);
        RawEvent Bsod(DateTime t, string code) => Ev(t, "Microsoft-Windows-WER-SystemErrorReporting", 1001, 2, $"{code} (0x0000000000000000, 0x0000000000000000, 0x0000000000000000, 0x0000000000000000)");
        var at = T0.AddDays(2);
        void Page(string name, string label, IEnumerable<RawEvent> raw, List<TestResult> results, Period period, DateTime now)
        {
            var h = EventHistory.Classify(raw, sys.Disks);
            h.Since = now.AddDays(-60);
            var d = Diagnosis.Build(sys, h, results, [], now, period);
            File.WriteAllText(Path.Combine(dir, name), Report.Html(sys, d, results, label));
            Out.WriteLine($"{name} : {d.Headline}");
        }

        // 1. Avant et après réinitialisation : mêmes données, une page avant, une page après.
        RawEvent[] old = [Ev(T0.AddDays(-9), "Microsoft-Windows-WHEA-Logger", 47, 3), Bsod(T0.AddDays(-8), "0x0000001a"), Ev(T0.AddDays(-8), "Display", 4101, 3), Bsod(T0.AddDays(-2), "0x0000009f")];
        var pass = new TestResult { Id = "cpu", Key = "cpu", Title = "Processeur", Profile = "Standard · 12 min", Status = TestStatus.Ok, Start = T0.AddDays(-5), Seconds = 720, Planned = 720, Credit = 720 };
        var reset = Period.Resolve(Period.Empty.WithReset(Period.ToUtc(T0), sys.Disks, "demo"), PeriodState.Active, Period.ToUtc(at));
        Page("1a-avant-reinitialisation.html", "Avant la réinitialisation des alertes matérielles.", old, [pass], Period.Empty, at);
        Page("1b-apres-reinitialisation.html", "Après la réinitialisation : anciens incidents archivés, alerte logicielle autonome et état du disque toujours visibles.", old, [pass], reset, at);

        // 2. Effets en cascade : arrêt du PC pendant le test graphique, redémarrage et écran bleu du même redémarrage ; puis un contrôleur de stockage.
        var crash = new TestResult { Id = "gpu", Key = "gpu", Title = "Carte graphique", Profile = "Standard · 8 min", Status = TestStatus.PcCrash, Start = T0, Seconds = 271, LastStep = "Calcul vérifié soutenu", Credit = 0, Boot = T0.AddMinutes(9) };
        RawEvent[] cascade = [Kp(T0.AddMinutes(9), "59"), Bsod(T0.AddMinutes(10), "0x0000003b"), Ev(T0.AddMinutes(10), "Microsoft-Windows-WER-SystemErrorReporting", 1019, 2, "dxgkrnl.sys"),
            Ev(T0.AddHours(5), "stornvme", 129, 3, @"\Device\RaidPort1"), Ev(T0.AddHours(5).AddSeconds(15), "disk", 153, 3, @"\Device\Harddisk1\DR1"), Ev(T0.AddHours(5).AddSeconds(30), "Ntfs", 140, 3, "D:")];
        Page("2-effets-en-cascade.html", "Effets en cascade : plusieurs observations, deux incidents, aucune panne comptée deux fois.", cascade, [crash], Period.Empty, at);

        // 3. Double panne possible : écart vérifié du processeur et alerte critique NVMe indépendante.
        var cpu = new TestResult
        {
            Id = "cpu", Key = "cpu", Title = "Processeur", Profile = "Standard · 12 min", Status = TestStatus.Errors, Start = T0, Seconds = 720, Planned = 720, Credit = 0,
            Errors = [new("cpu", "Cœur 5 (P) : entiers 64 bits, attendu 2CE354E216967B81, obtenu 2CE354E216947B81", 5)],
        };
        var worn = new SystemInfo { Disks = [sys.Disks[0], sys.Disks[1] with { Nvme = new Native.NvmeHealth(4, 48, 3, 10, 41, 12, 0, 9000) }] };
        worn.Cpu = sys.Cpu; worn.Board = sys.Board; worn.Bios = sys.Bios; worn.Ram = sys.Ram; worn.Windows = sys.Windows;
        var h3 = EventHistory.Classify([], worn.Disks);
        h3.Since = at.AddDays(-60);
        var d3 = Diagnosis.Build(worn, h3, [cpu], [], at);
        File.WriteAllText(Path.Combine(dir, "3-double-panne-possible.html"), Report.Html(worn, d3, [cpu], "Double panne possible : deux alertes indépendantes, gardées séparées."));
        Out.WriteLine($"3-double-panne-possible.html : {d3.Headline}");
        return 0;
    }

    static SystemInfo Machine()
    {
        var s = new SystemInfo
        {
            Disks = [new(0, "NVMe fictif A", "1.0", 1_000_000_000_000, "C", @"C:\", 0, 0, new Native.NvmeHealth(0, 38, 100, 10, 4, 3, 0, 1200), "DEMO-A"),
                     new(1, "NVMe fictif B", "1.0", 2_000_000_000_000, "D", @"D:\", 1, 0, new Native.NvmeHealth(0, 41, 100, 10, 7, 9, 2, 3100), "DEMO-B")],
        };
        s.Cpu = "Processeur fictif 8 cœurs"; s.Board = "Carte mère fictive"; s.Bios = "1.00"; s.Ram = "2 × 16 Go fictifs"; s.Windows = "10.0.26100";
        return s;
    }
}
