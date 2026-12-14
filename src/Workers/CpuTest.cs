// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using System.Security.Cryptography;

namespace Saumon.Workers;

/// Calculs déterministes comparés à une référence. Trois régimes :
///  1. un cœur à la fois : fréquence et tension maximales, là où un cœur dégradé se trahit ;
///  2. tous les cœurs : puissance et température maximales ;
///  3. à-coups synchronisés : variations brutales de courant.
public static class CpuTest
{
    sealed class Scratch
    {
        public readonly byte[] Source = MakeSource();
        public readonly byte[] Packed = new byte[400_000];
        public readonly byte[] Unpacked = new byte[256 * 1024];
        public readonly ulong[] Keys = new ulong[32 * 1024];

        static byte[] MakeSource()
        {
            var b = new byte[256 * 1024];
            ulong x = 0x9E3779B97F4A7C15;
            for (int i = 0; i < b.Length; i++)
            {
                x ^= x << 13; x ^= x >> 7; x ^= x << 17;
                // Mélange de répétitions et d'aléatoire : sollicite toutes les branches du compresseur.
                b[i] = (x & 3) == 0 && i > 300 ? b[i - 1 - (int)((x >> 8) % 256)] : (byte)("eaistnrulo "[(int)((x >> 32) % 11)] + (int)(x >> 62));
            }
            return b;
        }
    }

    static readonly (string Name, Func<Scratch, ulong> Run)[] Kernels =
    [
        ("virgule flottante AVX/FMA", _ => FloatKernel()),
        ("entiers 64 bits", _ => IntegerKernel()),
        ("compression zlib", ZlibKernel),
        ("SHA-256", s => BitConverter.ToUInt64(SHA256.HashData(s.Source))),
        ("tri et branchements", SortKernel),
    ];

    [MethodImpl(MethodImplOptions.AggressiveOptimization | MethodImplOptions.NoInlining)]
    static ulong FloatKernel()
    {
        Vector256<double> m = Vector256.Create(0.999999), c = Vector256.Create(1.0000003e-3);
        var a0 = Vector256.Create(1.1, 2.2, 3.3, 4.4);
        var a1 = a0 * 1.01; var a2 = a0 * 1.02; var a3 = a0 * 1.03; var a4 = a0 * 1.04;
        var a5 = a0 * 1.05; var a6 = a0 * 1.06; var a7 = a0 * 1.07; var a8 = a0 * 1.08; var a9 = a0 * 1.09;
        if (Fma.IsSupported)
            for (int i = 0; i < 400_000; i++)
            {
                a0 = Fma.MultiplyAdd(a0, m, c); a1 = Fma.MultiplyAdd(a1, m, c); a2 = Fma.MultiplyAdd(a2, m, c); a3 = Fma.MultiplyAdd(a3, m, c);
                a4 = Fma.MultiplyAdd(a4, m, c); a5 = Fma.MultiplyAdd(a5, m, c); a6 = Fma.MultiplyAdd(a6, m, c); a7 = Fma.MultiplyAdd(a7, m, c);
                a8 = Fma.MultiplyAdd(a8, m, c); a9 = Fma.MultiplyAdd(a9, m, c);
            }
        else
            for (int i = 0; i < 200_000; i++)
            {
                a0 = a0 * m + c; a1 = a1 * m + c; a2 = a2 * m + c; a3 = a3 * m + c; a4 = a4 * m + c;
                a5 = a5 * m + c; a6 = a6 * m + c; a7 = a7 * m + c; a8 = a8 * m + c; a9 = a9 * m + c;
            }
        ulong h = 17;
        Vector256<double>[] all = [a0, a1, a2, a3, a4, a5, a6, a7, a8, a9];
        foreach (var v in all)
            for (int k = 0; k < 4; k++) h = h * 1099511628211 ^ BitConverter.DoubleToUInt64Bits(v[k]);
        return h;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization | MethodImplOptions.NoInlining)]
    static ulong IntegerKernel()
    {
        ulong x = 0x123456789ABCDEF, y = 0xFEDCBA987654321, z = 88172645463325252, w = 1;
        for (int i = 0; i < 700_000; i++)
        {
            x = x * 6364136223846793005 + 1442695040888963407;
            y ^= y << 13; y ^= y >> 7; y ^= y << 17;
            z = ulong.RotateLeft(z + x, 23) ^ y;
            w = w * 0x9E3779B97F4A7C15 + (z | 1);
            if ((i & 63) == 0) w ^= z / ((x >> 40) | 1);
        }
        return x ^ y ^ z ^ w;
    }

    static ulong ZlibKernel(Scratch s)
    {
        var ms = new MemoryStream(s.Packed);
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal, true)) z.Write(s.Source);
        int n = (int)ms.Position;
        using (var d = new ZLibStream(new MemoryStream(s.Packed, 0, n), CompressionMode.Decompress)) d.ReadExactly(s.Unpacked);
        if (!s.Unpacked.AsSpan().SequenceEqual(s.Source)) return 0xBAD;
        ulong h = 14695981039346656037;
        for (int i = 0; i < n; i++) h = (h ^ s.Packed[i]) * 1099511628211;
        return h;
    }

    static ulong SortKernel(Scratch s)
    {
        ulong x = 42;
        for (int i = 0; i < s.Keys.Length; i++) { x ^= x << 13; x ^= x >> 7; x ^= x << 17; s.Keys[i] = x; }
        Array.Sort(s.Keys);
        ulong h = 14695981039346656037;
        foreach (var k in s.Keys) h = (h ^ k) * 1099511628211;
        return h;
    }

    public static void Run(WorkerContext ctx)
    {
        var cores = Native.Cores();
        bool allOnly = ctx.Arg("mode", "full") == "all";
        ctx.Step("Calcul des valeurs de référence");
        var golden = BuildReference(ctx, cores);

        double t1 = ctx.Seconds * 0.40, t2 = ctx.Seconds * 0.75;
        if (!allOnly)
        {
            double start = ctx.Elapsed;
            foreach (var c in cores)
            {
                if (ctx.Expired) break;
                double until = start + (t1 - start) * (c.Index + 1) / cores.Count;
                ctx.Step($"Un cœur à la fois : {c.Label}");
                ctx.Core(c.Index, "run");
                int before = ctx.Errors;
                RunThread(() => { Native.Pin(c, true); Loop(ctx, c, golden, until, false, ctx.Inject && c.Index == 1); });
                ctx.Core(c.Index, ctx.Errors > before ? "error" : "ok");
            }
        }
        if (!ctx.Expired)
        {
            ctx.Step($"Charge maximale sur les {cores.Count} cœurs");
            AllCores(ctx, cores, golden, allOnly ? ctx.Seconds : t2, false);
        }
        if (!allOnly && !ctx.Expired)
        {
            ctx.Step("À-coups de charge synchronisés");
            AllCores(ctx, cores, golden, ctx.Seconds, true);
        }
    }

    static void AllCores(WorkerContext ctx, List<CoreInfo> cores, ulong[] golden, double until, bool bursts)
    {
        var threads = new List<Thread>();
        foreach (var c in cores)
        {
            ctx.Core(c.Index, "run");
            for (ulong m = c.Mask; m != 0; m &= m - 1)
            {
                ulong bit = m & (~m + 1);
                threads.Add(new Thread(() => { Native.Pin(c.Group, bit); Loop(ctx, c, golden, until, bursts, false); }) { IsBackground = true });
            }
        }
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());
        foreach (var c in cores) ctx.Core(c.Index, "ok"); // l'interface garde en rouge un cœur déjà fautif
    }

    static void Loop(WorkerContext ctx, CoreInfo core, ulong[] golden, double until, bool bursts, bool inject)
    {
        var s = new Scratch();
        int errors = 0;
        for (int n = 0; !ctx.Stop && ctx.Elapsed < until; n++)
        {
            if (bursts)
            {
                // Tous les fils suivent la même horloge : charge et repos tombent ensemble.
                double phase = ctx.Elapsed % 0.4;
                if (phase > 0.2) Thread.Sleep(Math.Max(1, (int)((0.4 - phase) * 1000)));
            }
            int k = n % Kernels.Length;
            string? fault = null;
            try
            {
                ulong r = Kernels[k].Run(s);
                if (inject && n == 2) r ^= 1UL << 17;
                if (r != golden[k]) fault = $"résultat faux ({r:X16} au lieu de {golden[k]:X16})";
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // Ces calculs ne lèvent jamais d'exception sur un processeur sain (ex. : flux zlib corrompu).
                fault = $"échec inattendu ({e.GetType().Name})";
            }
            if (fault == null) continue;
            errors++;
            ctx.Error("cpu", $"{core.Label} : {Kernels[k].Name}, {fault}", core.Index);
            ctx.Core(core.Index, "error");
            if (errors >= 20) return; // ce cœur est jugé, inutile d'insister
        }
    }

    /// Référence à la majorité de cinq cœurs : un cœur défaillant ne peut pas la fausser à lui seul.
    static ulong[] BuildReference(WorkerContext ctx, List<CoreInfo> cores)
    {
        int count = Math.Min(5, cores.Count);
        var picks = Enumerable.Range(0, count).Select(i => cores[i * cores.Count / count]).ToList();
        var res = new List<ulong[]>();
        foreach (var c in picks)
            RunThread(() =>
            {
                Native.Pin(c, true);
                var s = new Scratch();
                res.Add(Kernels.Select(k => { try { return k.Run(s); } catch (Exception) { return 0xBADUL; } }).ToArray());
            });
        var golden = new ulong[Kernels.Length];
        for (int k = 0; k < golden.Length; k++)
        {
            golden[k] = res.GroupBy(r => r[k]).OrderByDescending(g => g.Count()).First().Key;
            for (int i = 0; i < picks.Count; i++)
                if (res[i][k] != golden[k]) ctx.Error("cpu", $"{picks[i].Label} : {Kernels[k].Name}, en désaccord avec les autres cœurs", picks[i].Index);
        }
        return golden;
    }

    static void RunThread(ThreadStart a) { var t = new Thread(a) { IsBackground = true }; t.Start(); t.Join(); }
}
