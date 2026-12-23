// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using Saumon.Core;
using Saumon.Workers;

namespace Saumon;

/// Défauts constatés sur la base b70be64, écrits avant leur correction.
public static partial class DiskSelfTest
{
    /// Lecture en file simulée : quatre demandes en vol, une terminée par pas d'horloge.
    sealed class QueueIo(SimIo io) : IDiskIo, IDiskQueue
    {
        readonly Queue<Action> _flight = [];
        public int LogicalSector => io.LogicalSector;
        public int PhysicalSector => io.PhysicalSector;
        public int Write(long at, ReadOnlySpan<byte> data) => io.Write(at, data);
        public int Read(long at, Span<byte> data) => io.Read(at, data);
        public Task<int> ReadAsync(long at, Memory<byte> data)
        {
            var done = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_flight)
            {
                _flight.Enqueue(() => done.SetResult(io.Read(at, data.Span)));
                if (_flight.Count >= 4) _flight.Dequeue()();
            }
            // Fin de phase : plus aucune demande n'arrive, les dernières se terminent seules.
            _ = Task.Delay(300).ContinueWith(_ => { lock (_flight) while (_flight.TryDequeue(out var last)) last(); });
            return done.Task;
        }
    }

    static void Regressions(Action<string, bool> C)
    {
        const long B = DiskEngine.Block;
        var half = Run(io => io.ShortRead = (at, len) => at == B && len == B ? len / 2 : at == B + B / 2 ? 0 : null);
        C("régression : un bloc lu à moitié ne compte ni parmi les octets vérifiés, ni dans une passe complète",
            half.Sum is { Passes: 0 } hs && hs.Verified == hs.Written - B && half.Code != 0);

        // Une vraie altération dans le même bloc que l'erreur volontaire.
        bool hit = false;
        var masked = Run(io => io.Remap = at => { if (at == B && !hit) { hit = true; io.Data[B + 100_000] ^= 0x10; } return at; }, inject: true);
        C("régression : l'erreur volontaire ne masque pas une vraie donnée fausse du même bloc",
            masked.Sum is { DataFaults: > 0, InjectSeen: true, Complete: false } && masked.Sink.Errors.Any(e => e.Fault.Origin == CpuFault.Divergence && e.Fault.ByteOffset == B + 100_000 && e.Fault.Requested == B)
            && masked.Sink.Errors.Any(e => e.Fault.Origin == CpuFault.Injection));

        var qc = new Clock();
        var qsum = DiskEngine.Run(new QueueIo(new SimIo(qc)), new DiskOptions { Target = @"T:\", Size = 32L << 20, Seconds = 60, Seed = 7, Budget = 1L << 30, Depth = 4 }, qc, new Sink());
        var q4 = qsum.Latency.FirstOrDefault(l => l.Depth == 4);
        // Un accès terminé tous les 10 ms : environ 100 accès/s, quelle que soit la profondeur.
        C("régression : le débit en file se calcule sur le temps écoulé, pas sur la somme des latences", q4 is { Count: > 20 } && q4.Iops is > 80 and < 125);

        var suspectRef = new TestResult { Id = "disk:X", Key = "disk:X", Start = DateTime.Now, Seconds = 10, Errors = [new("disk:X", "x") { Kind = DiskFault.Data, Disk = new DiskFault { Origin = DiskFault.Reference } }] };
        TestRunner.Conclude(new TestDef("disk:X", "disk:X", "Disque", "", 60, [("disk", @"path=X:\")]), suspectRef, [TestRunner.Outcome.Skipped], false, new EventHistory(), DateTime.Now);
        C("régression : référence de l'hôte douteuse, essai non concluant et non « erreurs trouvées »", suspectRef.Status == TestStatus.Skipped);

        C("régression : en ligne de commande aussi, jamais plus de 24 Gio",
            Rejected(@"path=D:\", "sizegb=25") && Rejected(@"path=D:\", "sizegb=8", "maxgb=40") && !Rejected(@"path=D:\", "sizegb=24", "seconds=720"));
    }

    /// Règles de sûreté ajoutées avec les corrections.
    static void Safety(Action<string, bool> C)
    {
        const long B = DiskEngine.Block, G = 1L << 30;
        // Un processeur qui se trompe une fois en calculant les données à écrire : rien n'est envoyé, le disque n'est pas accusé.
        int calls = 0;
        PatternFill flaky(int at) => (buf, p, s, o) => { DiskPattern.Fill(buf, p, s, o); if (++calls == at) buf[1234] ^= 8; };
        (DiskSummary Sum, Sink Sink) With(PatternFill fill, Action<SimIo>? setup = null)
        {
            calls = 0;
            var c = new Clock();
            var io = new SimIo(c);
            setup?.Invoke(io);
            var sink = new Sink();
            return (DiskEngine.Run(io, new DiskOptions { Target = @"T:\", Size = 32L << 20, Seconds = 60, Seed = 7, Budget = G, Fill = fill }, c, sink), sink);
        }
        var badWrite = With(flaky(3));
        C("donnée mal calculée avant l'écriture : bloc non envoyé, essai non concluant, disque non accusé", badWrite.Sum is { Submitted: B, DataFaults: 0, ReferenceFaults: 1, End: DiskSummary.HostDoubt, Complete: false }
            && badWrite.Sink.Errors.All(e => e.Fault.Origin == DiskFault.Reference) && WorkerHost.Code(badWrite.Sink.Errors.Count, null, null, badWrite.Sum) == 3);
        // Huit calculs pour quatre blocs écrits ; le neuvième est la première comparaison.
        var badRead = With(flaky(9));
        C("donnée attendue mal calculée à la relecture : écart conservé, non attribué au disque", badRead.Sum is { DataFaults: 0, ReferenceFaults: 1 } && badRead.Sink.Errors.Single().Fault is { Origin: DiskFault.Reference, ByteOffset: 1234 });
        var cc = new Clock();
        var timed = DiskEngine.Run(new SimIo(cc), new DiskOptions { Target = @"T:\", Size = 32L << 20, Seconds = 60, Seed = 7, Budget = G, Fill = (b, p, s, o) => { DiskPattern.Fill(b, p, s, o); cc.Now += 0.05; } }, cc, new Sink());
        var seq = timed.Latency.Single(l => l.Op == "lecture séquentielle");
        C("temps du processeur mesuré à part, absent des débits du disque", timed.CpuSeconds > 1 && Math.Abs(seq.MBps - B / 1e6 / 0.01) < 1 && DiskText.Summary(timed).Any(l => l.Contains("mesurés à part")));

        // Budget d'une campagne : le test SSD et le parcours carte mère partagent un seul plafond, sans se priver l'un l'autre.
        TestDef Ssd(int seconds) => new("disk:A", "disk:A", "Disque", "", seconds, [("disk", @"path=D:\")]);
        var board = new TestDef("board", "platform", "Carte mère", "", 480, []) { BoardDisk = "disk:A" };
        // Accord donné sans autre limite que celle du profil : seul le plafond technique joue ici.
        Dictionary<string, WriteConsent> Agreed(long cap, bool ssd, bool board) => new() { ["disk:A"] = new("c", "disk:A", "s", "v", @"D:\", "", ssd, board, cap, false, DateTime.Now) };
        foreach (var (s, cap, share) in new[] { (60, 2 * G, G / 2), (180, 8 * G, 2 * G), (720, 24 * G, 2 * G) })
            foreach (bool boardFirst in new[] { false, true })
            {
                List<TestDef> plan = boardFirst ? [board, Ssd(s)] : [Ssd(s), board];
                var b = new WriteBudget();
                TestRunner.SetCaps(b, plan, Agreed(24 * G, true, true));
                long a = b.Reserve("disk:A", TestRunner.Wanted(b, plan[0], [plan[1]])), z = b.Reserve("disk:A", TestRunner.Wanted(b, plan[1], []));
                C($"budget de campagne ({Diagnosis.Duration(s)}, {(boardFirst ? "carte mère d'abord" : "SSD d'abord")}) : plafond du profil respecté, part gardée pour chaque parcours",
                    a + z == cap && (boardFirst ? a : z) == share && b.Remaining("disk:A") == 0);
            }
        var alone = new WriteBudget();
        TestRunner.SetCaps(alone, [board], Agreed(24 * G, false, true));
        C("budget : parcours carte mère seul, 2 Gio au plus", TestRunner.Wanted(alone, board, []) == 2 * G && alone.CapOf("disk:A") == 2 * G);

        // Cible : le disque derrière la lettre est comparé au disque choisi, juste avant l'écriture.
        var d = new DiskInfo(1, "SSD A", "", 0, "D", @"D:\", 0, 0, null, "SA");
        Native.DiskId id = new(1, "SSD A", "", 17, "SA"), other = new(1, "SSD A", "", 17, "SB");
        C("cible : lettre passée sur un autre disque, même numéro Windows, essai refusé", DiskSafety.Moved(d, id, id) == null && DiskSafety.Moved(d, other, other) != null && DiskSafety.Moved(d, id with { Number = 2 }, id) != null && DiskSafety.Moved(d, null, id) != null);
        C("cible : repère transmis sans numéro de série, différent pour deux disques", !DiskSafety.Tag(id).Contains("SA") && DiskSafety.Tag(id) != DiskSafety.Tag(other));

        // Donnée fausse relevée par un essai précédent : écritures bloquées jusqu'à confirmation, réparation ou essai complet réussi.
        TestResult R(int hoursAgo, bool bad, string origin = CpuFault.Divergence) => new()
        {
            Id = "disk:A", Key = "disk:A", Start = DateTime.Now.AddHours(-hoursAgo), Seconds = 60, Status = bad ? TestStatus.Errors : TestStatus.Ok, Disk = new DiskSummary { Mode = "full", Complete = !bad },
            Errors = bad ? [new("disk:A", "x") { Disk = new DiskFault { Origin = origin } }] : [],
        };
        C("donnée fausse déjà relevée : nouvelles écritures bloquées, sauvegarde demandée", DiskSafety.HistoryBlock([R(5, false), R(2, true)], "disk:A", null)?.Contains("sauvegardez") == true && DiskSafety.HistoryBlock([R(2, true)], "disk:B", null) == null);
        C("donnée fausse déjà relevée : levée par une réparation ou un essai complet réussi, ignorée si elle venait d'une injection ou de l'hôte",
            DiskSafety.HistoryBlock([R(2, true)], "disk:A", DateTime.Now.AddHours(-1)) == null && DiskSafety.HistoryBlock([R(2, true), R(1, false)], "disk:A", null) == null
            && DiskSafety.HistoryBlock([R(2, true, CpuFault.Injection)], "disk:A", null) == null && DiskSafety.HistoryBlock([R(2, true, DiskFault.Reference)], "disk:A", null) == null);

        // Un seul essai à la fois sur un support, même lancé par une autre fenêtre ou une ligne de commande.
        string support = "recette-" + Guid.NewGuid().ToString("N")[..8];
        bool Free() { bool free = false; var t = new Thread(() => { using var c = DiskSession.Claim(support); free = c != null; }); t.Start(); t.Join(); return free; }
        bool during;
        using (var mine = DiskSession.Claim(support)) during = mine != null && !Free();
        C("concurrence : second essai sur le même disque refusé, place rendue ensuite", during && Free());

        // Dossier avec des espaces, transmis tel quel au processus de test.
        var args = TestRunner.Split(DiskProfile.All[0].Args(@"D:\", 2 * G, @"D:\Mes essais", "d123"));
        C("dossier accessible avec espaces : transmis en un seul argument, accepté par le test", args.Contains(@"folder=D:\Mes essais") && args.Contains("support=d123") && !Rejected([.. args]) && TestRunner.DiskPath(DiskProfile.All[0].Args(@"D:\", 2 * G, @"D:\Mes essais")) == @"D:\");
        string tmp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())), root = Path.GetPathRoot(tmp)!;
        C("dossier accessible : contrôlé comme la racine", DiskSession.CheckFolder(root, tmp) == null && DiskSession.CheckFolder(root, tmp + @"\absent-" + support) != null && DiskSession.CheckFolder("Q:\\", tmp) != null);
        C("paramètres : le plafond du profil vaut aussi en ligne de commande", Budget("sizegb=8", "seconds=60") == 2 * G && Budget("sizegb=8", "seconds=180") == 8 * G && Budget("sizegb=1", "seconds=60") == G);
        long Budget(params string[] more) { using var ctx = new WorkerContext([@"path=D:\", .. more], Stream.Null); return DiskArgs.Parse(ctx).Budget; }
    }

    /// Diagnostic du SSD : limites de température du disque lui-même, contrôleur commun à plusieurs espaces de noms.
    static void Ssd(Action<string, bool> C)
    {
        var page = new byte[48 + 4096];
        page[8 + 16] = 40; page[8 + 21] = 0x10;
        (page[48 + 266], page[48 + 267]) = (0x63, 0x01); // 355 K : 82 °C
        (page[48 + 268], page[48 + 269]) = (0x66, 0x01); // 358 K : 85 °C
        C("limites de température lues dans l'identité du contrôleur ; réponse tronquée ou nulle, limites inconnues",
            Native.ParseNvmeLimits(page, page.Length) == (82, 85) && Native.ParseNvmeLimits(page, 200) == (null, null) && Native.ParseNvmeLimits(new byte[page.Length], page.Length) == (null, null));
        Native.NvmeHealth T(int t, int? warn, int? crit, byte critical = 0) => new(critical, t, 100, 10, 3, 0, 0, 100) { WarnTempC = warn, CritTempC = crit };
        C("température : jugée avec les limites du disque, repère de 75 °C seulement à défaut",
            DiskText.Heat(T(78, 82, 85)) == null && DiskText.Heat(T(83, 82, 85))?.Weight == 2 && DiskText.Heat(T(86, 82, 85))?.Weight == 3 && DiskText.Heat(T(70, 65, null))?.Weight == 2
            && DiskText.Heat(T(76, null, null))?.Text.Contains("n'annonce pas") == true && DiskText.Heat(T(74, null, null)) == null);

        List<DevNode> nodes = [new(@"PCI\VEN_144D&DEV_A80A\1", null, "SCSIAdapter", "Contrôleur NVMe"), new(@"SCSI\DISK\A", @"PCI\VEN_144D&DEV_A80A\1", "DiskDrive", "A"), new(@"SCSI\DISK\B", @"PCI\VEN_144D&DEV_A80A\1", "DiskDrive", "B")];
        DiskInfo N(int n, string letter, string pnp, int bus = 17) => new(n, "SSD " + letter, "", 1L << 40, letter, letter + @":\", 0, 0, T(40, 82, 85, 0x04), "S" + letter) { Bus = bus, Media = "SSD", Pnp = pnp };
        List<DiskInfo> pair = [N(0, "C", @"SCSI\DISK\A"), N(1, "D", @"SCSI\DISK\B")];
        var d = Diagnosis.Build(new SystemInfo { Disks = pair, Devices = nodes }, new(), [], null, DateTime.Now);
        ComponentReport Of(string k) => d.Components.Single(c => c.Key == k);
        C("deux espaces de noms d'un même contrôleur : une seule alerte critique, l'autre volume prévenu sans panne inventée",
            Of("disk:SC").Evidence.Count(e => e.Weight >= 5) == 1 && Of("disk:SD").Evidence.All(e => e.Weight <= 1) && Of("disk:SD").Evidence.Any(e => e.Text.Contains("aussi concernées")));
        C("deux disques derrière un contrôleur RAID ou SATA : jamais confondus", Topology.SharedControllers(nodes, [N(0, "C", @"SCSI\DISK\A", 8), N(1, "D", @"SCSI\DISK\B", 8)]).Count == 0);
    }

    static bool Rejected(params string[] args)
    {
        try { using var ctx = new WorkerContext(args, Stream.Null); DiskArgs.Parse(ctx); return false; }
        catch (ArgumentException) { return true; }
    }
}
