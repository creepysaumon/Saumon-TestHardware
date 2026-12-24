// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using Saumon.Core;

namespace Saumon.Workers;

public enum RamStepKind { Invert, Walk, Permute, Move, Retain }

/// Valeur du mot i : Base + i × Step (sur 64 bits, sans contrôle de dépassement), brouillée si Mix.
public readonly record struct RamPattern(string Name, ulong Base, ulong Step, bool Mix);

/// Une étape. Down1 et Down2 : sens des deux relectures. Cross : le lecteur n'est jamais celui qui a écrit. Rest : repos avant relecture, en secondes.
public sealed record RamStep(RamStepKind Kind, RamPattern Pattern, bool Down1 = false, bool Down2 = false, bool Cross = false, double Rest = 0, string Label = "")
{
    public string Name => Label != "" ? Label : Pattern.Name;
    /// Relectures de toute la zone produites par l'étape ; les fenêtres de bits mobiles se comptent à part.
    public int Slots => Kind switch { RamStepKind.Invert or RamStepKind.Retain => 2, RamStepKind.Walk => 0, _ => 1 };
    /// Coût relatif : 1 = un remplissage et deux relectures avec inversion.
    public double Cost => Kind switch { RamStepKind.Permute => 3, RamStepKind.Move => 1.5, RamStepKind.Walk => 0, _ => 1 };
}

/// Ce qu'un essai s'engage à faire, décidé avant le premier travail compté. Une étape manquée est dite, jamais retirée après coup.
public sealed class RamPlan
{
    public const int MinSegments = 4, MaxWorkers = 16;
    public const ulong Golden = 0x9E3779B97F4A7C15;
    /// Un repos court suffit à montrer une perte franche ; il ne remplace pas un essai de plusieurs heures.
    public const double RetentionRest = 60;

    public required string Mode { get; init; }
    public required double Seconds { get; init; }
    public required string Name { get; init; }
    public required IReadOnlyList<RamStep> Mandatory { get; init; }
    /// Part minimale de la mémoire réservée que le profil doit s'engager à vérifier ; 0 : échantillon explicite permis.
    public double MinShare { get; init; }
    /// Essai de durée libre : utile pour vérifier l'outil, sans valeur pour la santé.
    public bool Technical { get; init; }

    public static string ProfileName(double seconds) => seconds switch { 60 => "Rapide", 720 => "Standard", 5400 => "Approfondi", _ => $"Essai technique de {seconds:0.#} s" };

    static RamPattern Random(ulong seed, int k) => new($"aléatoire {k + 1}", unchecked(seed * 0xD6E8FEB86659FD93UL + (ulong)k * 0xA24BAED4963EE407UL), Golden, true);
    static readonly RamPattern Address = new("adresse", 0, 8, false), Zero = new("0 / 1", 0, 0, false), Checker = new("damier 55 / AA", 0x5555555555555555, 0, false), Pairs = new("voisins 33 / CC", 0x3333333333333333, 0, false);

    public static RamPlan Build(string mode, double seconds, ulong seed)
    {
        // Charges partagées : des inversions simples, en boucle. Le travail compte pour ce parcours seulement.
        if (mode != "full")
            return new() { Mode = mode, Seconds = seconds, Name = mode == "load" ? "Charge combinée" : "Parcours carte mère", Technical = true, Mandatory = [new(RamStepKind.Invert, Random(seed, 0)), new(RamStepKind.Invert, Checker, Down2: true)] };
        int level = seconds switch { 60 => 1, 720 => 2, 5400 => 3, < 720 => 1, < 5400 => 2, _ => 3 };
        // Rapide : l'étendue d'abord, avec trois motifs simples.
        var steps = new List<RamStep> { new(RamStepKind.Invert, Address, Down2: level > 1), new(RamStepKind.Invert, Random(seed, 0), Down2: level > 1), new(RamStepKind.Invert, Zero, Down2: level > 1) };
        if (level >= 2)
            steps.AddRange([new(RamStepKind.Invert, Checker, Down1: true), new(RamStepKind.Invert, Pairs, Down2: true), new(RamStepKind.Invert, Random(seed, 1), Down2: true, Cross: true, Label: "aléatoire 2, lecteurs croisés"), new(RamStepKind.Walk, new("bits mobiles", 0, 0, false))]);
        if (level >= 3)
            steps.AddRange([new(RamStepKind.Invert, Random(seed, 2), Down1: true), new(RamStepKind.Invert, Random(seed, 3), Down1: true, Down2: true, Cross: true, Label: "aléatoire 4, lecteurs croisés"),
                new(RamStepKind.Permute, Random(seed, 4) with { Name = "adresse mêlée" }), new(RamStepKind.Move, Random(seed, 5) with { Name = "déplacements de blocs" }), new(RamStepKind.Retain, Random(seed, 6), Rest: RetentionRest, Label: "rétention")]);
        return new() { Mode = mode, Seconds = seconds, Name = ProfileName(seconds), Mandatory = steps, MinShare = level == 1 ? 0 : 0.5, Technical = seconds is not (60 or 720 or 5400) };
    }

    /// Cycle en plus, après les étapes obligatoires : autres graines, autre place du bit isolé. Facultatif, donc sans effet sur la réussite.
    public IEnumerable<RamStep> Extra(ulong seed, int cycle) => Mode != "full" ? Mandatory :
    [
        new(RamStepKind.Invert, Random(seed, 100 + cycle), Down2: true), new(RamStepKind.Invert, new("bit mobile", 1UL << cycle % 64, 0, false), Down1: true), new(RamStepKind.Invert, Address, Down1: true),
        new(RamStepKind.Invert, Checker, Down2: true), new(RamStepKind.Invert, Pairs, Down1: true), new(RamStepKind.Invert, Zero, Down2: true),
    ];

    /// Segments sur lesquels s'engager, d'après le débit mesuré : 60 % du temps restant au plus pour les étapes obligatoires, le reste absorbe les aléas.
    /// unit : secondes pour remplir puis relire deux fois un segment, par toute l'équipe.
    public int Commit(int obtained, double left, double unit)
    {
        double cost = Mandatory.Sum(s => s.Cost), rest = Mandatory.Sum(s => s.Rest) * 2;
        double room = Math.Max(0, left * 0.6 - rest);
        double fit = unit <= 0 || cost <= 0 ? obtained : room / (cost * unit);
        int floor = Math.Max(Math.Min(MinSegments, obtained), (int)Math.Ceiling(obtained * MinShare));
        return Math.Clamp((int)Math.Min(fit, int.MaxValue / 2), Math.Min(floor, obtained), obtained);
    }

    /// Segments de l'échantillon, répartis du début à la fin de la réservation, bornes comprises.
    public static int[] Spread(int obtained, int count) => count <= 1 ? [.. Enumerable.Range(0, Math.Min(count, obtained))]
        : [.. Enumerable.Range(0, count).Select(i => (int)((long)i * (obtained - 1) / (count - 1)))];
}

/// Demande faite au processus mémoire, contrôlée en entier avant toute réservation.
public sealed record RamOptions(string Mode, double Share, long MaxBytes, ulong Seed)
{
    static readonly HashSet<string> Known = ["seconds", "mode", "share", "maxgb", "seed", "inject", "standalone"];

    public static RamOptions Parse(WorkerContext ctx)
    {
        foreach (var k in ctx.Keys) if (!Known.Contains(k)) throw new ArgumentException($"Argument inconnu : {k}");
        string mode = ctx.Arg("mode", "full");
        if (mode is not ("full" or "load" or "board")) throw new ArgumentException($"Mode inconnu : {mode} (full, load ou board)");
        double share = ctx.Number("share", 0.8), gb = ctx.Number("maxgb", 4096);
        if (share is not (> 0 and <= 0.95)) throw new ArgumentException($"Part de mémoire refusée : share={ctx.Arg("share", "")} (entre 0 et 0,95)");
        if (gb is not (>= 0.25 and <= 65536)) throw new ArgumentException($"Plafond de mémoire refusé : maxgb={ctx.Arg("maxgb", "")} (entre 0,25 et 65 536)");
        return new(mode, share, (long)(gb * (1L << 30)), ctx.Keys.Contains("seed") ? ctx.Integer("seed", 0) : (ulong)System.Random.Shared.NextInt64(1, long.MaxValue));
    }
}
