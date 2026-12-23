// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Windows.Controls;
using Saumon.Core;

namespace Saumon;

/// Non-régression du conseil « test approfondi (12 min) » : il annonçait 12 minutes et lançait une consultation de 5 s, sans rien vérifier.
/// Ce fichier n'emploie que ce qui existait déjà : il se compile avec la version d'avant, sur laquelle il échoue.
public static partial class WindowSelfTest
{
    /// Deux disques du même modèle ; Windows a relevé une erreur sur le second seulement.
    static DiskSelfTest.SimDisk[] Twins(string run) =>
    [
        new(1, "J1" + run, 'T') { Info = new(1, "SSD jumeau", "", 1L << 40, "T", @"T:\", 0, 0, null, "J1" + run) { Bus = 17, Media = "SSD" }, Id = new(1, "SSD jumeau", "", 17, "J1" + run) },
        new(2, "J2" + run, 'U') { Info = new(2, "SSD jumeau", "", 1L << 40, "U", @"U:\", 1, 0, null, "J2" + run) { Bus = 17, Media = "SSD" }, Id = new(2, "SSD jumeau", "", 17, "J2" + run) },
    ];

    static EventHistory Trouble(List<DiskInfo> disks) => EventHistory.Classify([new(DateTime.Now.AddDays(-1), "disk", 51, 3, [@"\Device\Harddisk2\DR2"], [])], disks);

    static string Label(Button b) => b.Content is TextBlock t ? t.Text : b.Content as string ?? "";
    static List<Button> Buttons(System.Windows.DependencyObject root)
    {
        var all = new List<Button>();
        foreach (var o in System.Windows.LogicalTreeHelper.GetChildren(root).OfType<System.Windows.DependencyObject>())
        {
            if (o is Button b) all.Add(b);
            all.AddRange(Buttons(o));
        }
        return all;
    }

    static void Shortcut(Action<string, bool> C, Func<string> data)
    {
        string dir = data(), run = Guid.NewGuid().ToString("N")[..6];
        var host = new Host(dir, _ => Short(), Twins(run)) { Log = Trouble };
        var w = Open(host, _ => Answer.Yes);
        w.HistoryTab.IsSelected = true;
        var tip = Buttons(w.PastCards).First(b => Label(b).Contains("12 min"));
        Click(tip);
        if (w.FindName("PrepStart") is Button go) Click(go); // la version corrigée montre d'abord la cible
        Until(() => Store.LoadResults().Count > 0 && Idle(w), 40);
        var r = Store.LoadResults();
        C($"conseil « {Label(tip)} » : lance bien 12 minutes de test sur fichier, sur le disque signalé et lui seul",
            host.Launched.Count == 1 && host.Launched[0].Args.Contains("seconds=720") && host.Launched[0].Args.Contains(@"path=U:\") && r.Count == 1 && r[0].Disk != null && r[0].Status != TestStatus.Inventory);
        Close(w);
    }
}
