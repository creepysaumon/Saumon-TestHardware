// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using Saumon.Core;
using Saumon.Workers;

namespace Saumon;

/// Horloge virtuelle : chaque opération de la carte simulée coûte un temps fixé d'avance. Une heure de test simulée dure quelques secondes.
sealed class SimClock : GpuClock
{
    double _t;
    double? _stopped;
    public WorkerContext? Ctx { get; set; }
    /// Instant virtuel où l'utilisateur demande l'arrêt.
    public double? StopAt { get; set; }

    public override double Now
    {
        get
        {
            if (StopAt is { } s && _t >= s && _stopped == null) { _stopped = s; if (Ctx != null) Ctx.Stop = true; }
            return _t;
        }
    }
    public void Spend(double seconds) => _t += Math.Max(0, seconds);
    public override void Wait(double until)
    {
        if (StopAt is { } s && s < until && _t < s) _t = s; else _t = Math.Max(_t, until);
        _ = Now;
    }
    public override double? StopRequested => _stopped;
}

/// Tampon de la carte simulée. Petit : de vrais octets. Grand (16 Mio et plus) : un contenu décrit par segments de motif,
/// des pages réelles là où l'hôte a écrit, et une adresse dans la mémoire « physique » pour y placer des cellules défectueuses.
sealed class SimBuffer(SimCard owner, long bytes) : IGpuBuffer
{
    public const long LazyFrom = 16L << 20;
    public const int PageWords = 8192;
    public long Bytes => bytes;
    public long Words => bytes / 8;
    public byte[]? Data;
    public long Phys = -1;
    public bool Over;
    public readonly List<Seg> Segs = [];
    public readonly Dictionary<long, byte[]> Pages = [];
    public long Scattered;
    public bool Disposed;
    public void Dispose() { if (!Disposed) { Disposed = true; owner.Free(this); } }
}

readonly record struct Seg(long Start, long End, Pattern? P, long Base, ulong Flip);

/// Carte graphique simulée : mêmes opérations que l'implémentation OpenCL, noyaux réécrits ici à partir du source OpenCL
/// (sans passer par la référence du moteur), coûts en temps virtuel, défauts et incidents réglables.
sealed class SimCard : IGpuDevice
{
    public const int BaseObjects = 19; // contexte, file, 2 programmes, 15 noyaux
    readonly SimClock _clock;
    readonly List<(long Start, long End)> _free = [(0, long.MaxValue / 2)];
    readonly Dictionary<(uint, uint), uint[]> _lanes = [];
    int _buffers;
    long _used;
    bool _disposed, _hung;

    public GpuDevice Info { get; }
    public string Options => "-D T=16";
    public int Tile => 16;
    public bool Fp64 { get; init; } = true;
    public bool Fp16 => false;
    public int Live => _disposed ? 0 : BaseObjects + _buffers;
    public int Buffers => _buffers;
    public long PeakUsed { get; private set; }

    // Capacités et coûts.
    public long Capacity { get; set; }
    public (long Budget, long Usage)? Budget { get; set; }
    public double Speed { get; set; } = 5e8;        // éléments·itérations par seconde
    public double Bandwidth { get; set; } = 200e9;  // octets par seconde dans la mémoire de la carte
    public double Bus { get; set; } = 1e8;          // octets par seconde entre l'hôte et la carte

    // Défauts et incidents.
    public Dictionary<long, (ulong Mask, ulong Value)> Stuck { get; } = []; // mot physique → bits collés
    public Func<string, int>? Fail { get; set; }                            // opération → code OpenCL (0 = réussite)
    public Func<int, uint, uint, uint>? GoldFault { get; set; }             // copie, voie, valeur
    public Func<uint, uint, uint>? BurnFault { get; set; }                  // voie, valeur (tous les éléments de la voie)
    public Func<int, ulong, ulong>? IntFault { get; set; }                  // mot de sortie, valeur
    public Func<string, int, uint, uint>? FpFault { get; set; }             // noyau, cas, valeur
    public Func<long, int, byte[], bool>? ReadFault { get; set; }           // décalage, longueur, données lues : vrai si modifiées
    public bool NoFuse { get; set; }        // fma calculée en deux arrondis : contrat numérique non respecté
    public bool IgnoreBase { get; set; }    // défaut d'indexation : chaque tampon repart de l'indice 0
    public bool DeafCounter { get; set; }   // le compteur d'erreurs du noyau de charge ne compte rien
    public bool DropSmallWrites { get; set; } // écritures de 8 octets au plus perdues : une injection ne modifie rien
    public bool LazyCommit { get; set; }    // allocation acceptée au-delà de la capacité, refusée au premier usage
    public double HangAt { get; set; } = double.MaxValue;
    public double HangFor { get; set; }
    public int Allocations { get; private set; }

    public SimCard(SimClock clock, GpuDevice info, long capacity)
    {
        _clock = clock; Info = info; Capacity = capacity;
    }

    public static GpuDevice Card(string uuidHex, string name, long global, long maxAlloc, bool? shared = false, bool denormals = true, bool fp64 = true) => new()
    {
        Id = GpuDevice.Digest("u", uuidHex), Name = name, Vendor = "Simulation", Platform = "Plateforme simulée", Driver = "sim 1.0", OpenCl = "OpenCL 3.0",
        ComputeUnits = 8, ClockMhz = 1000, GlobalBytes = global, MaxAllocBytes = maxAlloc, Shared = shared, Kind = shared == true ? "intégrée" : "dédiée",
        Reliable = true, IdentityNote = "identifiée par son UUID matériel (repère local haché)", Available = true, Denormals = denormals, Fp64 = fp64,
    };

    void Op(string what)
    {
        if (_disposed) throw new ObjectDisposedException("carte simulée");
        if (Fail?.Invoke(what) is int c and not 0) throw new GpuApiException(what, c);
    }

    public (long Budget, long Usage)? VideoBudget() => Budget;

    public IGpuBuffer? Alloc(long bytes, out int code)
    {
        if (bytes <= 0 || bytes % 8 != 0) throw new ArgumentOutOfRangeException(nameof(bytes));
        _clock.Spend(2e-4);
        code = Fail?.Invoke("L'allocation") ?? 0;
        if (code != 0) return null;
        if (Info.MaxAllocBytes > 0 && bytes > Info.MaxAllocBytes) { code = -61; return null; }
        bool over = _used + bytes > Capacity;
        if (over && !LazyCommit) { code = -4; return null; }
        var b = new SimBuffer(this, bytes) { Over = over };
        if (bytes >= SimBuffer.LazyFrom)
        {
            int i = _free.FindIndex(f => f.End - f.Start >= bytes);
            var f = _free[i];
            b.Phys = f.Start / 8;
            if (f.End - f.Start == bytes) _free.RemoveAt(i); else _free[i] = (f.Start + bytes, f.End);
            b.Segs.Add(new(0, b.Words, null, 0, 0));
        }
        else b.Data = new byte[bytes];
        _used += bytes;
        PeakUsed = Math.Max(PeakUsed, _used);
        _buffers++;
        Allocations++;
        return b;
    }

    public void Free(SimBuffer b)
    {
        _used -= b.Bytes;
        _buffers--;
        if (b.Phys >= 0)
        {
            _free.Add((b.Phys * 8, b.Phys * 8 + b.Bytes));
            _free.Sort();
            for (int i = _free.Count - 1; i > 0; i--)
                if (_free[i - 1].End == _free[i].Start) { _free[i - 1] = (_free[i - 1].Start, _free[i].End); _free.RemoveAt(i); }
        }
    }

    static SimBuffer B(IGpuBuffer b) => (SimBuffer)b;
    void Touch(SimBuffer b, string what) { if (b.Over) throw new GpuApiException(what, -4); }

    // ---------------------------------------------------------------- Noyaux réécrits depuis le source OpenCL

    static ulong Val(Pattern p, ulong i)
    {
        if (p.Mode == 0) return p.A + i * p.B;
        if (p.Mode == 1) { ulong v = p.A + i * p.B; return v ^ (v >> 29); }
        if (p.Mode == 2)
        {
            ulong z = p.A + i * 0x9E3779B97F4A7C15UL + 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
        return ((i >> (int)p.A) & 1) != 0 ? ulong.MaxValue : 0UL;
    }

    static (ulong, ulong) IntK(uint seed, uint i, uint rounds)
    {
        uint x = seed ^ (i * 0x9E3779B9u), y = i + 0x7F4A7C15u, c = 0u;
        ulong acc = ((ulong)seed << 32) | i;
        for (uint r = 0; r < rounds; r++)
        {
            x = BitOperations.RotateLeft(x, 5) ^ y; y = y * 0x85EBCA6Bu + x; uint s = x + y; c += s < x ? 1u : 0u;
            acc = acc * 0x9E3779B97F4A7C15UL + s; acc ^= acc >> 31; y ^= (uint)(((ulong)x * (y | 1u)) >> 32);
        }
        return (acc, ((ulong)c << 32) | (x ^ y));
    }

    float Fma32(float a, float b, float c) => NoFuse ? a * b + c : MathF.FusedMultiplyAdd(a, b, c);

    uint Work(uint lane, uint iters, uint seed)
    {
        float off = lane * 0.001f;
        var a = new float[] { 1.1f + off, 1.2f + off, 1.3f + off, 1.4f + off };
        var c = new float[4]; var d = new float[4]; var e = new float[4];
        for (int j = 0; j < 4; j++) { c[j] = a[j] * 1.5f; d[j] = a[j] * 1.7f; e[j] = a[j] * 1.9f; }
        var u = new uint[] { lane ^ seed, lane + 77u + seed, lane * 31u + 5u, ~lane ^ (seed * 3u) };
        for (uint i = 0; i < iters; i++)
            for (int j = 0; j < 4; j++)
            {
                a[j] = Fma32(a[j], 0.9999f, 0.001f); c[j] = Fma32(c[j], 0.9998f, 0.002f);
                d[j] = Fma32(d[j], 0.9997f, 0.003f); e[j] = Fma32(e[j], 0.9996f, 0.004f);
                u[j] = u[j] * 1664525u + 1013904223u; u[j] ^= u[j] >> 13;
            }
        var h = new uint[4];
        for (int j = 0; j < 4; j++)
            h[j] = u[j] ^ BitConverter.SingleToUInt32Bits(a[j]) ^ (BitConverter.SingleToUInt32Bits(c[j]) * 3u) ^ (BitConverter.SingleToUInt32Bits(d[j]) * 5u) ^ (BitConverter.SingleToUInt32Bits(e[j]) * 7u);
        return h[0] ^ (h[1] * 3u) ^ (h[2] * 5u) ^ (h[3] * 7u);
    }

    uint[] Lanes(uint iters, uint seed)
    {
        if (_lanes.TryGetValue((iters, seed), out var r)) return r;
        r = new uint[1024];
        for (uint l = 0; l < 1024; l++) r[l] = Work(l, iters, seed);
        if (_lanes.Count > 32) _lanes.Clear();
        return _lanes[(iters, seed)] = r;
    }

    // ---------------------------------------------------------------- Contenu des tampons

    ulong SegValue(in Seg s, long k) => s.P is { } p ? Val(p, (ulong)(s.Base + k)) ^ s.Flip : 0UL;
    int SegAt(SimBuffer b, long k) { int lo = 0, hi = b.Segs.Count - 1; while (lo < hi) { int m = (lo + hi + 1) / 2; if (b.Segs[m].Start <= k) lo = m; else hi = m - 1; } return lo; }

    ulong Stored(SimBuffer b, long k)
    {
        if (b.Data != null) return BinaryPrimitives.ReadUInt64LittleEndian(b.Data.AsSpan((int)(k * 8)));
        if (b.Pages.TryGetValue(k / SimBuffer.PageWords, out var page)) return BinaryPrimitives.ReadUInt64LittleEndian(page.AsSpan((int)(k % SimBuffer.PageWords * 8)));
        return SegValue(b.Segs[SegAt(b, k)], k);
    }

    ulong Seen(SimBuffer b, long k, ulong v) => b.Phys >= 0 && Stuck.Count > 0 && Stuck.TryGetValue(b.Phys + k, out var s) ? (v & ~s.Mask) | (s.Value & s.Mask) : v;

    void Store(SimBuffer b, long k, ulong v)
    {
        if (b.Data != null) { BinaryPrimitives.WriteUInt64LittleEndian(b.Data.AsSpan((int)(k * 8)), v); return; }
        BinaryPrimitives.WriteUInt64LittleEndian(Page(b, k / SimBuffer.PageWords).AsSpan((int)(k % SimBuffer.PageWords * 8), 8), v);
    }

    byte[] Page(SimBuffer b, long pi)
    {
        if (b.Pages.TryGetValue(pi, out var page)) return page;
        page = new byte[SimBuffer.PageWords * 8];
        long from = pi * SimBuffer.PageWords, to = Math.Min(b.Words, from + SimBuffer.PageWords);
        for (long k = from; k < to; k++) BinaryPrimitives.WriteUInt64LittleEndian(page.AsSpan((int)((k - from) * 8)), SegValue(b.Segs[SegAt(b, k)], k));
        return b.Pages[pi] = page;
    }

    /// Remplace le contenu des mots [a, e) par un motif décrit.
    void SetRange(SimBuffer b, long a, long e, Pattern? p, long bas, ulong flip)
    {
        var seg = new Seg(a, e, p, bas, flip);
        var list = new List<Seg>();
        foreach (var s in b.Segs)
        {
            if (s.End <= a || s.Start >= e) { list.Add(s); continue; }
            if (s.Start < a) list.Add(s with { End = a });
            if (s.End > e) list.Add(s with { Start = e });
        }
        list.Add(seg);
        list.Sort((x, y) => x.Start.CompareTo(y.Start));
        b.Segs.Clear();
        foreach (var s in list)
            if (b.Segs.Count > 0 && b.Segs[^1] is var last && last.End == s.Start && last.P == s.P && last.Base == s.Base && last.Flip == s.Flip) b.Segs[^1] = last with { End = s.End };
            else b.Segs.Add(s);
        foreach (var pi in b.Pages.Keys.ToList())
        {
            long from = pi * SimBuffer.PageWords, to = from + SimBuffer.PageWords;
            if (to <= a || from >= e) continue;
            if (from >= a && to <= e) { b.Pages.Remove(pi); continue; }
            var page = b.Pages[pi];
            for (long k = Math.Max(from, a); k < Math.Min(to, e); k++) BinaryPrimitives.WriteUInt64LittleEndian(page.AsSpan((int)((k - from) * 8)), SegValue(seg, k));
        }
    }

    // ---------------------------------------------------------------- Opérations

    public void Write(IGpuBuffer buf, long offset, ReadOnlySpan<byte> data)
    {
        Op("L'envoi de données vers la carte");
        var b = B(buf);
        Touch(b, "L'envoi de données vers la carte");
        _clock.Spend(data.Length / Bus + 2e-5);
        if (DropSmallWrites && data.Length == 8 && b.Data == null) return;
        if (b.Data != null) { data.CopyTo(b.Data.AsSpan((int)offset)); return; }
        PutBytes(b, offset, data);
    }

    /// Écriture dans un grand tampon, page par page.
    void PutBytes(SimBuffer b, long offset, ReadOnlySpan<byte> data)
    {
        const long PageBytes = SimBuffer.PageWords * 8L;
        for (int i = 0; i < data.Length;)
        {
            long pos = offset + i, pi = pos / PageBytes;
            int inPage = (int)(pos - pi * PageBytes), n = (int)Math.Min(data.Length - i, PageBytes - inPage);
            data.Slice(i, n).CopyTo(Page(b, pi).AsSpan(inPage));
            i += n;
        }
    }

    byte[] Raw(SimBuffer b, long offset, int len)
    {
        var res = new byte[len];
        if (b.Data != null) { b.Data.AsSpan((int)offset, len).CopyTo(res); return res; }
        long w0 = offset / 8, w1 = (offset + len + 7) / 8;
        var tmp = new byte[(w1 - w0) * 8];
        for (long k = w0; k < w1 && k < b.Words; k++) BinaryPrimitives.WriteUInt64LittleEndian(tmp.AsSpan((int)((k - w0) * 8)), Seen(b, k, Stored(b, k)));
        tmp.AsSpan((int)(offset - w0 * 8), len).CopyTo(res);
        return res;
    }

    public void Read(IGpuBuffer buf, long offset, Span<byte> data)
    {
        Op("La lecture de données depuis la carte");
        var b = B(buf);
        _clock.Spend(data.Length / Bus + 2e-5);
        var got = Raw(b, offset, data.Length);
        ReadFault?.Invoke(offset, data.Length, got);
        got.CopyTo(data);
    }

    public void Copy(IGpuBuffer src, long so, IGpuBuffer dst, long dof, long bytes)
    {
        Op("La copie entre tampons de la carte");
        _clock.Spend(2.0 * bytes / Bandwidth + 1e-5);
        var data = Raw(B(src), so, (int)bytes);
        var d = B(dst);
        if (d.Data != null) data.CopyTo(d.Data.AsSpan((int)dof));
        else PutBytes(d, dof, data);
        Finish();
    }

    public void Fill(IGpuBuffer buf, long start, long words, long baseIndex, Pattern p, ulong flip)
    {
        Op("Le lancement d'un calcul");
        var b = B(buf);
        Touch(b, "Le lancement d'un calcul");
        if (IgnoreBase) baseIndex = 0;
        _clock.Spend(words * 8 / Bandwidth + 5e-6);
        if (b.Data == null) { SetRange(b, start, start + words, p, baseIndex, flip); return; }
        for (long k = start; k < start + words; k++) Store(b, k, Val(p, (ulong)(baseIndex + k)) ^ flip);
    }

    public void Scatter(IGpuBuffer buf, long start, long words, long total, long baseIndex, Pattern p, ulong stride)
    {
        Op("Le lancement d'un calcul");
        var b = B(buf);
        Touch(b, "Le lancement d'un calcul");
        if (IgnoreBase) baseIndex = 0;
        _clock.Spend(words * 8 / Bandwidth * 1.5 + 5e-6);
        if (b.Data != null)
        {
            for (long g = 0; g < words; g++) { long k = (long)((ulong)(start + g) * stride % (ulong)total); Store(b, k, Val(p, (ulong)(baseIndex + k))); }
            return;
        }
        // Grand tampon : le parcours permuté écrit chaque mot une fois ; le contenu n'est décrit qu'une fois la permutation complète.
        b.Scattered += words;
        if (b.Scattered >= total) { b.Scattered = 0; SetRange(b, 0, total, p, baseIndex, 0); }
    }

    public CheckResult Check(IGpuBuffer buf, long start, long words, long baseIndex, Pattern p, ulong flip)
    {
        Op("La remise à zéro du compteur d'erreurs");
        Op("Le lancement d'un calcul");
        var b = B(buf);
        Touch(b, "Le lancement d'un calcul");
        if (IgnoreBase) baseIndex = 0;
        _clock.Spend(words * 8 / Bandwidth + 3e-5);
        uint count = 0, bits = 0;
        var ex = new List<(long, ulong, ulong)>();
        void Test(long k, ulong stored)
        {
            ulong got = Seen(b, k, stored), want = Val(p, (ulong)(baseIndex + k)) ^ flip;
            if (got == want) return;
            count++; bits += (uint)BitOperations.PopCount(got ^ want);
            if (ex.Count < 8) ex.Add((k, got, want));
        }
        long end = start + words;
        if (b.Data != null)
        {
            for (long k = start; k < end; k++) { Test(k, Stored(b, k)); Store(b, k, ~(Val(p, (ulong)(baseIndex + k)) ^ flip)); }
        }
        else
        {
            var touched = new SortedSet<long>();
            foreach (var s in b.Segs.Where(s => s.End > start && s.Start < end).ToList())
            {
                long a = Math.Max(s.Start, start), e = Math.Min(s.End, end);
                if (s.P == p && s.Base == baseIndex && s.Flip == flip)
                {
                    foreach (var pi in b.Pages.Keys)
                        for (long k = Math.Max(a, pi * SimBuffer.PageWords); k < Math.Min(e, (pi + 1) * SimBuffer.PageWords); k++) touched.Add(k);
                    foreach (var w in Stuck.Keys) { long k = w - b.Phys; if (k >= a && k < e) touched.Add(k); }
                }
                else for (long k = a; k < e; k++) touched.Add(k);
            }
            foreach (long k in touched) Test(k, Stored(b, k));
            SetRange(b, start, end, p, baseIndex, ~flip); // le noyau remplace chaque mot par le complément attendu
        }
        _clock.Spend(2e-5);
        return new(count, bits, ex.OrderBy(x => x.Item1).ToArray());
    }

    T[] In<T>(IGpuBuffer b, int count) where T : unmanaged => MemoryMarshal.Cast<byte, T>(Raw(B(b), 0, count * Marshal.SizeOf<T>())).ToArray();
    void Out<T>(IGpuBuffer b, T[] v) where T : unmanaged => MemoryMarshal.AsBytes(v.AsSpan()).CopyTo(B(b).Data.AsSpan());

    readonly Dictionary<(uint, int, uint), ulong[]> _intMemo = [];

    public void Int(IGpuBuffer o, uint seed, int items, uint rounds)
    {
        Op("Le lancement d'un calcul");
        _clock.Spend((double)items * rounds / Speed + 1e-5);
        // La simulation calcule sur le processeur : un résultat déjà calculé est repris, puis les défauts sont appliqués à la copie.
        if (!_intMemo.TryGetValue((seed, items, rounds), out var memo))
        {
            memo = new ulong[2 * items];
            for (int i = 0; i < items; i++) (memo[2 * i], memo[2 * i + 1]) = IntK(seed, (uint)i, rounds);
            if (_intMemo.Count > 16) _intMemo.Clear();
            _intMemo[(seed, items, rounds)] = memo;
        }
        var r = (ulong[])memo.Clone();
        if (IntFault != null) for (int i = 0; i < r.Length; i++) r[i] = IntFault(i, r[i]);
        Out(o, r);
        Finish();
    }

    float Ftz(float f) => !Info.Denormals && float.IsSubnormal(f) ? (float.IsNegative(f) ? -0f : 0f) : f;
    float F(uint b) => Ftz(BitConverter.UInt32BitsToSingle(b));
    uint U(float f) => BitConverter.SingleToUInt32Bits(Ftz(f));

    public void Fp(string kernel, IGpuBuffer[] args, int items)
    {
        Op("Le lancement d'un calcul");
        _clock.Spend(items / Speed * 4 + 1e-5);
        if (kernel.StartsWith('d'))
        {
            if (!Fp64) throw new GpuApiException("Le lancement d'un calcul", -48);
            var x = In<ulong>(args[0], items); var y = In<ulong>(args[1], items);
            var r = new ulong[items];
            double D(ulong v) => BitConverter.UInt64BitsToDouble(v);
            if (kernel == "dfma") { var z = In<ulong>(args[2], items); for (int i = 0; i < items; i++) r[i] = BitConverter.DoubleToUInt64Bits(Math.FusedMultiplyAdd(D(x[i]), D(y[i]), D(z[i]))); }
            else for (int i = 0; i < items; i++) r[i] = BitConverter.DoubleToUInt64Bits(kernel == "dmul" ? D(x[i]) * D(y[i]) : D(x[i]) + D(y[i]));
            Out(args[^1], r);
        }
        else
        {
            var x = In<uint>(args[0], items); var y = In<uint>(args[1], items);
            var r = new uint[items];
            if (kernel is "ffma" or "ffma4") { var z = In<uint>(args[2], items); for (int i = 0; i < items; i++) r[i] = U(Fma32(F(x[i]), F(y[i]), F(z[i]))); }
            else for (int i = 0; i < items; i++) r[i] = U(kernel == "fmul" ? F(x[i]) * F(y[i]) : F(x[i]) + F(y[i]));
            if (FpFault != null) for (int i = 0; i < items; i++) r[i] = FpFault(kernel, i, r[i]);
            Out(args[^1], r);
        }
        Finish();
    }

    public void Matrix(IGpuBuffer a, IGpuBuffer b, IGpuBuffer c, int n)
    {
        Op("Le lancement d'un calcul");
        _clock.Spend((double)n * n * n / Speed + 1e-5);
        var A = In<float>(a, n * n); var Bm = In<float>(b, n * n);
        var C = new float[n * n];
        for (int r = 0; r < n; r++)
            for (int col = 0; col < n; col++) { float acc = 0f; for (int k = 0; k < n; k++) acc = acc + A[r * n + k] * Bm[k * n + col]; C[r * n + col] = acc; }
        Out(c, C);
        Finish();
    }

    public void Mixed(IGpuBuffer src, IGpuBuffer dst, long start, long words, long guard, ulong seed, uint rounds)
    {
        Op("Le lancement d'un calcul");
        _clock.Spend(words * (double)rounds / Speed / 4 + 1e-5);
        var s = B(src); var d = B(dst);
        for (long k = start; k < start + words; k++)
        {
            ulong x = Seen(s, k, Stored(s, k));
            for (uint r = 0; r < rounds; r++) { x ^= x >> 27; x *= 0x94D049BB133111EBUL; x += seed + (ulong)k; }
            Store(d, guard + k, x);
        }
        Finish();
    }

    public void Gold(IGpuBuffer o, uint iters, uint seed)
    {
        Op("Le lancement d'un calcul");
        long items = o.Bytes / 4;
        _clock.Spend(items * (double)iters / Speed + 1e-5);
        var lanes = Lanes(iters, seed);
        var r = new uint[items];
        for (long i = 0; i < items; i++)
        {
            uint lane = (uint)(i & 1023), v = BurnFault?.Invoke(lane, lanes[lane]) ?? lanes[lane];
            r[i] = GoldFault?.Invoke((int)(i >> 10), lane, v) ?? v;
        }
        Out(o, r);
        Finish();
    }

    public BurnResult Burn(IGpuBuffer gold, uint iters, uint seed, long items, uint pick, uint bad)
    {
        Op("La remise à zéro du compteur d'erreurs");
        Op("Le lancement d'un calcul");
        _clock.Spend(items * (double)iters / Speed + 2e-5);
        var g = In<uint>(gold, 1024);
        var lanes = Lanes(iters, seed);
        var v = new uint[1024];
        for (uint l = 0; l < 1024; l++) v[l] = BurnFault?.Invoke(l, lanes[l]) ?? lanes[l];
        uint Item(long i) { uint r = v[i & 1023]; if (bad != 0 && i == 5000) r ^= 16; return r; }
        long groups = items / 1024, rest = items % 1024;
        long count = 0, bits = 0;
        for (uint l = 0; l < 1024; l++)
        {
            long n = groups + (l < rest ? 1 : 0);
            if (v[l] != g[l]) { count += n; bits += n * BitOperations.PopCount(v[l] ^ g[l]); }
        }
        if (bad != 0 && items > 5000)
        {
            uint l = 5000 & 1023, was = v[l], now = was ^ 16u;
            if (was == g[l]) { count++; bits += BitOperations.PopCount(now ^ g[l]); }
            else { count -= 1; bits -= BitOperations.PopCount(was ^ g[l]); if (now != g[l]) { count++; bits += BitOperations.PopCount(now ^ g[l]); } }
        }
        var ex = new List<(long, uint, uint)>();
        if (Enumerable.Range(0, 1024).Any(l => v[l] != g[l]))
        {
            for (long i = 0; i < items && ex.Count < 4; i++) { uint r = Item(i); if (r != g[i & 1023]) ex.Add((i, r, g[i & 1023])); }
        }
        else if (bad != 0 && items > 5000 && Item(5000) != g[5000 & 1023]) ex.Add((5000, Item(5000), g[5000 & 1023]));
        var sample = new uint[1024];
        for (long l = 0; l < 1024; l++) { long i = (long)pick * 1024 + l; if (i < items) sample[l] = Item(i); }
        Op("Le calcul");
        if (DeafCounter) return new(0, 0, [], sample);
        return new((uint)Math.Min(count, uint.MaxValue), (uint)Math.Min(bits, uint.MaxValue), [.. ex], sample);
    }

    public void Finish()
    {
        Op("Le calcul");
        if (!_hung && _clock.Now >= HangAt) { _hung = true; _clock.Spend(HangFor); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _buffers = 0;
    }
}

/// Point d'entrée de GpuTest.Run pour les autotests : inventaire, ouverture et horloge simulés.
sealed class SimHost(SimClock clock, List<GpuInventory.Found> cards, Func<GpuInventory.Found, IGpuDevice> open, List<string>? notes = null) : GpuTest.GpuHost
{
    public override List<GpuInventory.Found> Inventory(out List<string> n) { n = [.. notes ?? []]; return cards; }
    public override IGpuDevice Open(GpuInventory.Found card) => open(card);
    public override GpuClock Clock(WorkerContext ctx) { clock.Ctx = ctx; return clock; }
    public override long AvailableRam => 32L << 30;
    public override GpuOptions Tune(GpuOptions o) => o with { TransferBytes = 1L << 20, WitnessBytes = 512L << 10 };
}
