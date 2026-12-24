// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

namespace Saumon.Core;

public sealed record BoardPhase(string Key, string Name, int Seconds, string[] Paths, string Excluded = "");

/// Table des phases du parcours carte mère. Totaux : 120, 480, 1 800 et 3 600 s. Une phase dont un chemin manque est exclue, avec sa raison.
public static class BoardPlan
{
    public static readonly int[] Durations = [120, 480, 1800, 3600];
    static readonly (string Key, string Name, string[] Paths, int[] S)[] Table =
    [
        ("idle", "Repos initial", [], [10, 30, 90, 180]),
        ("cpu", "Processeur et mémoire", ["cpu", "ram"], [20, 75, 300, 600]),
        ("gpu", "Carte graphique : transferts et calcul", ["gpu"], [20, 75, 300, 600]),
        ("ssd", "Relectures du SSD", ["disk"], [20, 75, 300, 600]),
        ("gpu+ssd", "Carte graphique et SSD ensemble", ["gpu", "disk"], [25, 120, 450, 900]),
        ("alt", "Alternances", ["gpu", "disk"], [15, 75, 270, 540]),
        ("final", "Contrôle final, chaque chemin séparément", ["disk", "cpu", "gpu"], [10, 30, 90, 180]),
    ];

    /// gpu / disk : raison de l'absence du chemin, ou null s'il est disponible.
    public static List<BoardPhase> Build(int total, string? gpu, string? disk)
    {
        int col = Array.IndexOf(Durations, total);
        if (col < 0) throw new ArgumentException($"Durée du parcours carte mère refusée : {total} s (120, 480, 1 800 ou 3 600)");
        var list = new List<BoardPhase>();
        foreach (var (key, name, paths, s) in Table)
        {
            if (key == "final")
            {
                // Chaque chemin sollicité est repris seul, l'un après l'autre : mêmes données du SSD qu'au début, pour comparer.
                list.Add(new(key, name, s[col], paths.Where(p => (p == "gpu" ? gpu : p == "disk" ? disk : null) == null).ToArray()));
                continue;
            }
            var missing = paths.Select(p => p == "gpu" ? gpu : p == "disk" ? disk : null).Where(r => r != null).ToList();
            if (key == "alt")
            {
                // Alternances entre les chemins disponibles ; avec un seul, alternance entre ce chemin et le processeur.
                var avail = paths.Where(p => (p == "gpu" ? gpu : disk) == null).ToArray();
                list.Add(avail.Length == 0 ? new(key, name, s[col], ["cpu"]) : new(key, name, s[col], avail.Length == 1 ? [avail[0], "cpu"] : avail));
                continue;
            }
            list.Add(new(key, name, s[col], paths, string.Join(" ; ", missing)));
        }
        return list;
    }

    /// Part de chaque chemin dans le contrôle final. La carte graphique a la plus grande : elle doit d'abord préparer ses programmes.
    public static double[] FinalEnds(IReadOnlyList<string> paths, double seconds)
    {
        var w = paths.Select(p => p switch { "disk" => 3.0, "cpu" => 2, _ => 5 }).ToArray();
        double total = w.Sum(), acc = 0;
        return w.Select(x => (acc += x) / total * seconds).ToArray();
    }

    /// Processus de charge d'un chemin : charges modérées, bornées par la durée de la phase.
    public static (string Kind, string Args)[] Workers(string path, string cpuCores, string? gpuDevice) => path switch
    {
        "cpu" => [("cpu", $"mode=all cores={cpuCores}")],
        "ram" => [("ram", "mode=board maxgb=2")],
        // Transferts vérifiés entre l'ordinateur et la carte, alternés avec du calcul : le calcul seul ne solliciterait pas la liaison.
        "gpu" => [("gpu", "mode=link" + (gpuDevice != null ? $" device={gpuDevice}" : ""))],
        _ => [],
    };
}
