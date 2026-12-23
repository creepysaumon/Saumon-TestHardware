// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

namespace Saumon.Core;

/// Textes du parcours carte mère, partagés par la fenêtre, le rapport HTML et --report.
public static class BoardText
{
    public static IEnumerable<string> Lines(BoardSummary b)
    {
        yield return $"Constat : {b.Verdict}.";
        if (b.Preparation != "") yield return $"Préparation du fichier temporaire, avant les phases et hors de leur durée : {b.Preparation}, {Diagnosis.Duration(Math.Round(b.PreparationSeconds))}.";
        foreach (var p in b.Paths) yield return $"{p.Name} : {p.State}" + (p.Detail != "" ? $" ({p.Detail})" : "") + ".";
        foreach (var ph in b.Phases)
        {
            yield return $"Phase « {ph.Name} » : {ph.State}" + (ph.Actual > 0 ? $", {Diagnosis.Duration((int)Math.Round(ph.Actual))} sur {Diagnosis.Duration(ph.Planned)}" : "")
                + (ph.Actual > 0 && b.StartAt is { } at ? $", de {at.AddSeconds(ph.From):HH:mm:ss} à {at.AddSeconds(ph.From + ph.Actual):HH:mm:ss}" : "")
                + (ph.Paths.Length > 1 && ph.Actual > 0 ? ph.Key == "final" ? $", un chemin après l'autre, {Diagnosis.Duration((int)ph.Overlap)} de travail réel" : $", chemins réellement actifs ensemble {Diagnosis.Duration((int)ph.Overlap)}" : "")
                + (ph.DiskRate is { } rate ? $", relectures du SSD à {rate:0} Mo/s" : "") + (ph.GpuRate is { } link ? $", échanges avec la carte graphique à {link:0} Mo/s" : "")
                + (ph.Detail != "" ? $" ; {ph.Detail}" : "") + ".";
            foreach (var w in ph.Work)
                yield return $"Travail fait, {w.Path} : {w.Done}" + (w.Seconds > 0 ? $", en {Diagnosis.Duration((int)Math.Round(w.Seconds))}" + (b.StartAt is { } t ? $" à partir de {t.AddSeconds(w.From):HH:mm:ss}" : "") : "") + ".";
        }
        foreach (var l in b.Links) yield return $"Liaison {l.Text}.";
        foreach (var l in b.Lost) yield return $"À vérifier : {l}.";
        foreach (var h in b.Hypotheses) yield return $"Hypothèse à vérifier : {h}";
        foreach (var t in b.Topology) yield return $"Inventaire : {t}.";
        foreach (var l in b.Limits) yield return $"Limite : {l}.";
        if (b.Simulated) yield return "Validation simulée : aucun matériel n'a été sollicité.";
    }
}
