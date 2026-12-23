// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

namespace Saumon.Core;

/// Textes du parcours carte mère, partagés par la fenêtre, le rapport HTML et --report.
public static class BoardText
{
    public static IEnumerable<string> Lines(BoardSummary b)
    {
        yield return $"Constat : {b.Verdict}.";
        foreach (var p in b.Paths) yield return $"{p.Name} : {p.State}" + (p.Detail != "" ? $" ({p.Detail})" : "") + ".";
        foreach (var ph in b.Phases)
            yield return $"Phase « {ph.Name} » : {ph.State}" + (ph.Actual > 0 ? $", {Diagnosis.Duration((int)Math.Round(ph.Actual))} sur {Diagnosis.Duration(ph.Planned)}" : "")
                + (ph.Paths.Length > 1 && ph.Actual > 0 ? $", chemins réellement actifs ensemble {Diagnosis.Duration((int)ph.Overlap)}" : "")
                + (ph.DiskRate is { } rate ? $", relectures du SSD à {rate:0} Mo/s" : "") + (ph.Detail != "" ? $" ; {ph.Detail}" : "") + ".";
        foreach (var h in b.Hypotheses) yield return $"Hypothèse à vérifier : {h}";
        foreach (var t in b.Topology) yield return $"Inventaire : {t}.";
        foreach (var l in b.Limits) yield return $"Limite : {l}.";
        if (b.Simulated) yield return "Validation simulée : aucun matériel n'a été sollicité.";
    }
}
