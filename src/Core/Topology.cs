// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Saumon.Core;

/// Nœud de l'arbre Plug and Play : identifiant, parent, classe, nom, chemin d'emplacement et liaison PCI Express (génération et largeur, négociées et maximales).
public sealed record DevNode(string Id, string? Parent, string Class, string Name, string Location = "", int? Speed = null, int? Width = null, int? MaxSpeed = null, int? MaxWidth = null)
{
    public bool IsRootComplex => Id.StartsWith(@"ACPI\PNP0A08", StringComparison.OrdinalIgnoreCase) || Id.StartsWith(@"ACPI\PNP0A03", StringComparison.OrdinalIgnoreCase);
    public bool IsPciBridge => Id.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase) && Class.Equals("System", StringComparison.OrdinalIgnoreCase);
    public string Link => Speed is { } s && Width is { } w
        ? $"PCIe {Gen(s)} x{w}" + (MaxSpeed is { } ms && MaxWidth is { } mw ? $" (maximum {Gen(ms)} x{mw})" : "") : "liaison non renseignée";
    public bool Reduced => Speed < MaxSpeed || Width < MaxWidth;
    static string Gen(int code) => code is >= 1 and <= 6 ? $"Gen{code}" : $"code {code}";
    public static string Describe(int speed, int width) => $"PCIe {Gen(speed)} x{width}";
    /// Bus et adresse PCI (périphérique × 65 536 + fonction) ; première installation sur ce Windows, en temps universel. Null : non fourni.
    public int? Bus { get; init; }
    public int? Address { get; init; }
    public DateTime? Installed { get; init; }
    /// Code de problème donné par Windows (0 : aucun ; 22 : désactivé par l'utilisateur).
    public int Problem { get; init; }
}

/// Lecture passive de la topologie. Une parenté lointaine ne prouve aucune dépendance ; aucun numéro d'emplacement M.2 n'est inventé.
public static class Topology
{
    static readonly string[] Watched = ["Display", "SCSIAdapter", "HDC", "USB", "Net", "MEDIA"];

    public static string Role(DevNode n) => n.Class switch
    {
        "Display" => "carte graphique",
        "SCSIAdapter" or "HDC" => "contrôleur de stockage",
        "DiskDrive" => "disque",
        "USB" => n.Id.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase) ? "contrôleur USB" : "périphérique USB",
        "Net" => "réseau",
        "MEDIA" => "audio",
        _ => n.Class,
    };

    static List<DevNode> Chain(Dictionary<string, DevNode> byId, DevNode n)
    {
        var list = new List<DevNode>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var cur = n.Parent is { } p ? byId.GetValueOrDefault(p) : null; cur != null && seen.Add(cur.Id); cur = cur.Parent is { } q ? byId.GetValueOrDefault(q) : null)
            list.Add(cur);
        return list;
    }

    /// Nom suivi du port qui le relie : deux contrôleurs de même nom restent distincts.
    static string Label(Dictionary<string, DevNode> byId, DevNode n) => Chain(byId, n).FirstOrDefault(a => a.IsPciBridge) is { } p ? $"{n.Name} (derrière « {p.Name} »)" : n.Name;

    /// Lignes de l'inventaire passif. Les contrôleurs USB, réseau et audio sont seulement observés.
    public static List<string> Describe(IReadOnlyList<DevNode> nodes, IEnumerable<DiskInfo> disks)
    {
        var byId = nodes.GroupBy(n => n.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var lines = new List<string>();
        // Contrôleurs physiques seulement (bus PCI) : les adaptateurs virtuels (VPN, audio logiciel) ne sont pas des liaisons de la carte mère.
        var relevant = nodes.Where(n => n.Id.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase) && Watched.Contains(n.Class, StringComparer.OrdinalIgnoreCase) && (n.Class != "USB" || n.Name.Contains("Host Controller", StringComparison.OrdinalIgnoreCase) || n.Name.Contains("xHCI", StringComparison.OrdinalIgnoreCase) || n.Name.Contains("contrôleur hôte", StringComparison.OrdinalIgnoreCase))).ToList();
        foreach (var n in relevant)
        {
            var port = Chain(byId, n).FirstOrDefault(a => a.IsPciBridge);
            string link = n.Speed != null ? n.Link : port?.Speed != null ? $"{port.Link} (lue sur le port)" : "liaison non renseignée";
            bool reduced = n.Reduced || n.Speed == null && port?.Reduced == true;
            lines.Add($"{n.Name} ({Role(n)}) : {link}" + (reduced ? " ; liaison négociée en dessous du maximum, ce qui n'est pas une panne (économie d'énergie, emplacement ou carte)" : "")
                + (port != null ? $", derrière « {port.Name} »" : "") + (n.Class is "USB" or "Net" or "MEDIA" ? " ; observé passivement, non exercé" : ""));
        }
        // Périphériques USB, réseau et audio déjà en erreur avant toute charge : signalés, jamais corrigés. Un périphérique désactivé volontairement n'est pas un défaut.
        foreach (var n in nodes.Where(n => n.Problem is not (0 or 22) && n.Class is "USB" or "Net" or "MEDIA" or "Display" or "SCSIAdapter" or "HDC"))
            lines.Add($"{n.Name} ({Role(n)}) : Windows signale déjà un problème (code {n.Problem}), avant toute charge");
        foreach (var d in disks)
        {
            var node = d.Pnp == "" ? null : byId.GetValueOrDefault(d.Pnp);
            var ctrl = node == null ? null : Chain(byId, node).FirstOrDefault(a => a.Class is "SCSIAdapter" or "HDC");
            lines.Add(ctrl != null ? $"Disque {d.Title} : {Label(byId, ctrl)}" : $"Disque {d.Title} : contrôleur non identifié (le numéro de port SCSI ne désigne pas un SSD)");
        }
        // Chemins communs entre la carte graphique et chaque contrôleur de stockage.
        foreach (var g in relevant.Where(n => n.Class == "Display"))
            foreach (var c in relevant.Where(n => n.Class is "SCSIAdapter" or "HDC"))
                lines.Add(Shared(byId, g, c));
        return lines;
    }

    /// Ancêtre commun : un pont PCI proche est un chemin commun identifié ; la racine seule ne prouve rien.
    public static string Shared(Dictionary<string, DevNode> byId, DevNode a, DevNode b)
    {
        var up = Chain(byId, b).Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var common = Chain(byId, a).FirstOrDefault(x => up.Contains(x.Id));
        return common is { IsPciBridge: true }
            ? $"{a.Name} et {Label(byId, b)} passent par le même pont « {common.Name} » : chemin commun identifié, à exercer ensemble"
            : $"Liaison entre {a.Name} et {Label(byId, b)} non identifiée" + (common != null ? $" (ancêtre commun lointain : {common.Name}, ce qui ne prouve aucune dépendance)" : "");
    }

    /// Disques NVMe directs servis par le même contrôleur (plusieurs espaces de noms d'un seul SSD) : clé de chaque disque suivant → titre du premier.
    /// Un contrôleur RAID ou SATA, qui dessert des disques distincts, n'est pas concerné.
    public static Dictionary<string, string> SharedControllers(IReadOnlyList<DevNode> nodes, IEnumerable<DiskInfo> disks)
    {
        var byId = nodes.GroupBy(n => n.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var map = new Dictionary<string, string>();
        foreach (var g in disks.Where(d => d.Bus == 17 && d.Pnp != "").Select(d => (Disk: d, Controller: byId.GetValueOrDefault(d.Pnp) is { } n ? Chain(byId, n).FirstOrDefault(a => a.Class is "SCSIAdapter" or "HDC")?.Id : null))
                     .Where(x => x.Controller != null).GroupBy(x => x.Controller, StringComparer.OrdinalIgnoreCase))
            foreach (var x in g.OrderBy(x => x.Disk.Number).Skip(1)) map[x.Disk.Key] = g.MinBy(y => y.Disk.Number).Disk.Title;
        return map;
    }

    /// Repère haché de l'emplacement physique d'un disque (chemin de connexion donné par Windows), pour comparer plusieurs essais. Vide : inconnu.
    public static string PathTag(IReadOnlyList<DevNode> nodes, DiskInfo disk)
    {
        var byId = nodes.GroupBy(n => n.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        if (disk.Bus is 7 or 8 or 16 || disk.Pnp == "" || byId.GetValueOrDefault(disk.Pnp) is not { } n) return ""; // pont USB, RAID : l'emplacement réel est masqué
        string where = n.Location != "" ? n.Location : Chain(byId, n).FirstOrDefault(a => a.Location != "")?.Location ?? "";
        return where == "" ? "" : GpuDevice.Digest("e", where);
    }

    /// Erreur PCI Express désignant un périphérique (VEN:DEV) : candidats derrière le même port. Aucune propagation aux autres appareils.
    /// place : bus, périphérique et fonction donnés par le matériel. Ils départagent deux appareils identiques.
    public static List<string> Candidates(IReadOnlyList<DevNode> nodes, string ven, string dev, (int Bus, int Device, int Function)? place = null)
    {
        var byId = nodes.GroupBy(n => n.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var hit = place is { } p0 ? nodes.FirstOrDefault(n => n.Bus == p0.Bus && n.Address == (p0.Device << 16 | p0.Function)) : null;
        hit ??= nodes.FirstOrDefault(n => Regex.IsMatch(n.Id, $@"VEN_{ven}&DEV_{dev}", RegexOptions.IgnoreCase) && !n.IsPciBridge)
            ?? nodes.FirstOrDefault(n => Regex.IsMatch(n.Id, $@"VEN_{ven}&DEV_{dev}", RegexOptions.IgnoreCase));
        if (hit == null) return [];
        var port = hit.IsPciBridge ? hit : Chain(byId, hit).FirstOrDefault(a => a.IsPciBridge);
        var list = new List<string> { hit.IsPciBridge ? $"port « {hit.Name} »" : $"{hit.Name} ({Role(hit)})" };
        if (port != null && port != hit) list.Add($"son port « {port.Name} »");
        // Autres appareils sous ce même port : candidats possibles, jamais accusés.
        if (port != null)
            list.AddRange(nodes.Where(n => n != hit && Watched.Contains(n.Class, StringComparer.OrdinalIgnoreCase) && Chain(byId, n).FirstOrDefault(a => a.IsPciBridge)?.Id == port.Id).Select(n => $"{n.Name} (même port)"));
        return list;
    }

    // Lecture de l'arbre par CfgMgr32, sans droit particulier ni modification.
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Locate_DevNodeW(out uint devInst, string? id, uint flags);
    [DllImport("cfgmgr32.dll")] static extern int CM_Get_Child(out uint child, uint devInst, uint flags);
    [DllImport("cfgmgr32.dll")] static extern int CM_Get_DevNode_Status(out uint status, out uint problem, uint devInst, uint flags);
    [DllImport("cfgmgr32.dll")] static extern int CM_Get_Sibling(out uint sibling, uint devInst, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_IDW(uint devInst, char[] buffer, int len, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_DevNode_PropertyW(uint devInst, ref DevPropKey key, out uint type, byte[]? buffer, ref uint size, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    struct DevPropKey(Guid g, uint pid) { public Guid Fmtid = g; public uint Pid = pid; }
    static readonly Guid Dev = new("a45c254e-df1c-4efd-8020-67d146a850e0"), Pci = new("3ab22e31-8264-4b4e-9af5-a8d2d8e33e62"), Set = new("83da6326-97a6-4088-9453-a1923f573b29");

    static byte[]? Prop(uint dn, Guid g, uint pid)
    {
        var k = new DevPropKey(g, pid);
        uint size = 0;
        CM_Get_DevNode_PropertyW(dn, ref k, out _, null, ref size, 0);
        if (size == 0 || size > 65536) return null;
        var buf = new byte[size];
        return CM_Get_DevNode_PropertyW(dn, ref k, out _, buf, ref size, 0) == 0 ? buf : null;
    }
    static string Str(byte[]? b) => b == null ? "" : System.Text.Encoding.Unicode.GetString(b).Split('\0')[0];
    static int? U32(byte[]? b) => b is { Length: >= 4 } ? BitConverter.ToInt32(b, 0) : null;

    static DateTime? Date(byte[]? b)
    {
        if (b is not { Length: >= 8 }) return null;
        long t = BitConverter.ToInt64(b, 0);
        return t > 0 && t < DateTime.MaxValue.ToFileTimeUtc() ? DateTime.FromFileTimeUtc(t) : null;
    }

    /// Arbre complet, borné à 5 000 nœuds. En cas d'échec : liste vide, jamais d'exception.
    public static List<DevNode> Read()
    {
        var list = new List<DevNode>();
        try
        {
            if (CM_Locate_DevNodeW(out uint root, null, 0) != 0) return list;
            var stack = new Stack<(uint Node, string? Parent)>();
            stack.Push((root, null));
            var id = new char[512];
            while (stack.Count > 0 && list.Count < 5000)
            {
                var (dn, parent) = stack.Pop();
                if (CM_Get_Device_IDW(dn, id, id.Length, 0) != 0) continue;
                string me = new string(id).Split('\0')[0];
                string name = Str(Prop(dn, Dev, 14)) is { Length: > 0 } f ? f : Str(Prop(dn, Dev, 2));
                list.Add(new DevNode(me, parent, Str(Prop(dn, Dev, 9)), name, Str(Prop(dn, Dev, 37)),
                    U32(Prop(dn, Pci, 9)), U32(Prop(dn, Pci, 10)), U32(Prop(dn, Pci, 11)), U32(Prop(dn, Pci, 12)))
                    { Bus = U32(Prop(dn, Dev, 23)), Address = U32(Prop(dn, Dev, 30)), Installed = Date(Prop(dn, Set, 101)), Problem = CM_Get_DevNode_Status(out uint status, out uint problem, dn, 0) == 0 && (status & 0x400) != 0 ? (int)problem : 0 });
                if (CM_Get_Child(out uint child, dn, 0) != 0) continue;
                for (uint c = child; ;)
                {
                    stack.Push((c, me));
                    if (CM_Get_Sibling(out uint next, c, 0) != 0) break;
                    c = next;
                }
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
        return list;
    }
}
