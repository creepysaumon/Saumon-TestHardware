// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Saumon.Workers;

/// Test graphique par OpenCL (fourni avec les pilotes NVIDIA, AMD et Intel) :
/// transferts PCIe, mémoire vidéo, puis calcul intensif vérifié sur la carte elle-même.
public static unsafe partial class GpuTest
{
    const string Lib = "OpenCL.dll";
    [LibraryImport(Lib)] private static partial int clGetPlatformIDs(uint n, nint* p, uint* count);
    [LibraryImport(Lib)] private static partial int clGetDeviceIDs(nint plat, ulong type, uint n, nint* d, uint* count);
    [LibraryImport(Lib)] private static partial int clGetDeviceInfo(nint d, uint what, nuint size, void* v, nuint* ret);
    [LibraryImport(Lib)] private static partial nint clCreateContext(nint props, uint n, nint* d, nint cb, nint data, int* err);
    [LibraryImport(Lib)] private static partial nint clCreateCommandQueue(nint ctx, nint dev, ulong props, int* err);
    [LibraryImport(Lib)] private static partial nint clCreateProgramWithSource(nint ctx, uint n, byte** src, nuint* len, int* err);
    [LibraryImport(Lib)] private static partial int clBuildProgram(nint p, uint n, nint* d, byte* opt, nint cb, nint data);
    [LibraryImport(Lib)] private static partial int clGetProgramBuildInfo(nint p, nint d, uint what, nuint size, void* v, nuint* ret);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)] private static partial nint clCreateKernel(nint p, string name, int* err);
    [LibraryImport(Lib)] private static partial int clSetKernelArg(nint k, uint i, nuint size, void* v);
    [LibraryImport(Lib)] private static partial nint clCreateBuffer(nint ctx, ulong flags, nuint size, void* host, int* err);
    [LibraryImport(Lib)] private static partial int clReleaseMemObject(nint m);
    [LibraryImport(Lib)] private static partial int clEnqueueNDRangeKernel(nint q, nint k, uint dim, nuint* off, nuint* global, nuint* local, uint n, nint wait, nint ev);
    [LibraryImport(Lib)] private static partial int clEnqueueReadBuffer(nint q, nint m, uint block, nuint off, nuint size, void* p, uint n, nint wait, nint ev);
    [LibraryImport(Lib)] private static partial int clEnqueueWriteBuffer(nint q, nint m, uint block, nuint off, nuint size, void* p, uint n, nint wait, nint ev);
    [LibraryImport(Lib)] private static partial int clFinish(nint q);

    // fill : écrit un motif. check : vérifie puis écrit le complément ; err[0] = nombre d'erreurs, puis position et bits.
    // burn : chaque groupe de 1024 éléments refait le même calcul, tous doivent trouver la même chose.
    const string Source = """
        ulong val(ulong base, ulong step, uint mix, ulong i) { ulong v = base + i * step; return mix ? v ^ (v >> 29) : v; }
        kernel void fill(global ulong* b, ulong base, ulong step, uint mix, ulong flip) {
            size_t i = get_global_id(0); b[i] = val(base, step, mix, i) ^ flip; }
        kernel void check(global ulong* b, ulong base, ulong step, uint mix, ulong flip, global uint* err) {
            size_t i = get_global_id(0); ulong want = val(base, step, mix, i) ^ flip; ulong got = b[i];
            if (got != want) { uint n = atomic_inc(err); if (n < 8) { ulong x = got ^ want;
                err[1+n*4] = (uint)i; err[2+n*4] = (uint)(i >> 32); err[3+n*4] = (uint)x; err[4+n*4] = (uint)(x >> 32); } }
            b[i] = ~want; }
        uint work(uint lane, uint iters) {
            float4 a = (float4)(1.1f, 1.2f, 1.3f, 1.4f) + lane * 0.001f, c = a * 1.5f, d = a * 1.7f, e = a * 1.9f;
            uint4 u = (uint4)(lane, lane + 77, lane * 31 + 5, ~lane);
            for (uint i = 0; i < iters; i++) {
                a = fma(a, (float4)(0.9999f), (float4)(0.001f)); c = fma(c, (float4)(0.9998f), (float4)(0.002f));
                d = fma(d, (float4)(0.9997f), (float4)(0.003f)); e = fma(e, (float4)(0.9996f), (float4)(0.004f));
                u = u * 1664525u + 1013904223u; u ^= u >> 13;
            }
            uint4 h = u ^ as_uint4(a) ^ (as_uint4(c) * 3u) ^ (as_uint4(d) * 5u) ^ (as_uint4(e) * 7u);
            return h.x ^ (h.y * 3u) ^ (h.z * 5u) ^ (h.w * 7u); }
        kernel void gold(global uint* o, uint iters) { size_t i = get_global_id(0); o[i] = work((uint)(i & 1023), iters); }
        kernel void burn(global const uint* g, uint iters, global uint* err, uint bad) {
            size_t i = get_global_id(0); uint lane = (uint)(i & 1023);
            uint r = work(lane, iters); if (bad && i == 5000) r ^= 16;
            if (r != g[lane]) atomic_inc(err); }
        """;

    sealed class ClException(string what, int code) : Exception($"{what} a échoué (code OpenCL {code})") { public int Code => code; }
    static void Ok(int code, string what) { if (code != 0) throw new ClException(what, code); }

    static string Name(nint d)
    {
        byte* b = stackalloc byte[512];
        nuint n;
        return clGetDeviceInfo(d, 0x102B, 512, b, &n) == 0 ? Encoding.UTF8.GetString(b, (int)n).TrimEnd('\0').Trim() : "Carte graphique";
    }
    static ulong InfoU64(nint d, uint what) { ulong v = 0; clGetDeviceInfo(d, what, 8, &v, null); return v; }

    static List<nint> Devices()
    {
        var res = new List<nint>();
        uint np, nd;
        nint* plats = stackalloc nint[16];
        nint* devs = stackalloc nint[16];
        if (clGetPlatformIDs(16, plats, &np) != 0) return res;
        for (int i = 0; i < Math.Min(np, 16); i++)
        {
            if (clGetDeviceIDs(plats[i], 4, 16, devs, &nd) != 0) continue; // 4 = GPU
            for (int j = 0; j < Math.Min(nd, 16); j++) res.Add(devs[j]);
        }
        return res;
    }

    public static void Run(WorkerContext ctx)
    {
        var devs = Devices();
        if (devs.Count == 0) throw new NotSupportedException("Aucune carte graphique compatible OpenCL.");
        bool burnOnly = ctx.Arg("mode", "full") == "burn";
        for (int i = 0; i < devs.Count && !ctx.Expired; i++)
        {
            string name = Name(devs[i]);
            double from = ctx.Elapsed, until = from + (ctx.Seconds - from) / (devs.Count - i);
            try { new Session(ctx, devs[i], name).Run(until, burnOnly); }
            catch (ClException e) { ctx.Error("gpu", $"{name} : {e.Message}" + (e.Code is -5 or -36 or -9999 ? ", la carte a cessé de répondre" : "")); }
        }
    }

    sealed class Session
    {
        readonly WorkerContext ctx;
        readonly nint dev, cl, q, prog, fill, check, gold, burn, errBuf;
        readonly string name;

        public Session(WorkerContext c, nint d, string n)
        {
            ctx = c; dev = d; name = n;
            int e;
            cl = clCreateContext(0, 1, &d, 0, 0, &e); Ok(e, "L'ouverture de la carte");
            q = clCreateCommandQueue(cl, d, 0, &e); Ok(e, "La création de la file de commandes");
            var src = Encoding.ASCII.GetBytes(Source);
            fixed (byte* s = src)
            {
                byte* ps = s;
                nuint len = (nuint)src.Length;
                prog = clCreateProgramWithSource(cl, 1, &ps, &len, &e);
            }
            Ok(e, "La création du programme");
            if (clBuildProgram(prog, 1, &d, null, 0, 0) != 0)
            {
                byte* log = stackalloc byte[4096];
                nuint ll = 0;
                clGetProgramBuildInfo(prog, d, 0x1183, 4096, log, &ll);
                throw new NotSupportedException($"{n} : compilation OpenCL impossible. " + Encoding.UTF8.GetString(log, (int)Math.Min(ll, 4096)));
            }
            fill = Kernel("fill"); check = Kernel("check"); gold = Kernel("gold"); burn = Kernel("burn");
            errBuf = Buffer(256);
        }

        nint Kernel(string k) { int e; var r = clCreateKernel(prog, k, &e); Ok(e, $"Le noyau {k}"); return r; }
        nint Buffer(nuint size) { int e; var m = clCreateBuffer(cl, 1, size, null, &e); Ok(e, "L'allocation de mémoire vidéo"); return m; }
        static void Arg<T>(nint k, uint i, T v) where T : unmanaged => Ok(clSetKernelArg(k, i, (nuint)sizeof(T), &v), "Le réglage du calcul");
        void Go(nint k, long n) { nuint g = (nuint)n; Ok(clEnqueueNDRangeKernel(q, k, 1, null, &g, null, 0, 0, 0), "Le lancement du calcul"); }
        void Finish() => Ok(clFinish(q), "Le calcul");
        void ClearErr() => Upload(errBuf, new uint[64]);
        uint[] ReadErr() => Download(errBuf, 64);
        void Upload(nint b, uint[] a) { fixed (uint* p = a) Ok(clEnqueueWriteBuffer(q, b, 1, 0, (nuint)a.Length * 4, p, 0, 0, 0), "L'envoi de données"); }
        uint[] Download(nint b, int n) { var a = new uint[n]; fixed (uint* p = a) Ok(clEnqueueReadBuffer(q, b, 1, 0, (nuint)n * 4, p, 0, 0, 0), "La lecture des résultats"); return a; }

        public void Run(double until, bool burnOnly)
        {
            double t0 = ctx.Elapsed, span = until - t0;
            if (!burnOnly)
            {
                Transfers(t0 + span * 0.15);
                Vram(t0 + span * 0.50);
            }
            Burn(t0 + span * (burnOnly ? 0.5 : 0.8), false);
            Burn(until, true);
        }

        void Transfers(double until)
        {
            ctx.Step($"{name} : transferts PCIe");
            const int size = 64 << 20;
            var src = new ulong[size / 8];
            var dst = new ulong[size / 8];
            var rnd = new Random(7);
            rnd.NextBytes(MemoryMarshal.AsBytes(src.AsSpan()));
            nint b = Buffer(size);
            long total = 0;
            while (!ctx.Stop && ctx.Elapsed < until)
            {
                for (int i = rnd.Next(64); i < src.Length; i += 64) src[i] = ~src[i]; // chaque envoi diffère du précédent
                fixed (ulong* s = src, d = dst)
                {
                    Ok(clEnqueueWriteBuffer(q, b, 1, 0, size, s, 0, 0, 0), "L'envoi de données");
                    Ok(clEnqueueReadBuffer(q, b, 1, 0, size, d, 0, 0, 0), "La lecture de données");
                }
                total += 2L * size;
                if (!src.AsSpan().SequenceEqual(dst)) ctx.Error("gpu", $"{name} : données altérées pendant un aller-retour PCIe");
            }
            ctx.Note($"{name} : {total / 1e9:F0} Go échangés par PCIe et comparés");
            clReleaseMemObject(b);
        }

        void Vram(double until)
        {
            ctx.Step($"{name} : réservation de la mémoire vidéo");
            ulong total = InfoU64(dev, 0x101F), maxAlloc = InfoU64(dev, 0x1010);
            ulong free = Core.GpuInfo.Read(name)?.FreeBytes ?? total * 6 / 10;
            long budget = (long)(Math.Min(free, total) * 0.9) - (768L << 20); // marge : sinon Windows déborde en RAM
            long chunk = (long)Math.Min(maxAlloc, 512UL << 20) / 4096 * 4096;
            var bufs = new List<nint>();
            try
            {
                for (; budget >= chunk; budget -= chunk) { var b = Buffer((nuint)chunk); bufs.Add(b); Fill(b, chunk, 0, 0, 0); Finish(); }
            }
            catch (ClException e) when (e.Code is -4 or -6 or -61) { } // plus de place : on teste ce qui a été obtenu
            if (bufs.Count == 0) { ctx.Note($"{name} : pas assez de mémoire vidéo libre, partie ignorée"); return; }
            ctx.Note($"{name} : {bufs.Count * (double)chunk / (1L << 30):F1} Go de mémoire vidéo testés sur {total / (double)(1L << 30):F0} Go");

            for (int pass = 0; !ctx.Stop && ctx.Elapsed < until; pass++)
            {
                (string, ulong, ulong, uint)[] pats =
                [
                    ("aléatoire", 0xD6E8FEB86659FD93UL * (ulong)(pass + 1), 0x9E3779B97F4A7C15, 1),
                    ("adresse", 0, 8, 0), ("0 / 1", 0, 0, 0), ("damier", 0x5555555555555555, 0, 0), ("bit mobile", 1UL << (pass % 64), 0, 0),
                ];
                foreach (var (pn, bas, step, mix) in pats)
                {
                    if (ctx.Stop || ctx.Elapsed >= until) break;
                    ctx.Step($"{name} : mémoire vidéo, passe {pass + 1}, motif {pn}");
                    ulong Base(int i) => bas + (ulong)i * (ulong)(chunk / 8) * step;
                    for (int i = 0; i < bufs.Count; i++) Fill(bufs[i], chunk, Base(i), step, mix);
                    Finish();
                    if (ctx.Inject && pass == 0 && pn == "adresse") Upload(bufs[0], [0xDEADBEEF]);
                    foreach (ulong flip in (ulong[])[0, ulong.MaxValue])
                        for (int i = 0; i < bufs.Count; i++)
                        {
                            ClearErr();
                            Arg(check, 0, bufs[i]); Arg(check, 1, Base(i)); Arg(check, 2, step); Arg(check, 3, mix); Arg(check, 4, flip); Arg(check, 5, errBuf);
                            Go(check, chunk / 8); Finish();
                            var e = ReadErr();
                            if (e[0] == 0) continue;
                            double at = (i * (double)chunk + 8.0 * (e[1] | (ulong)e[2] << 32)) / (1 << 20);
                            ctx.Error("gpu", $"{name} : {e[0]} erreur(s) de mémoire vidéo, motif {pn}, vers {at:F0} Mo, bits {e[4]:X8}{e[3]:X8}");
                        }
                }
            }
            foreach (var b in bufs) clReleaseMemObject(b);
        }

        void Fill(nint b, long bytes, ulong bas, ulong step, uint mix)
        { Arg(fill, 0, b); Arg(fill, 1, bas); Arg(fill, 2, step); Arg(fill, 3, mix); Arg(fill, 4, 0UL); Go(fill, bytes / 8); }

        /// Les lancements sont calibrés vers 25 à 50 ms : au-delà de 2 s, Windows réinitialiserait le pilote.
        void Burn(double until, bool bursts)
        {
            if (ctx.Stop || ctx.Elapsed >= until) return;
            ctx.Step($"{name} : " + (bursts ? "à-coups de calcul" : "calcul intensif"));
            const int blocks = 5;
            uint iters = 256;
            long items = 1 << 20;
            nint all = Buffer(4 * 1024 * blocks), one = Buffer(4096);

            while (true)
            {
                Reference(); ClearErr(); Shot(0);
                var sw = Stopwatch.StartNew();
                Shot(0);
                if (sw.Elapsed.TotalMilliseconds >= 25 || ctx.Expired) break;
                if (iters < 4096) iters *= 2; else if (items < 1 << 26) items *= 2; else break;
            }

            for (long shots = 1; !ctx.Stop && ctx.Elapsed < until; shots++)
            {
                if (bursts && ctx.Elapsed % 0.4 is > 0.2 and var phase) Thread.Sleep(Math.Max(1, (int)((0.4 - phase) * 1000)));
                Shot(ctx.Inject && shots == 3 ? 1u : 0u);
                if (shots % 8 == 0) CheckErrors();
            }
            CheckErrors();
            clReleaseMemObject(all); clReleaseMemObject(one);

            // Référence à la majorité de cinq exécutions réparties sur la carte.
            void Reference()
            {
                Arg(gold, 0, all); Arg(gold, 1, iters); Go(gold, 1024 * blocks); Finish();
                var a = Download(all, 1024 * blocks);
                var best = new uint[1024];
                int bad = 0;
                for (int l = 0; l < 1024; l++)
                {
                    var v = Enumerable.Range(0, blocks).Select(b => a[b * 1024 + l]).ToList();
                    best[l] = v.GroupBy(x => x).OrderByDescending(x => x.Count()).First().Key;
                    bad += v.Count(x => x != best[l]);
                }
                if (bad > 0) ctx.Error("gpu", $"{name} : {bad} résultat(s) de référence en désaccord");
                Upload(one, best);
            }
            void Shot(uint bad) { Arg(burn, 0, one); Arg(burn, 1, iters); Arg(burn, 2, errBuf); Arg(burn, 3, bad); Go(burn, items); Finish(); }
            void CheckErrors()
            {
                uint n = ReadErr()[0];
                if (n == 0) return;
                ctx.Error("gpu", $"{name} : {n} résultat(s) de calcul faux");
                ClearErr();
            }
        }
    }
}
