// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Buffers.Binary;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Saumon.Core;

/// Place d'un appareil PCI Express : segment, bus, périphérique, fonction. Elle désigne un port de la carte mère, pas un composant en panne.
public sealed record PciPlace(int Segment, int Bus, int Device, int Function)
{
    public override string ToString() => $"{Segment}:{Bus:X2}:{Device:X2}.{Function}";
}

/// Champs d'une erreur matérielle Windows (WHEA) réellement fournis. Un champ que le matériel n'a pas déclaré valable reste absent : jamais un zéro présenté comme une mesure.
public sealed record WheaInfo(PciPlace? Pci, string Vendor, string DeviceId, IReadOnlyList<string> Memory, string Binary)
{
    /// Emplacement de barrette déclaré valable par le matériel ; faux dans la plupart des PC grand public.
    public bool ModuleKnown { get; init; }
}

public static class Whea
{
    static readonly Guid MemorySection = new("a5bc1114-6f64-4ede-b863-3e83ed7c83b1"), PcieSection = new("d995e954-bbc1-430f-ad91-b44dcb3c6f35");
    public const string NoBinary = "", BadBinary = "enregistrement binaire incohérent, ignoré", GoodBinary = "enregistrement binaire vérifié";

    static long? Num(RawEvent e, string name)
    {
        if (!e.Named.TryGetValue(name, out var v)) return null;
        v = v.Trim();
        return v.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? long.TryParse(v[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var h) ? h : null
            : long.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
    }

    static PciPlace? Place(long? seg, long? bus, long? dev, long? fn) =>
        bus is >= 0 and <= 255 && dev is >= 0 and <= 31 && fn is >= 0 and <= 7 && (seg ?? 0) is >= 0 and <= 65535 and var s ? new((int)s, (int)bus, (int)dev, (int)fn) : null;

    public static WheaInfo Read(RawEvent e)
    {
        PciPlace? pci = null;
        string ven = "", dev = "", binary = NoBinary;
        var memory = new List<string>();
        bool module = false;
        if (e.Named.Values.Concat(e.Values).Select(v => Regex.Match(v, @"VEN_([0-9A-Fa-f]{4})&DEV_([0-9A-Fa-f]{4})")).FirstOrDefault(m => m.Success) is { } m)
            (ven, dev) = (m.Groups[1].Value.ToUpperInvariant(), m.Groups[2].Value.ToUpperInvariant());
        if (e.Id is 16 or 17) pci = Place(Num(e, "Segment"), Num(e, "Bus"), Num(e, "Device"), Num(e, "Function"));
        // Mémoire : le masque ValidBits dit quels champs ont un sens. Sans lui, aucun n'est repris.
        if (e.Id is 46 or 47 && Num(e, "ValidBits") is { } valid)
            foreach (var (bit, field, label) in ((int, string, string)[])[(3, "Node", "nœud"), (4, "Card", "canal ou carte"), (5, "Module", "module"), (6, "Bank", "banc"), (8, "Row", "ligne"), (9, "Column", "colonne")])
                if ((valid >> bit & 1) != 0 && Num(e, field) is { } n) { memory.Add($"{label} {n}"); module |= field == "Module"; }
        if (e.Named.TryGetValue("RawData", out var raw) && raw.Length > 0)
        {
            binary = BadBinary;
            byte[]? b = null;
            try { b = Convert.FromHexString(raw.Trim()); } catch (FormatException) { }
            if (b != null && Sections(b) is { } sections)
            {
                binary = GoodBinary;
                foreach (var (type, body) in sections)
                    if (type == PcieSection && body.Length >= 40 && (BinaryPrimitives.ReadUInt64LittleEndian(body) >> 3 & 1) != 0)
                    {
                        var place = Place(BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(33)), body[35], body[32], body[31]);
                        // Deux sources en désaccord : aucune place n'est retenue.
                        if (pci != null && place != pci) { pci = null; binary = "champs et enregistrement binaire en désaccord, place non retenue"; } else pci = place;
                        if (ven == "") (ven, dev) = (BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(24)).ToString("X4"), BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(26)).ToString("X4"));
                    }
            }
        }
        return new(pci, ven, dev, memory, binary) { ModuleKnown = module };
    }

    /// Sections d'un enregistrement d'erreur commun de l'UEFI (CPER). Toute longueur est vérifiée ; null si quoi que ce soit ne tient pas.
    static List<(Guid Type, byte[] Body)>? Sections(byte[] b)
    {
        if (b.Length < 128 || b.Length > 1 << 20 || BinaryPrimitives.ReadUInt32LittleEndian(b) != 0x52455043 || BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(6)) != 0xFFFFFFFF) return null;
        int count = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(10));
        if (BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(20)) > b.Length || count is 0 or > 64 || 128 + count * 72 > b.Length) return null;
        var list = new List<(Guid, byte[])>();
        for (int i = 0; i < count; i++)
        {
            var d = b.AsSpan(128 + i * 72, 72);
            uint at = BinaryPrimitives.ReadUInt32LittleEndian(d), len = BinaryPrimitives.ReadUInt32LittleEndian(d[4..]);
            if (at < 128 || (ulong)at + len > (ulong)b.Length) return null;
            list.Add((new Guid(d.Slice(16, 16)), b[(int)at..(int)(at + len)]));
        }
        return list;
    }

    /// Complément de phrase pour une erreur de liaison : appareil et place, si le matériel les a fournis.
    public static string Link(WheaInfo w) => (w.Vendor != "" ? $", périphérique {w.Vendor}:{w.DeviceId}" : "") + (w.Pci is { } p ? $", place {p}" : "");
    public static string MemoryText(WheaInfo w) => w.Memory.Count == 0 ? ". Le matériel n'indique aucun emplacement : aucune barrette n'est désignée"
        : $". Emplacement donné par le matériel : {string.Join(", ", w.Memory)}{(w.ModuleKnown ? " ; la correspondance avec une barrette dépend de la carte mère, à vérifier dans son manuel" : " ; aucune barrette n'est désignée")}";
}
