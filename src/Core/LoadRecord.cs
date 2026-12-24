// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Text.Json.Serialization;

namespace Saumon.Core;

/// Mesure du travail simultané, à l'heure d'un chronomètre qui ne recule jamais.
/// Un processus n'est actif qu'entre deux changements de son compteur de travaux terminés. Une fenêtre ouverte ou un minuteur qui avance ne comptent pas.
/// La première observation d'un processus ne vaut rien : on ignore depuis quand il travaillait.
public sealed class LoadMeter
{
    /// Écart accepté entre deux travaux terminés : certaines cartes rendent leurs résultats par lots de quelques secondes. Au-delà, le temps est perdu, pas supposé.
    public const double Tolerance = 5;
    sealed class Track { public long Beat; public double At, First = -1; public readonly List<(double From, double To)> Spans = []; }
    readonly Dictionary<string, Track> _all = [];

    public void See(string path, long beat, double now)
    {
        if (beat <= 0) return;
        if (!_all.TryGetValue(path, out var t)) { _all[path] = new Track { Beat = beat, At = now, First = now }; return; }
        if (beat == t.Beat) return;
        // Compteur revenu en arrière : ce n'est plus le même travail, rien n'est crédité pour ce passage.
        if (beat > t.Beat && now >= t.At && now - t.At <= Tolerance)
        {
            if (t.Spans.Count > 0 && t.Spans[^1].To == t.At) t.Spans[^1] = (t.Spans[^1].From, now); else t.Spans.Add((t.At, now));
        }
        (t.Beat, t.At) = (beat, now);
    }

    /// Premier travail terminé observé ; null : aucun.
    public double? First(string path) => _all.TryGetValue(path, out var t) ? t.First : null;
    public double Of(string path) => _all.TryGetValue(path, out var t) ? t.Spans.Sum(s => s.To - s.From) : 0;

    /// Temps pendant lequel tous ces chemins travaillaient, arrêts et reprises compris.
    public double Common(IReadOnlyCollection<string> paths)
    {
        if (paths.Count == 0) return 0;
        List<(double From, double To)>? common = null;
        foreach (var p in paths)
        {
            if (!_all.TryGetValue(p, out var t)) return 0;
            if (common == null) { common = [.. t.Spans]; continue; }
            var next = new List<(double, double)>();
            for (int i = 0, j = 0; i < common.Count && j < t.Spans.Count;)
            {
                double from = Math.Max(common[i].From, t.Spans[j].From), to = Math.Min(common[i].To, t.Spans[j].To);
                if (to > from) next.Add((from, to));
                if (common[i].To < t.Spans[j].To) i++; else j++;
            }
            common = next;
        }
        return common!.Sum(s => s.To - s.From);
    }
}

/// Participant de la charge combinée. First : secondes avant son premier travail observé ; null : jamais. Active : temps de travail mesuré.
public sealed record LoadPath(string Kind, string Name, double? First, double Active, bool Finished, string Detail = "");

/// Bilan de la charge combinée, établi par l'application et non par les processus : seul le recouvrement mesuré peut la valider.
public sealed class LoadSummary
{
    public const string Version = "load-1";
    public string Format { get; set; } = Version;
    public double Planned { get; set; }
    public double Elapsed { get; set; }
    /// Recouvrement exigé, fixé avant le lancement, et recouvrement mesuré.
    public double Required { get; set; }
    public double Common { get; set; }
    public double Tolerance { get; set; } = LoadMeter.Tolerance;
    public List<LoadPath> Paths { get; set; } = [];
    /// Cartes attendues et cartes qui ont vraiment calculé (repères locaux).
    public List<string> Expected { get; set; } = [];
    public List<string> Seen { get; set; } = [];
    /// Composant laissé de côté, avec la raison.
    public string Excluded { get; set; } = "";
    /// Arrêt coordonné des autres processus après un incident.
    public string Halt { get; set; } = "";
    public bool Complete { get; set; }
    public bool Simulated { get; set; }
    public List<string> Missing { get; set; } = [];

    /// Il manque au plus 30 s, ou 20 % de la durée sur un essai long : le démarrage des cartes graphiques n'est jamais instantané.
    public static double Needed(double planned) => Math.Max(planned * 0.5, planned - Math.Max(30, planned * 0.2));

    [JsonIgnore] public IEnumerable<string> Names => Paths.Select(p => p.Name);

    public static string NameOf(string kind) => kind switch { "cpu" => "le processeur", "ram" => "la mémoire", "gpu" => "la carte graphique", _ => kind };

    /// Bilan d'un essai. Rien n'est déduit de la durée écoulée.
    public static LoadSummary Of(LoadMeter meter, double planned, double elapsed, IReadOnlyList<(string Kind, bool Finished)> parts, IReadOnlyList<string> expected, IReadOnlyList<string> seen, string excluded, string halt)
    {
        var s = new LoadSummary { Planned = planned, Elapsed = elapsed, Required = Needed(planned), Expected = [.. expected], Seen = [.. seen], Excluded = excluded, Halt = halt, Common = meter.Common([.. parts.Select(p => p.Kind)]) };
        foreach (var (kind, finished) in parts)
        {
            double? first = meter.First(kind);
            double active = meter.Of(kind);
            string detail = first == null ? "n'a terminé aucun travail" : first > planned - s.Required ? "a démarré tard" : active < s.Required ? "s'est interrompu en cours de route" : "";
            s.Paths.Add(new(kind, NameOf(kind), first, active, finished, detail));
            if (!finished) s.Missing.Add($"{NameOf(kind)} n'a pas terminé son travail");
        }
        if (excluded != "") s.Missing.Add(excluded);
        foreach (var id in expected.Where(e => !seen.Contains(e))) s.Missing.Add($"la carte {id[..Math.Min(5, id.Length)]} n'a rien vérifié");
        foreach (var id in seen.Where(e => expected.Count > 0 && !expected.Contains(e))) s.Missing.Add($"une carte non demandée a travaillé ({id[..Math.Min(5, id.Length)]})");
        if (s.Common < s.Required) s.Missing.Add($"{LoadText.Time(s.Common)} de travail commun sur {LoadText.Time(s.Required)} nécessaires");
        s.Complete = s.Missing.Count == 0 && halt == "" && parts.Count >= 2;
        return s;
    }
}

public static class LoadText
{
    /// Durée arrondie vers le bas : jamais plus que ce qui a été mesuré.
    public static string Time(double s) => s < 60 ? $"{Math.Floor(s):0} s" : Math.Floor(s) % 60 == 0 ? $"{Math.Floor(s / 60):0} min" : $"{Math.Floor(s / 60):0} min {Math.Floor(s) % 60:0} s";
    static string Cap(string s) => char.ToUpperInvariant(s[0]) + s[1..];
    static string And(IReadOnlyList<string> l) => l.Count < 2 ? string.Concat(l) : $"{string.Join(", ", l.Take(l.Count - 1))} et {l[^1]}";

    /// Pour la fiche de réception : durée écoulée, durée du profil si elle diffère, temps commun mesuré et minimum exigé. Sans conclusion.
    public static string Shared(LoadSummary s)
    {
        string text = $"Sur {Time(s.Elapsed)} de test{(Time(s.Elapsed) == Time(s.Planned) ? "" : $" pour un profil de {Time(s.Planned)}")}, "
            + (s.Paths.Count < 2 ? "rien n'a été chargé en même temps" : And([.. s.Names]) + (s.Common < 1 ? " n'ont jamais travaillé ensemble" : $" ont travaillé ensemble pendant environ {Time(s.Common)}"))
            + $". Le minimum prévu était de {Time(s.Required)}";
        foreach (var p in s.Paths.Where(p => p.Detail != "")) text += $". {Cap(p.Name)} {p.Detail}";
        if (s.Excluded != "") text += $". {Cap(s.Excluded)}";
        else if (s.Paths.All(p => p.Kind != "gpu")) text += ". Aucune carte graphique n'a participé";
        return s.Seen.Count > 1 ? text + $". Les {s.Seen.Count} cartes graphiques ont travaillé l'une après l'autre : ce temps ne vaut pas pour chacune" : text;
    }

    /// clean : aucun écart, aucun incident relevé pendant l'essai.
    public static string Conclusion(LoadSummary s, bool clean)
    {
        var parts = new List<string>
        {
            s.Complete ? "Charge combinée menée au bout." : "Charge combinée incomplète.",
            $"Le test a duré {Time(s.Elapsed)}.",
            s.Paths.Count < 2 ? "Rien n'a été chargé en même temps." : $"{Cap(And([.. s.Names]))} ont travaillé ensemble pendant environ {Time(s.Common)}.",
        };
        parts.AddRange(s.Paths.Where(p => p.Detail != "").Select(p => $"{Cap(p.Name)} {p.Detail}."));
        if (s.Excluded != "") parts.Add($"{Cap(s.Excluded)}.");
        if (s.Halt != "") parts.Add($"Tout a été arrêté : {s.Halt}.");
        if (clean) parts.Add(s.Common > 0 ? "Aucun écart détecté pendant la partie vérifiée." : "Aucune partie commune n'a pu être vérifiée.");
        parts.Add(s.Complete ? "Cela ne valide ni l'alimentation, ni la carte mère : seule cette charge, sur cette durée, a été observée." : "La stabilité sur la durée prévue reste à vérifier.");
        return string.Join(" ", parts);
    }

    public static IEnumerable<string> Lines(TestResult r)
    {
        if (r.Load is not { } s) yield break;
        yield return Conclusion(s, r.Errors.Count == 0 && r.Status is TestStatus.Ok or TestStatus.Skipped or TestStatus.Stopped && r.Windows is not { Count: > 0 });
        foreach (var p in s.Paths)
            yield return $"{Cap(p.Name)} : {(p.First is { } f ? $"premier travail terminé après {Time(f)}, actif {Time(p.Active)}" : "aucun travail terminé")}{(p.Finished ? "" : ", bilan non reçu ou incomplet")}.";
        yield return $"Travail commun exigé avant le lancement : {Time(s.Required)} sur {Time(s.Planned)}. Un silence de plus de {s.Tolerance:0} s n'est jamais compté.";
    }
}
