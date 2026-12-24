// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using Saumon.Core;

namespace Saumon.Workers;

/// Accès au fichier temporaire. Les longueurs renvoyées sont celles que le système a réellement traitées.
public interface IDiskIo
{
    int LogicalSector { get; }
    int PhysicalSector { get; }
    int Write(long at, ReadOnlySpan<byte> data);
    int Read(long at, Span<byte> data);
    /// Contrôle de la cible pendant l'essai (même volume, même fichier) : null si tout va bien, sinon la raison d'arrêter.
    string? Check() => null;
    /// Octets encore disponibles pour l'utilisateur sur le volume, ou null si inconnu.
    long? Free() => null;
    /// Voie d'entrée-sortie réellement utilisée.
    string Mode => "simulée";
}

/// Lectures réellement concurrentes (entrées-sorties avec chevauchement). Absent : la profondeur de file 4 n'est pas mesurée, et c'est dit.
public interface IDiskQueue
{
    Task<int> ReadAsync(long at, Memory<byte> data);
}

/// Horloge et arrêt du test : réelle dans le processus de test, contrôlée dans la recette.
public interface IDiskClock
{
    double Elapsed { get; }
    bool Stop { get; }
    void Wait(double until);
}

/// Messages vers l'application. Error transmet la première observation avant tout nouvel essai ; Update la complète ensuite.
public interface IDiskSink
{
    void Step(string text);
    void Note(string text);
    void Error(string text, DiskFault fault);
    void Update(DiskFault fault);
    void Tick();
    /// Relecture séquentielle complète : octets et secondes passées dans la lecture.
    void SequentialRead(long bytes, double seconds);
}

public delegate void PatternFill(Span<byte> buf, string pattern, ulong seed, long offset);

public sealed class DiskOptions
{
    public string Target { get; set; } = "";
    /// Taille demandée : plafond, jamais objectif à tout prix. Le plan est figé après un court étalonnage, puis annoncé.
    public long Size { get; set; }
    /// Taille minimale du plan (256 Mio pour le profil complet).
    public long Min { get; set; } = DiskEngine.Block;
    public double Seconds { get; set; }
    public ulong Seed { get; set; }
    public string Pattern { get; set; } = DiskPattern.V2;
    public bool Inject { get; set; }
    /// Octets que l'application peut envoyer sur ce support pendant cette campagne (réessais et préparation compris).
    public long Budget { get; set; }
    /// Espace libre à ne jamais entamer pendant la préparation.
    public long Reserve { get; set; }
    public string Profile { get; set; } = "";
    /// Profondeur de file maximale (1 ou 4). 4 seulement si l'accès concurrent existe vraiment.
    public int Depth { get; set; } = 1;
    /// Disque à plateaux : relectures en ligne, dans un sens puis dans l'autre, et peu d'accès dispersés.
    public bool Rotating { get; set; }
    /// Repos avant la relecture différée, en secondes (0 : pas de relecture différée).
    public double Rest { get; set; }
    /// Contrôle du générateur de l'hôte avant de juger un écart ; remplaçable par la recette.
    public Func<bool> ReferenceCheck { get; set; } = DiskPattern.SelfCheck;
    /// Générateur du motif ; la recette le remplace pour simuler un processeur qui se trompe.
    public PatternFill Fill { get; set; } = DiskPattern.Fill;
    /// Mode « serve » (parcours carte mère) : le coordinateur dit quand relire. Vrai : relectures en pause, le fichier reste ouvert et intact.
    public Func<bool>? Paused { get; set; }
}

/// Protocole du test disque, sans accès direct au système : la recette le pilote avec des entrées-sorties simulées.
/// Écriture par blocs alignés de 8 Mio, relecture complète, relectures inversées et permutées, accès aléatoires et franchissements de frontières.
/// Aucun succès sans écriture ni sans première passe complète ; un octet non relu ne prouve jamais rien.
public static unsafe class DiskEngine
{
    public const int Block = 8 << 20;
    const int MaxDetailed = 50;

    public static DiskSummary Run(IDiskIo io, DiskOptions o, IDiskClock clock, IDiskSink sink)
    {
        var s = new DiskSummary
        {
            Target = o.Target, Pattern = o.Pattern, Seed = o.Seed, Profile = o.Profile, LogicalSector = io.LogicalSector, PhysicalSector = io.PhysicalSector,
            Budget = o.Budget, InjectPlanned = o.Inject, IoMode = io.Mode,
        };
        int ls = io.LogicalSector, ps = io.PhysicalSector;
        if (ls < 512 || !BitOperations.IsPow2(ls) || ps < ls || !BitOperations.IsPow2(ps) || ps > 1 << 16)
            return Refuse(s, $"tailles de secteur incohérentes (logique {ls}, physique {ps}) : alignement impossible, aucune écriture");
        if (o.Pattern is not (DiskPattern.V1 or DiskPattern.V2)) return Refuse(s, $"motif inconnu : {o.Pattern}");
        long cap = Math.Min(o.Size, o.Budget) / Block * Block;
        if (cap < Block) return Refuse(s, "taille ou budget d'écriture inférieur à un bloc de 8 Mio");
        // Les accès aléatoires restent alignés sur la plus grande des unités : secteur physique ou page de 4 Kio.
        int align = Math.Max(ps, DiskPattern.Page);

        var hist = new Dictionary<(string, int, int), Hist>();
        void Record(string op, int size, int depth, double ms, long bytes)
        {
            if (!hist.TryGetValue((op, size, depth), out var h)) hist[(op, size, depth)] = h = new Hist();
            h.Add(ms, bytes);
        }

        // Parcours carte mère : une mesure à part pour chaque reprise de lecture, sur le même fichier.
        var rounds = new SortedDictionary<int, Hist>();
        int round = 0;
        byte* w = null, r = null, r2 = null;
        try
        {
            w = (byte*)NativeMemory.AlignedAlloc(Block, 4096);
            r = (byte*)NativeMemory.AlignedAlloc(Block, 4096);
            r2 = (byte*)NativeMemory.AlignedAlloc(Block, 4096);
            var faults = 0;
            bool stopAll = false;
            // Vrai après une vérification dont toute la plage demandée a été reçue et retrouvée identique : c'est la seule chose qui compte comme couverture.
            bool matched = false;

            // Calcul des données attendues : temps du processeur compté à part, jamais dans les débits du disque.
            void Compute(byte* buf, int len, long at)
            {
                double t0 = clock.Elapsed;
                o.Fill(new Span<byte>(buf, len), o.Pattern, o.Seed, at);
                s.CpuSeconds += clock.Elapsed - t0;
                s.CpuBytes += len;
            }

            bool Expired() => clock.Stop || clock.Elapsed >= o.Seconds || stopAll;
            void Timed(double ms, string what)
            {
                s.SlowestMs = Math.Max(s.SlowestMs, ms);
                if (ms <= 3000) return;
                s.Stalls++;
                if (s.Stalls <= 20) sink.Error($"{o.Target} : le disque s'est figé {ms / 1000:F1} s pendant {what}. Retard sans donnée fausse : ce n'est pas une corruption",
                    new DiskFault { Id = ++faults, Kind = DiskFault.Stall, Target = o.Target, Ms = ms, Pattern = o.Pattern, Seed = o.Seed });
            }
            // Échec d'entrée-sortie : classé, jamais confondu avec une donnée fausse. Espace plein, accès refusé : pas une panne du disque.
            void Failed(Exception e, long at, int len, string what)
            {
                int code = e.HResult & 0xFFFF;
                (string end, string kind, bool hardware) = e switch
                {
                    UnauthorizedAccessException => (DiskSummary.Denied, "", false),
                    IOException when code is 112 or 39 or 1295 => (DiskSummary.Full, "", false), // disque plein, quota
                    IOException when code is 5 => (DiskSummary.Denied, "", false),
                    IOException when code is 21 or 55 or 1167 or 1110 => (DiskSummary.Removed, DiskFault.Removed, true),
                    OperationCanceledException => (DiskSummary.Stopped, "", false),
                    _ => (DiskSummary.IoError, DiskFault.Io, true),
                };
                s.End = end;
                stopAll = true;
                if (!hardware) { s.Missing.Add($"{what} à {DiskSummary.Size(at)} : {end} ({e.Message})"); return; }
                s.IoErrors++;
                sink.Error($"{o.Target} : {(kind == DiskFault.Removed ? "le support ne répond plus ou a disparu" : $"erreur d'entrée-sortie {code}")} pendant {what} à {DiskSummary.Size(at)} ({e.Message})",
                    new DiskFault { Id = ++faults, Kind = kind, Target = o.Target, Offset = at, Block = at / Block, Requested = len, Pattern = o.Pattern, Seed = o.Seed, Note = e.Message });
            }
            bool TargetChanged()
            {
                if (io.Check() is not { } why) return false;
                s.End = DiskSummary.Removed;
                s.Missing.Add($"cible modifiée pendant l'essai : {why}");
                stopAll = true;
                return true;
            }

            const string Sequential = "lecture séquentielle";
            // Mode serve : attente du coordinateur avant toute lecture, hors chronométrage (une pause n'est ni un retard ni un blocage).
            void Gate() { bool waited = false; while (o.Paused?.Invoke() == true && !Expired()) { waited = true; clock.Wait(clock.Elapsed + 0.2); } if (waited) round++; }

            // Lecture complète d'une plage : une lecture courte est complétée tant que le système l'accepte, sinon signalée.
            int ReadFull(byte* buf, long at, int len)
            {
                new Span<byte>(buf, len).Fill(0xA5); // octets non lus jamais confondus avec des données relues
                int got = 0;
                while (got < len)
                {
                    int n = io.Read(at + got, new Span<byte>(buf + got, len - got));
                    if (n <= 0 || n > len - got || n % ls != 0) break;
                    got += n;
                }
                return got;
            }

            // Compare une plage relue. Renvoie faux si le test doit s'arrêter (donnée fausse réelle).
            bool Verify(long at, int len, string op, int depth = 1, byte* buf = null, int got = -1, double ms = -1)
            {
                buf = buf == null ? r : buf;
                matched = false;
                if (got < 0)
                {
                    Gate();
                    double t0 = clock.Elapsed;
                    try { got = ReadFull(buf, at, len); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Failed(e, at, len, "une lecture"); return false; }
                    ms = (clock.Elapsed - t0) * 1000;
                }
                Record(op, len, depth, ms, got);
                if (o.Paused != null && op == Sequential) { if (!rounds.TryGetValue(round, out var h)) rounds[round] = h = new Hist(); h.Add(ms, got); }
                Timed(ms, "une lecture");
                s.ReadTotal += got;
                sink.Tick();
                if (op == Sequential && got == len) sink.SequentialRead(got, ms / 1000);
                Compute(w, len, at);
                double c0 = clock.Elapsed;
                bool equal = new ReadOnlySpan<byte>(buf, got).SequenceEqual(new ReadOnlySpan<byte>(w, got));
                s.CpuSeconds += clock.Elapsed - c0;
                if (!equal && !Mismatch(at, len, got, buf)) return false;
                if (got == len) return matched = true;
                s.ShortReads++;
                if (faults < MaxDetailed)
                    sink.Error($"{o.Target} : lecture courte à {DiskSummary.Size(at)} ({got} octets reçus sur {len}). La partie reçue est correcte ; le reste n'est pas vérifié et ne compte pas",
                        new DiskFault { Id = ++faults, Kind = DiskFault.Short, Target = o.Target, Offset = at, Block = at / Block, Requested = len, Received = got, Pattern = o.Pattern, Seed = o.Seed, Reread = "non faite" });
                return true;
            }

            DiskFault Describe(ReadOnlySpan<byte> exp, ReadOnlySpan<byte> seen, int first, string origin, long at)
            {
                long bits = 0, bytes = 0;
                for (int i = first; i < seen.Length; i++) if (seen[i] != exp[i]) { bytes++; bits += BitOperations.PopCount((uint)(seen[i] ^ exp[i])); }
                return new DiskFault
                {
                    Id = ++faults, Kind = DiskFault.Data, Origin = origin, Target = o.Target, Offset = at, Block = at / Block, Requested = exp.Length, Received = seen.Length, Pattern = o.Pattern,
                    Seed = o.Seed, ByteOffset = at + first, Expected = exp[first], Read = seen[first], BitsDiffering = bits, BytesDiffering = bytes,
                };
            }

            // Relecture indépendante, dans un autre tampon : elle complète la première observation, déjà transmise.
            void Reread(DiskFault f, long at, int len, int got, byte* buf)
            {
                try
                {
                    int again = ReadFull(r2, at, len);
                    s.ReadTotal += again;
                    var second = new ReadOnlySpan<byte>(r2, again);
                    f.Reread = again < len ? "impossible (lecture courte)"
                        : second[..got].SequenceEqual(new ReadOnlySpan<byte>(buf, got)) ? "identique : écart persistant"
                        : second.SequenceEqual(new ReadOnlySpan<byte>(w, len)) ? "correcte : écart passager"
                        : "différente des deux";
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { f.Reread = $"impossible ({e.Message})"; }
                sink.Update(f);
            }

            bool Mismatch(long at, int len, int got, byte* buf)
            {
                var exp = new Span<byte>(w, len);
                var seen = new ReadOnlySpan<byte>(buf, got);
                // L'erreur volontaire est un octet précis et un seul bit. Elle est retirée de la comparaison : tout autre écart de la même plage reste un vrai écart.
                long mark = Block + 777 - at;
                if (o.Inject && mark >= 0 && mark < got && (seen[(int)mark] ^ exp[(int)mark]) == 4)
                {
                    int m = (int)mark;
                    if (!s.InjectSeen)
                    {
                        s.InjectSeen = true;
                        var one = Describe(exp[..(m + 1)], seen[..(m + 1)], m, CpuFault.Injection, at);
                        (one.Requested, one.Received) = (len, got);
                        sink.Error($"{o.Target} : erreur volontaire retrouvée à l'octet {one.ByteOffset:N0} du fichier temporaire (bloc {one.Block}), comme prévu", one);
                        Reread(one, at, len, got, buf);
                    }
                    exp[m] ^= 4;
                    if (seen.SequenceEqual(exp[..got])) return true;
                }
                int first = 0;
                while (first < got && seen[first] == exp[first]) first++;
                long abs = at + first;
                // L'hôte est contrôlé avant d'accuser le disque : valeurs connues, puis même plage recalculée dans un autre tampon.
                Compute(r2, len, at);
                bool refOk = o.ReferenceCheck() && r2[first] == exp[first];
                var f = Describe(exp, seen, first, refOk ? CpuFault.Divergence : DiskFault.Reference, at);
                // Motif v2 : le repère de la page lue dit d'où viennent les données.
                if (o.Pattern == DiskPattern.V2)
                {
                    int page = first / DiskPattern.Page * DiskPattern.Page;
                    if (page + 8 <= got)
                    {
                        long from = DiskPattern.DecodeMarker(o.Seed, BinaryPrimitives.ReadUInt64LittleEndian(seen[page..]));
                        long expected = (at + page) / DiskPattern.Page;
                        if (from >= 0 && from != expected) f.FoundBlock = from * DiskPattern.Page / Block;
                    }
                }
                if (f.Origin == DiskFault.Reference) s.ReferenceFaults++;
                else s.DataFaults++;
                string where = $"à l'octet {abs:N0} du fichier temporaire (bloc {at / Block})";
                string text = f.Origin == DiskFault.Reference
                    ? $"{o.Target} : écart {where}, mais le calcul de référence de l'hôte est douteux : écart conservé, non attribué au disque"
                    : $"{o.Target} : données relues différentes {where} : attendu 0x{f.Expected:X2}, lu 0x{f.Read:X2}, {f.BitsDiffering} bit(s) différent(s)" + (f.FoundBlock >= 0 ? $", données du bloc {f.FoundBlock} lues à la place" : "");
                sink.Error(text, f); // première observation transmise avant tout nouvel essai
                Reread(f, at, len, got, buf);
                // Risque d'intégrité : aucune charge supplémentaire. La sauvegarde passe avant tout nouvel essai.
                s.End = f.Origin == DiskFault.Reference ? DiskSummary.HostDoubt : DiskSummary.Integrity;
                stopAll = true;
                return false;
            }

            // 1. Étalonnage puis plan figé et annoncé : la cible n'est plus jamais réduite ensuite.
            long planned = cap;
            sink.Step($"{o.Target} préparation du fichier temporaire");
            bool Write(long at)
            {
                if (s.Submitted + Block > o.Budget) { s.Missing.Add("budget d'écriture atteint"); return false; }
                if (o.Reserve > 0 && io.Free() is { } free && free - Block < o.Reserve)
                {
                    s.End = DiskSummary.Full;
                    s.Missing.Add($"espace libre passé sous la réserve de {DiskSummary.Size(o.Reserve)} pendant la préparation");
                    return false;
                }
                // Calculées deux fois et comparées avant l'envoi : un processeur qui se trompe ici ferait accuser le disque à la relecture.
                Compute(w, Block, at);
                Compute(r2, Block, at);
                var ready = new ReadOnlySpan<byte>(w, Block);
                var twice = new ReadOnlySpan<byte>(r2, Block);
                if (!ready.SequenceEqual(twice))
                {
                    int diff = ready.CommonPrefixLength(twice);
                    s.ReferenceFaults++;
                    var f = Describe(ready, twice, diff, DiskFault.Reference, at);
                    f.Reread = "sans objet : rien n'a été écrit";
                    sink.Error($"{o.Target} : le processeur a calculé deux valeurs différentes pour la même donnée, avant toute écriture de ce bloc. Le disque n'est pas en cause ; essai arrêté", f);
                    s.End = DiskSummary.HostDoubt;
                    stopAll = true;
                    return false;
                }
                bool inject = o.Inject && at == Block;
                if (inject) w[777] ^= 4;
                s.Submitted += Block; // réservé avant soumission : une écriture d'issue inconnue n'est jamais remboursée
                double t0 = clock.Elapsed;
                int n;
                try { n = io.Write(at, new ReadOnlySpan<byte>(w, Block)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Failed(e, at, Block, "une écriture"); return false; }
                double ms = (clock.Elapsed - t0) * 1000;
                Record("écriture séquentielle", Block, 1, ms, Math.Max(0, n));
                Timed(ms, "une écriture");
                sink.Tick();
                if (n != Block)
                {
                    s.End = DiskSummary.IoError;
                    s.Missing.Add($"écriture courte à {DiskSummary.Size(at)} ({n} octets sur {Block})");
                    stopAll = true;
                    return false;
                }
                s.Written += Block;
                if (inject) s.InjectDone = true;
                return true;
            }
            double first0 = clock.Elapsed;
            if (!Expired() && clock.Elapsed < o.Seconds * 0.4 && !TargetChanged() && Write(0))
            {
                double perBlock = Math.Max(1e-6, clock.Elapsed - first0);
                // Environ 30 % de la durée pour écrire, autant pour au moins une relecture complète.
                long fit = (long)(o.Seconds * 0.3 / perBlock) * Block;
                planned = Math.Clamp(fit, Math.Min(o.Min, cap) / Block * Block, cap);
                planned = Math.Max(planned, Block);
            }
            s.Planned = planned;
            s.WritesPlanned = planned / Block;
            sink.Note($"{o.Target} plan figé : {DiskSummary.Size(planned)} à écrire puis relire, au plus {DiskSummary.Size(o.Budget)} envoyés par l'application sur ce support");

            sink.Step($"{o.Target} écriture de {DiskSummary.Size(planned)}");
            for (long at = s.Written; at < planned && !Expired() && clock.Elapsed < o.Seconds * 0.4; at += Block)
                if (TargetChanged() || !Write(at)) break;
            if (s.Written == 0)
            {
                s.Missing.Add("aucune donnée écrite");
                return Close(s, hist, clock.Stop ? DiskSummary.Stopped : DiskSummary.Deadline);
            }
            if (s.Written < planned) s.Missing.Add($"écriture incomplète : {DiskSummary.Size(s.Written)} sur {DiskSummary.Size(planned)} annoncés");
            if (o.Paused != null) sink.Step($"{o.Target} jeu de données prêt");

            // 2. Relectures : passe complète, puis inversée, puis permutations déterministes ; accès aléatoires et frontières entre les passes.
            long blocks = s.Written / Block;
            var seenBlocks = new bool[blocks];
            var rnd = new Random(unchecked((int)o.Seed));
            int[] sizes = (DiskPattern.Page % ls == 0 && DiskPattern.Page >= ps ? new[] { DiskPattern.Page } : Array.Empty<int>()).Concat(new[] { 64 << 10, 1 << 20 }).ToArray();
            if (sizes[0] != DiskPattern.Page) s.Limits.Add($"accès aléatoires de 4 Kio impossibles sur ce support (secteur physique {ps} octets)");
            bool delayed = false;
            for (int pass = 1; !Expired(); pass++)
            {
                string kind = pass == 1 || o.Rotating && pass % 2 == 1 ? "relecture" : pass == 2 || o.Rotating ? "relecture inversée" : "relecture permutée";
                sink.Step($"{o.Target} {kind}, passe {pass}");
                long[] order = Order(blocks, o.Rotating ? 2 - pass % 2 : pass, o.Seed);
                long good = 0;
                foreach (long b in order)
                {
                    if (Expired() || TargetChanged()) break;
                    if (!Verify(b * Block, Block, Sequential)) break;
                    if (!matched) continue; // lecture courte : signalée, jamais comptée comme vérifiée
                    seenBlocks[b] = true;
                    good++;
                }
                s.Verified = seenBlocks.LongCount(x => x) * Block;
                if (good == blocks) s.Passes++;
                if (Expired()) break;

                sink.Step($"{o.Target} lectures aléatoires et franchissements de frontières");
                double until = Math.Min(o.Seconds, clock.Elapsed + Math.Max(2, o.Seconds * 0.08));
                int scattered = 0;
                while (!Expired() && clock.Elapsed < until && !(o.Rotating && ++scattered > 32))
                {
                    int len = sizes[rnd.Next(sizes.Length)];
                    long span = s.Written - len;
                    long at;
                    // Une lecture sur quatre chevauche une frontière de bloc (ou de 4 Gio si le fichier la dépasse).
                    if (rnd.Next(4) == 0 && blocks > 1)
                    {
                        long edge = s.Written > 4L << 30 && rnd.Next(2) == 0 ? 4L << 30 : (rnd.NextInt64(blocks - 1) + 1) * Block;
                        at = Math.Clamp(edge - len / 2, 0, span) / align * align;
                        if (!Verify(at, len, "lecture à cheval sur une frontière")) break;
                    }
                    else
                    {
                        at = rnd.NextInt64(span / align + 1) * align;
                        if (!Verify(at, len, "lecture aléatoire")) break;
                    }
                }
                if (Expired()) break;
                if (o.Depth >= 4 && !o.Rotating && io is IDiskQueue q && !QueueDepth(q, 4)) break;
                // Relecture différée après un repos : les données doivent tenir dans le temps, sans activité de l'application.
                if (o.Rest > 0 && !delayed && pass >= 2 && clock.Elapsed + o.Rest + 1 < o.Seconds)
                {
                    delayed = true;
                    sink.Step($"{o.Target} repos de {o.Rest:0} s puis relecture différée");
                    clock.Wait(clock.Elapsed + o.Rest);
                    if (!Verify(0, Block, "relecture différée") || !Verify((blocks - 1) * Block, Block, "relecture différée")) break;
                }
            }
            if (o.Rotating) s.Limits.Add("disque à plateaux : parcours en ligne et peu d'accès dispersés ; la surface en dehors du fichier d'essai n'est pas testée");
            if (rounds.Count > 0) s.Rounds = [.. rounds.Values.Select(h => h.Stat(Sequential, Block, 1))];
            if (o.Depth >= 4 && !o.Rotating && io is not IDiskQueue) s.Limits.Add("profondeur de file 4 non mesurée : la voie d'accès concurrente n'est pas disponible");
            if (o.Rest > 0 && !delayed) s.Limits.Add("relecture différée non faite : durée insuffisante");
            return Close(s, hist, s.End != "" ? s.End : clock.Stop ? DiskSummary.Stopped : DiskSummary.Done);

            // Profondeur 4 : quatre lectures de 4 Kio réellement en vol, comparées comme les autres. Pas de simulation par appels successifs.
            bool QueueDepth(IDiskQueue q, int depth)
            {
                const int len = DiskPattern.Page;
                if (len % ls != 0) return true;
                Gate();
                double until = Math.Min(o.Seconds, clock.Elapsed + Math.Max(2, o.Seconds * 0.04));
                var bufs = new byte*[depth];
                var mems = new NativeMemoryManager[depth];
                var pending = new (Task<int> Task, long At, double T0)[depth];
                long span = s.Written - len;
                void Submit(int i)
                {
                    long at = rnd.NextInt64(span / align + 1) * align;
                    new Span<byte>(bufs[i], len).Fill(0xA5);
                    double t0 = clock.Elapsed;
                    pending[i] = (q.ReadAsync(at, mems[i].Memory), at, t0);
                }
                try
                {
                    for (int i = 0; i < depth; i++) { bufs[i] = (byte*)NativeMemory.AlignedAlloc(len, 4096); mems[i] = new NativeMemoryManager(bufs[i], len); }
                    double begun = clock.Elapsed, last = begun;
                    try { for (int i = 0; i < depth; i++) Submit(i); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Failed(e, 0, len, "une lecture en file"); return false; }
                    bool ok = true;
                    while (true)
                    {
                        int k = Task.WaitAny(pending.Select(p => (Task)p.Task).ToArray());
                        var (task, at, t0) = pending[k];
                        int got;
                        try { got = task.GetAwaiter().GetResult(); }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Failed(e, at, len, "une lecture en file"); ok = false; break; }
                        last = clock.Elapsed;
                        if (!Verify(at, len, "lecture aléatoire en file", depth, bufs[k], got, (last - t0) * 1000)) { ok = false; break; }
                        if (Expired() || clock.Elapsed >= until) break;
                        try { Submit(k); }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Failed(e, at, len, "une lecture en file"); ok = false; break; }
                    }
                    // Lectures simultanées : le débit se calcule sur le temps écoulé, pas sur la somme des attentes.
                    if (hist.TryGetValue(("lecture aléatoire en file", len, depth), out var h)) h.Wall = (h.Wall ?? 0) + last - begun;
                    return ok;
                }
                finally
                {
                    // Les lectures encore en vol se terminent avant la libération des tampons, même après une erreur.
                    try { Task.WaitAll(pending.Where(p => p.Task != null).Select(p => (Task)p.Task).ToArray()); } catch (AggregateException) { }
                    for (int i = 0; i < depth; i++) if (bufs[i] != null) NativeMemory.AlignedFree(bufs[i]);
                }
            }
        }
        finally
        {
            if (w != null) NativeMemory.AlignedFree(w);
            if (r != null) NativeMemory.AlignedFree(r);
            if (r2 != null) NativeMemory.AlignedFree(r2);
        }
    }

    /// Ordre des blocs d'une passe : avant, arrière, puis permutation déterministe (même graine, même passe, même ordre).
    public static long[] Order(long blocks, int pass, ulong seed)
    {
        var o = new long[blocks];
        for (long i = 0; i < blocks; i++) o[i] = pass == 2 ? blocks - 1 - i : i;
        if (pass >= 3)
        {
            var rnd = new Random(unchecked((int)(seed ^ (ulong)pass * 0x9E3779B97F4A7C15)));
            for (long i = blocks - 1; i > 0; i--) { long j = rnd.NextInt64(i + 1); (o[i], o[j]) = (o[j], o[i]); }
        }
        return o;
    }

    static DiskSummary Refuse(DiskSummary s, string why)
    {
        s.End = DiskSummary.Refused;
        s.Missing.Add(why);
        return s;
    }

    static DiskSummary Close(DiskSummary s, Dictionary<(string, int, int), Hist> hist, string end)
    {
        if (s.End == "") s.End = end;
        s.Latency = hist.Select(h => h.Value.Stat(h.Key.Item1, h.Key.Item2, h.Key.Item3)).OrderBy(l => l.Op).ThenBy(l => l.Size).ThenBy(l => l.Depth).ToList();
        if (s.Passes == 0 && s.Written > 0) s.Missing.Add($"première relecture complète non terminée : {DiskSummary.Size(s.Verified)} vérifiés sur {DiskSummary.Size(s.Written)} écrits");
        if (s.InjectPlanned && !s.InjectDone) s.Missing.Add("injection prévue mais jamais effectuée : le détecteur n'a pas été contrôlé");
        else if (s.InjectPlanned && !s.InjectSeen && s.Passes > 0) s.Missing.Add("injection effectuée mais non retrouvée");
        s.Complete = s.Written > 0 && s.Written == s.Planned && s.Passes >= 1 && s.Verified == s.Written
            && s.ShortReads == 0 && s.IoErrors == 0 && s.ReferenceFaults == 0 && s.DataFaults == 0
            && (!s.InjectPlanned || s.InjectDone && s.InjectSeen) && s.End is DiskSummary.Done;
        if (!s.Complete && s.End == DiskSummary.Done) s.End = s.Passes == 0 ? DiskSummary.Deadline : DiskSummary.Done;
        return s;
    }

    /// Histogramme logarithmique borné (pas de 1,2 depuis 1 µs) : médiane, p95, p99 sans garder chaque mesure. Les accès lents y restent.
    sealed class Hist
    {
        readonly long[] _bins = new long[128];
        long _n, _bytes;
        double _sum, _max;
        public double? Wall;
        public void Add(double ms, long bytes)
        {
            _n++; _bytes += bytes; _sum += ms; _max = Math.Max(_max, ms);
            int i = ms <= 0.001 ? 0 : Math.Min(_bins.Length - 1, (int)Math.Ceiling(Math.Log(ms / 0.001, 1.2)));
            _bins[i]++;
        }
        double Q(double q)
        {
            long want = (long)Math.Ceiling(q * _n), acc = 0;
            for (int i = 0; i < _bins.Length; i++) if ((acc += _bins[i]) >= want) return Math.Min(_max, 0.001 * Math.Pow(1.2, i));
            return _max;
        }
        public LatencyStat Stat(string op, int size, int depth) => new()
        {
            Op = op, Size = size, Depth = depth, Count = _n, Bytes = _bytes, Seconds = _sum / 1000, WallSeconds = Wall, MedianMs = Q(0.5), P95Ms = Q(0.95), P99Ms = Q(0.99), MaxMs = _max,
        };
    }
}

/// Mémoire native alignée exposée comme Memory&lt;byte&gt; pour les lectures avec chevauchement.
public sealed unsafe class NativeMemoryManager(byte* p, int len) : MemoryManager<byte>
{
    public override Span<byte> GetSpan() => new(p, len);
    public override MemoryHandle Pin(int elementIndex = 0) => new(p + elementIndex);
    public override void Unpin() { }
    protected override void Dispose(bool disposing) { }
}
