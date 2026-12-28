// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using Saumon.Core;
using Saumon.Workers;
using Period = Saumon.Core.Period;

namespace Saumon;

/// Rapports de démonstration sur données fictives : « Saumon-TestHardware.exe --demo dossier ».
/// Rien n'est lu ni écrit dans les données de l'utilisateur ; le journal de Windows n'est pas lu.
public static class DemoReports
{
    /// Une situation fictive : la page HTML et les captures de la vraie fenêtre partent des mêmes données.
    internal sealed record Case(string Name, string Label, SystemInfo Sys, RawEvent[] Raw, List<TestResult> Results, Period Period, DateTime At);

    /// Date fixe des pages : elles ne changent pas d'une génération à l'autre.
    static readonly DateTime PagesAt = new(2026, 11, 5, 20, 15, 0, DateTimeKind.Local);
    static readonly StreamWriter Out = new(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false)) { AutoFlush = true };

    public static int Write(string dir)
    {
        Directory.CreateDirectory(dir);
        foreach (var c in Cases(PagesAt))
        {
            var h = EventHistory.Classify(c.Raw, c.Sys.Disks);
            h.Since = c.At.AddDays(-60);
            var d = Diagnosis.Build(c.Sys, h, c.Results, [], c.At, c.Period);
            // Date et identifiant fixes, pour la même raison.
            var shot = Core.Reports.ReportSnapshot.Take(c.Sys, d, c.Results, true, demo: c.Label, at: c.At, id: "demo-" + Path.GetFileNameWithoutExtension(c.Name));
            File.WriteAllText(Path.Combine(dir, c.Name), Report.Html(shot));
            Out.WriteLine($"{c.Name} : {d.Headline}");
        }
        File.WriteAllText(Path.Combine(dir, "14-fiche-de-reception.html"), Reception(PagesAt).Html("Fiche de réception d'une machine d'occasion."));
        Out.WriteLine($"14-fiche-de-reception.html : {Reception(PagesAt).Headline}");
        return 0;
    }

    // ---- Rapports d'exemple : « --exemples dossier »

    static readonly DateTime ExampleUtc = new(2026, 11, 5, 19, 15, 0, DateTimeKind.Utc);

    /// Deux photos fictives, toujours les mêmes : un test du processeur terminé, puis le même coupé à 12 min 08 s avec un écart déjà enregistré.
    internal static List<(string Name, Core.Reports.ReportSnapshot Shot)> Examples()
    {
        var at = ExampleUtc.ToLocalTime();
        var sys = Healthy();
        Core.Reports.ReportSnapshot Shot(TestResult r, RawEvent[] raw, string label, string id)
        {
            var h = EventHistory.Classify(raw, sys.Disks);
            h.Since = at.AddDays(-60);
            var results = new List<TestResult> { r };
            return Core.Reports.ReportSnapshot.Take(sys, Diagnosis.Build(sys, h, results, [], at, Period.Empty), results, true, demo: label, at: ExampleUtc, id: id);
        }
        return [("cpu-termine", Shot(FullCpu(at.AddMinutes(-40)), [], "Exemple : test du processeur terminé, sans écart.", "20261105-191500-e0000001")),
            ("cpu-interrompu", Shot(CutCpu(at.AddMinutes(-40)), [], "Exemple : test du processeur coupé à 12 min 08 s, avec un écart déjà enregistré.", "20261105-191500-e0000002"))];
    }

    /// Essai étendu de 30 min allé au bout, sur huit cœurs fictifs.
    internal static TestResult FullCpu(DateTime start)
    {
        var plan = CpuPlan.Build(1800, false, 8, false);
        plan.Schedule(plan.Preparation);
        var phases = plan.Windows.GroupBy(w => w.Phase).Select(g => new CpuPhase(CpuPlan.PhaseName(g.Key), Math.Round(g.Sum(w => w.End - w.Start), 1), Math.Round(g.Sum(w => w.End - w.Start), 1), 40_000L * g.Count(), 0, CpuSummary.Clean)).ToList();
        return new()
        {
            Run = "exemple-termine", Id = "cpu", Key = "cpu", Title = "Processeur", Profile = CpuPlan.ProfileName(1800), Status = TestStatus.Ok, Start = start, Campaign = start, Seconds = 1800.4, Planned = 1800, Credit = 1800, WindowsReadable = true, Windows = [], LastStep = CpuPlan.PhaseName(Phase.Return),
            Cpu = new CpuSummary
            {
                Engine = "cpu-2", Profile = CpuPlan.ProfileName(1800), Mode = "full", Session = "exemple", Seed = 0xFEDCBA9876543210, Planned = 1800, Elapsed = 1800.4, Credit = 1800, Complete = true, End = "plan terminé", Blocks = phases.Sum(p => p.Blocks), Cycles = 12, BufferBytes = 256L << 20, PeakBytes = 410L << 20,
                Phases = phases, Families = [new("Entiers scalaires", 160_000, "scalaire", CpuSummary.Clean), new("Entiers vectoriels", phases.Sum(p => p.Blocks) - 160_000, "avx2", CpuSummary.Clean)], Cores = [.. Enumerable.Range(0, 8).Select(i => new CpuCore(i, $"Cœur {i}", 15_000, 50_000, 5_000, 0, CpuSummary.Clean))],
                Limits = ["Exemple fictif : aucun processeur n'a été testé."],
            },
        };
    }

    /// Le même, dont la trace a gardé un écart avant la coupure : ni bilan du processus, ni durée acquise.
    internal static TestResult CutCpu(DateTime start) => new()
    {
        Run = "exemple-coupe", Id = "cpu", Key = "cpu", Title = "Processeur", Profile = CpuPlan.ProfileName(1800), Status = TestStatus.PcCrash, Start = start, Campaign = start, Seconds = 728.4, Planned = 1800, Credit = 0, LastStep = CpuPlan.PhaseName(Phase.Logical), Boot = start.AddMinutes(14),
        Errors = [new("cpu", "Cœur 3 : calcul divergent, entiers scalaires", 3) { Fault = new CpuFault { Id = 1, Engine = "cpu-2", Profile = CpuPlan.ProfileName(1800), Session = "exemple", Seed = 0xFEDCBA9876543210, Phase = CpuPlan.PhaseName(Phase.Logical), At = 728, Located = true, Core = 3, Where = "Cœur 3", Logical = 3, SeenLogical = 3, Rank = 3, Threads = 8,
            Kernel = "int-v1", Name = "Entiers scalaires", Path = "scalaire", Work = "Tous les cœurs", Block = 42, Kind = "entier", Expected = "0x2CE354E216967B81", Obtained = "0x2CE354E216947B81", Xor = "0x0000000000020000", Place = "mot 7" } }],
        Cut = new Interruption { Cause = Interruption.Restart, ActivityUtc = Period.ToUtc(start.AddSeconds(728.4)), ActivityAt = 728.4, Role = "cpu", WrittenUtc = Period.ToUtc(start.AddSeconds(728.5)), StepUtc = Period.ToUtc(start.AddSeconds(669)), Reported = 1, NotStarted = [new("ram", "Mémoire vive", "Standard · 12 min", 720)] },
    };

    /// Écrit les deux exemples, chacun dans ses deux formats. Une génération donne toujours les mêmes octets sur un même fuseau horaire.
    public static int WriteExamples(string dir)
    {
        foreach (var (name, shot) in Examples())
            foreach (var (ext, format) in new[] { (".html", Core.Reports.ReportFormats.Html), (".json", Core.Reports.ReportFormats.Json) })
                if (Core.Reports.ReportFiles.SaveOne(shot, Path.Combine(dir, name + ext), format) is { Ok: false } bad) { Out.WriteLine($"{name}{ext} : {bad.Problem}"); return 5; }
                else Out.WriteLine(name + ext);
        return 0;
    }

    /// Machine d'occasion fictive : mémoire vérifiée en partie, carte graphique calculée seulement, écriture refusée sur D:, charge combinée où la carte est partie tard, une prise USB sur deux essayée.
    internal static ReceptionSheet Reception(DateTime at)
    {
        var (s, results, notes) = ReceptionData(at);
        return ReceptionSheet.Of(s, Diagnosis.Build(s, new EventHistory { Since = at.AddDays(-60) }, results, [], at, Period.Empty), results, notes, at);
    }

    /// Machine, essais et notes de cette fiche.
    internal static (SystemInfo Sys, List<TestResult> Results, List<NoteEntry> Notes) ReceptionData(DateTime at)
    {
        var s = Equipped();
        string card = s.GpuCards![0].Key;
        TestResult R(string id, string title, double hours, TestStatus status, double credit, int seconds) => new() { Id = id, Key = id, Title = title, Status = status, Start = at.AddHours(-hours), Seconds = seconds, Planned = seconds, Credit = credit, WindowsReadable = true, Machine = MachineContext.Of(s, at.AddHours(-hours)) };
        var ram = PartialRam(at.AddHours(-5)); ram.Machine = MachineContext.Of(s, at.AddHours(-5));
        var disk = R(s.Disks[1].Key, "Disque " + s.Disks[1].Title, 3, TestStatus.Skipped, 0, 1);
        disk.Disk = new DiskSummary { Target = @"D:\", End = DiskSummary.Refused, Missing = ["vous n'avez pas autorisé d'écriture sur ce disque pour cette campagne"] };
        var gpu = R(card, "Carte graphique · Carte graphique fictive A", 4, TestStatus.Ok, 480, 480);
        gpu.Gpus = [FullGpu(s.GpuCards[0])];
        List<TestResult> results = [ram, gpu, disk, LateRun(s, at.AddHours(-2))];
        List<NoteEntry> notes = [new() { At = at.AddHours(-1), Kind = NoteEntry.Check, Subject = "Prises USB avant", Outcome = NoteEntry.Good }, new() { At = at.AddHours(-1), Kind = NoteEntry.Check, Subject = "Batterie", Outcome = NoteEntry.Absent }, new() { At = at.AddDays(-1), Kind = NoteEntry.External, Subject = "MemTest86", Outcome = NoteEntry.Good }];
        return (s, results, notes);
    }

    /// Machine fictive au disque B sans erreur d'intégrité, pour que chaque page ne montre que son sujet.
    static SystemInfo Healthy()
    {
        var s = Machine();
        s.Disks[1] = s.Disks[1] with { Nvme = new Native.NvmeHealth(0, 41, 100, 10, 7, 9, 0, 3100) { Returned = 512 } };
        return s;
    }

    /// La même avec 2 × 32 Go : assez de mémoire pour en réserver 40 Gio, comme dans PartialRam.
    static SystemInfo Roomy()
    {
        var s = Healthy();
        s.Ram = "2 × 32 Go fictifs";
        return s;
    }
    const long RoomyBytes = 64L << 30, RoomyFree = 54L << 30;

    /// La même avec une carte graphique vue par OpenCL.
    static SystemInfo Equipped()
    {
        var s = Roomy();
        s.GpuCards = [DemoHost.Card("u1111aaaa", "Carte graphique fictive A")];
        return s;
    }

    /// 40 Gio réservés sur les 64 de la machine Roomy, 32 vérifiés à toutes les étapes, 8 en partie : l'échéance tombe pendant la toute dernière relecture.
    static TestResult PartialRam(DateTime at)
    {
        var r = RamSelfTest.Passed(12, at);
        var m = r.Ram!;
        (r.Status, r.Credit, r.Seconds) = (TestStatus.Skipped, 0, 720);
        (m.Complete, m.Credit, m.End) = (false, 0, RamSummary.Deadline);
        const long zone = 40L << 30, full = 32L << 30;
        int all = (int)(zone / m.SegmentBytes), last = (int)(full / m.SegmentBytes);
        m.Memory = new() { Installed = RoomyBytes, Usable = RoomyBytes, Available = RoomyFree, Margin = MemoryTest.Margin, Floor = MemoryTest.Floor, Target = zone, Allocated = zone, Locked = zone };
        m.Slots = [.. m.Slots.Select((s, i) => s with { Planned = all, Done = i < m.Slots.Count - 1 ? all : last })];
        // Chaque étape remplit la zone, puis la relit deux fois en la réécrivant ; la dernière relecture s'arrête à 32 Gio.
        long steps = m.Slots.Count / 2;
        (m.Committed, m.Filled, m.Compared, m.Distinct, m.Full, m.Crossed) = (zone, zone * 3 * steps - (zone - full), zone * 2 * steps - (zone - full), zone, full, zone);
        m.Readers = [.. m.Readers.Select(x => x with { Segments = m.Compared / m.SegmentBytes / m.Readers.Count })];
        (m.WalkPositions, m.WalkBytes, m.Cycles) = (0, 0, 0);
        m.Missing = [$"{m.Slots[^1].Label} : {DiskSummary.Size(full)} sur {DiskSummary.Size(zone)}", "bits mobiles : 0 positions sur 64"];
        (m.Session, m.Seed) = ("demo", 42);
        r.Notes = [];
        return r;
    }

    /// Carte graphique partie tard, puis menée à son terme : 360 s d'essai, 145 communes, mesurées par le même compteur que l'application.
    static LoadMeter LateLoad() => LoadSelfTest.Meter(("cpu", 0, 360), ("ram", 0, 360), ("gpu", 215, 360));
    static TestResult LateRun(SystemInfo sys, DateTime at)
    {
        var r = LoadSelfTest.Recorded(sys, at, LateLoad(), installed: RoomyBytes, available: RoomyFree);
        // Chaque participant a terminé : son bilan dit le travail fait, sur tous les cœurs et pendant les phases du vrai plan.
        var cpu = CpuPlan.Build(360, true, sys.Cores.Count, false);
        var families = Enum.GetValues<Family>().Where(f => f != Family.Exchange).ToList();
        const long each = 1000;
        r.Cpu = new()
        {
            Engine = CpuTest.Engine, Profile = cpu.Name, Mode = "all", Session = "demo", Seed = 42, Planned = 360, Elapsed = 360, Complete = true, End = "plan terminé", Blocks = each * families.Count * sys.Cores.Count, Cycles = 1, BufferBytes = 256L << 20, PeakBytes = 512L << 20,
            Phases = [.. cpu.Windows.Select(w => new CpuPhase(CpuPlan.PhaseName(w.Phase), w.Weight, w.Weight, each * families.Count * sys.Cores.Count, 0, CpuSummary.Clean))],
            Families = [.. families.Select(f => new CpuFamily(CpuKernels.FamilyName(f), each * sys.Cores.Count, string.Join(", ", CpuKernels.All.Where(k => k.Family == f).Select(k => k.Path).Distinct()), CpuSummary.Clean)), new(CpuKernels.FamilyName(Family.Exchange), 0, "", CpuSummary.NotApplicable)],
            Cores = [.. sys.Cores.Select(c => new CpuCore(c.Index, c.Label, 0, each * families.Count, 0, 0, CpuSummary.Clean))],
        };
        foreach (var g in r.Gpus!)
        {
            var plan = GpuPlan.Build(360, true);
            (g.Session, g.Seed, g.TransferBytes) = ("demo", 42, g.RoundTrips * 2 * (64L << 20));
            // Partie tard : le calibrage a eu lieu, puis le calcul a occupé tout le temps restant.
            double start = plan.Windows[0].Seconds;
            g.Phases = [.. plan.Windows.Select((w, i) => new GpuPhaseResult(GpuPlan.PhaseName(w.Phase), w.Seconds, i == 0 ? start : g.Elapsed - start, 1000, 0, GpuSummary.Clean))];
            g.Families = [new("Charge soutenue (work-v2, référence processeur)", 2000, GpuSummary.Clean)];
        }
        r.Ram!.Session = "demo"; r.Ram.Seed = 42;
        return r;
    }

    /// Profil « Standard · 8 min » mené à son terme sur cette carte : phases du vrai plan, une passe sur la mémoire laissée libre par Windows.
    static GpuSummary FullGpu(GpuDevice card)
    {
        var plan = GpuPlan.Build(480, false);
        const long chunk = 512L << 20, target = 26 * chunk;
        return new()
        {
            Engine = GpuTest.EngineName, Session = "demo", Seed = 42, Target = card, Mode = "full", Profile = plan.Name, Planned = 480, Elapsed = 480, Complete = true, Credit = 480, End = GpuSummary.Done, RoundTrips = 400, TransferBytes = 400 * 2 * (64L << 20),
            Memory = new() { TargetBytes = target, PeakBytes = target, DistinctBytes = target, CheckedBytes = target * 16, CpuCheckedBytes = 64L << 20, Passes = plan.MemoryPasses, BitPositions = 1, ChunkBytes = chunk, Buffers = 26, Budget = "mémoire libre fictive" },
            Phases = [.. plan.Windows.Select(w => new GpuPhaseResult(GpuPlan.PhaseName(w.Phase), w.Seconds, w.Seconds, 1000, 0, GpuSummary.Clean))],
        };
    }

    /// at : heure de lecture simulée ; tout le reste en découle.
    internal static List<Case> Cases(DateTime at)
    {
        var T0 = at.AddDays(-2);
        var all = new List<Case>();
        var sys = Machine();
        long rec = 41000;
        RawEvent Ev(DateTime t, string p, int id, int level, params string[] v) => new(t, p, id, level, v, [], ++rec);
        RawEvent Kp(DateTime t, string code) => new(t, "Microsoft-Windows-Kernel-Power", 41, 1, [], new() { ["BugcheckCode"] = code, ["PowerButtonTimestamp"] = "0", ["SleepInProgress"] = "0" }, ++rec);
        RawEvent Bsod(DateTime t, string code) => Ev(t, "Microsoft-Windows-WER-SystemErrorReporting", 1001, 2, $"{code} (0x0000000000000000, 0x0000000000000000, 0x0000000000000000, 0x0000000000000000)");
        void Page(string name, string label, IEnumerable<RawEvent> raw, List<TestResult> results, Period period, DateTime now) => all.Add(new(name, label, sys, [.. raw], results, period, now));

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
            Errors = [new("cpu", "Cœur 5 : entiers 64 bits, attendu 2CE354E216967B81, obtenu 2CE354E216947B81", 5)],
        };
        var worn = Machine();
        worn.Disks[1] = worn.Disks[1] with { Nvme = new Native.NvmeHealth(5, 48, 3, 10, 41, 12, 0, 9000) }; // réserve sous le seuil et fiabilité dégradée
        all.Add(new("3-double-panne-possible.html", "Double panne possible : deux alertes indépendantes, gardées séparées.", worn, [], [cpu], Period.Empty, at));

        sys = Healthy();
        // 4. SSD : consultation de l'état du support, sans écriture.
        var nvme = sys.Disks[0];
        var state = new TestResult { Id = nvme.Key, Key = nvme.Key, Title = $"Disque {nvme.Title} · état du support", Profile = "état", Status = TestStatus.Inventory, Start = at.AddMinutes(-20), Seconds = 1, Credit = 0,
            Disk = new DiskSummary { Target = @"C:\", Mode = "state", End = "consultation", Before = nvme.Nvme, After = nvme.Nvme }, Notes = ["Consultation de l'état du support : aucune écriture, aucun fichier d'essai. Ce n'est pas un test d'intégrité des données.", .. DiskText.State(nvme, nvme.Nvme)] };
        Page("4-ssd-etat-du-support.html", "SSD : état déclaré consulté, sans écriture ni test d'intégrité (données fictives).", [], [state], Period.Empty, at);

        // 5. SSD : test d'intégrité sur fichier temporaire, complet, puis un écart relu.
        LatencyStat L(string op, int size, int depth, int count, double med, double p95, double p99, double max, double mbps) =>
            new() { Op = op, Size = size, Depth = depth, Count = count, Bytes = (long)count * size, Seconds = (double)count * size / 1e6 / mbps, MedianMs = med, P95Ms = p95, P99Ms = p99, MaxMs = max };
        DiskSummary Full(string target, Native.NvmeHealth health) => new()
        {
            Target = target, Mode = "full", Pattern = "v2", Seed = 0x5EED5EED5EED5EED, Profile = "Standard", LogicalSector = 512, PhysicalSector = 4096, IoMode = "sans cache de Windows, écriture immédiate ; le cache interne du SSD n'est pas contourné",
            Budget = 8L << 30, Planned = 8L << 30, WritesPlanned = 1024, Submitted = 8L << 30, Written = 8L << 30, Verified = 8L << 30, ReadTotal = (56L << 30) + 41_000L * 4096 + 41_200L * (64 << 10), Passes = 7, End = DiskSummary.Done, Complete = true,
            Latency = [L("écriture séquentielle", 8 << 20, 1, 1024, 4.1, 6.3, 9.8, 41, 1950), L("lecture séquentielle", 8 << 20, 1, 7168, 2.6, 3.4, 5.1, 18, 3100), L("lecture aléatoire", 4096, 1, 41000, 0.07, 0.11, 0.19, 2.4, 58), L("lecture aléatoire", 64 << 10, 1, 41200, 0.09, 0.15, 0.31, 3.1, 620)],
            Before = health, After = health with { DataUnitsWritten = health.DataUnitsWritten + 16_800 }, MaxTempC = 52, Limits = ["les relectures peuvent venir du cache interne du SSD"],
        };
        var okDisk = new TestResult { Id = nvme.Key, Key = nvme.Key, Title = "Disque " + nvme.Title, Profile = "Standard", Status = TestStatus.Ok, Start = at.AddHours(-3), Seconds = 180, Planned = 180, Credit = 180, Disk = Full(@"C:\", nvme.Nvme!) };
        Page("5-ssd-test-integrite.html", "SSD : test d'intégrité complet sur fichier temporaire, couverture réelle et latences (données fictives).", [], [okDisk], Period.Empty, at);
        var fault = new DiskFault { Id = 1, Kind = DiskFault.Data, Target = @"D:\", Offset = 3L << 30, Block = 384, Requested = 8 << 20, Received = 8 << 20, Pattern = "v2", Seed = 0x5EED5EED5EED5EED,
            ByteOffset = (3L << 30) + 1_234_567, Expected = 0x9C, Read = 0x1C, BitsDiffering = 1, BytesDiffering = 1, FoundBlock = -1, Reread = "identique : écart persistant" };
        var bad = new TestResult { Id = sys.Disks[1].Key, Key = sys.Disks[1].Key, Title = "Disque " + sys.Disks[1].Title, Profile = "Standard", Status = TestStatus.Errors, Start = at.AddHours(-1), Seconds = 64, Planned = 180, Credit = 0,
            Errors = [new(sys.Disks[1].Key, DiskText.Fault(fault)) { Kind = DiskFault.Data, Disk = fault }],
            Disk = new DiskSummary { Target = @"D:\", Mode = "full", Pattern = "v2", Seed = 0x5EED5EED5EED5EED, Profile = "Standard", LogicalSector = 512, PhysicalSector = 4096, Budget = 8L << 30, Planned = 8L << 30, WritesPlanned = 1024,
                Submitted = 8L << 30, Written = 8L << 30, Verified = 3L << 30, ReadTotal = (3L << 30) + 2 * fault.Requested, Passes = 0, Complete = false, End = DiskSummary.Integrity, DataFaults = 1, // le bloc faux a été lu deux fois
                Missing = ["arrêt après une donnée fausse : écritures de test arrêtées", $"première relecture complète non terminée : {DiskSummary.Size(3L << 30)} vérifiés sur {DiskSummary.Size(8L << 30)} écrits"] } };
        Page("5b-ssd-donnee-fausse.html", "SSD : donnée relue différente, écritures arrêtées, sauvegarde conseillée (données fictives).", [], [bad], Period.Empty, at);

        // 6 et 7. Carte mère et interconnexions : inventaire passif, puis parcours de 8 min simulé.
        var passive = new TestResult { Id = "board", Key = "platform", Title = "Carte mère et interconnexions", Profile = "analyse passive", Status = TestStatus.Inventory, Start = at.AddMinutes(-30), Seconds = 2, Credit = 0,
            Board = new BoardSummary { Profile = "analyse passive", Topology = [SystemInfo.BoardLine(sys.Board, sys.Bios), .. Topology.Describe(sys.Devices, sys.Disks)], Verdict = "Inventaire passif : aucun chemin exercé, rien n'est conclu sur leur stabilité",
                Paths = [new("Processeur, mémoire, carte graphique, SSD", "non exercés", "choisissez une durée pour les solliciter"), new("USB, réseau, audio", "observés passivement, non exercés")] } };
        Page("6-carte-mere-passive.html", "Carte mère et interconnexions : inventaire passif des liaisons (données fictives).", [], [passive], Period.Empty, at);
        var board = BoardSelfTest.Simulate(480, contention: true);
        board.Topology = [SystemInfo.BoardLine(sys.Board, sys.Bios), .. Topology.Describe(sys.Devices, sys.Disks)];
        board.StartAt = at.AddHours(-2).AddSeconds(Math.Round(board.PreparationSeconds));
        // Liaisons au repos puis sous charge, sur l'arbre fictif : la carte graphique ralentit sa liaison au repos, ce qui est normal.
        var watch = new BoardWatch([.. sys.Devices.Select(n => n.Class == "Display" ? n with { Speed = 1 } : n)]);
        watch.See(sys.Devices, true);
        board.Links = watch.Links();
        board.Simulated = false; // page de démonstration : tout y est fictif, comme sur les autres pages ; dit explicitement ci-dessous
        board.Limits.Add("parcours produit par le coordinateur avec des processus simulés, pour la démonstration : aucun matériel sollicité");
        var run = new TestResult { Id = "board", Key = "platform", Title = "Carte mère et interconnexions", Profile = "8 min", Status = TestStatus.Ok, Start = at.AddHours(-2), Seconds = board.Actual, Planned = 480, Credit = 0, Board = board };
        Page("7-carte-mere-parcours.html", "Carte mère et interconnexions : parcours de 8 min entièrement simulé, contention possible entre la carte graphique et le SSD.", [], [run], Period.Empty, at);

        // 8. Cas guide : gel en jeu pendant un chargement ; contrôleur de stockage réinitialisé, erreur PCI Express, pilote graphique redémarré.
        var g0 = at.AddHours(-4);
        RawEvent[] guide = [Ev(g0, "stornvme", 129, 3, @"\Device\RaidPort0"), Ev(g0.AddSeconds(12), "Microsoft-Windows-WHEA-Logger", 17, 3, "PCI\\VEN_10DE&DEV_2684"), Ev(g0.AddSeconds(25), "Display", 4101, 3)];
        Page("8-cas-guide-gel-en-jeu.html", "Cas guide : gel pendant le chargement d'une zone. Quelles observations sont liées, vos données sont-elles en danger, que vérifier d'abord ?", guide, [state], Period.Empty, at);

        // 9. Plantages de programmes sans rapport entre eux. Un programme qui replante au même endroit ne compte pas.
        RawEvent App(double days, string app, string module, string offset) => Ev(at.AddDays(-days), "Application Error", 1000, 2, app, "1.0", "0", module, "1.0", "0", "c0000005", offset, "0x1", "0x1", "", "");
        Page("9-plantages-programmes.html", "Plantages de programmes sans rapport entre eux : quand Windows note ce que les tests n'ont pas encore vu.",
            [App(1, "jeu-fictif.exe", "jeu-fictif.exe", "a10"), App(3, "navigateur-fictif.exe", "ntdll.dll", "b20"), App(5, "tableur-fictif.exe", "unknown", "1"), App(8, "musique-fictive.exe", "ucrtbase.dll", "c30"), App(9, "photo-fictive.exe", "coreclr.dll", "d40"),
             App(2, "meteo-fictive.exe", "meteo.dll", "e50"), App(4, "meteo-fictive.exe", "meteo.dll", "e50"), App(6, "meteo-fictive.exe", "meteo.dll", "e50")], [], Period.Empty, at);
        // 10 à 13. Couverture partielle, écart vu par un seul cœur, carte partie tard, disque remplacé.
        all.Add(new("10-memoire-test-incomplet.html", "Mémoire vive : zone réservée, mais vérifiée en partie seulement. Aucune durée n'est validée.", Roomy(), [], [PartialRam(at.AddHours(-2))], Period.Empty, at));
        var cross = RamSelfTest.Passed(12, at.AddHours(-2));
        (cross.Status, cross.Credit) = (TestStatus.Errors, 0);
        var cm = cross.Ram!;
        (cm.Memory.Installed, cm.Memory.Usable) = (32L << 30, 32L << 30);
        (cm.Session, cm.Seed, cm.Credit, cm.Faults, cm.FaultBits) = ("demo", 42, 0, 1, 1); // tout a été parcouru : le bilan est complet, mais un écart ne donne aucune durée
        var crossed = cm.Slots[^2];
        cm.Slots[^2] = crossed with { Faults = 1 };
        cm.Readers[2] = cm.Readers[2] with { Faults = 1 };
        var seen = new RamFault { Id = 1, Engine = cm.Engine, Profile = cm.Profile, Session = cm.Session, Seed = cm.Seed, Phase = crossed.Motif, Motif = "aléatoire 2", At = 402.5, Segment = 2, Word = 25_000_000, Expected = "9C3E51F0A7B2D846", Obtained = "9C3E51F0A7B2D806", Xor = "0000000000000040", Bits = 1,
            Same = Reread.SameWrong, Witness = Reread.Correct, WitnessWhere = "Cœur 6", Located = true, Core = 2, Where = "Cœur 2", Asked = 2, SeenGroup = 0, SeenLogical = 2 };
        cross.Errors = [new("ram", RamText.Fault(seen), 2) { Ram = seen }];
        Page("11-memoire-lecture-croisee.html", "Mémoire vive : un cœur relit une valeur fausse, un autre relit la bonne. Aucune barrette n'est désignée.", [], [cross], Period.Empty, at);
        var equipped = Equipped();
        all.Add(new("12-carte-graphique-partie-tard.html", "Charge combinée : la carte graphique a démarré tard. La durée commune, seule, compte.", equipped, [], [LateRun(equipped, at.AddHours(-1))], Period.Empty, at));
        var oldDisk = new SystemInfo { Boot = Period.ToUtc(at.AddDays(-20)), Disks = [sys.Disks[0], sys.Disks[1] with { Serial = "DEMO-ANCIEN" }] };
        var newSys = Machine();
        newSys.Boot = Period.ToUtc(at.AddDays(-3));
        newSys.Disks[1] = sys.Disks[1] with { Serial = "DEMO-NEUF", Model = "NVMe fictif de remplacement", FirstSeen = Period.ToUtc(at.AddDays(-3)), Nvme = new Native.NvmeHealth(0, 39, 100, 10, 0, 1, 0, 60) { Returned = 512 } };
        newSys.Devices = [.. newSys.Devices.Select(n => n.Id == newSys.Disks[1].Pnp ? n with { Name = newSys.Disks[1].Model } : n)];
        var gone = new TestResult { Id = "disk:DEMO-ANCIEN", Key = "disk:DEMO-ANCIEN", Title = "Disque NVMe fictif B (D:)", Profile = "Standard", Status = TestStatus.Ok, Start = at.AddDays(-12), Seconds = 180, Planned = 180, Credit = 180, Machine = MachineContext.Of(oldDisk, at.AddDays(-12)), Disk = Full(@"D:\", sys.Disks[1].Nvme! with { PowerOnHours = 2800 }) };
        all.Add(new("13-disque-remplace.html", "Disque remplacé : ni la réussite ni l'erreur de l'ancien ne passent au nouveau.", newSys, [Ev(at.AddDays(-12.02), "disk", 7, 2, @"\Device\Harddisk1\DR1")], [gone], Period.Empty, at));
        return all;
    }

    /// Situation signalée sur la 0.2.2, refaite sur données fictives : trois disques, deux cartes, une écriture différée échouée sur D:, rien encore testé.
    internal static Case Reference(DateTime at)
    {
        var s = Machine();
        Processor(s, 24); s.Ram = "2 × 32 Go fictifs";
        s.Disks.Clear();
        DiskInfo Disk(int n, string model, char letter) => new(n, model, "1.0", 2_000_000_000_000, letter.ToString(), $@"{letter}:\", n, 0, new Native.NvmeHealth(0, 40, 100, 10, 5, 4, 0, 2100) { Returned = 512 }, "REF-" + letter) { Bus = 17, Media = "SSD", Pnp = $@"SCSI\DISK&VEN_NVME&PROD_{letter}\5&{n}" };
        s.Disks.AddRange([Disk(0, "Samsung SSD 990 PRO 2TB", 'C'), Disk(1, "KINGSTON SNVS2000G", 'D'), Disk(2, "WD_BLACK SN850X HS 2000GB", 'E')]);
        // Liaisons de cette machine : la racine, un contrôleur par disque, puis les deux cartes.
        string root = s.Devices[0].Id;
        s.Devices = [s.Devices[0], .. s.Disks.SelectMany(d => new DevNode[] { new($@"PCI\VEN_1234&DEV_000{d.Number}\4&{d.Number}", root, "SCSIAdapter", $"Contrôleur NVMe fictif {d.Letters}"), new(d.Pnp, $@"PCI\VEN_1234&DEV_000{d.Number}\4&{d.Number}", "DiskDrive", d.Model) }),
            .. ReferenceCards.Select((c, i) => new DevNode($@"PCI\VEN_1234&DEV_001{i}\4&1{i}", root, "Display", c.Name))];
        return new("reference", "Situation de référence de la préparation (données fictives).", s, [new(at.AddDays(-1), "Ntfs", 140, 3, ["D:"], [], 42000)], [], Period.Empty, at);
    }
    internal static List<GpuDevice> ReferenceCards => [DemoHost.Card("u3333cccc", "NVIDIA GeForce RTX 5080"), DemoHost.Card("u4444dddd", "Intel(R) UHD Graphics 770", integrated: true)];

    /// Nom et inventaire ensemble : un processeur « 8 cœurs » a toujours 8 cœurs, tous semblables, un processeur logique par cœur.
    internal static void Processor(SystemInfo s, int cores)
    {
        s.Cpu = $"Processeur fictif {cores} cœurs";
        s.Cores = [.. Enumerable.Range(0, cores).Select(i => new CoreInfo(i, 0, (ushort)(i / 64), 1UL << i % 64))];
    }

    internal static SystemInfo Machine()
    {
        var s = new SystemInfo
        {
            Disks = [new(0, "NVMe fictif A", "1.0", 1_000_000_000_000, "C", @"C:\", 0, 0, new Native.NvmeHealth(0, 38, 100, 10, 4, 3, 0, 1200) { DataUnitsWritten = 46_875_000, Returned = 512 }, "DEMO-A") { Bus = 17, Media = "SSD", Pnp = @"SCSI\DISK&VEN_NVME&PROD_A\5&1" },
                     new(1, "NVMe fictif B", "1.0", 2_000_000_000_000, "D", @"D:\", 1, 0, new Native.NvmeHealth(0, 41, 100, 10, 7, 9, 2, 3100) { Returned = 512 }, "DEMO-B") { Bus = 17, Media = "SSD", Pnp = @"SCSI\DISK&VEN_NVME&PROD_B\5&2" }],
            Devices =
            [
                new(@"ACPI\PNP0A08\0", null, "System", "Complexe racine PCI Express fictif"),
                new(@"PCI\VEN_8086&DEV_A70D\3&1", @"ACPI\PNP0A08\0", "System", "Port racine PCIe 1 (fictif)", Speed: 4, Width: 16, MaxSpeed: 5, MaxWidth: 16),
                new(@"PCI\VEN_10DE&DEV_2684\4&1", @"PCI\VEN_8086&DEV_A70D\3&1", "Display", "Carte graphique fictive", Speed: 4, Width: 16, MaxSpeed: 4, MaxWidth: 16),
                new(@"PCI\VEN_8086&DEV_A74D\3&2", @"ACPI\PNP0A08\0", "System", "Port racine PCIe 2 (fictif)"),
                new(@"PCI\VEN_144D&DEV_A80A\4&2", @"PCI\VEN_8086&DEV_A74D\3&2", "SCSIAdapter", "Contrôleur NVMe fictif A", Speed: 3, Width: 4, MaxSpeed: 4, MaxWidth: 4),
                new(@"SCSI\DISK&VEN_NVME&PROD_A\5&1", @"PCI\VEN_144D&DEV_A80A\4&2", "DiskDrive", "NVMe fictif A"),
                new(@"PCI\VEN_8086&DEV_7A84\3&3", @"ACPI\PNP0A08\0", "System", "Pont du chipset (fictif)"),
                new(@"PCI\VEN_144D&DEV_A80B\4&3", @"PCI\VEN_8086&DEV_7A84\3&3", "SCSIAdapter", "Contrôleur NVMe fictif B", Speed: 4, Width: 4, MaxSpeed: 4, MaxWidth: 4),
                new(@"SCSI\DISK&VEN_NVME&PROD_B\5&2", @"PCI\VEN_144D&DEV_A80B\4&3", "DiskDrive", "NVMe fictif B"),
                new(@"PCI\VEN_8086&DEV_7AE0\3&4", @"PCI\VEN_8086&DEV_7A84\3&3", "USB", "Contrôleur hôte USB xHCI fictif"),
            ],
        };
        Processor(s, 8);
        s.Board = "Carte mère fictive"; s.Bios = "1.00"; s.Ram = "2 × 16 Go fictifs"; s.Windows = "10.0.26100";
        return s;
    }
}
