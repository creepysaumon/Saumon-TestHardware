// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Saumon.Workers;

/// Écrit des motifs dans une grande partie de la RAM libre, puis les relit (inversions mobiles).
/// Le remplissage contourne le cache quand le processeur le permet.
public static unsafe class MemoryTest
{
    const long Segment = 64L << 20;
    const long Words = Segment / 8;

    // .NET n'expose pas cette instruction : mfence ; clflush [rcx] ; mfence ; ret.
    static readonly delegate* unmanaged<void*, void> CacheFlush = MakeCacheFlush();

    static delegate* unmanaged<void*, void> MakeCacheFlush()
    {
        ReadOnlySpan<byte> code = [0x0F, 0xAE, 0xF0, 0x0F, 0xAE, 0x39, 0x0F, 0xAE, 0xF0, 0xC3];
        void* p = Native.VirtualAlloc(null, 4096, 0x3000, 0x40);
        if (p != null) code.CopyTo(new Span<byte>(p, 4096));
        return (delegate* unmanaged<void*, void>)p;
    }

    /// Valeur du mot i : Base + i*Step, brouillée si Mix.
    readonly record struct Pattern(string Name, ulong Base, ulong Step, bool Mix);

    public static void Run(WorkerContext ctx)
    {
        var cores = Native.Cores();
        var mem = Native.Memory();
        double share = ctx.Number("share", 0.8);
        long max = (long)(ctx.Number("maxgb", 4096) * (1L << 30));
        // On laisse au moins 4 Go à Windows pour ne pas le pousser à écrire sur le disque.
        long free = (long)Math.Min(mem.AvailPhys, mem.AvailPageFile) - (4L << 30);
        int segCount = (int)(Math.Min((long)(free * share), max) / Segment);
        if (segCount < 4) throw new NotSupportedException("Pas assez de mémoire libre pour tester la RAM. Fermez des applications puis recommencez.");

        ctx.Step("Réservation de la mémoire");
        var segs = new List<nint>();
        Native.SetProcessWorkingSetSize(-1, (nint)(segCount * Segment + (256L << 20)), (nint)(segCount * Segment + (1024L << 20)));
        bool locked = true;
        for (int i = 0; i < segCount && !ctx.Expired; i++)
        {
            void* p = Native.VirtualAlloc(null, (nuint)Segment, 0x3000, 4);
            if (p == null) break;
            if (locked && Native.VirtualLock(p, (nuint)Segment) == 0) locked = false;
            segs.Add((nint)p);
        }
        if (segs.Count == 0) throw new OutOfMemoryException("Windows a refusé de réserver la mémoire.");
        double gb = segs.Count * (double)Segment / (1L << 30);
        ctx.Note($"{gb:F1} Go testés sur {mem.TotalPhys / (double)(1L << 30):F0} Go" + (locked ? "" : " (pages non verrouillées)"));

        int pass = 0;
        while (!ctx.Expired)
        {
            Pattern[] patterns =
            [
                new("adresse", 0, 8, false),
                new("aléatoire", 0xD6E8FEB86659FD93UL * (ulong)(pass + 1), 0x9E3779B97F4A7C15, true),
                new("0 / 1", 0, 0, false),
                new("damier 55 / AA", 0x5555555555555555, 0, false),
                new("bit mobile", 1UL << (pass % 64), 0, false),
                new("voisins 33 / CC", 0x3333333333333333, 0, false),
            ];
            foreach (var pat in patterns)
            {
                if (ctx.Expired) break;
                ctx.Step($"Passe {pass + 1} : motif {pat.Name} sur {gb:F1} Go");
                Each(ctx, cores, segs, (p, b, c) => Fill(p, pat, b));
                if (ctx.Inject && pass == 0 && pat.Mix) ((ulong*)segs[^1])[12345] ^= 1UL << 9;
                Each(ctx, cores, segs, (p, b, c) => CheckAndInvert(ctx, p, pat, b, 0, c));
                Each(ctx, cores, segs, (p, b, c) => CheckAndInvert(ctx, p, pat, b, ulong.MaxValue, c));
            }
            if (!ctx.Expired) pass++;
        }
        ctx.Note(pass == 0 ? "Première passe de mémoire incomplète : durée trop courte" : $"{pass} passe(s) complète(s) de la mémoire");
    }

    internal delegate void SegmentAction(ulong* p, ulong firstIndex, CoreInfo core);

    internal static void Each(WorkerContext ctx, List<CoreInfo> cores, List<nint> segs, SegmentAction act)
    {
        int next = -1;
        var threads = cores.Take(16).Select(c => new Thread(() =>
        {
            Native.Pin(c, false);
            // Une fois le temps écoulé, plus aucune étape ne démarre : un segment sauté n'est donc jamais relu à tort.
            while (!ctx.Expired)
            {
                int i = Interlocked.Increment(ref next);
                if (i >= segs.Count) return;
                act((ulong*)segs[i], (ulong)i * (ulong)Words, c);
                ctx.Tick(); // travail terminé, visible du parcours carte mère
            }
        }) { IsBackground = true }).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());
    }

    static ulong Value(Pattern p, ulong i) { ulong v = p.Base + i * p.Step; return p.Mix ? v ^ (v >> 29) : v; }

    static Vector256<ulong> First(Pattern p, ulong i) =>
        Vector256.Create(p.Base + i * p.Step, p.Base + (i + 1) * p.Step, p.Base + (i + 2) * p.Step, p.Base + (i + 3) * p.Step);

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    static void Fill(ulong* p, Pattern pat, ulong first)
    {
        var v = First(pat, first);
        var inc = Vector256.Create(pat.Step * 4);
        bool nonTemporal = Avx.IsSupported, mix = pat.Mix;
        for (long i = 0; i < Words; i += 4, v += inc)
        {
            var x = mix ? v ^ (v >>> 29) : v;
            if (nonTemporal) Avx.StoreAlignedNonTemporal(p + i, x); else x.Store(p + i);
        }
        if (Sse.IsSupported) Sse.StoreFence();
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    static void CheckAndInvert(WorkerContext ctx, ulong* p, Pattern pat, ulong first, ulong flip, CoreInfo core)
    {
        var v = First(pat, first);
        var inc = Vector256.Create(pat.Step * 4);
        var f = Vector256.Create(flip);
        bool mix = pat.Mix;
        int found = 0;
        for (long i = 0; i < Words; i += 4, v += inc)
        {
            var want = (mix ? v ^ (v >>> 29) : v) ^ f;
            if (Vector256.Load(p + i) != want && found < 20) found += Report(ctx, p + i, pat, first + (ulong)i, flip, core);
            (~want).Store(p + i);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Report(WorkerContext ctx, ulong* q, Pattern pat, ulong index, ulong flip, CoreInfo core)
    {
        int n = 0;
        for (int k = 0; k < 4; k++)
        {
            ulong want = Value(pat, index + (ulong)k) ^ flip;
            ulong got = Volatile.Read(ref q[k]);
            // Relecture depuis la RAM, cache vidé : l'erreur est-elle dans la cellule ou dans le transport ?
            if (CacheFlush != null) CacheFlush(q + k);
            ulong again = Volatile.Read(ref q[k]);
            if (got == want && again == want) continue;
            n++;
            string kind = again != want ? "valeur enregistrée fausse" : "erreur de lecture passagère";
            ctx.Error("ram", $"Motif {pat.Name}, position {Gb(index + (ulong)k)} Go : bits {(got != want ? got ^ want : again ^ want):X16}, {kind} (lue par {core.Label})", core.Index);
        }
        if (n > 0) return n;
        ctx.Error("ram", $"Motif {pat.Name}, position {Gb(index)} Go : erreur de lecture passagère, disparue à la relecture (lue par {core.Label})", core.Index);
        return 1;
    }

    static string Gb(ulong word) => (word * 8 / (double)(1L << 30)).ToString("F3");
}
