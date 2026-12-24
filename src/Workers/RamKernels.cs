// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Saumon.Workers;

/// Boucles d'écriture et de comparaison du test mémoire, sans état : les mêmes servent sur la vraie mémoire et sur les petits tampons de la recette.
/// Toute taille est acceptée : les derniers mots, hors des vecteurs entiers, passent par le chemin scalaire.
public static unsafe class RamKernels
{
    /// Écart vu pendant une comparaison, avant toute réécriture. got : valeur réellement chargée ; vanished : le vecteur différait, mais plus aucun mot.
    public delegate void Mismatch(ulong* at, long word, ulong got, ulong want, bool vanished);

    // .NET n'expose pas cette instruction : mfence ; clflush [rcx] ; mfence ; ret.
    static readonly delegate* unmanaged<void*, void> CacheFlush = MakeCacheFlush();

    static delegate* unmanaged<void*, void> MakeCacheFlush()
    {
        ReadOnlySpan<byte> code = [0x0F, 0xAE, 0xF0, 0x0F, 0xAE, 0x39, 0x0F, 0xAE, 0xF0, 0xC3];
        void* p = Native.VirtualAlloc(null, 4096, 0x3000, 0x40);
        if (p != null) code.CopyTo(new Span<byte>(p, 4096));
        return (delegate* unmanaged<void*, void>)p;
    }

    /// Relit un mot depuis la mémoire, ligne de cache vidée si le processeur le permet.
    public static ulong Reread(ulong* p)
    {
        if (CacheFlush != null) CacheFlush(p);
        return Volatile.Read(ref *p);
    }

    public static ulong Value(RamPattern p, ulong i) { ulong v = unchecked(p.Base + i * p.Step); return p.Mix ? v ^ (v >> 29) : v; }

    /// Même valeur par un chemin sans rien de commun avec les boucles : additions décalées, puis brouillage bit par bit.
    /// Une même formule fautive ne peut donc pas se donner raison à l'écriture et à la lecture.
    public static ulong Reference(RamPattern p, ulong i)
    {
        ulong sum = p.Base;
        for (int b = 0; b < 64; b++) if ((i >> b & 1) != 0) sum = unchecked(sum + (p.Step << b));
        if (!p.Mix) return sum;
        ulong r = 0;
        for (int b = 0; b < 64; b++) r |= ((sum >> b & 1) ^ (b + 29 < 64 ? sum >> (b + 29) & 1 : 0)) << b;
        return r;
    }

    static Vector256<ulong> First(RamPattern p, ulong i) => unchecked(Vector256.Create(p.Base + i * p.Step, p.Base + (i + 1) * p.Step, p.Base + (i + 2) * p.Step, p.Base + (i + 3) * p.Step));

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void Fill(ulong* p, long words, RamPattern pat, ulong first, bool scalar = false)
    {
        long i = 0, whole = scalar ? 0 : words & ~3L;
        var v = First(pat, first);
        var inc = Vector256.Create(unchecked(pat.Step * 4));
        // Écriture qui contourne le cache : la relecture vient alors de la mémoire.
        bool nonTemporal = Avx.IsSupported && ((nuint)p & 31) == 0, mix = pat.Mix;
        for (; i < whole; i += 4, v += inc)
        {
            var x = mix ? v ^ (v >>> 29) : v;
            if (nonTemporal) Avx.StoreAlignedNonTemporal(p + i, x); else x.Store(p + i);
        }
        if (Sse.IsSupported) Sse.StoreFence();
        for (; i < words; i++) p[i] = Value(pat, first + (ulong)i);
    }

    /// Compare tout le segment au motif (inversé par flip), et écrit l'inverse de la valeur attendue si write. Rend le nombre de mots faux.
    /// down : du dernier mot au premier.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static long Check(ulong* p, long words, RamPattern pat, ulong first, ulong flip, bool down, bool write, Mismatch report, bool scalar = false)
    {
        long whole = scalar ? 0 : words & ~3L, bad = 0;
        var f = Vector256.Create(flip);
        bool mix = pat.Mix;
        var inc = Vector256.Create(unchecked(pat.Step * 4));
        if (!down)
        {
            var v = First(pat, first);
            for (long i = 0; i < whole; i += 4, v += inc)
            {
                var want = (mix ? v ^ (v >>> 29) : v) ^ f;
                var got = Vector256.Load(p + i);
                if (got != want) bad += Lanes(p + i, i, got, want, report);
                if (write) (~want).Store(p + i);
            }
            for (long i = whole; i < words; i++) bad += One(p, i, Value(pat, first + (ulong)i) ^ flip, write, report);
        }
        else
        {
            for (long i = words - 1; i >= whole; i--) bad += One(p, i, Value(pat, first + (ulong)i) ^ flip, write, report);
            var v = First(pat, unchecked(first + (ulong)whole - 4));
            for (long i = whole - 4; i >= 0; i -= 4, v -= inc)
            {
                var want = (mix ? v ^ (v >>> 29) : v) ^ f;
                var got = Vector256.Load(p + i);
                if (got != want) bad += Lanes(p + i, i, got, want, report);
                if (write) (~want).Store(p + i);
            }
        }
        return bad;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static long Lanes(ulong* at, long word, Vector256<ulong> got, Vector256<ulong> want, Mismatch report)
    {
        long n = 0;
        for (int k = 0; k < 4; k++)
            if (got.GetElement(k) != want.GetElement(k)) { n++; report(at + k, word + k, got.GetElement(k), want.GetElement(k), false); }
        if (n == 0) { report(at, word, 0, want.GetElement(0), true); n = 1; }
        return n;
    }

    static long One(ulong* p, long i, ulong want, bool write, Mismatch report)
    {
        ulong got = Volatile.Read(ref p[i]);
        long bad = 0;
        if (got != want) { report(p + i, i, got, want, false); bad = 1; }
        if (write) p[i] = ~want;
        return bad;
    }

    // ---- Lecture en ordre permuté : ligne de 64 octets par ligne, chacune une seule fois.

    /// Pas premier avec n : i → (i × pas + départ) mod n visite chaque ligne une fois et une seule, quelle que soit la taille.
    public static long Stride(long n)
    {
        if (n < 3) return 1;
        long a = Math.Max(2, (long)(n * 0.6180339887498949));
        while (Gcd(a, n) != 1) a = a + 1 < n ? a + 1 : 1;
        return a;
    }
    static long Gcd(long a, long b) { while (b != 0) (a, b) = (b, a % b); return a; }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static long CheckPermuted(ulong* p, long words, RamPattern pat, ulong first, Mismatch report)
    {
        long lines = words / 8, bad = 0, step = Stride(lines), at = lines == 0 ? 0 : lines / 3;
        for (long k = 0; k < lines; k++)
        {
            long i = at * 8;
            for (int half = 0; half < 8; half += 4)
            {
                var v = First(pat, first + (ulong)(i + half));
                var want = pat.Mix ? v ^ (v >>> 29) : v;
                var got = Vector256.Load(p + i + half);
                if (got != want) bad += Lanes(p + i + half, i + half, got, want, report);
            }
            at += step;
            if (at >= lines) at -= lines;
        }
        for (long i = lines * 8; i < words; i++) bad += One(p, i, Value(pat, first + (ulong)i), false, report);
        return bad;
    }

    // ---- Bits mobiles : le mot i porte le bit (i + tour) mod 64, ou son complément. Le bloc de 64 mots se répète.

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static long Walk(ulong* p, long words, int turn, ulong flip, Action? filled, Mismatch report)
    {
        ulong* tile = stackalloc ulong[64];
        for (int i = 0; i < 64; i++) tile[i] = 1UL << (i + turn & 63) ^ flip;
        long whole = words & ~3L, bad = 0;
        bool nonTemporal = Avx.IsSupported && ((nuint)p & 31) == 0;
        for (long i = 0; i < whole; i += 4) { var x = Vector256.Load(tile + (i & 63)); if (nonTemporal) Avx.StoreAlignedNonTemporal(p + i, x); else x.Store(p + i); }
        for (long i = whole; i < words; i++) p[i] = tile[i & 63];
        if (Sse.IsSupported) Sse.StoreFence();
        filled?.Invoke();
        for (long i = 0; i < whole; i += 4)
        {
            var want = Vector256.Load(tile + (i & 63));
            var got = Vector256.Load(p + i);
            if (got != want) bad += Lanes(p + i, i, got, want, report);
        }
        for (long i = whole; i < words; i++) bad += One(p, i, tile[i & 63], false, report);
        return bad;
    }

    // ---- Déplacements de blocs : la première moitié est copiée par blocs dans la seconde, entre des sentinelles.

    static readonly int[] Lengths = [1, 2, 3, 7, 8, 9, 31, 64, 257, 1024, 4099];
    const ulong Guard = 0xA5A55A5AC3C33C3C;
    public static ulong Sentinel(long i) => Guard ^ unchecked((ulong)i * 0x0001000100010001);

    /// Blocs déplacés : source, destination, longueur. Même suite pour l'écriture et le contrôle ; destinations disjointes, au moins une sentinelle entre deux blocs.
    public static IEnumerable<(long From, long To, long Length)> Blocks(long words)
    {
        long half = words / 2, from = 0, to = half + 1;
        for (int k = 0; ; k++)
        {
            long n = Lengths[k % Lengths.Length];
            if (from + n > half || to + n + 1 > words) yield break;
            yield return (from, to, n);
            from += n;
            to += n + 1 + k % 3;
        }
    }

    /// Remplit la source avec le motif, la destination avec des sentinelles, puis copie : blocs pairs dans l'ordre, puis blocs impairs.
    public static void Move(ulong* p, long words, RamPattern pat, ulong first)
    {
        long half = words / 2;
        Fill(p, half, pat, first);
        for (long i = half; i < words; i++) p[i] = Sentinel(i);
        for (int odd = 0; odd < 2; odd++)
        {
            int k = 0;
            foreach (var (from, to, n) in Blocks(words))
                if ((k++ & 1) == odd) Buffer.MemoryCopy(p + from, p + to, n * 8, n * 8);
        }
    }

    /// Compare la source, chaque bloc déplacé et chaque sentinelle à des valeurs recalculées, jamais à la source elle-même.
    public static long CheckMove(ulong* p, long words, RamPattern pat, ulong first, Mismatch report)
    {
        long half = words / 2, at = half, bad = Check(p, half, pat, first, 0, false, false, report);
        foreach (var (from, to, n) in Blocks(words))
        {
            for (; at < to; at++) bad += One(p, at, Sentinel(at), false, report);
            for (long j = 0; j < n; j++, at++) bad += One(p, at, Value(pat, first + (ulong)(from + j)), false, report);
        }
        for (; at < words; at++) bad += One(p, at, Sentinel(at), false, report);
        return bad;
    }

    /// Ce que dit une valeur fausse trouvée dans la moitié d'arrivée : donnée altérée, bloc mal placé, bloc non écrit ou sentinelle écrasée.
    public static string MoveNature(long words, RamPattern pat, ulong first, long word, ulong got)
    {
        if (word < words / 2) return "donnée altérée";
        bool Known(long around, bool self = false) { for (long d = -64; d <= 64; d++) if ((d != 0 || self) && around + d >= 0 && Value(pat, first + (ulong)(around + d)) == got) return true; return false; }
        foreach (var (from, to, n) in Blocks(words))
            if (word >= to && word < to + n) return got == Sentinel(word) ? "bloc non écrit" : Known(from + word - to) ? "bloc mal placé" : "donnée altérée";
        foreach (var (from, to, n) in Blocks(words))
            if (word >= to - 3 && word < to + n + 4 && (Known(from, true) || Known(from + n, true))) return "sentinelle écrasée";
        return "donnée altérée";
    }

    // ---- Contrôle connu : les boucles face à la référence indépendante, sur un petit tampon.

    /// Vérifie chaque boucle avant tout essai. Rend null si tout concorde, sinon ce qui se contredit. reference : remplacée par la recette pour simuler un hôte fautif.
    public static string? SelfCheck(ulong* p, long words, Func<RamPattern, ulong, ulong>? reference = null)
    {
        reference ??= Reference;
        RamPattern[] patterns = [new("adresse", 0, 8, false), new("aléatoire", 0xD6E8FEB86659FD93, RamPlan.Golden, true), new("signe", 0x7FFFFFFFFFFFFFFD, 1, false), new("damier", 0x5555555555555555, 0, false), new("recul", 5, unchecked((ulong)-3L), true)];
        foreach (var pat in patterns)
            foreach (ulong first in (ulong[])[0, 1, (1UL << 32) - 2, 1UL << 61])
                foreach (bool scalar in (bool[])[false, true])
                {
                    string path = scalar ? "scalaire" : "vectoriel";
                    Fill(p, words, pat, first, scalar);
                    for (long i = 0; i < words; i++) if (p[i] != reference(pat, first + (ulong)i)) return $"écriture {path}, motif {pat.Name}, mot {i}";
                    long seen = 0;
                    void Count(ulong* at, long w, ulong got, ulong want, bool gone) => seen++;
                    // Relectures dans les deux sens, avec inversion : aucun écart ne doit apparaître, et l'inverse doit être en place.
                    if (Check(p, words, pat, first, 0, false, true, Count, scalar) + Check(p, words, pat, first, ulong.MaxValue, true, true, Count, scalar) + seen != 0) return $"relecture {path}, motif {pat.Name}";
                    // Un bit faux au début, à la fin et au milieu doit être vu à sa place exacte.
                    foreach (var (word, bit) in ((long, int)[])[(0, 0), (words - 1, 63), (words / 2, 31)])
                    {
                        p[word] ^= 1UL << bit;
                        long found = -1; ulong xor = 0;
                        long n = Check(p, words, pat, first, 0, bit == 31, false, (at, w, got, want, gone) => { found = w; xor = got ^ want; }, scalar);
                        p[word] ^= 1UL << bit;
                        if (n != 1 || found != word || xor != 1UL << bit) return $"détection {path}, motif {pat.Name}, mot {word}";
                    }
                }
        var mixed = patterns[1];
        Fill(p, words, mixed, 7);
        if (CheckPermuted(p, words, mixed, 7, (_, _, _, _, _) => { }) != 0) return "lecture permutée";
        Move(p, words, mixed, 7);
        if (CheckMove(p, words, mixed, 7, (_, _, _, _, _) => { }) != 0) return "déplacement de blocs";
        return null;
    }
}
