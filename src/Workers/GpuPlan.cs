// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Numerics;

namespace Saumon.Workers;

public enum GpuPhase { Calibrate, Transfers, Memory, Compute, Mixed, Pulses, Final, Link }

/// Fenêtre d'une phase dans le plan d'une carte, fixée avant le départ.
public sealed class GpuWindow(GpuPhase phase, double seconds)
{
    public GpuPhase Phase => phase;
    public double Seconds => seconds;
    public double Start { get; set; }
    public double End { get; set; }
}

/// Budget de temps et exigences minimales d'un profil, pour une carte. Le même plan sert à l'application et à la ligne de commande.
/// Il ne se réduit jamais après coup : une session qui n'atteint pas ses minima reste incomplète.
public sealed class GpuPlan
{
    public static readonly int[] Durations = [60, 480, 1800, 3600];
    static readonly string[] Names = ["Rapide", "Standard", "Étendu", "Approfondi"];
    /// Secondes par phase : contrôles et calibrage, transferts, mémoire, calcul soutenu, calcul et mémoire, alternances, contrôle final.
    public static readonly int[][] Shares = [[4, 8, 18, 14, 8, 5, 3], [12, 48, 150, 120, 84, 48, 18], [20, 150, 600, 450, 300, 210, 70], [30, 300, 1200, 900, 600, 420, 150]];

    public required string Name { get; init; }
    public required double Seconds { get; init; }
    public required int Tier { get; init; }
    /// Durée hors profil : essai technique, sans valeur pour l'état de santé.
    public required bool Technical { get; init; }
    /// Charge de calcul seule, pour le test de l'alimentation : ni grande réservation de mémoire, ni crédit pour la carte.
    public required bool Burn { get; init; }
    /// Variante de Burn pour le parcours carte mère : transferts vérifiés et calcul alternés. Ni grande réservation, ni crédit.
    public bool Link { get; init; }
    public List<GpuWindow> Windows { get; } = [];

    // Minima, fixés ici avant l'exécution.
    public int MemoryPasses => Burn ? 0 : Tier switch { 0 => 1, 1 => 1, 2 => 2, _ => 3 };
    public int Ladders => Tier == 0 ? 1 : 2;
    public int Checkpoints => Link ? 1 : 3;
    public int Cycles => Tier == 0 ? 1 : 3;
    /// Tolérance sur la fin d'une phase : la dernière opération peut déborder un peu, jamais l'inverse.
    public double Tolerance => Math.Max(2, Seconds * 0.03);

    public static int TierOf(double s) => s >= 3600 ? 3 : s >= 1800 ? 2 : s >= 480 ? 1 : 0;

    public static string ProfileName(double seconds, bool burn = false, bool link = false)
    {
        string time = seconds < 120 ? $"{seconds:0.##} s" : $"{seconds / 60:0.#} min";
        if (link) return $"Transferts et calcul · {time}";
        if (burn) return $"Charge de calcul · {time}";
        int i = Array.IndexOf(Durations, (int)seconds);
        return i >= 0 && seconds == Durations[i] ? $"{Names[i]} · {time}" : $"Essai technique · {time}";
    }

    public static GpuPlan Build(double seconds, bool burn, bool link = false)
    {
        burn |= link;
        int tier = Array.IndexOf(Durations, (int)seconds) is >= 0 and var i && seconds == Durations[i] ? i : TierOf(seconds);
        bool technical = !burn && !(Array.IndexOf(Durations, (int)seconds) >= 0 && seconds == (int)seconds);
        var p = new GpuPlan { Name = ProfileName(seconds, burn, link), Seconds = seconds, Tier = technical ? 0 : tier, Technical = technical, Burn = burn, Link = link };
        if (burn)
        {
            p.Windows.Add(new(GpuPhase.Calibrate, Math.Min(4, seconds * 0.1)));
            p.Windows.Add(new(link ? GpuPhase.Link : GpuPhase.Compute, seconds - p.Windows[0].Seconds));
        }
        else
        {
            var share = Shares[p.Tier];
            double scale = seconds / share.Sum();
            for (int k = 0; k < share.Length; k++) p.Windows.Add(new((GpuPhase)k, share[k] * scale));
        }
        return p;
    }

    /// Place les phases à partir du début réel de la charge. Les fenêtres gardent leur durée nominale.
    public void Schedule(double from)
    {
        double t = from;
        foreach (var w in Windows) { w.Start = t; w.End = t += w.Seconds; }
    }

    public static string PhaseName(GpuPhase p) => p switch
    {
        GpuPhase.Calibrate => "Contrôles connus et calibrage", GpuPhase.Transfers => "Transferts hôte ↔ GPU", GpuPhase.Memory => "Intégrité de la mémoire GPU",
        GpuPhase.Compute => "Calcul vérifié soutenu", GpuPhase.Mixed => "Calcul et accès mémoire simultanés", GpuPhase.Pulses => "Alternances de charge et repos",
        GpuPhase.Link => "Transferts et calcul alternés",
        _ => "Contrôle final, en fin de plan",
    };

    /// Alternances : charge stable, pointes courtes, relâchement et reprise. Séquence fixe, en secondes de charge puis de repos.
    public static readonly (double Load, double Pause)[] Beats = [(1.5, 0.5), (0.1, 0.1), (0.1, 0.1), (0.1, 0.1), (3, 1), (0.25, 0.75)];
}

/// Motif mémoire : valeur de chaque mot de 64 bits selon son indice global, indépendante du découpage en tampons.
/// Mode 0 : a + i·b ; 1 : idem puis v ^ (v >> 29) ; 2 : splitmix64(a + i·φ) ; 3 : bandes de 2^a mots.
public readonly record struct Pattern(string Name, int Mode, ulong A, ulong B, bool Permuted = false)
{
    public const ulong Golden = 0x9E3779B97F4A7C15;

    public static ulong Splitmix(ulong z)
    {
        z += Golden;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EB;
        return z ^ (z >> 31);
    }

    public ulong Word(ulong i) => Mode switch
    {
        0 => A + i * B,
        1 => (A + i * B) is var v ? v ^ (v >> 29) : 0,
        2 => Splitmix(A + i * Golden),
        _ => ((i >> (int)A) & 1) != 0 ? ulong.MaxValue : 0,
    };

    /// Motifs d'une passe, dans l'ordre. Le premier dépend de l'adresse et de la graine : le profil rapide l'exige seul.
    public static Pattern[] Pass(int pass, ulong seed) =>
    [
        new("adresse et graine", 2, seed ^ (ulong)pass * 0xD1B54A32D192ED03, 0),
        new("aléatoire", 1, 0xD6E8FEB86659FD93UL * (ulong)(pass + 1), Golden),
        new("adresse", 0, 0, 8),
        new("0 / 1", 0, 0, 0),
        new("damier", 0, 0x5555555555555555, 0),
        new("bit mobile", 0, 1UL << (pass % 64), 0),
        new("bandes", 3, (ulong)(pass % 4 * 3), 0),
        new("parcours permuté", 2, ~seed ^ (ulong)pass * 0x8CB92BA72F3D8DD7, 0, true),
    ];

    /// Familles historiques de la 0.1.1, et nouvelles familles obligatoires à partir du profil étendu.
    public static readonly string[] Historic = ["aléatoire", "adresse", "0 / 1", "damier", "bit mobile"];
    public static string[] Required(int tier) => tier switch
    {
        0 => ["adresse et graine"],
        1 => ["adresse et graine", .. Historic],
        _ => ["adresse et graine", .. Historic, "bandes", "parcours permuté"],
    };

    /// Pas de parcours sans collision : premier avec le nombre de mots, donc chaque mot est écrit une seule fois.
    public static ulong Stride(long words)
    {
        ulong s = 0x9E3779B1UL % (ulong)Math.Max(1, words) | 1;
        while (words > 1 && BigInteger.GreatestCommonDivisor(s, (ulong)words) != 1) s += 2;
        return s;
    }
}

/// Références calculées par le processeur, sans rien partager avec les noyaux OpenCL. Virtuelles pour pouvoir simuler une référence fausse.
public class GpuReference
{
    /// Pilote qui calcule fma sans fusion (contrat numérique non respecté) : la charge work-v2 est alors comparée à une référence non fusionnée.
    public bool Unfused { get; set; }
    float Fm(float a, float b, float c) => Unfused ? a * b + c : MathF.FusedMultiplyAdd(a, b, c);

    public virtual ulong Word(Pattern p, ulong i) => p.Word(i);

    public virtual (ulong Acc, ulong Mix) Int(uint seed, uint item, uint rounds)
    {
        uint x = seed ^ (item * 0x9E3779B9u), y = item + 0x7F4A7C15u, c = 0;
        ulong acc = (ulong)seed << 32 | item;
        for (uint r = 0; r < rounds; r++)
        {
            x = BitOperations.RotateLeft(x, 5) ^ y;
            y = y * 0x85EBCA6Bu + x;
            uint s = x + y;
            c += s < x ? 1u : 0u;
            acc = acc * 0x9E3779B97F4A7C15UL + s;
            acc ^= acc >> 31;
            y ^= (uint)((ulong)x * (y | 1u) >> 32);
        }
        return (acc, (ulong)c << 32 | (x ^ y));
    }

    public virtual uint Work(uint lane, uint iters, uint seed)
    {
        float off = (float)lane * 0.001f;
        Span<float> a = [1.1f + off, 1.2f + off, 1.3f + off, 1.4f + off];
        Span<float> c = stackalloc float[4], d = stackalloc float[4], e = stackalloc float[4];
        for (int j = 0; j < 4; j++) { c[j] = a[j] * 1.5f; d[j] = a[j] * 1.7f; e[j] = a[j] * 1.9f; }
        Span<uint> u = [lane ^ seed, lane + 77u + seed, lane * 31u + 5u, ~lane ^ (seed * 3u)];
        for (uint i = 0; i < iters; i++)
            for (int j = 0; j < 4; j++)
            {
                a[j] = Fm(a[j], 0.9999f, 0.001f); c[j] = Fm(c[j], 0.9998f, 0.002f);
                d[j] = Fm(d[j], 0.9997f, 0.003f); e[j] = Fm(e[j], 0.9996f, 0.004f);
                u[j] = u[j] * 1664525u + 1013904223u; u[j] ^= u[j] >> 13;
            }
        Span<uint> h = stackalloc uint[4];
        for (int j = 0; j < 4; j++) h[j] = u[j] ^ Bits(a[j]) ^ Bits(c[j]) * 3u ^ Bits(d[j]) * 5u ^ Bits(e[j]) * 7u;
        return h[0] ^ h[1] * 3u ^ h[2] * 5u ^ h[3] * 7u;
    }

    public virtual ulong Mixed(ulong x, ulong seed, ulong i, uint rounds)
    {
        for (uint r = 0; r < rounds; r++) { x ^= x >> 27; x *= 0x94D049BB133111EB; x += seed + i; }
        return x;
    }

    /// Entrées de matrice entières dans [-8, 8] : toutes les sommes partielles restent exactes en FP32, quel que soit l'ordre.
    public static float Entry(ulong seed, ulong i) => (int)(Pattern.Splitmix(seed + i * Pattern.Golden) % 17) - 8;

    public virtual int[] Matrix(int n, ulong seed)
    {
        var c = new int[n * n];
        for (int r = 0; r < n; r++)
            for (int k = 0; k < n; k++)
            {
                int a = (int)Entry(seed, (ulong)(r * n + k));
                for (int col = 0; col < n; col++) c[r * n + col] += a * (int)Entry(seed + 1, (ulong)(k * n + col));
            }
        return c;
    }

    public virtual uint Fma(uint x, uint y, uint z) => Bits(MathF.FusedMultiplyAdd(F(x), F(y), F(z)));
    public virtual uint Mul(uint x, uint y) => Bits(F(x) * F(y));
    public virtual uint Add(uint x, uint y) => Bits(F(x) + F(y));
    public virtual ulong Fma64(ulong x, ulong y, ulong z) => BitConverter.DoubleToUInt64Bits(Math.FusedMultiplyAdd(D(x), D(y), D(z)));
    public virtual ulong Mul64(ulong x, ulong y) => BitConverter.DoubleToUInt64Bits(D(x) * D(y));
    public virtual ulong Add64(ulong x, ulong y) => BitConverter.DoubleToUInt64Bits(D(x) + D(y));

    public static uint Bits(float f) => BitConverter.SingleToUInt32Bits(f);
    public static float F(uint b) => BitConverter.UInt32BitsToSingle(b);
    static double D(ulong b) => BitConverter.UInt64BitsToDouble(b);

    /// Contrôle la référence elle-même sur des valeurs connues. Un échec invalide la référence, jamais la carte.
    public List<string> SelfCheck()
    {
        var bad = new List<string>();
        void Is(string what, bool ok) { if (!ok) bad.Add(what); }
        var random = new Pattern("aléatoire", 1, 0xD6E8FEB86659FD93, Pattern.Golden);
        foreach (var (i, w) in GpuVectors.Random) Is($"motif aléatoire, indice {i}", Word(random, i) == w);
        var seeded = new Pattern("adresse et graine", 2, GpuVectors.PatternSeed, 0);
        foreach (var (i, w) in GpuVectors.Seeded) Is($"motif adresse et graine, indice {i}", Word(seeded, i) == w);
        foreach (var (i, acc, mix) in GpuVectors.Int) Is($"int-v1, élément {i}", Int(GpuVectors.IntSeed, i, GpuVectors.IntRounds) == (acc, mix));
        foreach (var (seed, lane, r) in GpuVectors.Work) Is($"work-v2, voie {lane}", Work(lane, GpuVectors.WorkIters, seed) == r);
        foreach (var (i, w) in GpuVectors.MixedWords) Is($"mixed-v1, indice {i}", Mixed(Word(seeded, i), GpuVectors.MixedSeed, i, GpuVectors.MixedRounds) == w);
        var m = Matrix(GpuVectors.MatrixN, GpuVectors.MatrixSeed);
        uint fnv = 0x811C9DC5;
        foreach (int v in m) fnv = (fnv ^ (uint)v) * 16777619;
        Is("matrix-v1", m[0] == GpuVectors.MatrixFirst && m[^1] == GpuVectors.MatrixLast && fnv == GpuVectors.MatrixFnv);
        foreach (var (x, y, z, fused, separate) in GpuVectors.Fp32)
            Is($"FP32 {x:X8}·{y:X8}+{z:X8}", Fma(x, y, z) == fused && Add(Mul(x, y), z) == separate);
        return bad;
    }
}

/// Valeurs connues d'avance, recalculées par tools/vecteurs-gpu.pl sans le code de l'application.
/// Changer un noyau ou un motif impose un nouvel identifiant de version et de nouvelles valeurs.
public static class GpuVectors
{
    public const string Kernels = "gpu-kernels-1";
    /// Premier passage du motif pseudo-aléatoire de la 0.1.1 : mot = v ^ (v >> 29), v = D6E8FEB86659FD93 + i·9E3779B97F4A7C15.
    /// 67 108 863 termine un bloc de 512 Mio, 67 108 864 commence le suivant.
    public static readonly (ulong I, ulong Word)[] Random =
    [
        (0, 0xD6E8FEBED11E0850), (1, 0x752078724CA7BA27), (67_108_863, 0x1EAEAEEFCE7AF607), (67_108_864, 0xBCE628AD5D68B8D6), (67_108_865, 0x5B1DA260E1496AB9),
    ];
    public const ulong PatternSeed = 0x5EED5EED5EED5EED;
    /// 536 870 912 mots = 4 Gio logiques.
    public static readonly (ulong I, ulong Word)[] Seeded =
    [
        (0, 0xFBFD33B4B6E4D3F7), (1, 0xE32B9BC4598B0C68), (67_108_863, 0xA81481E93CA05AF3), (67_108_864, 0x5DCC26AA45B5ECAC),
        (536_870_911, 0x947D7CC8E016A949), (536_870_912, 0xD511EE38918540FF), (536_870_913, 0xA0D892B14DE5470E),
    ];
    public const uint IntSeed = 0x12345678, IntRounds = 1000;
    public static readonly (uint I, ulong Acc, ulong Mix)[] Int =
    [
        (0, 0xFFF00B6C8ABE7153, 0x000001FBBB378FBA), (1, 0x3B6A791956444EBA, 0x000001E9EF53BF26),
        (1023, 0xCCD8BDC25C04125D, 0x000001FD5203DF70), (4095, 0x3867260E49A848BE, 0x00000201E7FBEDCD),
    ];
    public const uint WorkIters = 256;
    public static readonly (uint Seed, uint Lane, uint Result)[] Work =
    [
        (0, 0, 0x8241EABC), (0, 1, 0x5BE140E2), (0, 511, 0x60DBB7C1), (0, 1023, 0x3AD486F1),
        (0xC0FFEE, 0, 0x59A99EC8), (0xC0FFEE, 1, 0x6AA4F44A), (0xC0FFEE, 511, 0xAFB65BFD), (0xC0FFEE, 1023, 0x9E0D835E),
    ];
    public const ulong MixedSeed = 0xABCDEF;
    public const uint MixedRounds = 16;
    public static readonly (ulong I, ulong Word)[] MixedWords = [(0, 0x5505A7A3654CE2D5), (1000, 0x7356410C7381E597), (67_108_864, 0x411F2F42F3C25EA3)];
    public const int MatrixN = 67, MatrixFirst = 135, MatrixLast = -411;
    public const ulong MatrixSeed = 77;
    public const uint MatrixFnv = 0xECA9E1EA;
    /// x, y, z, fma(x, y, z), puis produit arrondi en FP32 suivi d'une addition FP32. Le premier distingue une contraction involontaire.
    public static readonly (uint X, uint Y, uint Z, uint Fused, uint Separate)[] Fp32 =
    [
        (0x3F800400, 0x3F7FF800, 0xBF800000, 0xB2800000, 0x00000000),
        (0x3FC00000, 0x40000000, 0xC0400000, 0x00000000, 0x00000000),
        (0x7F7FFFFF, 0x40000000, 0xFF7FFFFF, 0x7F7FFFFF, 0x7F800000),
        (0x3EAAAAAB, 0x40400000, 0xBF800000, 0x33000000, 0x00000000),
    ];
}
