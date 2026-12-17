// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.IO.Compression;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using System.Security.Cryptography;

namespace Saumon.Workers;

public enum Family { Integer, Float, Simd, Matrix, Zlib, Sha, Sort, Cache, Exchange }

/// Données d'un bloc : elles ne dépendent que de la graine, du noyau, du numéro de bloc, jamais de l'ordre des fils.
public readonly record struct BlockKey(ulong Seed, long Block);

/// Premier écart vu par le comparateur d'un noyau. Software : défaut de l'application, pas du matériel.
public sealed record Mismatch(string Kind, string Expected, string Obtained, string Place = "", string Xor = "") { public bool Software { get; init; } }

/// Altération volontaire d'un résultat, après le calcul et avant le vrai comparateur.
public delegate void Alter(Span<byte> result);

/// Calcul vérifié. L'identifiant porte la version du cas ; Path est le jeu d'instructions réellement demandé.
public sealed record Kernel(string Id, string Name, Family Family, string Path, string Work, Func<bool> Supported, Func<Scratch, BlockKey, Mismatch?> Run)
{
    /// Tampons exigés : 0 = petits, 1 = lourds (compression, tri), sinon nombre de mots du parcours mémoire.
    public int Needs { get; init; }
    public bool Vector => Path is "sse2" or "avx" or "avx2" or "avx-fma";
    public bool Fits(Scratch s) => Needs == 0 || s.Heavy && (Needs == 1 || s.Words.Length >= Needs);
}

/// Tampons d'un fil, réutilisés d'une phase à l'autre. La source historique est partagée et jamais modifiée.
public sealed class Scratch(bool heavy, int words)
{
    public static readonly byte[] Source = MakeSource();
    public const int Small = 4096, Medium = 65536, Large = 524288;
    public const long LightBytes = 3 * 8L * 4096, HeavyBytes = 2 * 8L * 32768 + 3 * 262144 + 400_000 + 8L * Small;

    public bool Heavy => heavy;
    public readonly ulong[] A = new ulong[4096], B = new ulong[4096], C = new ulong[4096];
    public readonly ulong[] Keys = new ulong[heavy ? 32768 : 0], Want = new ulong[heavy ? 32768 : 0], Words = new ulong[heavy ? words : 0];
    public readonly byte[] Input = new byte[heavy ? 262144 : 0], Check = new byte[heavy ? 262144 : 0], Unpacked = new byte[heavy ? 262145 : 0], Packed = new byte[heavy ? 400_000 : 0];
    IncrementalHash? _hash;
    public IncrementalHash Hash => _hash ??= IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

    /// Posé par le moteur pour un seul bloc, en simulation.
    public Alter? Alter;
    public void Observe<T>(Span<T> result) where T : unmanaged => Alter?.Invoke(MemoryMarshal.AsBytes(result));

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

public static class CpuKernels
{
    const MethodImplOptions Hot = MethodImplOptions.AggressiveOptimization | MethodImplOptions.NoInlining;
    const MethodImplOptions Inline = MethodImplOptions.AggressiveInlining;

    static bool Always() => true;
    public static readonly Kernel[] All =
    [
        new("int64-v1", "entiers 64 bits", Family.Integer, "scalaire", "700 000 tours", Always, Int64),
        new("int32-v1", "entiers 32 bits", Family.Integer, "scalaire", "400 000 tours", Always, Int32),
        new("int64-ops-v1", "opérations 64 bits", Family.Integer, "scalaire", "512 couples, 8 opérations, 50 passes", Always, Ops64),
        new("int32-ops-v1", "opérations 32 bits", Family.Integer, "scalaire", "512 couples, 8 opérations, 100 passes", Always, Ops32),

        new("fp64-fma-v1", "virgule flottante 64 bits fusionnée", Family.Float, "avx-fma", "40 voies, 400 000 tours", () => Fma.IsSupported,
            (s, _) => Fp64<Vector256<double>, Fused>(s, Vector256.Create(M64), Vector256.Create(C64), 400_000, CpuVectors.Fp64Fused, 0)),
        new("fp64-avx-v1", "virgule flottante 64 bits", Family.Float, "avx", "40 voies, 200 000 tours", () => Avx.IsSupported,
            (s, _) => Fp64<Vector256<double>, Separate>(s, Vector256.Create(M64), Vector256.Create(C64), 200_000, CpuVectors.Fp64Separate, 1)),
        new("fp64-sse2-v1", "virgule flottante 64 bits", Family.Float, "sse2", "40 voies, 200 000 tours", Always,
            (s, _) => Fp64<Vector128<double>, Separate>(s, Vector128.Create(M64), Vector128.Create(C64), 200_000, CpuVectors.Fp64Separate, 1)),
        new("fp64-v1", "virgule flottante 64 bits", Family.Float, "scalaire", "40 voies, 200 000 tours", Always,
            (s, _) => Fp64<double, Separate>(s, M64, C64, 200_000, CpuVectors.Fp64Separate, 1)),
        new("fp32-fma-v1", "virgule flottante 32 bits fusionnée", Family.Float, "avx-fma", "80 voies, 50 000 tours", () => Fma.IsSupported,
            (s, _) => Fp32<Vector256<float>, Fused>(s, Vector256.Create(M32), Vector256.Create(C32), 50_000, CpuVectors.Fp32Fused, 2)),
        new("fp32-avx-v1", "virgule flottante 32 bits", Family.Float, "avx", "80 voies, 50 000 tours", () => Avx.IsSupported,
            (s, _) => Fp32<Vector256<float>, Separate>(s, Vector256.Create(M32), Vector256.Create(C32), 50_000, CpuVectors.Fp32Separate, 3)),
        new("fp32-sse2-v1", "virgule flottante 32 bits", Family.Float, "sse2", "80 voies, 50 000 tours", Always,
            (s, _) => Fp32<Vector128<float>, Separate>(s, Vector128.Create(M32), Vector128.Create(C32), 50_000, CpuVectors.Fp32Separate, 3)),
        new("fp32-v1", "virgule flottante 32 bits", Family.Float, "scalaire", "80 voies, 50 000 tours", Always,
            (s, _) => Fp32<float, Separate>(s, M32, C32, 50_000, CpuVectors.Fp32Separate, 3)),
        new("arrondi-v1", "arrondi en deux opérations", Family.Float, "scalaire", "64 voies FP64 et 64 voies FP32, 500 passes", Always, (s, _) => Rounding(s, false)),
        new("arrondi-fma-v1", "arrondi fusionné", Family.Float, "avx-fma", "64 voies FP64 et 64 voies FP32, 500 passes", () => Fma.IsSupported, (s, _) => Rounding(s, true)),

        new("simd-avx2-v1", "entiers vectoriels 256 bits", Family.Simd, "avx2", "256 vecteurs, 8 tours, 100 passes", () => Avx2.IsSupported, (s, k) => SimdInt(s, k, true)),
        new("simd-sse2-v1", "entiers vectoriels 128 bits", Family.Simd, "sse2", "256 vecteurs, 8 tours, 100 passes", Always, (s, k) => SimdInt(s, k, false)),

        new("matrice-fma-v1", "produit de matrices", Family.Matrix, "avx-fma", "32 × 32, FP32, 1 000 produits", () => Fma.IsSupported, Matrix<Vector256<float>, Fused>),
        new("matrice-avx-v1", "produit de matrices", Family.Matrix, "avx", "32 × 32, FP32, 1 000 produits", () => Avx.IsSupported, Matrix<Vector256<float>, Separate>),
        new("matrice-sse2-v1", "produit de matrices", Family.Matrix, "sse2", "32 × 32, FP32, 1 000 produits", Always, Matrix<Vector128<float>, Separate>),

        new("zlib-v1", "compression zlib", Family.Zlib, "zlib", "source historique, 262 144 octets", Always, (s, _) => Zlib(s, Scratch.Source, Scratch.Source)) { Needs = 1 },
        new("zlib-cas-v1", "compression zlib, cas variés", Family.Zlib, "zlib", "données répétitives, aléatoires ou mêlées, 262 144 octets", Always, ZlibCases) { Needs = 1 },
        new("sha256-v1", "SHA-256", Family.Sha, "cng", "source historique, 262 144 octets", Always, (s, _) => Sha(s)),
        new("sha256-blocs-v1", "SHA-256 par morceaux", Family.Sha, "cng", "16 tailles, en une passe puis par morceaux", Always, ShaBlocks),
        new("tri-v1", "tri", Family.Sort, "scalaire", "32 768 clés, graine 42", Always, (s, _) => Sort(s)) { Needs = 1 },
        new("tri-cas-v1", "tri, cas variés", Family.Sort, "scalaire", "32 768 clés : doublons, inversées, presque triées, mélangées", Always, SortCases) { Needs = 1 },

        new("parcours-petit-v1", "parcours mémoire, petit ensemble", Family.Cache, "memoire", "32 Kio, 64 tours", Always, (s, k) => Walk(s, k, Scratch.Small, 64)) { Needs = Scratch.Small },
        new("parcours-moyen-v1", "parcours mémoire, ensemble moyen", Family.Cache, "memoire", "512 Kio, 4 tours", Always, (s, k) => Walk(s, k, Scratch.Medium, 4)) { Needs = Scratch.Medium },
        new("parcours-grand-v1", "parcours mémoire, grand ensemble", Family.Cache, "memoire", "4 Mio, 1 tour", Always, (s, k) => Walk(s, k, Scratch.Large, 1)) { Needs = Scratch.Large },

        new(Channel.Id, "échange entre deux cœurs", Family.Exchange, "memoire", $"{Channel.Transfers} messages de 4 Kio", Always, (_, _) => throw new InvalidOperationException("Un échange demande deux cœurs.")),
    ];

    public static string FamilyName(Family f) => f switch
    {
        Family.Integer => "Entiers scalaires", Family.Float => "Virgule flottante", Family.Simd => "Entiers vectoriels", Family.Matrix => "Produit de matrices",
        Family.Zlib => "Compression zlib", Family.Sha => "SHA-256", Family.Sort => "Tri et branchements", Family.Cache => "Parcours mémoire", _ => "Échanges entre cœurs",
    };

    /// Mélangeur SplitMix64.
    public static ulong Mix(ulong x)
    {
        unchecked
        {
            x += 0x9E3779B97F4A7C15;
            x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9;
            x = (x ^ (x >> 27)) * 0x94D049BB133111EB;
            return x ^ (x >> 31);
        }
    }

    /// Graine d'un bloc : dérivation stable par noyau et par bloc.
    public static ulong Derive(BlockKey k, string id)
    {
        ulong h = 14695981039346656037;
        foreach (char c in id) h = unchecked((h ^ c) * 1099511628211);
        return Mix(unchecked(Mix(k.Seed ^ h) + (ulong)k.Block));
    }

    /// Compare deux suites et rend le premier élément différent.
    static Mismatch? Diff<T>(ReadOnlySpan<T> want, ReadOnlySpan<T> got, string kind, Func<int, string> place) where T : unmanaged, IBinaryInteger<T>
    {
        int i = want.CommonPrefixLength(got);
        if (i == want.Length && i == got.Length) return null;
        if (i == want.Length || i == got.Length) return new(kind, $"{want.Length} éléments", $"{got.Length} éléments", "longueur");
        string f = "X" + Unsafe.SizeOf<T>() * 2;
        return new(kind, want[i].ToString(f, null), got[i].ToString(f, null), place(i), (want[i] ^ got[i]).ToString(f, null));
    }

    // ---- Entiers scalaires : chaînes aux résultats connus, vérifiées à chaque palier.

    static Mismatch? Int64(Scratch s, BlockKey _)
    {
        var got = s.C.AsSpan(0, CpuVectors.Int64States.Length);
        ulong x = 0x123456789ABCDEF, y = 0xFEDCBA987654321, z = 88172645463325252, w = 1;
        int from = 0;
        for (int k = 0; k < CpuVectors.Int64Rounds.Length; k++)
        {
            int to = CpuVectors.Int64Rounds[k];
            Int64Loop(ref x, ref y, ref z, ref w, from, to);
            (got[4 * k], got[4 * k + 1], got[4 * k + 2], got[4 * k + 3]) = (x, y, z, w);
            from = to;
        }
        s.Observe(got);
        return Diff<ulong>(CpuVectors.Int64States, got, "entier 64 bits", i => $"état {"xyzw"[i % 4]} après {CpuVectors.Int64Rounds[i / 4]} tour{(CpuVectors.Int64Rounds[i / 4] > 1 ? "s" : "")}");
    }

    [MethodImpl(Hot)]
    static void Int64Loop(ref ulong rx, ref ulong ry, ref ulong rz, ref ulong rw, int from, int to)
    {
        ulong x = rx, y = ry, z = rz, w = rw;
        for (int i = from; i < to; i++)
            unchecked
            {
                x = x * 6364136223846793005 + 1442695040888963407;
                y ^= y << 13; y ^= y >> 7; y ^= y << 17;
                z = ulong.RotateLeft(z + x, 23) ^ y;
                w = w * 0x9E3779B97F4A7C15 + (z | 1);
                if ((i & 63) == 0) w ^= z / ((x >> 40) | 1);
            }
        rx = x; ry = y; rz = z; rw = w;
    }

    static Mismatch? Int32(Scratch s, BlockKey _)
    {
        var got = MemoryMarshal.Cast<ulong, uint>(s.C)[..CpuVectors.Int32States.Length];
        Span<uint> v = [0x12345678, 0x9ABCDEF1, 2463534242, 1, 0, 1, 2, 3, 4];
        int from = 0;
        for (int k = 0; k < CpuVectors.Int32Rounds.Length; k++)
        {
            int to = CpuVectors.Int32Rounds[k];
            Int32Chain(v, from, to);
            Int32Accumulators(v[5..], from, to);
            v.CopyTo(got[(9 * k)..]);
            from = to;
        }
        s.Observe(got);
        return Diff<uint>(CpuVectors.Int32States, got, "entier 32 bits",
            i => (i % 9) switch { < 4 => $"état {"xyzw"[i % 9]}", 4 => "retenues", var a => $"accumulateur {a - 5}" } + $" après {CpuVectors.Int32Rounds[i / 9]} tour{(CpuVectors.Int32Rounds[i / 9] > 1 ? "s" : "")}");
    }

    [MethodImpl(Hot)]
    static void Int32Chain(Span<uint> v, int from, int to)
    {
        uint x = v[0], y = v[1], z = v[2], w = v[3], c = v[4];
        for (int i = from; i < to; i++)
            unchecked
            {
                x = x * 1664525 + 1013904223;
                y ^= y << 13; y ^= y >> 17; y ^= y << 5;
                uint t = z + x;
                if (t < z) c++;
                z = uint.RotateLeft(t, 11) ^ y;
                w = w * 0x9E3779B1 + (z | 1);
                if ((i & 63) == 0) w ^= z / ((x >> 20) | 1);
            }
        (v[0], v[1], v[2], v[3], v[4]) = (x, y, z, w, c);
    }

    [MethodImpl(Hot)]
    static void Int32Accumulators(Span<uint> v, int from, int to)
    {
        uint a = v[0], b = v[1], c = v[2], d = v[3];
        for (int i = from; i < to; i++)
            unchecked
            {
                a = a * 0xCC9E2D51 + 1;
                b = uint.RotateLeft(b, 13) + 0xE6546B64;
                c = (c ^ (c >> 15)) * 0x85EBCA6B + 7;
                d = d + (d << 5) + (uint)i;
            }
        (v[0], v[1], v[2], v[3]) = (a, b, c, d);
    }

    // ---- Opérations entières sur des entrées variables, comparées à une autre façon de les calculer.

    static readonly string[] OpNames = ["produit, moitié basse", "produit, moitié haute", "somme", "retenue", "rotation", "décalage", "division recomposée", "reste inférieur au diviseur"];
    static readonly string[] OpNames32 = ["produit", "somme", "retenue", "rotation", "décalage logique", "décalage signé", "division recomposée", "reste inférieur au diviseur"];

    /// Un seul bit actif, puis toutes les paires de valeurs limites ou alternées, puis de l'aléatoire.
    static void Operands(Scratch s, ulong seed)
    {
        ReadOnlySpan<ulong> edge = [0, 1, 0xAAAAAAAAAAAAAAAA, 0x5555555555555555, ulong.MaxValue, ulong.MaxValue - 1, 0x8000000080000000, 0x7FFFFFFF7FFFFFFF];
        for (int i = 0; i < 512; i++)
        {
            s.A[i] = i < 64 ? 1UL << i : i < 128 ? edge[(i - 64) / 8] : Mix(seed + (ulong)i);
            s.B[i] = i is >= 64 and < 128 ? edge[i % 8] : Mix(~seed + (ulong)i);
        }
    }

    static Mismatch? Ops64(Scratch s, BlockKey key)
    {
        Operands(s, Derive(key, "int64-ops-v1"));
        var want = s.B.AsSpan(2048, 2048);
        var got = s.C.AsSpan(0, 2048);
        for (int half = 0; half < 2; half++)
        {
            int first = half * 256;
            var a = s.A.AsSpan(first, 256); var b = s.B.AsSpan(first, 256);
            for (int i = 0; i < 256; i++) Reference64(a[i], b[i], want.Slice(8 * i, 8));
            Func<int, string> place = i => $"{OpNames[i % 8]}, couple {first + i / 8}";
            for (int pass = 0; pass < 50; pass++)
            {
                Ops64Loop(a, b, got);
                s.Observe(got);
                if (Diff<ulong>(want, got, "entier 64 bits", place) is { } m) return m;
            }
        }
        return null;
    }

    [MethodImpl(Hot)]
    static void Ops64Loop(ReadOnlySpan<ulong> a, ReadOnlySpan<ulong> b, Span<ulong> r)
    {
        for (int i = 0; i < a.Length; i++)
            unchecked
            {
                ulong x = a[i], y = b[i], d = y | 1, sum = x + y, q = x / d, rest = x % d;
                int n = (int)(y & 63);
                r[8 * i + 1] = Math.BigMul(x, y, out ulong lo);
                r[8 * i] = lo;
                r[8 * i + 2] = sum;
                r[8 * i + 3] = sum < x ? 1UL : 0;
                r[8 * i + 4] = ulong.RotateLeft(x, n);
                r[8 * i + 5] = x >> n;
                r[8 * i + 6] = q * d + rest;
                r[8 * i + 7] = rest < d ? 1UL : 0;
            }
    }

    /// Mêmes opérations, par moitiés de 32 bits.
    static void Reference64(ulong x, ulong y, Span<ulong> r)
    {
        static (ulong Lo, ulong Hi) Product(ulong x, ulong y)
        {
            ulong x0 = (uint)x, x1 = x >> 32, y0 = (uint)y, y1 = y >> 32, a = x0 * y0, b = x0 * y1, c = x1 * y0;
            ulong mid = (a >> 32) + (uint)b + (uint)c;
            return (mid << 32 | (uint)a, x1 * y1 + (b >> 32) + (c >> 32) + (mid >> 32));
        }
        int n = (int)(y & 63);
        (r[0], r[1]) = Product(x, y);
        ulong low = (ulong)(uint)x + (uint)y, high = (x >> 32) + (y >> 32) + (low >> 32);
        r[2] = high << 32 | (uint)low;
        r[3] = high >> 32;
        var (l, h) = Product(x, 1UL << n);
        r[4] = l | h;
        r[5] = n == 0 ? x : Product(x, 1UL << (64 - n)).Hi;
        r[6] = x;
        r[7] = 1;
    }

    static Mismatch? Ops32(Scratch s, BlockKey key)
    {
        Operands(s, Derive(key, "int32-ops-v1"));
        for (int i = 32; i < 64; i++) s.A[i] = 1UL << (i - 32);
        var want = MemoryMarshal.Cast<ulong, uint>(s.B.AsSpan(1024, 2048)); var got = MemoryMarshal.Cast<ulong, uint>(s.C.AsSpan(0, 2048));
        for (int i = 0; i < 512; i++)
        {
            // Même chose en 64 bits, où rien ne déborde.
            ulong x = (uint)s.A[i], y = (uint)s.B[i];
            int n = (int)(y & 31);
            long v = (int)x, p = 1L << n;
            ulong turned = x * (1UL << n);
            var r = want.Slice(8 * i, 8);
            r[0] = (uint)(x * y); r[1] = (uint)(x + y); r[2] = (uint)((x + y) >> 32); r[3] = (uint)turned | (uint)(turned >> 32);
            r[4] = (uint)(x / (1UL << n)); r[5] = (uint)(int)((v - (v % p + p) % p) / p); r[6] = (uint)x; r[7] = 1;
        }
        for (int pass = 0; pass < 100; pass++)
        {
            Ops32Loop(s.A, s.B, got);
            s.Observe(got);
            if (Diff<uint>(want, got, "entier 32 bits", i => $"{OpNames32[i % 8]}, couple {i / 8}") is { } m) return m;
        }
        return null;
    }

    [MethodImpl(Hot)]
    static void Ops32Loop(ReadOnlySpan<ulong> a, ReadOnlySpan<ulong> b, Span<uint> r)
    {
        for (int i = 0; i < 512; i++)
            unchecked
            {
                uint x = (uint)a[i], y = (uint)b[i], d = y | 1, sum = x + y, q = x / d, rest = x % d;
                int n = (int)(y & 31);
                r[8 * i] = x * y;
                r[8 * i + 1] = sum;
                r[8 * i + 2] = sum < x ? 1u : 0;
                r[8 * i + 3] = uint.RotateLeft(x, n);
                r[8 * i + 4] = x >> n;
                r[8 * i + 5] = (uint)((int)x >> n);
                r[8 * i + 6] = q * d + rest;
                r[8 * i + 7] = rest < d ? 1u : 0;
            }
    }

    // ---- Virgule flottante. Toutes les comparaisons se font bit à bit : aucune tolérance, donc rien à justifier.

    interface IMulAdd<V> { static abstract V Do(V a, V m, V c); }
    interface ISplat<V> { static abstract V Splat(float x); }

    /// Produit arrondi, puis somme arrondie.
    readonly struct Separate : IMulAdd<double>, IMulAdd<float>, IMulAdd<Vector128<double>>, IMulAdd<Vector128<float>>, IMulAdd<Vector256<double>>, IMulAdd<Vector256<float>>, ISplat<Vector128<float>>, ISplat<Vector256<float>>
    {
        [MethodImpl(Inline)] public static double Do(double a, double m, double c) { double p = a * m; return p + c; }
        [MethodImpl(Inline)] public static float Do(float a, float m, float c) { float p = a * m; return p + c; }
        [MethodImpl(Inline)] public static Vector128<double> Do(Vector128<double> a, Vector128<double> m, Vector128<double> c) => Sse2.Add(Sse2.Multiply(a, m), c);
        [MethodImpl(Inline)] public static Vector128<float> Do(Vector128<float> a, Vector128<float> m, Vector128<float> c) => Sse.Add(Sse.Multiply(a, m), c);
        [MethodImpl(Inline)] public static Vector256<double> Do(Vector256<double> a, Vector256<double> m, Vector256<double> c) => Avx.Add(Avx.Multiply(a, m), c);
        [MethodImpl(Inline)] public static Vector256<float> Do(Vector256<float> a, Vector256<float> m, Vector256<float> c) => Avx.Add(Avx.Multiply(a, m), c);
        [MethodImpl(Inline)] static Vector128<float> ISplat<Vector128<float>>.Splat(float x) => Vector128.Create(x);
        [MethodImpl(Inline)] static Vector256<float> ISplat<Vector256<float>>.Splat(float x) => Vector256.Create(x);
    }

    /// Un seul arrondi.
    readonly struct Fused : IMulAdd<Vector256<double>>, IMulAdd<Vector256<float>>, ISplat<Vector256<float>>
    {
        [MethodImpl(Inline)] public static Vector256<double> Do(Vector256<double> a, Vector256<double> m, Vector256<double> c) => Fma.MultiplyAdd(a, m, c);
        [MethodImpl(Inline)] public static Vector256<float> Do(Vector256<float> a, Vector256<float> m, Vector256<float> c) => Fma.MultiplyAdd(a, m, c);
        [MethodImpl(Inline)] public static Vector256<float> Splat(float x) => Vector256.Create(x);
    }

    const double M64 = 0.999999, C64 = 1.0000003e-3;
    const float M32 = 0.99999f, C32 = 0.0100003f;
    static readonly double[] Factors = [1, 1.01, 1.02, 1.03, 1.04, 1.05, 1.06, 1.07, 1.08, 1.09];
    /// Voies finales d'un passage dont la signature était celle attendue : elles ne servent qu'à situer un écart ultérieur.
    static readonly ulong[]?[] GoodLanes = new ulong[]?[4];

    [MethodImpl(Hot)]
    static void Chain<V, Op>(Span<V> a, V m, V c, int rounds) where V : struct where Op : struct, IMulAdd<V>
    {
        V a0 = a[0], a1 = a[1], a2 = a[2], a3 = a[3], a4 = a[4], a5 = a[5], a6 = a[6], a7 = a[7], a8 = a[8], a9 = a[9];
        for (int i = 0; i < rounds; i++)
        {
            a0 = Op.Do(a0, m, c); a1 = Op.Do(a1, m, c); a2 = Op.Do(a2, m, c); a3 = Op.Do(a3, m, c); a4 = Op.Do(a4, m, c);
            a5 = Op.Do(a5, m, c); a6 = Op.Do(a6, m, c); a7 = Op.Do(a7, m, c); a8 = Op.Do(a8, m, c); a9 = Op.Do(a9, m, c);
        }
        a[0] = a0; a[1] = a1; a[2] = a2; a[3] = a3; a[4] = a4; a[5] = a5; a[6] = a6; a[7] = a7; a[8] = a8; a[9] = a9;
    }

    static Mismatch? Fp64<V, Op>(Scratch s, V m, V c, int rounds, ulong want, int slot) where V : struct where Op : struct, IMulAdd<V>
    {
        var lanes = MemoryMarshal.Cast<ulong, double>(s.C.AsSpan(0, 40));
        for (int i = 0; i < 40; i++) lanes[i] = (i % 4) switch { 0 => 1.1, 1 => 2.2, 2 => 3.3, _ => 4.4 } * Factors[i / 4];
        var v = MemoryMarshal.Cast<double, V>(lanes);
        for (int i = 0; i < v.Length; i += 10) Chain<V, Op>(v.Slice(i, 10), m, c, rounds);
        s.Observe(lanes);
        for (int i = 0; i < 40; i++)
            if (!double.IsFinite(lanes[i])) return new("FP64, valeur non finie", "nombre fini", $"{s.C[i]:X16}", $"voie {i % 4} du vecteur {i / 4}");
        return Signature<ulong>(s.C.AsSpan(0, 40), want, slot, "FP64, bits bruts", rounds, 4);
    }

    static Mismatch? Fp32<V, Op>(Scratch s, V m, V c, int rounds, ulong want, int slot) where V : struct where Op : struct, IMulAdd<V>
    {
        var lanes = MemoryMarshal.Cast<ulong, float>(s.C.AsSpan(0, 40));
        for (int i = 0; i < 80; i++) lanes[i] = (float)((i % 8 + 1) * 1.1) * (float)(1 + i / 8 / 100.0);
        var v = MemoryMarshal.Cast<float, V>(lanes);
        for (int i = 0; i < v.Length; i += 10) Chain<V, Op>(v.Slice(i, 10), m, c, rounds);
        s.Observe(lanes);
        for (int i = 0; i < 80; i++)
            if (!float.IsFinite(lanes[i])) return new("FP32, valeur non finie", "nombre fini", $"{BitConverter.SingleToUInt32Bits(lanes[i]):X8}", $"voie {i % 8} du vecteur {i / 8}");
        return Signature<uint>(MemoryMarshal.Cast<float, uint>(lanes), want, slot, "FP32, bits bruts", rounds, 8);
    }

    /// Réduction historique : l'ordre compte, deux erreurs identiques ne s'annulent pas.
    static Mismatch? Signature<T>(ReadOnlySpan<T> bits, ulong want, int slot, string kind, int rounds, int width) where T : unmanaged, IBinaryInteger<T>
    {
        ulong h = 17;
        foreach (var b in bits) h = unchecked(h * 1099511628211UL) ^ ulong.CreateTruncating(b);
        if (h == want)
        {
            if (GoodLanes[slot] != null) return null;
            var good = new ulong[bits.Length];
            for (int i = 0; i < good.Length; i++) good[i] = ulong.CreateTruncating(bits[i]);
            GoodLanes[slot] = good;
            return null;
        }
        if (GoodLanes[slot] is { } known)
        {
            var k = new T[known.Length];
            for (int i = 0; i < k.Length; i++) k[i] = T.CreateTruncating(known[i]);
            if (Diff<T>(k, bits, kind, i => $"voie {i % width} du vecteur {i / width} après {rounds} tours") is { } m) return m;
        }
        return new("signature finale des voies", $"{want:X16}", $"{h:X16}", $"après {rounds} tours", $"{want ^ h:X16}");
    }

    /// Deux cas où un ou deux arrondis donnent des résultats différents : -2^-54 ou 0 en FP64, -2^-26 ou 0 en FP32.
    static Mismatch? Rounding(Scratch s, bool fused)
    {
        var d = MemoryMarshal.Cast<ulong, double>(s.A); var f = MemoryMarshal.Cast<ulong, float>(s.B);
        var rd = MemoryMarshal.Cast<ulong, double>(s.C.AsSpan(0, 64)); var rf = MemoryMarshal.Cast<ulong, float>(s.C.AsSpan(64, 32));
        for (int i = 0; i < 64; i++)
        {
            (d[i], d[64 + i], d[128 + i]) = (1 + Math.ScaleB(1, -27), 1 - Math.ScaleB(1, -27), -1);
            (f[i], f[64 + i], f[128 + i]) = (1 + MathF.ScaleB(1, -13), 1 - MathF.ScaleB(1, -13), -1);
        }
        Span<ulong> wd = stackalloc ulong[64]; Span<uint> wf = stackalloc uint[64];
        wd.Fill(fused ? 0xBC90000000000000 : 0); // -2^-54
        wf.Fill(fused ? 0xB2800000 : 0);         // -2^-26
        for (int pass = 0; pass < 500; pass++)
        {
            if (fused) RoundFused(d, f, rd, rf); else RoundTwice(d, f, rd, rf);
            s.Observe(s.C.AsSpan(0, 96));
            if ((Diff<ulong>(wd, MemoryMarshal.Cast<double, ulong>(rd), "FP64, bits bruts", i => $"voie {i}") ?? Diff<uint>(wf, MemoryMarshal.Cast<float, uint>(rf), "FP32, bits bruts", i => $"voie {i}")) is { } m) return m;
        }
        return null;
    }

    [MethodImpl(Hot)]
    static void RoundTwice(ReadOnlySpan<double> d, ReadOnlySpan<float> f, Span<double> rd, Span<float> rf)
    {
        for (int i = 0; i < 64; i++) { double p = d[i] * d[64 + i]; rd[i] = p + d[128 + i]; }
        for (int i = 0; i < 64; i++) { float p = f[i] * f[64 + i]; rf[i] = p + f[128 + i]; }
    }

    [MethodImpl(Hot)]
    static void RoundFused(ReadOnlySpan<double> d, ReadOnlySpan<float> f, Span<double> rd, Span<float> rf)
    {
        for (int i = 0; i < 32; i += 4) Fma.MultiplyAdd(Vector256.Create(d.Slice(i, 4)), Vector256.Create(d.Slice(64 + i, 4)), Vector256.Create(d.Slice(128 + i, 4))).CopyTo(rd[i..]);
        for (int i = 32; i < 64; i++) rd[i] = Math.FusedMultiplyAdd(d[i], d[64 + i], d[128 + i]);
        for (int i = 0; i < 32; i += 8) Fma.MultiplyAdd(Vector256.Create(f.Slice(i, 8)), Vector256.Create(f.Slice(64 + i, 8)), Vector256.Create(f.Slice(128 + i, 8))).CopyTo(rf[i..]);
        for (int i = 32; i < 64; i++) rf[i] = MathF.FusedMultiplyAdd(f[i], f[64 + i], f[128 + i]);
    }

    // ---- Entiers vectoriels, comparés voie par voie à une écriture scalaire distincte.

    static Mismatch? SimdInt(Scratch s, BlockKey key, bool wide)
    {
        int width = wide ? 8 : 4, n = 256 * width;
        ulong seed = Derive(key, wide ? "simd-avx2-v1" : "simd-sse2-v1");
        for (int i = 0; i < 1024; i++) { s.A[i] = Mix(seed + (ulong)i); s.B[i] = Mix(~seed + (ulong)i); }
        var a = MemoryMarshal.Cast<ulong, uint>(s.A)[..n]; var b = MemoryMarshal.Cast<ulong, uint>(s.B)[..n];
        var want = MemoryMarshal.Cast<ulong, uint>(s.A.AsSpan(2048))[..n]; var got = MemoryMarshal.Cast<ulong, uint>(s.C)[..n];
        if (wide) Avx2Reference(a, b, want); else Sse2Reference(a, b, want);
        Func<int, string> place = i => $"voie {i % width} du vecteur {i / width}";
        for (int pass = 0; pass < 100; pass++)
        {
            if (wide) Avx2Loop(a, b, got); else Sse2Loop(a, b, got);
            s.Observe(got);
            if (Diff<uint>(want, got, "entier 32 bits vectoriel", place) is { } m) return m;
        }
        return null;
    }

    static int Other(int v, int r) => (v * 5 + r * 37 + 1) & 255;

    [MethodImpl(Hot)]
    static void Sse2Loop(ReadOnlySpan<uint> a, ReadOnlySpan<uint> b, Span<uint> o)
    {
        var va = MemoryMarshal.Cast<uint, Vector128<uint>>(a); var vb = MemoryMarshal.Cast<uint, Vector128<uint>>(b); var vo = MemoryMarshal.Cast<uint, Vector128<uint>>(o);
        for (int v = 0; v < 256; v++)
        {
            var u = va[v];
            for (int r = 0; r < 8; r++)
            {
                var y = vb[Other(v, r)];
                var t = Sse2.Xor(Sse2.Add(u, y), Sse2.Xor(Sse2.ShiftLeftLogical(u, 7), Sse2.ShiftRightLogical(y, 3)));
                t = Sse2.Shuffle(t, 0b01_11_00_10);
                var wide = Sse2.Multiply(t, y).AsUInt32();
                var low = Sse2.MultiplyLow(t.AsInt16(), y.AsInt16()).AsUInt32();
                u = Sse2.Add(Sse2.Xor(wide, low), Sse2.ShiftLeftLogical128BitLane(t, 4));
            }
            vo[v] = u;
        }
    }

    static void Sse2Reference(ReadOnlySpan<uint> a, ReadOnlySpan<uint> b, Span<uint> o)
    {
        Span<uint> u = stackalloc uint[4], x = stackalloc uint[4], t = stackalloc uint[4];
        for (int v = 0; v < 256; v++)
        {
            a.Slice(4 * v, 4).CopyTo(u);
            for (int r = 0; r < 8; r++)
            {
                var y = b.Slice(4 * Other(v, r), 4);
                for (int k = 0; k < 4; k++) x[k] = (u[k] + y[k]) ^ (u[k] << 7) ^ (y[k] >> 3);
                (t[0], t[1], t[2], t[3]) = (x[2], x[0], x[3], x[1]);
                for (int k = 0; k < 4; k++)
                {
                    ulong product = (ulong)t[k & 2] * y[k & 2];
                    uint wide = (uint)((k & 1) == 0 ? product : product >> 32);
                    uint low = (t[k] & 0xFFFF) * (y[k] & 0xFFFF) & 0xFFFF | (t[k] >> 16) * (y[k] >> 16) << 16;
                    u[k] = (wide ^ low) + (k == 0 ? 0 : t[k - 1]);
                }
            }
            u.CopyTo(o[(4 * v)..]);
        }
    }

    [MethodImpl(Hot)]
    static void Avx2Loop(ReadOnlySpan<uint> a, ReadOnlySpan<uint> b, Span<uint> o)
    {
        var va = MemoryMarshal.Cast<uint, Vector256<uint>>(a); var vb = MemoryMarshal.Cast<uint, Vector256<uint>>(b); var vo = MemoryMarshal.Cast<uint, Vector256<uint>>(o);
        var low5 = Vector256.Create(31u); var seven = Vector256.Create(7u); var ramp = Vector256.Create(0, 1, 2, 3, 4, 5, 6, 7);
        var swap = Vector256.Create((byte)3, 2, 1, 0, 7, 6, 5, 4, 11, 10, 9, 8, 15, 14, 13, 12, 3, 2, 1, 0, 7, 6, 5, 4, 11, 10, 9, 8, 15, 14, 13, 12);
        for (int v = 0; v < 256; v++)
        {
            var u = va[v];
            for (int r = 0; r < 8; r++)
            {
                var y = vb[Other(v, r)];
                var t = Avx2.Xor(Avx2.Add(u, y), Avx2.Xor(Avx2.ShiftLeftLogicalVariable(u, Avx2.And(y, low5)), Avx2.ShiftRightLogicalVariable(y, Avx2.And(u, low5))));
                // Permutation complète des huit voies : k -> (k × impair + r) mod 8.
                var index = Avx2.And(Avx2.Add(Avx2.MultiplyLow(ramp, Vector256.Create(2 * r + 1)).AsUInt32(), Vector256.Create((uint)r)), seven);
                t = Avx2.PermuteVar8x32(t, index);
                var product = Avx2.MultiplyLow(t.AsInt32(), y.AsInt32()).AsUInt32();
                t = Avx2.Shuffle(t.AsByte(), swap).AsUInt32();
                u = Avx2.Add(Avx2.Xor(product, Avx2.Multiply(t, y).AsUInt32()), t);
            }
            vo[v] = u;
        }
    }

    static void Avx2Reference(ReadOnlySpan<uint> a, ReadOnlySpan<uint> b, Span<uint> o)
    {
        Span<uint> u = stackalloc uint[8], x = stackalloc uint[8], p = stackalloc uint[8], t = stackalloc uint[8];
        for (int v = 0; v < 256; v++)
        {
            a.Slice(8 * v, 8).CopyTo(u);
            for (int r = 0; r < 8; r++)
            {
                var y = b.Slice(8 * Other(v, r), 8);
                for (int k = 0; k < 8; k++) x[k] = (u[k] + y[k]) ^ (u[k] << (int)(y[k] % 32)) ^ (y[k] >> (int)(u[k] % 32));
                for (int k = 0; k < 8; k++)
                {
                    uint w = x[(k * (2 * r + 1) + r) % 8];
                    p[k] = (uint)((ulong)w * y[k]);
                    t[k] = w >> 24 | (w >> 8 & 0xFF00) | (w << 8 & 0xFF0000) | w << 24;
                }
                for (int k = 0; k < 8; k++)
                {
                    ulong product = (ulong)t[k & 6] * y[k & 6];
                    u[k] = (p[k] ^ (uint)((k & 1) == 0 ? product : product >> 32)) + t[k];
                }
            }
            u.CopyTo(o[(8 * v)..]);
        }
    }

    // ---- Matrices 32 × 32 de petits entiers en FP32 : toute somme partielle est exacte (moins de 2 049 en valeur absolue).

    static Mismatch? Matrix<V, Op>(Scratch s, BlockKey key) where V : struct where Op : struct, IMulAdd<V>, ISplat<V>
    {
        ulong seed = Derive(key, "matrice-v1");
        var a = MemoryMarshal.Cast<ulong, float>(s.A)[..1024]; var b = MemoryMarshal.Cast<ulong, float>(s.B)[..1024];
        var c = MemoryMarshal.Cast<ulong, float>(s.C)[..1024]; var want = MemoryMarshal.Cast<ulong, uint>(s.A.AsSpan(1024))[..1024];
        int sign = (key.Block & 1) == 0 ? 1 : -1; // signes alternés d'un bloc à l'autre
        for (int i = 0; i < 1024; i++) { a[i] = (int)(Mix(seed + (ulong)i) % 17) - 8; b[i] = sign * ((int)(Mix(~seed + (ulong)i) % 17) - 8); }
        for (int i = 0; i < 32; i++)
            for (int j = 0; j < 32; j++)
            {
                long sum = 0;
                for (int k = 0; k < 32; k++) sum += (long)a[32 * i + k] * (long)b[32 * k + j];
                want[32 * i + j] = BitConverter.SingleToUInt32Bits(sum);
            }
        for (int pass = 0; pass < 1000; pass++)
        {
            MatrixLoop<V, Op>(a, MemoryMarshal.Cast<float, V>(b), MemoryMarshal.Cast<float, V>(c));
            s.Observe(c);
            if (Diff<uint>(want, MemoryMarshal.Cast<float, uint>(c), "FP32, bits bruts", i => $"ligne {i / 32}, colonne {i % 32}") is { } m) return m;
        }
        return null;
    }

    [MethodImpl(Hot)]
    static void MatrixLoop<V, Op>(ReadOnlySpan<float> a, ReadOnlySpan<V> b, Span<V> c) where V : struct where Op : struct, IMulAdd<V>, ISplat<V>
    {
        int row = b.Length / 32;
        for (int part = 0; part < row; part += 4)
            for (int i = 0; i < 32; i++)
            {
                V c0 = default, c1 = default, c2 = default, c3 = default;
                for (int k = 0; k < 32; k++)
                {
                    V x = Op.Splat(a[32 * i + k]);
                    int j = row * k + part;
                    c0 = Op.Do(x, b[j], c0); c1 = Op.Do(x, b[j + 1], c1); c2 = Op.Do(x, b[j + 2], c2); c3 = Op.Do(x, b[j + 3], c3);
                }
                int o = row * i + part;
                c[o] = c0; c[o + 1] = c1; c[o + 2] = c2; c[o + 3] = c3;
            }
    }

    // ---- Compression : seule compte la restitution exacte, le flux compressé peut changer d'une version de zlib à l'autre.

    static Mismatch? Zlib(Scratch s, byte[] source, byte[] reference)
    {
        int n, read = 0;
        try
        {
            var ms = new MemoryStream(s.Packed);
            using (var z = new ZLibStream(ms, CompressionLevel.Optimal, true)) z.Write(source);
            n = (int)ms.Position;
        }
        catch (NotSupportedException) { return new("tampon de compression trop petit", "", "") { Software = true }; }
        // Un octet de plus que nécessaire : un flux trop long se voit, et la fin du flux est vérifiée.
        using (var d = new ZLibStream(new MemoryStream(s.Packed, 0, n), CompressionMode.Decompress))
            while (read < s.Unpacked.Length && d.Read(s.Unpacked, read, s.Unpacked.Length - read) is > 0 and var got) read += got;
        s.Observe(s.Unpacked.AsSpan(0, read));
        return Diff<byte>(reference, s.Unpacked.AsSpan(0, read), "octet décompressé", i => $"octet {i}");
    }

    /// Signature du flux compressé : elle ne sert qu'au vote entre cœurs d'un même lancement.
    public static ulong PackedSignature(Scratch s)
    {
        var ms = new MemoryStream(s.Packed);
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal, true)) z.Write(Scratch.Source);
        ulong h = 14695981039346656037;
        for (int i = 0; i < (int)ms.Position; i++) h = unchecked((h ^ s.Packed[i]) * 1099511628211);
        return h;
    }

    static Mismatch? ZlibCases(Scratch s, BlockKey key)
    {
        ulong seed = Derive(key, "zlib-cas-v1");
        int kind = (int)(key.Block % 3);
        Fill(s.Input, seed, kind);
        Fill(s.Check, seed, kind); // régénérée à part : la référence ne partage pas le tampon comprimé
        return Zlib(s, s.Input, s.Check);

        static void Fill(Span<byte> bytes, ulong seed, int kind)
        {
            var w = MemoryMarshal.Cast<byte, ulong>(bytes);
            for (int i = 0; i < w.Length; i++)
                w[i] = kind switch { 0 => Mix(seed + (ulong)(i % 37)), 1 => Mix(seed + (ulong)i), _ => Mix(seed + (ulong)(i % 5 == 0 ? i : i % 64)) & 0x0F0F0F0F0F0F0F0F | 0x6060606060606060 };
        }
    }

    // ---- SHA-256 : les 32 octets sont comparés à des empreintes connues.

    static Mismatch? Sha(Scratch s)
    {
        Span<byte> h = stackalloc byte[32];
        SHA256.HashData(Scratch.Source, h);
        s.Observe(h);
        return Diff<byte>(CpuVectors.ShaSource, h, "empreinte SHA-256", i => $"octet {i} sur 32");
    }

    static Mismatch? ShaBlocks(Scratch s, BlockKey key)
    {
        ulong seed = Derive(key, "sha256-blocs-v1");
        Span<byte> h = stackalloc byte[32];
        foreach (var (size, want) in CpuVectors.Sha)
        {
            if (size > 65537) continue;
            var data = Scratch.Source.AsSpan(0, size);
            for (int way = 0; way < 2; way++)
            {
                if (way == 0) SHA256.HashData(data, h);
                else
                {
                    for (int at = 0; at < size;)
                    {
                        int part = Math.Min(size - at, 1 + (int)(Mix(seed + (ulong)at) % 200));
                        s.Hash.AppendData(data.Slice(at, part));
                        at += part;
                    }
                    s.Hash.GetHashAndReset(h);
                }
                s.Observe(h);
                if (h.SequenceEqual(want)) continue;
                string how = way == 0 ? "en une passe" : "par morceaux";
                return Diff<byte>(want, h, "empreinte SHA-256", i => $"octet {i} sur 32, {size} octets {how}");
            }
        }
        return null;
    }

    // ---- Tri.

    static Mismatch? Sort(Scratch s)
    {
        ulong x = 42;
        for (int i = 0; i < s.Keys.Length; i++) { x ^= x << 13; x ^= x >> 7; x ^= x << 17; s.Keys[i] = x; }
        Array.Sort(s.Keys);
        s.Observe(s.Keys.AsSpan());
        for (int i = 1; i < s.Keys.Length; i++)
            if (s.Keys[i] < s.Keys[i - 1]) return new("ordre du tri", $"au moins {s.Keys[i - 1]:X16}", $"{s.Keys[i]:X16}", $"clé {i}");
        ulong h = 14695981039346656037;
        foreach (var k in s.Keys) h = unchecked((h ^ k) * 1099511628211);
        return h == CpuVectors.Sort ? null : new("signature des clés triées", $"{CpuVectors.Sort:X16}", $"{h:X16}", "", $"{h ^ CpuVectors.Sort:X16}");
    }

    /// Le résultat trié est construit d'abord, puis mélangé : la comparaison vérifie l'ordre et la conservation des valeurs.
    static Mismatch? SortCases(Scratch s, BlockKey key)
    {
        ulong seed = Derive(key, "tri-cas-v1"), v = 1UL << 62;
        int kind = (int)(key.Block % 4), n = s.Keys.Length;
        for (int i = 0; i < n; i++)
        {
            ulong r = Mix(seed + (ulong)i);
            v += kind == 0 && (r & 7) != 0 ? 0 : r >> 16; // cas 0 : sept clés sur huit sont des doublons
            s.Want[i] = v;
        }
        if (kind == 1) for (int i = 0; i < n; i++) s.Keys[i] = s.Want[n - 1 - i];
        else
        {
            s.Want.CopyTo(s.Keys, 0);
            int swaps = kind == 2 ? 64 : n; // cas 2 : presque trié
            for (int i = 0; i < swaps; i++)
            {
                ulong r = Mix(~seed + (ulong)i);
                int a = kind == 2 ? (int)(r >> 40) % n : i, b = (int)((uint)r % (uint)n);
                (s.Keys[a], s.Keys[b]) = (s.Keys[b], s.Keys[a]);
            }
        }
        Array.Sort(s.Keys);
        s.Observe(s.Keys.AsSpan());
        return Diff<ulong>(s.Want, s.Keys, "clé triée", i => $"clé {i}");
    }

    // ---- Parcours mémoire : permutation à cycle unique (Hull et Dobell : a - 1 multiple de 4, c impair), contenu attendu dans chaque case.

    static Mismatch? Walk(Scratch s, BlockKey key, int n, int laps)
    {
        ulong seed = Derive(key, "parcours-v1");
        uint a = (uint)(seed >> 8) & ~7u | 5, c = (uint)(seed >> 40) | 1;
        ulong Cell(int i) => (ulong)(uint)Mix(seed + (ulong)i) << 32 | (a * (uint)i + c) & (uint)(n - 1);
        var w = s.Words.AsSpan(0, n);
        ulong sum = 0;
        for (int i = 0; i < n; i++) sum += (w[i] = Cell(i)) >> 32;
        Span<ulong> want = [(ulong)n, 0, sum], got = stackalloc ulong[3];
        for (int lap = 0; lap < laps; lap++)
        {
            WalkLoop(w, got);
            s.Observe(got);
            if (want.SequenceEqual(got)) continue;
            for (int i = 0; i < n; i++)
                if (w[i] != Cell(i)) return new("mot relu en mémoire", $"{Cell(i):X16}", $"{w[i]:X16}", $"mot {i} sur {n}", $"{Cell(i) ^ w[i]:X16}");
            return Diff<ulong>(want, got, "parcours mémoire, écart passager", i => i switch { 0 => "nombre de cases visitées", 1 => "case d'arrivée", _ => "somme des contenus" });
        }
        return null;
    }

    [MethodImpl(Hot)]
    static void WalkLoop(ReadOnlySpan<ulong> w, Span<ulong> r)
    {
        ulong sum = 0;
        long at = 0, steps = 0;
        do
        {
            ulong v = w[(int)at];
            sum += v >> 32;
            steps++;
            at = (uint)v;
        } while (at != 0 && at < w.Length && steps < w.Length); // un indice corrompu n'est jamais suivi
        (r[0], r[1], r[2]) = ((ulong)steps, (ulong)at, sum);
    }
}

/// Échange vérifié entre deux fils : le producteur écrit un contenu attendu puis publie son numéro de séquence,
/// le consommateur le copie, le vérifie et l'acquitte. Les drapeaux sont espacés pour éviter le faux partage.
public sealed class Channel
{
    public const string Id = "echange-v1";
    public const int Transfers = 256;
    const int Command = 0, Sequence = 16, Acknowledge = 32, Length = 512;
    readonly long[] _flag = new long[48];
    readonly ulong[] _data = new ulong[Length];

    /// Un participant est parti, ou un message a trop tardé : l'autre ne l'attend plus.
    public volatile bool Broken;
    /// Retard de plus de deux secondes : à distinguer d'une corruption.
    public volatile bool Late;

    /// Le meneur annonce le tour suivant (à partir de 1), ou -1 pour la fin.
    public void Announce(long turn) => Volatile.Write(ref _flag[Command], turn);

    /// Le second attend le tour qui suit « previous ». Rend -1 à la fin ou si l'attente est abandonnée.
    public long Next(long previous, Func<bool> cancel)
        => Until(Command, previous, false, cancel) ? Volatile.Read(ref _flag[Command]) : -1;

    bool Until(int cell, long value, bool equal, Func<bool> cancel)
    {
        long start = 0;
        for (int spin = 0; Volatile.Read(ref _flag[cell]) == value != equal; spin++)
        {
            if (spin < 500) { Thread.SpinWait(8); continue; }
            if (cancel() || Broken) return false;
            if (start == 0) start = Environment.TickCount64;
            else if (cell != Command && Environment.TickCount64 - start > 2000) { Late = Broken = true; return false; }
            Thread.Yield();
        }
        return true;
    }

    /// Rend faux si l'échange n'est pas allé au bout ; l'écart éventuel est vu par le consommateur.
    public bool Run(bool producer, long turn, Scratch s, BlockKey key, Func<bool> cancel, out Mismatch? fault)
    {
        fault = null;
        ulong seed = CpuKernels.Derive(key, Id);
        for (int t = 0; t < Transfers; t++)
        {
            long seq = turn * Transfers + t;
            ulong from = seed + (ulong)(t * Length);
            if (producer)
            {
                for (int i = 0; i < Length; i++) _data[i] = CpuKernels.Mix(from + (ulong)i);
                Volatile.Write(ref _flag[Sequence], seq);
                if (!Until(Acknowledge, seq, true, cancel)) return false;
            }
            else
            {
                if (!Until(Sequence, seq, true, cancel)) return false;
                var got = s.C.AsSpan(0, Length);
                _data.CopyTo(got);
                s.Observe(got);
                for (int i = 0; i < Length && fault == null; i++)
                    if (CpuKernels.Mix(from + (ulong)i) is var want && got[i] != want)
                        fault = new("mot échangé", $"{want:X16}", $"{got[i]:X16}", $"message {t}, mot {i}", $"{want ^ got[i]:X16}");
                Volatile.Write(ref _flag[Acknowledge], seq);
            }
        }
        return true;
    }
}
