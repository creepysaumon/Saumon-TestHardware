// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

namespace Saumon.Workers;

public enum Phase { Prepare, Solo, Physical, Logical, Mixed, Transitions, Return, Sustained, Replay }

/// Ce que font les fils pendant une fenêtre.
public enum Load { Sweep, Vector, Varied, Caches, Pairs, Duos, Quads, Pulses, Sustained }

public enum Act { Rest, Any, Scalar, Vector }
public readonly record struct Slot(Act Act, double Until, long Cycle);
public enum Beat { Together, Staggered, Relay }

/// Alternance de travail et de repos. Fonction pure du temps écoulé : tous les fils suivent la même origine,
/// et un réveil tardif retombe de lui-même sur le créneau en cours au lieu de rattraper les précédents.
public sealed record Cadence(double Work, double Rest, Beat Beat = Beat.Together)
{
    public double Period => Beat == Beat.Relay ? 3 * Work + Rest : Work + Rest;

    public Slot At(double t, int order, int count)
    {
        double shift = Beat == Beat.Staggered && (order & 1) == 1 ? Period / 2 : 0;
        t += 1e-9 - shift;
        if (t < 0) return new(Act.Rest, shift, -1);
        long c = (long)Math.Floor(t / Period);
        double from = shift + c * Period, x = t - c * Period;
        if (Beat != Beat.Relay) return x < Work ? new(Act.Any, from + Work, c) : new(Act.Rest, from + Period, c);
        // Relais : calcul scalaire, calcul vectoriel, repos de tous, puis un seul cœur, différent à chaque cycle.
        if (x < Work) return new(Act.Scalar, from + Work, c);
        if (x < 2 * Work) return new(Act.Vector, from + 2 * Work, c);
        if (x < 2 * Work + Rest) return new(Act.Rest, from + 2 * Work + Rest, c);
        return new(c % Math.Max(1, count) == order ? Act.Any : Act.Rest, from + Period, c);
    }

    public string Text => $"{Work * 1000:F0} ms de travail, {Rest * 1000:F0} ms de repos" + Beat switch { Beat.Staggered => ", groupes décalés", Beat.Relay => ", relais scalaire, vectoriel, repos, solo", _ => "" };
}

/// Fenêtre de temps absolue d'une phase. Weight est sa durée nominale, préparation parfaite comprise.
public sealed class Period(Phase phase, Load load, double weight, string title)
{
    public Phase Phase => phase;
    public Load Load => load;
    public double Weight => weight;
    public string Title => title;
    /// Frère SMT visé, et ordre de visite : 0 croissant, 1 décroissant, 2 un cœur sur deux.
    public int Rank { get; init; }
    public int Order { get; init; }
    public Cadence? Cadence { get; init; }
    /// Premier numéro de bloc : le retour en solo reprend celui de la première passe, donc les mêmes données.
    public long FirstBlock { get; set; }
    public double Start { get; set; }
    public double End { get; set; }
}

/// Répartition du budget de temps. Le même plan sert à l'application et à la ligne de commande.
public sealed class CpuPlan
{
    public required string Name { get; init; }
    public required double Seconds { get; init; }
    /// 0 rapide, 1 standard, 2 étendu, 3 approfondi.
    public required int Tier { get; init; }
    public required bool Sustained { get; init; }
    /// Essai réduit, sans valeur pour l'état de santé.
    public required bool Technical { get; init; }
    public double Preparation { get; private init; }
    public List<Period> Windows { get; } = [];

    public static readonly int[] Durations = [120, 720, 1800, 3600];
    static readonly string[] Names = ["Rapide", "Standard", "Étendu", "Approfondi"];
    /// Secondes par phase : préparation, solo, un fil par cœur, tous les fils, caches et échanges, transitions, retour en solo.
    static readonly int[][] Shares = [[3, 33, 16, 30, 10, 18, 10], [6, 180, 90, 180, 72, 120, 72], [8, 450, 210, 480, 180, 300, 172], [12, 900, 420, 960, 360, 600, 348]];

    static int TierOf(double seconds) => seconds >= 3600 ? 3 : seconds >= 1800 ? 2 : seconds >= 720 ? 1 : 0;

    public static string ProfileName(double seconds, bool sustained = false)
    {
        string time = seconds < 120 ? $"{seconds:0.##} s" : $"{seconds / 60:0.#} min";
        return sustained ? $"Charge soutenue · {time}" : seconds < 120 ? $"Essai technique · {time}" : $"{Names[TierOf(seconds)]} · {time}";
    }

    public static CpuPlan Build(double seconds, bool sustained, int cores, bool smt, bool partial = false)
    {
        int tier = TierOf(seconds);
        var share = Shares[tier];
        double scale = seconds / share.Sum();
        var p = new CpuPlan
        {
            Name = ProfileName(seconds, sustained), Seconds = seconds, Tier = tier, Sustained = sustained, Technical = partial || seconds < (sustained ? 60 : 120),
            Preparation = sustained ? Math.Min(2, seconds * 0.1) : share[0] * scale,
        };
        void Add(Phase phase, Load load, double s, string title, int rank = 0, int order = 0, Cadence? cadence = null)
        {
            if (s > 0) p.Windows.Add(new(phase, load, s * scale, title) { Rank = rank, Order = order, Cadence = cadence, FirstBlock = phase == Phase.Return ? 0 : p.Windows.Count * 1_000_000L });
        }
        if (sustained)
        {
            Add(Phase.Sustained, Load.Sustained, share.Sum(), "Charge soutenue sur tous les processeurs logiques");
            return p;
        }

        // Solo : une première passe courte sur tous les cœurs, puis des rotations qui changent d'ordre et de frère SMT.
        string brother = smt ? "Un cœur à la fois, second fil du cœur" : "Un cœur à la fois, autre ordre";
        (double S, int Rank, int Order)[] solo = tier switch
        {
            0 => [(8, 0, 0), (25, 0, 1)],
            1 => [(36, 0, 0), (144, 1, 1)],
            2 => [(45, 0, 0), (180, 0, 0), (225, 1, 2)],
            _ => [(45, 0, 0), (180, 0, 0), (225, 1, 2), (225, 0, 1), (225, 1, 0)],
        };
        for (int i = 0; i < solo.Length; i++)
            Add(Phase.Solo, Load.Sweep, solo[i].S, i == 0 ? "Un cœur à la fois, première passe" : solo[i].Rank > 0 ? brother : "Un cœur à la fois", solo[i].Rank, solo[i].Order);

        Add(Phase.Physical, Load.Vector, share[2] / 2.0, "Un fil par cœur, calcul vectoriel");
        Add(Phase.Physical, Load.Varied, share[2] / 2.0, "Un fil par cœur, calculs variés", tier > 0 ? 1 : 0);
        string all = smt ? "Tous les fils du processeur" : "Tous les cœurs (pas de second fil par cœur)";
        Add(Phase.Logical, Load.Vector, share[3] / 2.0, all + ", calcul vectoriel");
        Add(Phase.Logical, Load.Varied, share[3] / 2.0, all + ", calculs variés");

        double pairs = cores < 2 ? 0 : tier == 0 ? 0.5 : 0.4, duos = tier > 0 && cores >= 3 ? 0.15 : 0, quads = tier > 0 && cores >= 5 ? 0.15 : 0;
        Add(Phase.Mixed, Load.Pairs, share[4] * pairs, "Échanges de données entre deux cœurs");
        Add(Phase.Mixed, Load.Caches, share[4] * (1 - pairs - duos - quads), "Caches et mémoire, tailles alternées");
        Add(Phase.Mixed, Load.Duos, share[4] * duos, "Deux cœurs actifs, par rotation");
        Add(Phase.Mixed, Load.Quads, share[4] * quads, "Quatre cœurs actifs, par rotation");

        (double W, double R)[] beats = [(0.2, 0.2), (0.05, 0.15), (0.8, 0.2)];
        if (share[5] * scale < 6) beats = beats[..1]; // trop court pour finir un cycle de chaque cadence
        foreach (var (w, r) in beats)
        {
            double s = (double)share[5] / beats.Length;
            void Pulse(double part, Beat beat) { var c = new Cadence(w, r, beat); Add(Phase.Transitions, Load.Pulses, s * part, "À-coups : " + c.Text, 0, 0, c); }
            if (beats.Length == 1) { Pulse(1, Beat.Together); continue; }
            Pulse(cores > 1 ? 0.6 : 0.8, Beat.Together);
            if (cores > 1) Pulse(0.2, Beat.Staggered);
            Pulse(0.2, Beat.Relay);
        }
        Add(Phase.Return, Load.Sweep, share[6], "Retour à un seul cœur, mêmes calculs qu'au début", 0, 1);
        return p;
    }

    /// Place les fenêtres entre la fin réelle de la préparation et l'échéance : une avance profite à toutes, un retard les réduit toutes.
    public void Schedule(double from)
    {
        double total = Windows.Sum(w => w.Weight), left = Math.Max(0, Seconds - from), t = from;
        foreach (var w in Windows) { w.Start = t; w.End = t += w.Weight / total * left; }
        if (left > 0) Windows[^1].End = Seconds;
    }

    public static string PhaseName(Phase p) => p switch
    {
        Phase.Prepare => "Préparation et contrôles connus", Phase.Solo => "Un cœur à la fois", Phase.Physical => "Un fil par cœur", Phase.Logical => "Tous les fils",
        Phase.Mixed => "Caches, échanges et charges mixtes", Phase.Transitions => "Transitions entre charge et repos", Phase.Return => "Retour à un seul cœur",
        Phase.Sustained => "Charge soutenue", _ => "Rejeu",
    };

    /// Ordre de visite des cœurs.
    public static int[] Visit(int order, int n) => order switch
    {
        1 => Enumerable.Range(0, n).Reverse().ToArray(),
        2 => Enumerable.Range(0, n).OrderBy(i => i % 2 == 0).ThenBy(i => i).ToArray(), // impairs, puis pairs
        _ => Enumerable.Range(0, n).ToArray(),
    };
}

/// Budget des tampons, fixé avant le départ : min(256 Mio, 5 % de la mémoire disponible), moitié moins en charge soutenue.
public static class Sizing
{
    /// Nombre de fils dotés de tampons lourds, et mots de leur parcours mémoire. Null si même les petits tampons dépassent le budget.
    public static (int Heavy, int Words, long Bytes)? For(ulong available, int threads, bool sustained)
    {
        long budget = (long)Math.Min(256UL << 20, available / 20) / (sustained ? 2 : 1), light = threads * Scratch.LightBytes;
        if (light > budget) return null;
        int heavy = (int)Math.Min(threads, (budget - light) / Scratch.HeavyBytes), words = Scratch.Small;
        if (heavy == 0) return (0, 0, light);
        long each = (budget - light - heavy * Scratch.HeavyBytes) / heavy / 8 + Scratch.Small;
        foreach (int w in sustained ? [Scratch.Medium] : new[] { Scratch.Large, Scratch.Medium }) if (each >= w) { words = w; break; }
        return (heavy, words, light + heavy * (Scratch.HeavyBytes + 8L * (words - Scratch.Small)));
    }
}

/// Voix d'un cœur. Value est nul en cas d'abstention, d'exception ou d'échec de placement : aucun nombre réservé ne joue ce rôle.
public sealed record Ballot(int Core, bool Placed, ulong? Value, string Failure = "");

/// Vote entre cœurs : contrôle supplémentaire seulement, jamais au-dessus d'une valeur connue.
public static class Vote
{
    public sealed record Outcome(ulong? Value, int Votes, int Selected, List<Ballot> Dissent, List<Ballot> Abstained, bool Known);

    /// Exige strictement plus de la moitié des cœurs sélectionnés, sur au moins deux cœurs distincts.
    public static Outcome Count(IReadOnlyList<Ballot> ballots, ulong? known = null)
    {
        var distinct = ballots.DistinctBy(b => b.Core).ToList();
        var valid = distinct.Where(b => b is { Placed: true, Value: not null }).ToList();
        var top = valid.GroupBy(b => b.Value!.Value).OrderByDescending(g => g.Count()).FirstOrDefault();
        ulong? value = known ?? (top != null && distinct.Count >= 2 && top.Count() * 2 > distinct.Count ? top.Key : null);
        return new(value, valid.Count(b => b.Value == value), distinct.Count, value == null ? [] : valid.Where(b => b.Value != value).ToList(), distinct.Except(valid).ToList(), known != null);
    }
}
