// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Buffers.Binary;
using Saumon.Core;
using Saumon.Workers;

namespace Saumon;

/// Recette du test disque et du diagnostic SSD : entrées-sorties simulées en mémoire, horloge contrôlée, fichiers seulement dans un dossier temporaire privé.
/// Aucun vrai lecteur n'est parcouru, aucun fichier de l'utilisateur n'est lu ni écrit.
public static partial class DiskSelfTest
{
    /// Horloge de recette : avance d'un pas fixe à chaque accès.
    public sealed class Clock(double step = 0.01) : IDiskClock
    {
        public double Now;
        public bool Halt;
        public double Elapsed => Now;
        public bool Stop => Halt;
        public void Wait(double until) { if (!Halt) Now = Math.Max(Now, until); }
        public void Advance() => Now += step;
    }

    /// Fichier simulé en mémoire, sur 64 Mio au plus. Les défauts sont injectés par les délégués.
    public sealed class SimIo(Clock clock, long capacity = 64L << 20, int logical = 512, int physical = 4096) : IDiskIo
    {
        public readonly byte[] Data = new byte[capacity];
        public int LogicalSector => logical;
        public int PhysicalSector => physical;
        public long Writes, Reads;
        /// (position, demandé) → octets réellement lus ; null : lecture normale.
        public Func<long, int, int?>? ShortRead;
        /// Remplit le tampon entier avec des données correctes même si la lecture est courte (tampon trompeur).
        public bool FillWholeBuffer;
        /// Position lue réellement à la place de la position demandée (permutation de blocs).
        public Func<long, long>? Remap;
        public Func<long, int, Exception?>? Fail;
        /// Coût d'une lecture, en pas d'horloge (les lectures sans cache peuvent être plus lentes que les écritures).
        public int ReadCost = 1;
        public Func<string?>? CheckResult;
        public Func<long?>? FreeBytes;
        public string? Check() => CheckResult?.Invoke();
        public long? Free() => FreeBytes?.Invoke();
        public int Write(long at, ReadOnlySpan<byte> data)
        {
            clock.Advance(); Writes++;
            if (Fail?.Invoke(at, data.Length) is { } e) throw e;
            data.CopyTo(Data.AsSpan((int)at, data.Length));
            return data.Length;
        }
        public int Read(long at, Span<byte> data)
        {
            for (int i = 0; i < ReadCost; i++) clock.Advance();
            Reads++;
            if (Fail?.Invoke(at, data.Length) is { } e) throw e;
            long src = Remap?.Invoke(at) ?? at;
            int n = ShortRead?.Invoke(at, data.Length) ?? data.Length;
            Data.AsSpan((int)src, FillWholeBuffer ? data.Length : n).CopyTo(data);
            return n;
        }
    }

    public sealed class Sink : IDiskSink
    {
        public readonly List<(string Text, DiskFault Fault)> Errors = [];
        public readonly List<string> Notes = [], Steps = [];
        public long Ticks;
        public void Step(string text) => Steps.Add(text);
        public void Note(string text) => Notes.Add(text);
        public void Error(string text, DiskFault fault) => Errors.Add((text, fault));
        public void Update(DiskFault fault) { }
        public void Tick() => Ticks++;
        public long Sequential;
        public void SequentialRead(long bytes, double seconds) => Sequential += bytes;
    }

    public static (DiskSummary? Sum, Sink Sink, int Code, SimIo Io) Run(Action<SimIo>? setup = null, long size = 32L << 20, double seconds = 60, bool inject = false,
        string pattern = DiskPattern.V2, Clock? clock = null, Func<bool>? reference = null, double step = 0.01, long reserve = 0)
    {
        clock ??= new Clock(step);
        var io = new SimIo(clock);
        setup?.Invoke(io);
        var sink = new Sink();
        var o = new DiskOptions { Target = @"T:\", Size = size, Seconds = seconds, Seed = DiskPattern.TestSeed, Pattern = pattern, Inject = inject, Budget = 2L << 30, Profile = "recette", Reserve = reserve };
        if (reference != null) o.ReferenceCheck = reference;
        var sum = DiskEngine.Run(io, o, clock, sink);
        return (sum, sink, WorkerHost.Code(sink.Errors.Count, null, null, sum), io);
    }

    public static void Run(Action<string, bool> Check, Action<string>? info = null)
    {
        void C(string name, bool ok) => Check("Disque : " + name, ok);
        Integrity(C);
        Cleanup(C, info ?? (_ => { }));
        Limits(C);
        Inventory(C);
        DiskDiagnosis(C);
        Compatibility(C);
        Health(C);
        Protocol(C);
        Regressions(C);
        Safety(C);
        Ssd(C);
    }

    /// Partie « campagnes » : accord, plafond et octets soumis de bout en bout.
    public static void RunCampaigns(Action<string, bool> Check, Action<string> info) => Campaigns((name, ok) => Check("Disque : " + name, ok), info);

    static void Integrity(Action<string, bool> C)
    {
        C("les dix vecteurs du motif historique (graine 0x5EED5EED5EED5EED)", DiskPattern.Vectors.All(v => DiskPattern.Word(DiskPattern.TestSeed, v.Index) == v.Word));
        // Au-delà de 4 Gio, en mémoire : aucun fichier géant.
        var around4G = new byte[24];
        DiskPattern.Fill(around4G, DiskPattern.V1, DiskPattern.TestSeed, 536_870_911L * 8);
        C("frontière de 4 Gio calculée en mémoire", BinaryPrimitives.ReadUInt64LittleEndian(around4G) == 0xD617C8A7119C8203
            && BinaryPrimitives.ReadUInt64LittleEndian(around4G.AsSpan(8)) == 0x8135B022466C820E && BinaryPrimitives.ReadUInt64LittleEndian(around4G.AsSpan(16)) == 0xFEC506419B287567);

        var inj = Run(inject: true, pattern: DiskPattern.V1);
        var f = inj.Sink.Errors.Select(e => e.Fault).FirstOrDefault(x => x.Kind == DiskFault.Data);
        C("injection historique : écart à l'octet 8 389 385, attendu 0x56, lu 0x52, XOR 0x04, un bit", f is { ByteOffset: 8_389_385, Expected: 0x56, Read: 0x52, Xor: 0x04, BitsDiffering: 1 });
        C("injection : le détecteur la voit et elle reste isolée de la santé réelle", inj.Sum is { InjectDone: true, InjectSeen: true } && f?.Origin == CpuFault.Injection && inj.Code == 2);

        var rate = Run();
        C("débit : seules les relectures séquentielles complètes comptent, ni la préparation ni les petits accès", rate.Sink.Sequential > 0 && rate.Sink.Sequential % DiskEngine.Block == 0 && rate.Sink.Sequential < rate.Sum!.ReadTotal);

        // Aucune écriture : l'échéance est atteinte avant le premier bloc.
        var none = Run(clock: new Clock { Now = 59 });
        C("régression : zéro bloc écrit n'est pas un succès", none.Code == 3 && none.Sum is { Complete: false, Written: 0 });
        // Première relecture tronquée : la durée ne suffit pas à tout relire.
        var cut = Run(io => io.ReadCost = 3, size: 64L << 20, seconds: 0.5, step: 0.03);
        C("régression : première passe tronquée, résultat partiel sans succès", cut.Code == 3 && cut.Sum is { Complete: false } s1 && s1.Verified < s1.Written);
        // Lecture courte, tampon prérempli de données correctes : seuls les octets réellement lus comptent.
        var shortRead = Run(io => { io.FillWholeBuffer = true; io.ShortRead = (at, len) => at == 8L << 20 && len == 8 << 20 ? len / 2 : at == (8L << 20) + (4L << 20) ? 0 : null; });
        C("régression : seconde lecture courte sur tampon prérempli, aucune fausse comparaison",
            !shortRead.Sink.Errors.Any(e => e.Fault.Kind == DiskFault.Data) && shortRead.Sink.Errors.Any(e => e.Fault.Kind == DiskFault.Short) && shortRead.Code != 0);
        // Permutation de blocs : le bloc 2 renvoie les données du bloc 1.
        var perm = Run(io => io.Remap = at => at >= 16L << 20 && at < 24L << 20 ? at - (8L << 20) : at);
        var pf = perm.Sink.Errors.Select(e => e.Fault).FirstOrDefault(x => x.Kind == DiskFault.Data);
        C("régression : permutation de blocs détectée, avec le bloc d'origine des données", pf is { Offset: 16L << 20 } && pf.FoundBlock == 1 && perm.Code == 2);
        // Injection prévue mais jamais atteinte (un seul bloc écrit) : pas un contrôle réussi.
        var missed = Run(size: 8L << 20, inject: true);
        C("régression : injection prévue mais non effectuée, pas de succès", missed.Code == 3 && missed.Sum is { InjectPlanned: true, InjectDone: false, Complete: false });
        // Générateur de l'hôte douteux : l'écart est gardé, mais pas attribué au disque.
        var badRef = Run(io => io.Remap = at => at >= 16L << 20 && at < 24L << 20 ? at - (8L << 20) : at, reference: () => false);
        C("référence de l'hôte douteuse : écart conservé, non attribué au disque", badRef.Sink.Errors.Count > 0 && badRef.Sink.Errors.All(e => e.Fault.Origin == DiskFault.Reference) && badRef.Code == 3);
    }

    /// Fichiers réels, mais uniquement dans un dossier temporaire privé ; le registre des sessions est celui de SAUMON_DATA.
    static void Cleanup(Action<string, bool> C, Action<string> info)
    {
        string tmp = Path.GetTempPath(), root = Path.GetPathRoot(tmp)!;
        string bas = Path.Combine(tmp, "saumon-nettoyage-" + Guid.NewGuid().ToString("N")[..8]);
        string ours = Path.Combine(bas, DiskTest.FolderName), pre = Path.Combine(bas, "dossier-préexistant");
        Directory.CreateDirectory(ours);
        Directory.CreateDirectory(pre);
        string sentinel = Path.Combine(ours, "test-123.bin"), user = Path.Combine(bas, "document-utilisateur.txt");
        File.WriteAllText(sentinel, "ne pas effacer");
        File.WriteAllText(user, "données de l'utilisateur");
        void Orphan(string name) => DiskSession.Change(l => { foreach (var e in l.Where(e => e.Name == name)) e.Pid = 0x7FFFFFF0; }); // session terminée (processus disparu)
        try
        {
            // Fichier laissé par une session terminée, dans un dossier préexistant : seul ce fichier disparaît.
            var owned = DiskSession.Create(root, pre, keep: true);
            string ownedPath = owned.Path, ownedName = Path.GetFileName(ownedPath);
            owned.Handle.Dispose();
            Orphan(ownedName);
            // Fichier remplacé par un lien physique vers un document : même nom, autre identité.
            var swapped = DiskSession.Create(root, pre, keep: true);
            string swappedPath = swapped.Path;
            swapped.Handle.Dispose();
            File.Delete(swappedPath);
            Native.CreateHardLink(swappedPath, user);
            Orphan(Path.GetFileName(swappedPath));
            // Lien symbolique à la place du fichier (si Windows autorise sa création ici).
            var linked = DiskSession.Create(root, pre, keep: true);
            string linkedPath = linked.Path;
            linked.Handle.Dispose();
            File.Delete(linkedPath);
            bool symlink;
            try { File.CreateSymbolicLink(linkedPath, user); symlink = true; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { symlink = false; }
            Orphan(Path.GetFileName(linkedPath));
            // Identité incertaine : le registre parle d'un autre volume.
            var odd = DiskSession.Create(root, pre, keep: true);
            string oddPath = odd.Path;
            odd.Handle.Dispose();
            DiskSession.Change(l => { foreach (var e in l.Where(e => e.Name == Path.GetFileName(oddPath))) { e.Pid = 0x7FFFFFF0; e.Serial ^= 0xFFFF; } });
            // Autre instance encore active : sa session est ouverte, son processus vit.
            using var live = DiskSession.Create(root, pre);

            var report = DiskTest.CleanLeftovers();
            C("nettoyage : un fichier sentinelle test-123.bin, sans preuve de propriété, survit", File.Exists(sentinel));
            C("nettoyage : les dossiers préexistants survivent", Directory.Exists(ours) && Directory.Exists(pre));
            C("nettoyage : seul le fichier dont la propriété est confirmée disparaît", !File.Exists(ownedPath) && report.Deleted == 1);
            C("nettoyage : un fichier substitué (autre identité) est préservé, le document visé aussi", File.Exists(swappedPath) && File.ReadAllText(user) == "données de l'utilisateur");
            if (symlink) C("nettoyage : un lien symbolique redirigé est préservé, sa cible aussi", File.Exists(linkedPath) && File.Exists(user));
            else info("nettoyage : lien symbolique non créable sans droit particulier sur ce poste ; le cas du lien physique couvre la substitution d'identité.");
            C("nettoyage : un résidu à l'identité incertaine est préservé", File.Exists(oddPath));
            C("nettoyage : la session d'une autre instance active est préservée", File.Exists(live.Path) && report.Kept.Any(k => k.Contains("session encore en cours")));
            C("nettoyage : chaque élément préservé est expliqué", report.Kept.Count >= 3 && report.Kept.All(k => k.Contains(':')));
        }
        finally
        {
            DiskSession.Change(l => l.RemoveAll(e => e.Dir.Contains("saumon-nettoyage-", StringComparison.Ordinal)));
            try { Directory.Delete(bas, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    static void Limits(Action<string, bool> C)
    {
        foreach (var (name, l, p) in new[] { ("512n", 512, 512), ("512e", 512, 4096), ("4Kn", 4096, 4096) })
        {
            var clock = new Clock();
            var io = new SimIo(clock, logical: l, physical: p);
            long misaligned = 0;
            var sink = new Sink();
            var aligned = new AlignIo(io, a => { if (a.At % Math.Max(p, 4096) != 0 && a.Len < DiskEngine.Block || a.Len % l != 0) misaligned++; });
            var sum = DiskEngine.Run(aligned, new DiskOptions { Target = @"T:\", Size = 32L << 20, Seconds = 60, Seed = 7, Budget = 1L << 30 }, clock, sink);
            C($"secteurs {name} : essai complet, accès alignés", sum.Complete && misaligned == 0 && sum.LogicalSector == l && sum.PhysicalSector == p);
        }
        var bad = DiskEngine.Run(new SimIo(new Clock(), logical: 520, physical: 4096), new DiskOptions { Target = @"T:\", Size = 32L << 20, Seconds = 60, Budget = 1L << 30 }, new Clock(), new Sink());
        C("alignement impossible (secteur de 520 octets) : refusé avant toute écriture", bad is { End: DiskSummary.Refused, Submitted: 0, Complete: false });
        long free = 40L << 20;
        var quota = Run(io => io.FreeBytes = () => free -= 8L << 20, size: 64L << 20, reserve: 8L << 20);
        C("quota modifié pendant la préparation : arrêt avant la réserve, résultat partiel", quota.Code == 3 && quota.Sum is { End: DiskSummary.Full } q && q.Written < q.Planned && quota.Sink.Errors.Count == 0);
        var full = Run(io => io.Fail = (at, len) => at == 16L << 20 && len == DiskEngine.Block && io.Writes > 2 ? new IOException("plein", unchecked((int)0x80070070)) : null);
        C("espace insuffisant : pas une panne du disque, essai incomplet", full.Code == 3 && full.Sum!.End == DiskSummary.Full && full.Sink.Errors.Count == 0);
        int checks = 0;
        var moved = Run(io => io.CheckResult = () => ++checks > 2 ? "la lettre T:\\ désigne maintenant un autre volume" : null);
        C("volume remplacé pendant l'essai : arrêt, essai incomplet", moved.Code == 3 && moved.Sum!.End == DiskSummary.Removed && moved.Sum.Missing.Any(m => m.Contains("autre volume")));
        var denied = Run(io => io.Fail = (at, len) => at == 0 ? new UnauthorizedAccessException("refusé") : null);
        C("refus d'accès : essai impossible, aucune erreur de disque", denied.Code == 3 && denied.Sum!.End == DiskSummary.Denied && denied.Sink.Errors.Count == 0);
        var gone = Run(io => io.Fail = (at, len) => at == 8L << 20 && io.Reads > 0 ? new IOException("périphérique absent", unchecked((int)0x8007048F)) : null);
        C("support disparu pendant la relecture : signalé distinctement", gone.Sink.Errors.Any(e => e.Fault.Kind == DiskFault.Removed) && gone.Sum!.End == DiskSummary.Removed);
        var cc = new Clock();
        var capped = DiskEngine.Run(new SimIo(cc), new DiskOptions { Target = @"T:\", Size = 64L << 20, Seconds = 60, Budget = 24L << 20 }, cc, new Sink());
        C("budget d'écriture : jamais dépassé, même si la taille demandée est plus grande", capped.Submitted <= 24L << 20 && capped.Planned <= 24L << 20 && capped.Complete);
        var stopped = Run(clock: new Clock { Halt = true });
        C("arrêt avant le départ : rien d'écrit, aucun succès", stopped.Code == 3 && stopped.Sum!.Written == 0);

        var b = new WriteBudget();
        b.Cap("disk:A", 8L << 30);
        long first = b.Reserve("disk:A", 6L << 30), second = b.Reserve("disk:A", 6L << 30);
        C("budget partagé : deux partitions du même SSD n'ouvrent pas deux budgets", first == 6L << 30 && second == 2L << 30 && b.Remaining("disk:A") == 0);
        b.Cap("disk:A", 24L << 30);
        C("budget : le premier plafond vaut pour toute la campagne", b.Remaining("disk:A") == 0);
        var par = new WriteBudget();
        par.Cap("disk:B", 1L << 30);
        long granted = 0;
        Parallel.For(0, 64, _ => Interlocked.Add(ref granted, par.Reserve("disk:B", 64L << 20)));
        C("budget : réservations simultanées jamais au-delà du plafond", granted == 1L << 30 && par.Used("disk:B") == 1L << 30);
        var refund = new WriteBudget();
        refund.Cap("disk:C", 2L << 30);
        long g = refund.Reserve("disk:C", 2L << 30);
        refund.Settle("disk:C", g, null);
        C("budget : une écriture d'issue inconnue (annulation, plantage) n'est pas remboursée", refund.Remaining("disk:C") == 0);
        refund.Settle("disk:C", g, 1L << 30);
        C("budget : seul l'écart prouvé par le bilan est rendu", refund.Remaining("disk:C") == 1L << 30);

        string? Form(string root, string? folder = null) => DiskSession.CheckForm(root, folder);
        C("cible : chemins réseau, relatifs, de périphérique ou sans racine refusés",
            Form(@"\\serveur\partage\") != null && Form("C:") != null && Form(@"C:\dossier") != null && Form(@"\\?\C:\") != null && Form("disque") != null && Form(@"D:\") == null);
        C("cible : dossier sur un autre lecteur ou avec détour refusé", Form(@"D:\", @"C:\x") != null && Form(@"D:\", @"D:\a\..\b") != null && Form(@"D:\", @"D:\Essais") == null);
        bool Refused(params string[] args)
        {
            try { using var ctx = new WorkerContext(args, Stream.Null); DiskArgs.Parse(ctx); return false; }
            catch (ArgumentException) { return true; }
        }
        C("paramètres : taille hors bornes ou débordement refusés", Refused(@"path=D:\", "sizegb=1e30") && Refused(@"path=D:\", "sizegb=0") && Refused(@"path=D:\", "maxgb=-1"));
        C("paramètres : sélecteurs incompatibles ou inconnus refusés", Refused(@"path=D:\", "mode=serve", "inject") && Refused(@"path=D:\", "lecteur=D") && Refused(@"path=D:\", "depth=3") && Refused(@"path=D:\", "seed=0xZZ"));
        C("paramètres : la ligne de commande historique reste acceptée", !Refused(@"path=D:\", "sizegb=2", "seconds=60", "standalone") && !Refused(@"path=D:\", "sizegb=2", "seconds=60", "standalone", "inject"));
        var rf = new DiskFault { Kind = DiskFault.Data, Pattern = DiskPattern.V1, Seed = DiskPattern.TestSeed };
        C("rejeu : arguments acceptés, injection refusée en rejeu", !Refused([.. TestRunner.ReplayArgs(rf, @"D:\").Skip(2)]) && Refused(@"path=D:\", "mode=replay", "inject"));
        var rdef = new TestDef("disk:S1", "disk:S1", "Disque", "", 30, [("disk", @"path=D:\ mode=replay")]);
        var rres = new TestResult { Id = "disk:S1", Key = "disk:S1", Start = DateTime.Now.AddMinutes(-1), Seconds = 30, Disk = new DiskSummary { Target = @"D:\", Mode = "replay", Complete = true, Written = 256L << 20, Planned = 256L << 20, Verified = 256L << 20, WritesPlanned = 32, Submitted = 256L << 20, Passes = 1, End = DiskSummary.Done } };
        TestRunner.Conclude(rdef, rres, [TestRunner.Outcome.Finished], false, new EventHistory(), DateTime.Now);
        C("rejeu complet : aucune durée acquise", rres.Credit == 0);
    }

    /// Enveloppe d'accès qui observe chaque position et longueur.
    sealed class AlignIo(SimIo io, Action<(long At, int Len)> seen) : IDiskIo
    {
        public int LogicalSector => io.LogicalSector;
        public int PhysicalSector => io.PhysicalSector;
        public int Write(long at, ReadOnlySpan<byte> data) { seen((at, data.Length)); return io.Write(at, data); }
        public int Read(long at, Span<byte> data) { seen((at, data.Length)); return io.Read(at, data); }
    }

    static void Inventory(Action<string, bool> C)
    {
        Native.DiskId Id(int n, string serial, int bus = 17, string model = "SSD Exemple") => new(n, model, "1.0", bus, serial);
        SystemInfo.VolumeProbe V(char l, int disk, string serial, int bus = 17, params int[] extents) =>
            new(l, 100L << 30, Id(disk, serial, bus), [.. (extents.Length == 0 ? [disk] : extents).Select(d => (d, 0L, 1L << 30))]);
        SystemInfo.PhysicalProbe P(int n, string serial, int bus = 17, int? media = 4, int? health = 0, string model = "SSD Exemple") =>
            new(n, Id(n, serial, bus, model), 0, 1L << 40, $@"SCSI\DISK&VEN_X\{n}", media, health, bus);
        List<DiskInfo> M(IEnumerable<SystemInfo.VolumeProbe> v, IEnumerable<SystemInfo.PhysicalProbe> p) => SystemInfo.Merge(v, p, _ => null, _ => null, false);
        var two = M([V('C', 0, "S1"), V('D', 0, "S1")], [P(0, "S1")]);
        C("inventaire : deux partitions d'un même SSD → un seul support, deux lettres", two is [{ Letters: "CD", Testable: true, Key: "disk:S1" }]);
        var twins = M([V('C', 0, "S"), V('D', 1, "S")], [P(0, "S"), P(1, "S")]);
        C("inventaire : deux SSD identiques au même numéro de série → identités séparées, prudence signalée", twins.Count == 2 && twins.Select(d => d.Key).Distinct().Count() == 2 && twins.All(d => d.Mapping.Contains("même numéro de série")));
        var bare = M([V('C', 0, "S1")], [P(0, "S1"), P(1, "S2")]);
        C("inventaire : disque sans lettre → état seulement, jamais de test ciblé", bare.Single(d => d.Number == 1) is { Testable: false, Letters: "" } nl && nl.Untestable.Contains("aucun volume"));
        var span = M([V('E', 0, "S1", 17, 0, 1)], [P(0, "S1"), P(1, "S2")]);
        C("inventaire : volume réparti sur deux disques → test ciblé refusé", span.All(d => !d.Testable) && span.All(d => d.Mapping.Contains("réparti")));
        var raid = M([V('C', 0, "R", 8)], [P(0, "R", 8, media: null)]);
        C("inventaire : RAID ou VMD → support non identifié, type de média non deviné", raid is [{ Media: "inconnu", BusName: "RAID" } r] && r.Mapping.Contains("RAID"));
        var usb = M([V('F', 0, "U", 7)], [P(0, "U", 7, media: 4, health: null)]);
        C("inventaire : pont USB → santé masquée, état inconnu (pas sain)", usb is [{ Health: null } u] && u.Mapping.Contains("USB") && u.HealthNote.Contains("non déclaré"));
        var sata = M([V('C', 0, "H", 11)], [P(0, "H", 11, media: 3)]);
        C("inventaire : SATA n'implique pas SSD (disque dur reconnu comme tel)", sata is [{ Media: "HDD", BusName: "SATA", IsSsd: false }]);
        var sataSsd = M([V('C', 0, "Q", 11)], [P(0, "Q", 11, media: null)]);
        C("inventaire : SATA sans type déclaré → type inconnu, pas « SSD » par défaut", sataSsd is [{ Media: "inconnu", IsSsd: false }]);
        var virt = M([V('V', 0, "VHD", 15)], [P(0, "VHD", 15)]);
        C("inventaire : disque virtuel exclu", virt.Count == 0);
        var nvmeNoHealth = M([V('C', 0, "N")], [P(0, "N")]);
        C("inventaire : journal NVMe illisible → raison donnée, santé inconnue", nvmeNoHealth[0].HealthNote.Contains("illisible") && nvmeNoHealth[0].Nvme == null);
        var hdd = SystemInfo.Merge([V('C', 0, "H", 11)], [P(0, "H", 11, media: 3)], _ => throw new InvalidOperationException("journal NVMe lu sur un disque dur"), _ => new(30, 7, 0, 0, 100), false);
        C("inventaire : disque dur → parcours existant, aucun indicateur d'usure de SSD", hdd[0] is { Nvme: null, Counters.WearPct: null });

        // Niveaux d'intervention : l'état du support par défaut, sans écriture ; le test sur fichier seulement sur choix explicite.
        var sys = new SystemInfo { Disks = bare };
        var plan = TestDef.Plan(sys, Depth.Standard);
        C("niveaux : « État du support » par défaut, aucun processus d'écriture", plan.Where(t => t.Key.StartsWith("disk:", StringComparison.Ordinal)).All(t => t.Workers.Length == 0 && t.Profile == "état"));
        var chosen = TestDef.Plan(sys, Depth.Standard, diskLevels: new Dictionary<string, DiskLevel> { ["disk:S1"] = DiskLevel.File, ["disk:S2"] = DiskLevel.File }, diskSeconds: 1800);
        var file = chosen.Single(t => t.Key == "disk:S1");
        C("niveaux : test sur fichier choisi → profil Étendu, plafond 24 Gio transmis", file is { Seconds: 1800, Profile: "Étendu" } && file.Workers[0].Args.Contains("maxgb=24") && file.Workers[0].Args.Contains(@"path=C:\"));
        C("niveaux : disque sans lettre → reste en consultation même si le test est demandé", chosen.Single(t => t.Key == "disk:S2").Workers.Length == 0);
        C("profils SSD : 1, 3, 12, 30, 60 min avec plafonds 2, 8, 24, 24, 24 Gio",
            DiskProfile.All.Select(p => (p.Seconds, p.Cap >> 30)).SequenceEqual([(60, 2L), (180, 8L), (720, 24L), (1800, 24L), (3600, 24L)]));
        C("plan : charge combinée renommée, sans crédit transféré à la carte mère", plan.Single(t => t.Id == "power").Key == "power" && plan.Single(t => t.Id == "board") is { Key: "platform", Workers.Length: 0, Profile: "analyse passive" });

        // Garde-fous d'écriture.
        var d0 = two[0];
        Native.NvmeHealth H(byte warning = 0, ulong media = 0, byte spare = 100) => new(warning, 40, spare, 10, 3, 1, media, 100);
        C("écritures bloquées : alerte critique", DiskSafety.WriteBlock(d0, H(warning: 0x04), null) is { } w1 && w1.Contains("sauvegardez"));
        C("écritures bloquées : lecture seule", DiskSafety.WriteBlock(d0, H(warning: 0x08), null)!.Contains("lecture seule"));
        C("écritures bloquées : nouvelles erreurs d'intégrité depuis le relevé précédent", DiskSafety.WriteBlock(d0, H(media: 3), H(media: 2)) != null && DiskSafety.WriteBlock(d0, H(media: 3), H(media: 3)) == null);
        C("écritures bloquées : santé Windows mauvaise ; santé inconnue n'est pas une panne", DiskSafety.WriteBlock(d0 with { Health = 2 }, null, null) != null && DiskSafety.WriteBlock(d0 with { Health = null }, null, null) == null);
        C("écritures bloquées : support non testable (cible ambiguë)", DiskSafety.WriteBlock(span[0], null, null) != null);
        C("annonce avant test : cible, durée, octets maximum et espace laissé", DiskSafety.Announce(d0, WriteApproval.Limit(DiskProfile.All[1].Cap, 40L << 30, 5L << 30).Cap, "3 min", 5L << 30) is { } a && a.Contains(@"C:\") && a.Contains("3 min") && a.Contains("au plus") && a.Contains("laissés libres"));

        // Consultation : « État relevé », jamais un test réussi, jamais de crédit.
        var observed = new TestResult { Id = "disk:S1", Key = "disk:S1", Title = "Disque", Status = TestStatus.Inventory, Start = DateTime.Now.AddHours(-1), Seconds = 1, Credit = 0, Disk = new DiskSummary { Mode = "state" } };
        var dg = Diagnosis.Build(new SystemInfo { Disks = two }, new(), [observed], null, DateTime.Now);
        C("consultation : statut « État relevé, sans test », aucune durée acquise", Report.StatusText(TestStatus.Inventory).Contains("sans test") && dg.Components.Single(c => c.Key == "disk:S1").Verdict == Verdict.Untested);
    }

    static void DiskDiagnosis(Action<string, bool> C)
    {
        var start = DateTime.Now.AddHours(-2);
        List<DiskInfo> disks = [new(0, "SSD", "", 1L << 40, "C", @"C:\", 0, 0, null, "SA") { Bus = 17, Media = "SSD" }];
        TestResult R(params DiskFault[] f)
        {
            var r = new TestResult { Id = "disk:SA", Key = "disk:SA", Title = "Disque", Start = start, Seconds = 180, Status = f.Length > 0 ? TestStatus.Errors : TestStatus.Ok, Disk = new DiskSummary { Target = @"C:\", Mode = "full" } };
            foreach (var x in f) r.Errors.Add(new("disk:SA", DiskText.Fault(x)) { Kind = x.Kind, Disk = x });
            return r;
        }
        DiskFault F(string origin = "", string reread = "identique : écart persistant") => new() { Id = 1, Kind = DiskFault.Data, Origin = origin, ByteOffset = 8_389_385, Block = 1, Requested = 8 << 20, Received = 8 << 20, Expected = 0x56, Read = 0x52, BitsDiffering = 1, BytesDiffering = 1, Reread = reread, Pattern = "v1", Seed = DiskPattern.TestSeed };
        ComponentReport Of(Diagnosis d, string k) => d.Components.First(c => c.Key == k);
        Diagnosis D(List<DiskInfo>? dl = null, params TestResult[] r) => Diagnosis.Build(new SystemInfo { Disks = dl ?? disks }, new(), [.. r], null, DateTime.Now);
        var inj = D(null, R(F(CpuFault.Injection)));
        C("diagnostic : injection volontaire retrouvée, jamais imputée au disque", Of(inj, "disk:SA").Evidence.Count == 0);
        var host = D(null, R(F(DiskFault.Reference)));
        C("diagnostic : référence de l'hôte fausse → disque non accusé, résultats suspendus", Of(host, "disk:SA").Evidence.Count == 0 && Of(host, "cpu").Evidence.Any(e => e.Text.Contains("pas attribués au disque")));
        var real = D(null, R(F()));
        var ev = Of(real, "disk:SA").Evidence.SingleOrDefault(e => e.Weight == 10);
        C("diagnostic : donnée relue fausse → preuve sur le disque, position, attendu, lu, consigne de sauvegarde",
            ev != null && ev.Text.Contains("0x56") && ev.Text.Contains("0x52") && ev.Text.Contains("Sauvegardez") && ev.Solidity.Contains("reproduit"));
        var once = D(null, R(F(reread: "correcte : écart passager")));
        C("diagnostic : écart non reproduit à la relecture → dit tel quel", Of(once, "disk:SA").Evidence.Any(e => e.Solidity.Contains("non reproduit")));
        var critical = disks.Select(x => x with { Nvme = new(0x04, null, 100, 10, 3, null, null, null) }).ToList();
        var cd = Diagnosis.Build(new SystemInfo { Disks = critical }, new(), [], null, DateTime.Now,
            Saumon.Core.Period.Resolve(new PeriodFile { Resets = [new ResetEntry { Id = "r1", At = Saumon.Core.Period.ToUtc(DateTime.Now.AddMinutes(-30)), Disks = [new DiskBaseline("disk:SA", "SA", 2)] }] }, PeriodState.Active, Saumon.Core.Period.ToUtc(DateTime.Now)));
        C("diagnostic : alerte critique active visible après une réinitialisation, compteur illisible sans plantage",
            Of(cd, "disk:SA").Evidence.Any(e => e.Text.Contains("alerte critique") && e.Text.Contains("bloquées")) && Of(cd, "disk:SA").Evidence.Any(e => e.Text.Contains("évolution inconnue") || e.Text.Contains("illisible")));
        var worn = disks.Select(x => x with { Nvme = new(0, 40, 100, 10, 120, 0, 0, 100) }).ToList();
        C("diagnostic : endurance au-delà de 100 % → attention, pas une preuve de panne", Of(D(worn), "disk:SA").Evidence.Single() is { Weight: 2 } w && w.Text.Contains("pas une preuve"));
        var sim = R(F());
        sim.Disk!.Simulated = true;
        C("diagnostic : essai simulé jamais compté", Of(D(null, sim), "disk:SA").Evidence.Count == 0);

        // Restitution : jamais de numéro de série brut, couverture réelle annoncée.
        var gone = R(F());
        gone.Key = gone.Id = "disk:NUMSERIE123";
        string html = Report.Html(new SystemInfo { Disks = disks }, D(null, gone, R()), [gone]);
        C("rapport : aucun numéro de série brut d'un disque disparu", !html.Contains("NUMSERIE123"));
        var cover = new DiskSummary { Mode = "full", Written = 8L << 30, Verified = 8L << 30, ReadTotal = 56L << 30, Passes = 7, Planned = 8L << 30, Complete = true };
        C("rapport : couverture réelle (distincts vérifiés, lectures cumulées, passes)", DiskText.Summary(cover).First().Contains("8 Gio") && DiskText.Summary(cover).First().Contains("56 Gio") && DiskText.Summary(cover).First().Contains("7 passes"));
    }

    static void Compatibility(Action<string, bool> C)
    {
        // Résultat disque écrit par la 0.1.2 : ni bilan, ni défaut détaillé.
        var old = Store.Decode("""[{"Id":"disk:S0","Title":"Disque Ancien (C:)","Key":"disk:S0","Status":1,"Start":"2026-12-10T10:00:00+01:00","Seconds":180.2,"LastStep":"relecture","Errors":[{"Key":"disk:S0","Text":"Donnée différente à 1,2 Go","Core":-1}],"Notes":[]},{"Id":"power","Title":"Alimentation et carte mère","Key":"power","Status":0,"Start":"2026-12-10T11:00:00+01:00","Seconds":360,"LastStep":"x","Errors":[],"Notes":[]}]""");
        C("compatibilité 0.1.2 : résultat disque relu sans bilan ni défaut inventé", old is [{ Disk: null, Board: null, Status: TestStatus.Errors }, { Key: "power" }] && old[0].Errors[0].Disk == null);
        List<DiskInfo> disks = [new(0, "Ancien", "", 1L << 40, "C", @"C:\", 0, 0, null, "S0")];
        var d = Diagnosis.Build(new SystemInfo { Disks = disks }, new(), old, null, DateTime.Now);
        C("compatibilité 0.1.2 : ancienne erreur disque toujours comptée", d.Components.Single(c => c.Key == "disk:S0").Evidence.Any(e => e.Weight >= 5));
        C("compatibilité 0.1.2 : charge combinée gardée sous « power », rien transféré à la carte mère", d.Components.All(c => c.Key != "platform"));
        string html = Report.Html(new SystemInfo { Disks = disks }, d, old);
        C("compatibilité 0.1.2 : rapport produit", html.Contains("</html>") && html.Contains("1,2 Go"));
        var again = Store.Decode(Store.Encode(old));
        C("compatibilité : réécriture sans champ inventé", again[0].Disk == null && again[0].Errors[0].Disk == null && again[1].Board == null);

        // Campagne interrompue pendant l'essai disque : arrêt du PC constaté, rien d'acquis, aucune reprise automatique des écritures.
        var now = DateTime.Now;
        var run = new RunningTest { Id = "disk:S0", Key = "disk:S0", Title = "Disque", Profile = "Standard", Planned = 180, Step = @"C:\ relecture, passe 2", Start = now.AddMinutes(-3), Updated = now.AddMinutes(-1) };
        C("campagne interrompue : arrêt du PC enregistré, aucune durée acquise", Store.Recover(run, now) is { Status: TestStatus.PcCrash, Credit: 0, Disk: null });

        // Fenêtre, historique et --report : mêmes lignes, échappées dans le rapport.
        var r = new TestResult { Id = "disk:S0", Key = "disk:S0", Title = "Disque <Ancien>", Start = now.AddHours(-1), Seconds = 180, Status = TestStatus.Ok, Credit = 180,
            Disk = new DiskSummary { Mode = "full", Written = 2L << 30, Verified = 2L << 30, ReadTotal = 6L << 30, Passes = 3, Planned = 2L << 30, Complete = true, Limits = ["note <b>"] } };
        string page = Report.Html(new SystemInfo { Disks = disks }, Diagnosis.Build(new SystemInfo { Disks = disks }, new(), [r], null, now), [r]);
        C("restitution : chaque ligne de l'historique figure dans le rapport, échappée", DiskText.Lines(r).All(l => page.Contains(System.Net.WebUtility.HtmlEncode(l))) && !page.Contains("<b>"));
    }

    static void Health(Action<string, bool> C)
    {
        const int head = 48;
        // Réponse telle que le pilote la rend : en-tête, descripteur de protocole (décalage 40, longueur 512), page de santé.
        byte[] Page(Action<byte[]> set) { var b = new byte[head + 512]; b[8 + 16] = 40; b[8 + 21] = 2; set(b); return b; }
        // Avertissement critique valide (lecture seule), température absente.
        var noTemp = Page(b => { b[head] = 0x08; b[head + 3] = 100; b[head + 4] = 10; b[head + 5] = 3; });
        var h1 = Native.ParseNvmeHealth(noTemp, noTemp.Length);
        C("régression : température absente avec alerte valide, l'alerte reste lue", h1 is { CriticalWarning: 0x08, TemperatureC: null, ReadOnly: true });
        // Compteur d'erreurs d'intégrité au-delà de 64 bits : 2⁶⁴ + 1.
        var big = Page(b => { b[head + 1] = 0x2C; b[head + 2] = 0x01; b[head + 160] = 1; b[head + 168] = 1; });
        var h2 = Native.ParseNvmeHealth(big, big.Length);
        C("régression : compteur au-delà de 64 bits conservé sans troncature", h2?.MediaErrors?.ToString() == "18446744073709551617");
        // Réponse tronquée : les champs reçus restent lus, les autres sont inconnus (jamais zéro).
        var part = Page(b => { b[head] = 0x01; b[head + 1] = 0x2C; b[head + 2] = 0x01; b[head + 3] = 5; b[head + 4] = 10; b[head + 5] = 104; });
        var h3 = Native.ParseNvmeHealth(part, head + 100);
        C("régression : structure tronquée, champs reçus gardés et compteurs absents inconnus", h3 is { CriticalWarning: 0x01, SparePct: 5, UsedPct: 104, MediaErrors: null, PowerOnHours: null });
        var lying = Page(b => { b[head] = 0x04; b[8 + 16] = 0xF0; b[8 + 17] = 0x0F; });
        C("santé : descripteur annonçant des données hors de la réponse refusé, rien d'inventé", Native.ParseNvmeHealth(lying, lying.Length) == null);
        var full = Page(b => { b[head + 1] = 0x2C; b[head + 2] = 0x01; b[head + 5] = 120; b[head + 48] = 10; b[head + 112] = 3; b[head + 192] = 7; });
        var h4 = Native.ParseNvmeHealth(full, full.Length);
        C("santé : unités de données de 512 000 octets, usure au-delà de 100 % lue telle quelle", h4 is { UsedPct: 120, TemperatureC: 27, WarningTempMinutes: 7 } && h4.BytesWritten == 5_120_000 && h4.PowerCycles == 3);
        C("santé : usure au-delà de 100 % signalée sans parler de panne", DiskText.Health(h4!).Any(l => l.Contains("120 %") && l.Contains("pas une preuve")));
        C("santé : température et compteurs absents affichés « inconnue », jamais 0", DiskText.Health(h1!).Any(l => l.Contains("Température : inconnue")) && DiskText.Health(h3!).Any(l => l.Contains("non reçu")));
        C("santé : évolution d'un compteur remis à zéro déclarée inconnue", DiskText.Delta("Erreurs", 5, 2)!.Contains("inconnue") && DiskText.Delta("Erreurs", null, 2)!.Contains("inconnue") && DiskText.Delta("Erreurs", 2, 2) == null);
        // État de santé absent de Windows : inconnu, jamais « sain ».
        int? health = SystemInfo.HealthOf(new Dictionary<int, int>(), 3);
        C("régression : santé absente déclarée inconnue, pas saine", health == null);
        // Historique : un numéro Windows réutilisé ne suffit pas à rattacher d'anciens résultats à un autre disque.
        List<TestResult> old = [new() { Id = "disk:1", Key = "disk:1", Status = TestStatus.Errors, Errors = [new("disk:1", "x")] }];
        Store.MigrateDiskKeys(old, [new(1, "B", "", 0, "D", @"D:\", 3, 0, null, "S")]);
        C("régression : aucun historique transféré sur la seule base d'un numéro Windows", old[0].Key == "disk:1");
    }

    static void Protocol(Action<string, bool> C)
    {
        var bare = new TestResult();
        C("régression : sortie 0 du test disque sans bilan refusée", TestRunner.Assess("disk", "disk:X", 0, false, false, true, 0, "", bare) != TestRunner.Outcome.Finished);
        var def = new TestDef("disk:X", "disk:X", "Disque X", "", 180, [("disk", @"path=X:\ sizegb=8")]);
        var partial = new TestResult { Id = def.Id, Key = def.Key, Start = DateTime.Now, Seconds = 181, Disk = new DiskSummary { Target = @"X:\", Written = 8L << 30, Verified = 2L << 30, Complete = false } };
        TestRunner.Conclude(def, partial, [TestRunner.Outcome.Finished], false, new EventHistory(), DateTime.Now);
        C("régression : durée écoulée sans couverture complète, aucun crédit", partial.Credit == 0);
        var sys = new SystemInfo { Disks = [] };
        var plan = TestDef.Plan(sys, Depth.Standard);
        C("régression : le test combiné ne se présente plus comme un test de la carte mère", plan.First(t => t.Id == "power").Title == "Alimentation et stabilité sous charge combinée");
        C("régression : parcours « Carte mère et interconnexions » distinct", plan.Any(t => t.Key == "platform" && t.Workers.Length == 0));
    }
}
