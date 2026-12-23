// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Globalization;

namespace Saumon.Core;

/// Niveau d'intervention choisi pour un support. State est le choix par défaut : aucune écriture, aucun fichier d'essai.
public enum DiskLevel { State, File }

/// Profil du test d'intégrité sur fichier temporaire : durée indicative et plafond d'octets envoyés par l'application, par support et par campagne.
public sealed record DiskProfile(string Name, int Seconds, long Cap, int Depth, double Rest)
{
    public static readonly DiskProfile[] All =
    [
        new("Rapide", 60, 2L << 30, 1, 0),
        new("Standard", 180, 8L << 30, 1, 0),
        new("Approfondi", 720, 24L << 30, 1, 20),
        new("Étendu", 1800, 24L << 30, 4, 60),
        new("Long", 3600, 24L << 30, 4, 60),
    ];
    public static DiskProfile For(int seconds) => All.LastOrDefault(p => p.Seconds <= seconds) ?? All[0];
    public static DiskProfile For(Saumon.Core.Depth d) => d switch { Saumon.Core.Depth.Quick => All[0], Saumon.Core.Depth.Standard => All[1], _ => All[2] };
    public string Label => $"{Name} · {Diagnosis.Duration(Seconds)}, au plus {DiskSummary.Size(Cap)} écrits";

    /// Arguments du processus de test, identiques à la ligne de commande.
    public string Args(string root, long budget) =>
        FormattableString.Invariant($"path={root} sizegb={Cap / (double)(1L << 30):0.###} maxgb={budget / (double)(1L << 30):0.###}") + (Depth > 1 ? $" depth={Depth}" : "") + (Rest > 0 ? FormattableString.Invariant($" rest={Rest:0}") : "");
}

/// Garde-fous avant toute écriture de test sur un support.
public static class DiskSafety
{
    /// Raison de refuser les écritures de test sur ce support, ou null. Une information absente n'est jamais une panne : elle est « inconnue ».
    /// last : dernier relevé de santé connu du même support (même identité), pour voir une hausse des erreurs d'intégrité.
    public static string? WriteBlock(DiskInfo d, Native.NvmeHealth? now, Native.NvmeHealth? last)
    {
        if (!d.Testable) return d.Untestable;
        if (now is { } n)
        {
            if (n.ReadOnly) return "le disque s'est déclaré en lecture seule : sauvegardez vos données, n'écrivez plus dessus";
            if (n.CriticalWarning != 0) return $"le disque signale une alerte critique ({string.Join(", ", n.Warnings)}) : sauvegardez d'abord vos données";
            if (n.MediaErrors is { } m && last?.MediaErrors is { } before && m > before) return $"nouvelles erreurs d'intégrité depuis le dernier relevé ({before} → {m}) : sauvegardez d'abord vos données";
            if (n.SparePct is { } sp && n.SpareThreshold is { } th && sp < th) return "réserve de secours épuisée : sauvegardez d'abord vos données";
        }
        if (d.Health == 2) return "Windows déclare ce disque en mauvaise santé : sauvegardez d'abord vos données";
        return null;
    }

    /// Ce que l'utilisateur doit savoir avant de lancer une écriture de test : affiché, jamais implicite.
    public static string Announce(DiskInfo d, DiskProfile p, long free)
    {
        long reserve = (5L << 30) + (d.Letters.Contains(char.ToUpperInvariant(Environment.SystemDirectory[0])) ? 10L << 30 : 0);
        long cap = Math.Min(p.Cap, Math.Max(0, (free - reserve) / 2));
        return $"{d.Title} : fichier temporaire neuf sur {d.TestPath}, {Diagnosis.Duration(p.Seconds)}, au plus {DiskSummary.Size(cap)} écrits par l'application, "
            + $"au moins {DiskSummary.Size(Math.Max(0, free - cap))} laissés libres. Vos fichiers ne sont ni lus ni modifiés.";
    }
}
