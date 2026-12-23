// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

namespace Saumon.Core;

/// Liaison PCI Express relevée avant et pendant la charge, avec la capacité de chaque extrémité. Champs absents : non fournis par Windows.
public sealed record BoardLink(string Name, string Before, string Load, string DeviceMax, string PortMax, bool Reduced)
{
    public string Text => $"{Name} : {Before} au repos, {Load} pendant la charge ; capacité de l'appareil {DeviceMax}, du port {PortMax}"
        + (Reduced ? " ; sous charge, la liaison reste en dessous de ce que ses deux extrémités permettent : emplacement, réglage du BIOS ou contact à vérifier, ce n'est pas une panne prouvée" : "");
}

/// Observation passive de l'arbre Plug and Play pendant le parcours : vitesse des liaisons sous charge, périphériques disparus ou passés en erreur.
/// Lecture seule. Un relevé vide (arbre illisible) ne permet aucune conclusion et n'est pas interprété comme une disparition.
public sealed class BoardWatch(IReadOnlyList<DevNode> before)
{
    static readonly string[] Classes = ["USB", "Net", "MEDIA", "Display", "SCSIAdapter", "HDC", "DiskDrive"], Buses = [@"PCI\", @"USB\", @"HDAUDIO\", @"SCSI\"];
    readonly Dictionary<string, DevNode> _before = Index(before);
    readonly Dictionary<string, (int Speed, int Width)> _load = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, bool> _gone = new(StringComparer.OrdinalIgnoreCase); // identifiant → revenu depuis
    readonly Dictionary<string, int> _broken = new(StringComparer.OrdinalIgnoreCase);

    static Dictionary<string, DevNode> Index(IReadOnlyList<DevNode> nodes) => nodes.GroupBy(n => n.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
    static bool Followed(DevNode n) => Classes.Contains(n.Class, StringComparer.OrdinalIgnoreCase) && Buses.Any(b => n.Id.StartsWith(b, StringComparison.OrdinalIgnoreCase));
    static DevNode? Port(Dictionary<string, DevNode> byId, DevNode n) => n.Parent is { } p && byId.GetValueOrDefault(p) is { IsPciBridge: true } port ? port : null;

    /// load : relevé pris pendant une phase où cette liaison travaille.
    public void See(IReadOnlyList<DevNode> now, bool load)
    {
        if (now.Count == 0 || _before.Count == 0) return;
        var byId = Index(now);
        foreach (var n in _before.Values.Where(Followed))
        {
            if (!byId.TryGetValue(n.Id, out var cur)) { _gone[n.Id] = false; continue; }
            if (_gone.ContainsKey(n.Id)) _gone[n.Id] = true;
            if (cur.Problem != 0 && n.Problem == 0) _broken[n.Id] = cur.Problem;
            if (load && (cur.Speed ?? Port(byId, cur)?.Speed) is { } s && (cur.Width ?? Port(byId, cur)?.Width) is { } w)
                _load[n.Id] = _load.TryGetValue(n.Id, out var old) && (old.Speed, old.Width).CompareTo((s, w)) >= 0 ? old : (s, w);
        }
    }

    static string Gen(int? s, int? w) => s is { } a && w is { } b ? DevNode.Describe(a, b) : "non fournie par Windows";

    /// Carte graphique et contrôleurs de stockage : les liaisons que le parcours sollicite.
    public List<BoardLink> Links()
    {
        var list = new List<BoardLink>();
        foreach (var n in _before.Values.Where(n => n.Class is "Display" or "SCSIAdapter" or "HDC" && n.Id.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase)))
        {
            var port = Port(_before, n);
            if (n.Speed == null && n.MaxSpeed == null && port?.Speed == null) continue;
            (int, int)? load = _load.TryGetValue(n.Id, out var l) ? l : null;
            int? speed = Least(n.MaxSpeed, port?.MaxSpeed), width = Least(n.MaxWidth, port?.MaxWidth);
            // Réduite : seulement si les deux extrémités sont connues et que la charge n'a pas suffi à atteindre leur capacité commune.
            bool reduced = load is { } x && n.MaxSpeed != null && port?.MaxSpeed != null && (x.Item1 < speed || x.Item2 < width);
            // Plusieurs contrôleurs portent souvent le même nom : le disque servi, ou à défaut le port, les distingue.
            var served = _before.Values.Where(d => d.Class == "DiskDrive" && string.Equals(d.Parent, n.Id, StringComparison.OrdinalIgnoreCase)).Select(d => d.Name).ToList();
            string name = served.Count > 0 ? $"{n.Name} ({string.Join(", ", served)})" : port != null ? $"{n.Name} (derrière « {port.Name} »)" : n.Name;
            list.Add(new(name, Gen(n.Speed ?? port?.Speed, n.Width ?? port?.Width), load is { } y ? Gen(y.Item1, y.Item2) : "non relevée", Gen(n.MaxSpeed, n.MaxWidth), Gen(port?.MaxSpeed, port?.MaxWidth), reduced));
        }
        return list;
        static int? Least(int? a, int? b) => a is { } x && b is { } y ? Math.Min(x, y) : a ?? b;
    }

    /// Périphériques disparus ou passés en erreur pendant le parcours.
    public List<string> Lost() =>
    [
        .. _gone.Select(g => $"{_before[g.Key].Name} ({Topology.Role(_before[g.Key])}) a disparu pendant le parcours" + (g.Value ? ", puis est revenu" : "") + " ; sans débranchement de votre part, vérifiez son branchement, son port ou son pilote"),
        .. _broken.Select(b => $"{_before[b.Key].Name} ({Topology.Role(_before[b.Key])}) : Windows signale un problème apparu pendant le parcours (code {b.Value})"),
    ];
}
