// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Runtime.InteropServices;
using System.Text;
using Saumon.Core;

namespace Saumon.Workers;

/// Échec d'un appel OpenCL. Lost : la carte ou son pilote ne répond plus (réinitialisation, retrait). Jamais un écart de données.
public sealed class GpuApiException(string what, int code) : Exception($"{what} a échoué (code OpenCL {code})")
{
    public int Code => code;
    public string What => what;
    public bool Lost => code is -36 or -9999 || code is -5 or -14 && what.StartsWith("Le calcul", StringComparison.Ordinal);
    public bool Resource => code is -4 or -5 or -6 or -61;
}

public interface IGpuBuffer : IDisposable { long Bytes { get; } }

/// Résultat d'un contrôle sur la carte : nombre de comparaisons fausses, bits différents, et jusqu'à 8 exemples (indice local, lu, attendu).
public sealed record CheckResult(uint Count, uint Bits, (long Index, ulong Got, ulong Want)[] Examples);
public sealed record BurnResult(uint Count, uint Bits, (long Item, uint Got, uint Want)[] Examples, uint[] Sample);

/// Ce que le moteur demande à une carte. L'implémentation OpenCL et la carte simulée des autotests offrent la même surface.
public interface IGpuDevice : IDisposable
{
    GpuDevice Info { get; }
    /// Options de compilation fixes, gardées avec chaque preuve.
    string Options { get; }
    int Tile { get; }
    bool Fp64 { get; }
    bool Fp16 { get; }
    /// Objets OpenCL vivants (contextes, files, programmes, noyaux, tampons) : zéro après Dispose.
    int Live { get; }
    /// Budget de mémoire vidéo du processus et usage courant, si Windows le donne pour cette carte avec certitude.
    (long Budget, long Usage)? VideoBudget();
    IGpuBuffer? Alloc(long bytes, out int code);
    void Write(IGpuBuffer b, long offset, ReadOnlySpan<byte> data);
    void Read(IGpuBuffer b, long offset, Span<byte> data);
    void Copy(IGpuBuffer src, long srcOffset, IGpuBuffer dst, long dstOffset, long bytes);
    void Fill(IGpuBuffer b, long start, long words, long baseIndex, Pattern p, ulong flip);
    void Scatter(IGpuBuffer b, long start, long words, long total, long baseIndex, Pattern p, ulong stride);
    CheckResult Check(IGpuBuffer b, long start, long words, long baseIndex, Pattern p, ulong flip);
    void Int(IGpuBuffer o, uint seed, int items, uint rounds);
    void Fp(string kernel, IGpuBuffer[] args, int items);
    void Matrix(IGpuBuffer a, IGpuBuffer b, IGpuBuffer c, int n);
    void Mixed(IGpuBuffer src, IGpuBuffer dst, long start, long words, long guard, ulong seed, uint rounds);
    void Gold(IGpuBuffer o, uint iters, uint seed);
    BurnResult Burn(IGpuBuffer gold, uint iters, uint seed, long items, uint pick, uint bad);
    void Finish();
}

/// Accès à OpenCL.dll, fourni par les pilotes NVIDIA, AMD et Intel. Chaque appel est contrôlé.
public static unsafe partial class Cl
{
    const string Lib = "OpenCL.dll";
    [LibraryImport(Lib)] public static partial int clGetPlatformIDs(uint n, nint* p, uint* count);
    [LibraryImport(Lib)] public static partial int clGetPlatformInfo(nint p, uint what, nuint size, void* v, nuint* ret);
    [LibraryImport(Lib)] public static partial int clGetDeviceIDs(nint plat, ulong type, uint n, nint* d, uint* count);
    [LibraryImport(Lib)] public static partial int clGetDeviceInfo(nint d, uint what, nuint size, void* v, nuint* ret);
    [LibraryImport(Lib)] public static partial nint clCreateContext(nint props, uint n, nint* d, nint cb, nint data, int* err);
    [LibraryImport(Lib)] public static partial nint clCreateCommandQueue(nint ctx, nint dev, ulong props, int* err);
    [LibraryImport(Lib)] public static partial nint clCreateProgramWithSource(nint ctx, uint n, byte** src, nuint* len, int* err);
    [LibraryImport(Lib)] public static partial int clBuildProgram(nint p, uint n, nint* d, byte* opt, nint cb, nint data);
    [LibraryImport(Lib)] public static partial int clGetProgramBuildInfo(nint p, nint d, uint what, nuint size, void* v, nuint* ret);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)] public static partial nint clCreateKernel(nint p, string name, int* err);
    [LibraryImport(Lib)] public static partial int clSetKernelArg(nint k, uint i, nuint size, void* v);
    [LibraryImport(Lib)] public static partial nint clCreateBuffer(nint ctx, ulong flags, nuint size, void* host, int* err);
    [LibraryImport(Lib)] public static partial int clEnqueueNDRangeKernel(nint q, nint k, uint dim, nuint* off, nuint* global, nuint* local, uint n, nint wait, nint ev);
    [LibraryImport(Lib)] public static partial int clEnqueueReadBuffer(nint q, nint m, uint block, nuint off, nuint size, void* p, uint n, nint wait, nint ev);
    [LibraryImport(Lib)] public static partial int clEnqueueWriteBuffer(nint q, nint m, uint block, nuint off, nuint size, void* p, uint n, nint wait, nint ev);
    [LibraryImport(Lib)] public static partial int clEnqueueCopyBuffer(nint q, nint src, nint dst, nuint so, nuint dof, nuint size, uint n, nint wait, nint ev);
    [LibraryImport(Lib)] public static partial int clFinish(nint q);
    [LibraryImport(Lib)] public static partial int clReleaseMemObject(nint m);
    [LibraryImport(Lib)] public static partial int clReleaseKernel(nint k);
    [LibraryImport(Lib)] public static partial int clReleaseProgram(nint p);
    [LibraryImport(Lib)] public static partial int clReleaseCommandQueue(nint q);
    [LibraryImport(Lib)] public static partial int clReleaseContext(nint c);

    public static void Ok(int code, string what) { if (code != 0) throw new GpuApiException(what, code); }

    /// Lit une propriété de taille fixe. Null si l'appel échoue ou si la taille rendue ne correspond pas.
    public static T? Info<T>(nint d, uint what) where T : unmanaged
    {
        T v = default;
        nuint ret = 0;
        return clGetDeviceInfo(d, what, (nuint)sizeof(T), &v, &ret) == 0 && ret == (nuint)sizeof(T) ? v : null;
    }
    public static byte[]? Bytes(nint d, uint what, int size)
    {
        var b = new byte[size];
        nuint ret = 0;
        fixed (byte* p = b) return clGetDeviceInfo(d, what, (nuint)size, p, &ret) == 0 && ret == (nuint)size ? b : null;
    }
    public static string? Text(nint d, uint what) => Str((s, v, r) => clGetDeviceInfo(d, what, s, v, r));
    public static string? PlatformText(nint p, uint what) => Str((s, v, r) => clGetPlatformInfo(p, what, s, v, r));
    delegate int Getter(nuint size, void* v, nuint* ret);
    static string? Str(Getter get)
    {
        nuint n = 0;
        if (get(0, null, &n) != 0 || n == 0 || n > 1 << 16) return null;
        var b = new byte[(int)n];
        fixed (byte* p = b) if (get(n, p, null) != 0) return null;
        return Encoding.UTF8.GetString(b).TrimEnd('\0').Trim();
    }
}

/// Une carte ouverte par OpenCL. Tout objet créé est suivi et libéré, même après une initialisation partielle ou une exception.
public sealed unsafe class ClDevice : IGpuDevice
{
    const string Source = """
        #pragma OPENCL FP_CONTRACT OFF
        ulong val(uint mode, ulong a, ulong b, ulong i) {
            if (mode == 0) return a + i * b;
            if (mode == 1) { ulong v = a + i * b; return v ^ (v >> 29); }
            if (mode == 2) { ulong z = a + i * 0x9E3779B97F4A7C15UL + 0x9E3779B97F4A7C15UL; z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL; return z ^ (z >> 31); }
            return ((i >> a) & 1) ? 0xFFFFFFFFFFFFFFFFUL : 0UL; }
        kernel void fill(global ulong* m, ulong start, ulong base, uint mode, ulong a, ulong b, ulong flip) {
            ulong k = start + get_global_id(0); m[k] = val(mode, a, b, base + k) ^ flip; }
        kernel void scatter(global ulong* m, ulong start, ulong total, ulong base, uint mode, ulong a, ulong b, ulong flip, ulong stride) {
            ulong k = ((start + get_global_id(0)) * stride) % total; m[k] = val(mode, a, b, base + k) ^ flip; }
        kernel void check(global ulong* m, ulong start, ulong base, uint mode, ulong a, ulong b, ulong flip, global uint* err) {
            ulong k = start + get_global_id(0); ulong want = val(mode, a, b, base + k) ^ flip, got = m[k];
            if (got != want) { ulong x = got ^ want; uint n = atomic_inc(err); atomic_add(err + 1, (uint)popcount(x));
                if (n < 8) { global uint* e = err + 2 + n * 6; e[0] = (uint)k; e[1] = (uint)(k >> 32); e[2] = (uint)got; e[3] = (uint)(got >> 32); e[4] = (uint)want; e[5] = (uint)(want >> 32); } }
            m[k] = ~want; }
        kernel void intk(global ulong* o, uint seed, uint rounds) {
            uint i = get_global_id(0); uint x = seed ^ (i * 0x9E3779B9u), y = i + 0x7F4A7C15u, c = 0u; ulong acc = ((ulong)seed << 32) | i;
            for (uint r = 0; r < rounds; r++) { x = rotate(x, 5u) ^ y; y = y * 0x85EBCA6Bu + x; uint s = x + y; c += (s < x) ? 1u : 0u;
                acc = acc * 0x9E3779B97F4A7C15UL + (ulong)s; acc ^= acc >> 31; y ^= mul_hi(x, y | 1u); }
            o[2 * i] = acc; o[2 * i + 1] = ((ulong)c << 32) | (ulong)(x ^ y); }
        kernel void ffma(global const uint* x, global const uint* y, global const uint* z, global uint* o) { size_t i = get_global_id(0); o[i] = as_uint(fma(as_float(x[i]), as_float(y[i]), as_float(z[i]))); }
        kernel void ffma4(global const uint4* x, global const uint4* y, global const uint4* z, global uint4* o) { size_t i = get_global_id(0); o[i] = as_uint4(fma(as_float4(x[i]), as_float4(y[i]), as_float4(z[i]))); }
        kernel void fmul(global const uint* x, global const uint* y, global uint* o) { size_t i = get_global_id(0); o[i] = as_uint(as_float(x[i]) * as_float(y[i])); }
        kernel void fadd(global const uint* x, global const uint* y, global uint* o) { size_t i = get_global_id(0); o[i] = as_uint(as_float(x[i]) + as_float(y[i])); }
        kernel void matmul(global const float* A, global const float* B, global float* C, int n) {
            local float As[T][T]; local float Bs[T][T];
            int c = get_global_id(0), r = get_global_id(1), lc = get_local_id(0), lr = get_local_id(1); float acc = 0.0f;
            for (int t = 0; t < (n + T - 1) / T; t++) {
                int ac = t * T + lc, br = t * T + lr;
                As[lr][lc] = (r < n && ac < n) ? A[r * n + ac] : 0.0f; Bs[lr][lc] = (br < n && c < n) ? B[br * n + c] : 0.0f;
                barrier(CLK_LOCAL_MEM_FENCE);
                for (int k = 0; k < T; k++) acc = acc + As[lr][k] * Bs[k][lc];
                barrier(CLK_LOCAL_MEM_FENCE); }
            if (r < n && c < n) C[r * n + c] = acc; }
        kernel void mixed(global const ulong* src, global ulong* dst, ulong start, ulong guard, ulong seed, uint rounds) {
            ulong k = start + get_global_id(0); ulong x = src[k];
            for (uint r = 0; r < rounds; r++) { x ^= x >> 27; x *= 0x94D049BB133111EBUL; x += seed + k; }
            dst[guard + k] = x; }
        uint work(uint lane, uint iters, uint seed) {
            float off = (float)lane * 0.001f;
            float4 a = (float4)(1.1f + off, 1.2f + off, 1.3f + off, 1.4f + off), c = a * 1.5f, d = a * 1.7f, e = a * 1.9f;
            uint4 u = (uint4)(lane ^ seed, lane + 77u + seed, lane * 31u + 5u, ~lane ^ (seed * 3u));
            for (uint i = 0; i < iters; i++) {
                a = fma(a, (float4)(0.9999f), (float4)(0.001f)); c = fma(c, (float4)(0.9998f), (float4)(0.002f));
                d = fma(d, (float4)(0.9997f), (float4)(0.003f)); e = fma(e, (float4)(0.9996f), (float4)(0.004f));
                u = u * 1664525u + 1013904223u; u ^= u >> 13; }
            uint4 h = u ^ as_uint4(a) ^ (as_uint4(c) * 3u) ^ (as_uint4(d) * 5u) ^ (as_uint4(e) * 7u);
            return h.x ^ (h.y * 3u) ^ (h.z * 5u) ^ (h.w * 7u); }
        kernel void gold(global uint* o, uint iters, uint seed) { size_t i = get_global_id(0); o[i] = work((uint)(i & 1023), iters, seed); }
        kernel void burn(global const uint* g, uint iters, uint seed, global uint* err, global uint* sample, uint pick, uint bad) {
            size_t i = get_global_id(0); uint lane = (uint)(i & 1023);
            uint r = work(lane, iters, seed); if (bad && i == 5000) r ^= 16;
            if ((uint)(i >> 10) == pick) sample[lane] = r;
            uint want = g[lane];
            if (r != want) { uint n = atomic_inc(err); atomic_add(err + 1, (uint)popcount(r ^ want));
                if (n < 4) { global uint* e = err + 2 + n * 4; e[0] = (uint)i; e[1] = (uint)(i >> 32); e[2] = r; e[3] = want; } } }
        """;
    const string Source64 = """
        #pragma OPENCL EXTENSION cl_khr_fp64 : enable
        #pragma OPENCL FP_CONTRACT OFF
        kernel void dfma(global const ulong* x, global const ulong* y, global const ulong* z, global ulong* o) { size_t i = get_global_id(0); o[i] = as_ulong(fma(as_double(x[i]), as_double(y[i]), as_double(z[i]))); }
        kernel void dmul(global const ulong* x, global const ulong* y, global ulong* o) { size_t i = get_global_id(0); o[i] = as_ulong(as_double(x[i]) * as_double(y[i])); }
        kernel void dadd(global const ulong* x, global const ulong* y, global ulong* o) { size_t i = get_global_id(0); o[i] = as_ulong(as_double(x[i]) + as_double(y[i])); }
        """;

    readonly nint _dev, _cl, _q;
    readonly List<(nint H, int Kind)> _owned = []; // 0 tampon, 1 noyau, 2 programme, 3 file, 4 contexte
    readonly Dictionary<string, nint> _k = [];
    nint _err, _sample;
    bool _disposed;

    public GpuDevice Info { get; }
    public string Options { get; }
    public int Tile { get; }
    public bool Fp64 { get; private set; }
    public bool Fp16 => false; // demi-précision : non testée par cette version, annoncée comme telle
    public int Live { get { lock (_owned) return _owned.Count; } }
    /// Temps de compilation mesuré à part, jamais compté comme charge.
    public double CompileSeconds { get; }
    public string BuildLog { get; private set; } = "";

    public ClDevice(nint dev, GpuDevice info)
    {
        _dev = dev; Info = info;
        try
        {
            int e;
            _cl = Cl.clCreateContext(0, 1, &dev, 0, 0, &e); Own(_cl, 4, e, "L'ouverture de la carte");
            _q = Cl.clCreateCommandQueue(_cl, dev, 0, &e); Own(_q, 3, e, "La création de la file de commandes");
            ulong wg = Cl.Info<nuint>(dev, 0x1004) is { } w ? (ulong)w : 0; // CL_DEVICE_MAX_WORK_GROUP_SIZE
            Tile = wg >= 256 ? 16 : wg >= 64 ? 8 : throw new GpuApiException("La lecture de la taille des groupes de calcul", -30);
            Options = $"-D T={Tile}";
            var sw = System.Diagnostics.Stopwatch.StartNew();
            nint prog = Build(Source, Options) ?? throw new NotSupportedException($"{info.Title} : compilation OpenCL refusée par le pilote. {BuildLog}");
            foreach (var k in (string[])["fill", "scatter", "check", "intk", "ffma", "ffma4", "fmul", "fadd", "matmul", "mixed", "gold", "burn"]) _k[k] = Kernel(prog, k);
            if (info.Fp64 && Build(Source64, "") is { } p64)
            {
                foreach (var k in (string[])["dfma", "dmul", "dadd"]) _k[k] = Kernel(p64, k);
                Fp64 = true;
            }
            CompileSeconds = sw.Elapsed.TotalSeconds;
            _err = Raw(4 * 64); _sample = Raw(4 * 1024);
        }
        catch { Dispose(); throw; }
    }

    void Own(nint h, int kind, int code, string what)
    {
        if (code != 0 || h == 0) throw new GpuApiException(what, code != 0 ? code : -9998);
        lock (_owned) _owned.Add((h, kind));
    }

    nint? Build(string src, string options)
    {
        var bytes = Encoding.ASCII.GetBytes(src);
        int e;
        nint prog;
        fixed (byte* s = bytes)
        {
            byte* ps = s;
            nuint len = (nuint)bytes.Length;
            prog = Cl.clCreateProgramWithSource(_cl, 1, &ps, &len, &e);
        }
        Own(prog, 2, e, "La création du programme");
        var opt = Encoding.ASCII.GetBytes(options + "\0");
        nint d = _dev;
        int code;
        fixed (byte* o = opt) code = Cl.clBuildProgram(prog, 1, &d, o, 0, 0);
        if (code == 0) return prog;
        // Journal borné : un pilote peut en produire des mégaoctets.
        nuint n = 0;
        Cl.clGetProgramBuildInfo(prog, d, 0x1183, 0, null, &n);
        int keep = (int)Math.Min((ulong)n, 4096);
        var log = new byte[Math.Max(1, keep)];
        nuint got = 0;
        fixed (byte* l = log) if (keep > 0 && Cl.clGetProgramBuildInfo(prog, d, 0x1183, (nuint)keep, l, &got) != 0) got = 0;
        BuildLog = LogText(code, log, (ulong)got, (ulong)n);
        return null;
    }

    /// Journal de compilation montré à l'utilisateur : 4 096 octets au plus, caractères de contrôle retirés, taille d'origine annoncée.
    public static string LogText(int code, byte[] log, ulong got, ulong total)
    {
        string text = Encoding.UTF8.GetString(log, 0, (int)Math.Min(Math.Min(got, (ulong)log.Length), 4096)).TrimEnd('\0').Trim();
        text = GpuText.Clean(text, 4096);
        return $"Code {code}. " + (text == "" ? "Journal vide." : text) + (total > 4096 ? $" [journal tronqué : {total} octets au total]" : "");
    }

    nint Kernel(nint prog, string name) { int e; var k = Cl.clCreateKernel(prog, name, &e); Own(k, 1, e, $"Le noyau {name}"); return k; }
    nint Raw(long bytes) { int e; var m = Cl.clCreateBuffer(_cl, 1, (nuint)bytes, null, &e); Own(m, 0, e, "L'allocation d'un tampon de contrôle"); return m; }

    sealed class Buf(ClDevice owner, nint h, long bytes) : IGpuBuffer
    {
        public nint H { get; private set; } = h;
        public long Bytes => bytes;
        public void Dispose() { if (H != 0) { owner.Release(H); H = 0; } }
    }

    void Release(nint h)
    {
        lock (_owned)
        {
            int i = _owned.FindIndex(o => o.H == h);
            if (i < 0) return;
            _owned.RemoveAt(i);
        }
        Cl.clReleaseMemObject(h);
    }

    public IGpuBuffer? Alloc(long bytes, out int code)
    {
        if (bytes <= 0 || bytes % 8 != 0) throw new ArgumentOutOfRangeException(nameof(bytes), $"Taille de tampon refusée : {bytes}");
        int e;
        var m = Cl.clCreateBuffer(_cl, 1, (nuint)bytes, null, &e);
        code = e != 0 ? e : m == 0 ? -4 : 0;
        if (code != 0) { if (m != 0) Cl.clReleaseMemObject(m); return null; }
        lock (_owned) _owned.Add((m, 0));
        return new Buf(this, m, bytes);
    }

    static nint H(IGpuBuffer b) => ((Buf)b).H;
    static void Arg<T>(nint k, uint i, T v) where T : unmanaged => Cl.Ok(Cl.clSetKernelArg(k, i, (nuint)sizeof(T), &v), "Le réglage d'un calcul");
    void Go(string name, long n, long local = 0)
    {
        nuint g = (nuint)n, l = (nuint)local;
        Cl.Ok(Cl.clEnqueueNDRangeKernel(_q, _k[name], 1, null, &g, local > 0 ? &l : null, 0, 0, 0), "Le lancement d'un calcul");
    }

    public (long Budget, long Usage)? VideoBudget() => Info.DxgiMatched ? Dxgi.Budget(Info) : null;

    public void Write(IGpuBuffer b, long offset, ReadOnlySpan<byte> data)
    { fixed (byte* p = data) Cl.Ok(Cl.clEnqueueWriteBuffer(_q, H(b), 1, (nuint)offset, (nuint)data.Length, p, 0, 0, 0), "L'envoi de données vers la carte"); }
    public void Read(IGpuBuffer b, long offset, Span<byte> data)
    { fixed (byte* p = data) Cl.Ok(Cl.clEnqueueReadBuffer(_q, H(b), 1, (nuint)offset, (nuint)data.Length, p, 0, 0, 0), "La lecture de données depuis la carte"); }
    public void Copy(IGpuBuffer src, long so, IGpuBuffer dst, long dof, long bytes)
    { Cl.Ok(Cl.clEnqueueCopyBuffer(_q, H(src), H(dst), (nuint)so, (nuint)dof, (nuint)bytes, 0, 0, 0), "La copie entre tampons de la carte"); Finish(); }

    void Pat(nint k, uint from, Pattern p) { Arg(k, from, (uint)p.Mode); Arg(k, from + 1, p.A); Arg(k, from + 2, p.B); }

    public void Fill(IGpuBuffer b, long start, long words, long baseIndex, Pattern p, ulong flip)
    {
        var k = _k["fill"];
        Arg(k, 0, H(b)); Arg(k, 1, (ulong)start); Arg(k, 2, (ulong)baseIndex); Pat(k, 3, p); Arg(k, 6, flip);
        Go("fill", words);
    }

    public void Scatter(IGpuBuffer b, long start, long words, long total, long baseIndex, Pattern p, ulong stride)
    {
        var k = _k["scatter"];
        Arg(k, 0, H(b)); Arg(k, 1, (ulong)start); Arg(k, 2, (ulong)total); Arg(k, 3, (ulong)baseIndex); Pat(k, 4, p); Arg(k, 7, 0UL); Arg(k, 8, stride);
        Go("scatter", words);
    }

    public CheckResult Check(IGpuBuffer b, long start, long words, long baseIndex, Pattern p, ulong flip)
    {
        var zero = new byte[4 * 64];
        fixed (byte* z = zero) Cl.Ok(Cl.clEnqueueWriteBuffer(_q, _err, 1, 0, (nuint)zero.Length, z, 0, 0, 0), "La remise à zéro du compteur d'erreurs");
        var k = _k["check"];
        Arg(k, 0, H(b)); Arg(k, 1, (ulong)start); Arg(k, 2, (ulong)baseIndex); Pat(k, 3, p); Arg(k, 6, flip); Arg(k, 7, _err);
        Go("check", words);
        var e = new uint[64];
        fixed (uint* pe = e) Cl.Ok(Cl.clEnqueueReadBuffer(_q, _err, 1, 0, 4 * 64, pe, 0, 0, 0), "La lecture du compteur d'erreurs");
        int n = (int)Math.Min(e[0], 8u);
        var ex = new (long, ulong, ulong)[n];
        for (int i = 0; i < n; i++) { int o = 2 + i * 6; ex[i] = ((long)(e[o] | (ulong)e[o + 1] << 32), e[o + 2] | (ulong)e[o + 3] << 32, e[o + 4] | (ulong)e[o + 5] << 32); }
        return new(e[0], e[1], ex);
    }

    public void Int(IGpuBuffer o, uint seed, int items, uint rounds)
    { var k = _k["intk"]; Arg(k, 0, H(o)); Arg(k, 1, seed); Arg(k, 2, rounds); Go("intk", items); Finish(); }

    public void Fp(string kernel, IGpuBuffer[] args, int items)
    {
        var k = _k[kernel];
        for (uint i = 0; i < args.Length; i++) Arg(k, i, H(args[i]));
        Go(kernel, kernel == "ffma4" ? items / 4 : items);
        Finish();
    }

    public void Matrix(IGpuBuffer a, IGpuBuffer b, IGpuBuffer c, int n)
    {
        var k = _k["matmul"];
        Arg(k, 0, H(a)); Arg(k, 1, H(b)); Arg(k, 2, H(c)); Arg(k, 3, n);
        nuint g = (nuint)((n + Tile - 1) / Tile * Tile);
        nuint* gs = stackalloc nuint[2] { g, g };
        nuint* ls = stackalloc nuint[2] { (nuint)Tile, (nuint)Tile };
        Cl.Ok(Cl.clEnqueueNDRangeKernel(_q, k, 2, null, gs, ls, 0, 0, 0), "Le lancement d'un calcul");
        Finish();
    }

    public void Mixed(IGpuBuffer src, IGpuBuffer dst, long start, long words, long guard, ulong seed, uint rounds)
    {
        var k = _k["mixed"];
        Arg(k, 0, H(src)); Arg(k, 1, H(dst)); Arg(k, 2, (ulong)start); Arg(k, 3, (ulong)guard); Arg(k, 4, seed); Arg(k, 5, rounds);
        Go("mixed", words);
        Finish();
    }

    public void Gold(IGpuBuffer o, uint iters, uint seed)
    { var k = _k["gold"]; Arg(k, 0, H(o)); Arg(k, 1, iters); Arg(k, 2, seed); Go("gold", o.Bytes / 4); Finish(); }

    public BurnResult Burn(IGpuBuffer gold, uint iters, uint seed, long items, uint pick, uint bad)
    {
        var zero = new byte[4 * 64];
        fixed (byte* z = zero) Cl.Ok(Cl.clEnqueueWriteBuffer(_q, _err, 1, 0, (nuint)zero.Length, z, 0, 0, 0), "La remise à zéro du compteur d'erreurs");
        var k = _k["burn"];
        Arg(k, 0, H(gold)); Arg(k, 1, iters); Arg(k, 2, seed); Arg(k, 3, _err); Arg(k, 4, _sample); Arg(k, 5, pick); Arg(k, 6, bad);
        Go("burn", items);
        var e = new uint[64];
        var s = new uint[1024];
        fixed (uint* pe = e) Cl.Ok(Cl.clEnqueueReadBuffer(_q, _err, 1, 0, 4 * 64, pe, 0, 0, 0), "Le calcul");
        fixed (uint* ps = s) Cl.Ok(Cl.clEnqueueReadBuffer(_q, _sample, 1, 0, 4 * 1024, ps, 0, 0, 0), "Le calcul");
        int n = (int)Math.Min(e[0], 4u);
        var ex = new (long, uint, uint)[n];
        for (int i = 0; i < n; i++) { int o = 2 + i * 4; ex[i] = ((long)(e[o] | (ulong)e[o + 1] << 32), e[o + 2], e[o + 3]); }
        return new(e[0], e[1], ex, s);
    }

    public void Finish() => Cl.Ok(Cl.clFinish(_q), "Le calcul");

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_q != 0) Cl.clFinish(_q); // attend les commandes en vol avant de libérer leurs tampons
        List<(nint H, int Kind)> all;
        lock (_owned) { all = [.. _owned]; _owned.Clear(); }
        foreach (var (h, kind) in all.OrderBy(o => o.Kind).ThenByDescending(o => all.IndexOf(o)))
            _ = kind switch { 0 => Cl.clReleaseMemObject(h), 1 => Cl.clReleaseKernel(h), 2 => Cl.clReleaseProgram(h), 3 => Cl.clReleaseCommandQueue(h), _ => Cl.clReleaseContext(h) };
    }
}

/// Inventaire des cartes : OpenCL pour ce qui est testable, DXGI pour ce que Windows voit. Jamais d'implémentation sur processeur.
public static unsafe class GpuInventory
{
    public sealed record Found(GpuDevice Info, nint Handle);

    /// Ce qu'OpenCL a répondu, propriété par propriété : null quand la lecture échoue. Aucune règle de tri ici.
    public sealed record DeviceProbe(nint Handle, ulong? Type, string? Name, string? Vendor, string? Driver, string? OpenCl, string? Extensions,
        uint? Units, uint? Clock, ulong? Global, ulong? MaxAlloc, uint? Unified, ulong? FpConfig, byte[]? Uuid, uint? LuidValid, byte[]? Luid, byte[]? Pci);
    public sealed record PlatformProbe(string? Name, int ListCode, List<DeviceProbe> Devices);
    /// Code : retour de clGetPlatformIDs, -1 si OpenCL.dll est absent.
    public sealed record Probe(int Code, List<PlatformProbe> Platforms);

    public static List<Found> Read(out List<string> notes)
    {
        notes = [];
        var windows = Dxgi.Adapters(notes);
        return Build(ProbeOpenCl(), windows, notes);
    }

    static Probe ProbeOpenCl()
    {
        uint np = 0;
        nint* plats = stackalloc nint[32];
        int code;
        try { code = Cl.clGetPlatformIDs(32, plats, &np); }
        catch (DllNotFoundException) { return new(-1, []); }
        var list = new List<PlatformProbe>();
        for (int i = 0; code == 0 && i < Math.Min(np, 32u); i++)
        {
            uint nd = 0;
            nint* devs = stackalloc nint[32];
            int dc = Cl.clGetDeviceIDs(plats[i], 4, 32, devs, &nd); // 4 = GPU seulement
            var devices = new List<DeviceProbe>();
            for (int j = 0; dc == 0 && j < Math.Min(nd, 32u); j++)
            {
                nint d = devs[j];
                string? ext = Cl.Text(d, 0x1030);
                bool uuid = ext?.Contains("cl_khr_device_uuid") == true;
                devices.Add(new(d, Cl.Info<ulong>(d, 0x1000), Cl.Text(d, 0x102B), Cl.Text(d, 0x102C), Cl.Text(d, 0x102D), Cl.Text(d, 0x102F), ext,
                    Cl.Info<uint>(d, 0x1002), Cl.Info<uint>(d, 0x100C), Cl.Info<ulong>(d, 0x101F), Cl.Info<ulong>(d, 0x1010),
                    Cl.Info<uint>(d, 0x1035), Cl.Info<ulong>(d, 0x101B), // CL_DEVICE_HOST_UNIFIED_MEMORY, CL_DEVICE_SINGLE_FP_CONFIG
                    uuid ? Cl.Bytes(d, 0x106A, 16) : null, uuid ? Cl.Info<uint>(d, 0x106C) : null, uuid ? Cl.Bytes(d, 0x106D, 8) : null, // UUID, LUID valide, LUID
                    ext?.Contains("cl_khr_pci_bus_info") == true ? Cl.Bytes(d, 0x410F, 16) : null));
            }
            list.Add(new(Cl.PlatformText(plats[i], 0x0902), dc, devices)); // CL_PLATFORM_NAME
        }
        return new(code, list);
    }

    /// Règles de l'inventaire, sans appel au système : jamais une implémentation sur processeur, aucune fusion de cartes indiscernables,
    /// une carte vue par Windows mais pas par OpenCL reste visible avec sa raison.
    public static List<Found> Build(Probe probe, List<Dxgi.Adapter> windows, List<string> notes)
    {
        var found = new List<Found>();
        var luids = new Dictionary<GpuDevice, ulong>();
        if (probe.Code == -1) notes.Add("OpenCL n'est pas installé (OpenCL.dll absent) : pilote graphique manquant ?");
        else if (probe.Code == -1001 || probe.Code == 0 && probe.Platforms.Count == 0) notes.Add("Aucune plateforme OpenCL : le pilote graphique n'installe pas OpenCL, ou il manque.");
        else if (probe.Code != 0) notes.Add($"OpenCL ne répond pas (code {probe.Code}).");
        foreach (var plat in probe.Platforms)
        {
            string platform = plat.Name ?? "Plateforme inconnue";
            if (plat.ListCode == -1) continue; // aucune carte sur cette plateforme
            if (plat.ListCode != 0) { notes.Add($"{platform} : liste des cartes illisible (code {plat.ListCode})."); continue; }
            foreach (var p in plat.Devices)
            {
                if (Describe(p, platform, windows, notes) is not var (info, luid)) continue;
                // Couche de traduction (OpenCLOn12) : écarte le rendu logiciel et les doublons d'une carte déjà vue nativement.
                if (platform.Contains("OpenCLOn12", StringComparison.OrdinalIgnoreCase) || platform.Contains("D3D12", StringComparison.OrdinalIgnoreCase))
                {
                    if (luid != null && windows.Any(a => a.Luid == luid && a.Software)) continue;
                    if (found.Any(f => f.Info.Id == info.Id || luid != null && luids.TryGetValue(f.Info, out var l) && l == luid)) continue;
                }
                if (found.Any(f => f.Info.Id == info.Id))
                {
                    // Même empreinte : rien ne les distingue sûrement. Repères séparés, jamais d'historique commun.
                    string ambiguous = "identité ambiguë : une autre carte donne la même empreinte, leurs historiques ne seront pas réunis";
                    foreach (var twin in found.Where(f => f.Info.Id == info.Id)) { twin.Info.Reliable = false; twin.Info.IdentityNote = ambiguous; }
                    info.Id = GpuDevice.Digest("n", info.Id + "/" + found.Count);
                    info.Reliable = false;
                    info.IdentityNote = ambiguous;
                }
                if (luid is { } id) { luids[info] = id; if (info.DxgiMatched) Dxgi.Remember(info.Id, id); }
                found.Add(new(info, p.Handle));
            }
        }
        for (int i = 0; i < found.Count; i++) found[i].Info.Index = i;
        // Cartes vues par Windows sans équivalent OpenCL : visibles, avec la raison.
        foreach (var w in windows.Where(w => !w.Software && !luids.ContainsValue(w.Luid)))
        {
            if (found.Any(f => !f.Info.DxgiMatched && f.Info.Name.Contains(w.Name.Split(' ').Last(), StringComparison.OrdinalIgnoreCase))) continue; // probablement la même, sans LUID
            found.Add(new(new GpuDevice
            {
                Id = GpuDevice.Digest("w", w.Name + "/" + w.Luid), Name = w.Name, DedicatedBytes = w.Dedicated, Available = false,
                Kind = w.Dedicated < 512L << 20 ? "intégrée" : "dédiée",
                Reason = "Vue par Windows, mais absente d'OpenCL : le pilote n'expose pas OpenCL pour elle, ou elle est désactivée.",
            }, 0));
        }
        return found;
    }

    static (GpuDevice Info, ulong? Luid)? Describe(DeviceProbe d, string platform, List<Dxgi.Adapter> windows, List<string> notes)
    {
        ulong type = d.Type ?? 0; // CL_DEVICE_TYPE
        if ((type & 4) == 0 || (type & 2) != 0) return null; // jamais une implémentation sur processeur
        string name = d.Name ?? "";
        string ext = d.Extensions ?? "";
        var info = new GpuDevice
        {
            Name = name == "" ? "Carte graphique sans nom" : name, Vendor = d.Vendor ?? "", Platform = platform,
            Driver = d.Driver ?? "inconnu", OpenCl = d.OpenCl ?? "",
            ComputeUnits = (int)(d.Units ?? 0), ClockMhz = (int)(d.Clock ?? 0),
            GlobalBytes = (long)Math.Min(d.Global ?? 0, long.MaxValue), MaxAllocBytes = (long)Math.Min(d.MaxAlloc ?? 0, long.MaxValue),
            Shared = d.Unified is { } u ? u != 0 : null,
            Fp64 = ext.Contains("cl_khr_fp64"), Fp16 = ext.Contains("cl_khr_fp16"),
            Denormals = d.FpConfig is { } fp && (fp & 1) != 0, // CL_FP_DENORM
        };
        info.Kind = info.Shared switch { true => "intégrée", false => "dédiée", _ => "inconnue" };
        ulong? luid = null;
        if (d.Uuid is { Length: 16 } uuid && uuid.Any(b => b != 0))
        {
            info.Id = GpuDevice.Digest("u", Convert.ToHexString(uuid));
            info.Reliable = true;
            info.IdentityNote = "identifiée par son UUID matériel (repère local haché)";
            if (d.LuidValid is 1 && d.Luid is { Length: 8 } l) luid = BitConverter.ToUInt64(l); // LUID valide pendant la session
        }
        else
        {
            string pci = d.Pci is { } p ? Convert.ToHexString(p) : "";
            info.Id = GpuDevice.Digest("n", $"{platform}/{name}/{pci}");
            info.IdentityNote = "identité non garantie : le pilote ne donne pas d'UUID matériel, une carte remplacée par le même modèle ne serait pas reconnue";
        }
        if (info.MaxAllocBytes <= 0 || info.GlobalBytes <= 0) notes.Add($"{info.Name} : tailles mémoire illisibles, la carte sera testée en mode prudent.");
        if (luid is { } id && windows.FirstOrDefault(a => a.Luid == id && !a.Software) is { } w)
        {
            info.DxgiMatched = true;
            info.DedicatedBytes = w.Dedicated;
            if (info.Shared == null) info.Kind = w.Dedicated < 512L << 20 ? "intégrée" : "dédiée";
        }
        return (info, luid);
    }

    /// Ouvre la carte demandée : par repère local, par indice de cette session, ou toutes. Null si elle est introuvable.
    public static List<Found> Select(List<Found> all, string selector)
    {
        var usable = all.Where(f => f.Info.Available).ToList();
        if (selector is "" or "all") return usable;
        if (int.TryParse(selector, out int i)) return usable.Where(f => f.Info.Index == i).ToList();
        return usable.Where(f => f.Info.Id == selector).ToList();
    }
}

/// Adaptateurs vus par Windows (DXGI) : LUID, mémoire, rendu logiciel, et budget vidéo du processus.
public static unsafe partial class Dxgi
{
    public sealed record Adapter(string Name, uint Vendor, ulong Luid, long Dedicated, long SharedBytes, bool Software);

    [LibraryImport("dxgi.dll")] private static partial int CreateDXGIFactory1(Guid* riid, nint* factory);
    static readonly Guid Factory1 = new("770aae78-f26f-4dba-a829-253c83d1b387"), Adapter3 = new("645967a4-1392-4310-a798-8053ce3e93fd");
    static readonly Dictionary<string, ulong> Luids = [];

    static void Release(nint p) { if (p != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)(*(nint**)p)[2])(p); }

    static List<(Adapter A, nint Ptr)> Enumerate(List<string>? notes)
    {
        var res = new List<(Adapter, nint)>();
        nint f = 0;
        try
        {
            Guid g = Factory1;
            if (CreateDXGIFactory1(&g, &f) != 0 || f == 0) { notes?.Add("Windows ne donne pas la liste des cartes (DXGI)."); return res; }
            var enumAdapters1 = (delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)(*(nint**)f)[12];
            for (uint i = 0; i < 16; i++)
            {
                nint a = 0;
                if (enumAdapters1(f, i, &a) != 0 || a == 0) break;
                byte* desc = stackalloc byte[320];
                if (((delegate* unmanaged[Stdcall]<nint, byte*, int>)(*(nint**)a)[10])(a, desc) != 0) { Release(a); continue; }
                string name = new string((char*)desc).Trim();
                var ad = new Adapter(name, *(uint*)(desc + 256), *(ulong*)(desc + 296), (long)*(nuint*)(desc + 272), (long)*(nuint*)(desc + 288), (*(uint*)(desc + 304) & 2) != 0);
                res.Add((ad, a));
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { notes?.Add("DXGI indisponible sur ce système."); }
        finally { Release(f); }
        return res;
    }

    public static List<Adapter> Adapters(List<string>? notes)
    {
        var l = Enumerate(notes);
        foreach (var (_, p) in l) Release(p);
        return l.Select(x => x.A).ToList();
    }

    public static void Remember(string id, ulong luid) { lock (Luids) Luids[id] = luid; }

    public static ulong? LuidOf(GpuDevice d) { lock (Luids) return Luids.TryGetValue(d.Id, out var l) ? l : null; }

    /// Budget local du processus et usage courant : des indications dynamiques, pas une preuve de résidence physique.
    public static (long Budget, long Usage)? Budget(GpuDevice d)
    {
        if (LuidOf(d) is not { } luid) return null;
        (long, long)? res = null;
        foreach (var (a, p) in Enumerate(null))
        {
            if (a.Luid == luid && res == null)
            {
                Guid g = Adapter3;
                nint a3 = 0;
                if (((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)(*(nint**)p)[0])(p, &g, &a3) == 0 && a3 != 0)
                {
                    ulong* info = stackalloc ulong[4];
                    if (((delegate* unmanaged[Stdcall]<nint, uint, int, ulong*, int>)(*(nint**)a3)[14])(a3, 0, 0, info) == 0 && info[0] > 0) res = ((long)info[0], (long)info[1]);
                    Release(a3);
                }
            }
            Release(p);
        }
        return res;
    }
}
