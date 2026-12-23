// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Buffers.Binary;

namespace Saumon.Workers;

/// Motifs écrits dans le fichier temporaire. Chaque mot dépend de la graine et de sa position globale dans le fichier :
/// une donnée lue au mauvais endroit, décalée ou substituée ne peut pas passer pour correcte.
/// v1 : motif historique des versions 0.1.0 à 0.1.3, gardé à l'identique. v2 : v1 plus un repère par page de 4 Kio, qui dit d'où vient la page lue.
public static class DiskPattern
{
    public const string V1 = "v1", V2 = "v2";
    public const int Page = 4096;
    const ulong Golden = 0x9E3779B97F4A7C15, Mark = 0x53414D4F4E5F5632; // « SAMON_V2 »

    /// Graine des vecteurs de référence (même valeur que le cahier de recette).
    public const ulong TestSeed = 0x5EED5EED5EED5EED;

    /// Mot v1 d'indice global i (mot de 64 bits depuis le début du fichier). Calcul non signé modulo 2⁶⁴.
    public static ulong Word(ulong seed, ulong i)
    {
        ulong v = seed + i * Golden;
        v = (v ^ (v >> 30)) * 0xBF58476D1CE4E5B9;
        return v ^ (v >> 27);
    }

    /// Repère v2 de la page n : premier mot de chaque page de 4 Kio. Il dépend de la graine, et se décode en numéro de page.
    public static ulong Marker(ulong seed, ulong page) => Mark ^ Word(seed ^ Golden, 0) ^ page;
    public static long DecodeMarker(ulong seed, ulong word) => (long)(word ^ Mark ^ Word(seed ^ Golden, 0)) is var p && p >= 0 && p < 1L << 40 ? p : -1;

    /// Valeur attendue du mot d'indice global i.
    public static ulong Expected(string pattern, ulong seed, ulong i) =>
        pattern == V2 && i % (Page / 8) == 0 ? Marker(seed, i / (Page / 8)) : Word(seed, i);

    /// Remplit buf avec les données attendues à partir de l'octet offset du fichier (offset et longueur multiples de 8).
    public static void Fill(Span<byte> buf, string pattern, ulong seed, long offset)
    {
        if (offset % 8 != 0 || buf.Length % 8 != 0) throw new ArgumentException("Motif : position ou longueur non alignée sur 8 octets.");
        ulong first = (ulong)offset / 8;
        for (int k = 0; k <= buf.Length - 8; k += 8) BinaryPrimitives.WriteUInt64LittleEndian(buf[k..], Word(seed, first + (ulong)k / 8));
        if (pattern != V2) return;
        const ulong words = Page / 8;
        for (ulong i = (first + words - 1) / words * words; i < first + (ulong)buf.Length / 8; i += words)
            BinaryPrimitives.WriteUInt64LittleEndian(buf[(int)((i - first) * 8)..], Marker(seed, i / words));
    }

    /// Vecteurs de référence du motif v1 avec la graine de test, recoupés hors de l'application (Python et C).
    public static readonly (ulong Index, ulong Word)[] Vectors =
    [
        (0, 0x24FD0B1927DBD72F), (1, 0xB464C2BEBFCBA997), (511, 0x4A05D94C585065EA), (512, 0xEBF8A026CB6DD7C4),
        (1_048_575, 0x27B703D4B091148E), (1_048_576, 0x34D2261094E95070), (1_048_673, 0xA1789B6231F656C0),
        (536_870_911, 0xD617C8A7119C8203), (536_870_912, 0x8135B022466C820E), (536_870_913, 0xFEC506419B287567),
    ];

    /// Vérifie le générateur de l'hôte avant de juger une donnée relue : un calcul de référence faux ne doit jamais accuser le disque.
    public static bool SelfCheck() => Vectors.All(v => Word(TestSeed, v.Index) == v.Word)
        && DecodeMarker(TestSeed, Marker(TestSeed, 123_456)) == 123_456;
}
