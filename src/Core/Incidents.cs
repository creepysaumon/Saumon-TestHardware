// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

namespace Saumon.Core;

public enum ObservationSource { Test, Windows, BlueScreen, Restart }

/// Ce qui a été observé, sans conclusion. Les champs absents restent vides : aucune valeur n'est inventée.
/// Pas de XML brut ni d'identifiant privé : source, numéro, enregistrement et paramètres utiles seulement.
public sealed record Observation
{
    public int Id { get; init; }
    public ObservationSource Source { get; init; }
    /// Famille : calcul, donnees, arret-pc, reference, test-plante, appli-plantee, ralentissement, erreurs, graphique, stockage, systeme-fichiers,
    /// processeur, memoire, liaison, arret-brutal, ecran-bleu, redemarrage.
    public string Kind { get; init; } = "";
    /// Composant visé, et si cette désignation est sûre. Candidates : composants possibles quand la cible est ambiguë.
    public string? Target { get; init; }
    public bool TargetReliable { get; init; } = true;
    public string[] Candidates { get; init; } = [];
    /// Heure en UTC ; End : fin de la session de test qui l'englobe.
    public DateTime Time { get; init; }
    public DateTime? End { get; init; }
    public string? Session { get; init; }
    public string? Phase { get; init; }
    /// Démarrage de Windows qui a suivi un arrêt du PC pendant un test (UTC).
    public DateTime? Boot { get; init; }
    public string? Provider { get; init; }
    public int Code { get; init; }
    public long Record { get; init; }
    public uint BugCheck { get; init; }
    /// Gravité observée, distincte de la solidité de l'attribution.
    public int Weight { get; init; }
    /// Écart de calcul ou de données vérifié par comparaison.
    public bool Proof { get; init; }
    /// Donnée relue différente de celle écrite sur un support de stockage.
    public bool FalseData { get; init; }
    /// Comparaisons fausses de calcul ou de mémoire vive ; Falsified : données relues fausses sur un support. Deux comptes, jamais mélangés.
    public long Comparisons { get; init; }
    public long Falsified { get; init; }
    /// Confirmation la plus forte des écarts de cette observation, et bouton de l'historique qui permet de refaire le cas (vide : aucun).
    public Confirmation Confirmed { get; init; }
    public string Replay { get; init; } = "";
    /// Identité incomplète (copie d'une ancienne version, sans source ni numéro) : rapprochement limité à la session.
    public bool Limited { get; init; }
    public string Text { get; init; } = "";
}

public sealed class Incident
{
    public int Id { get; init; }
    public List<Observation> Members { get; } = [];
    /// Raisons du rapprochement, une par lien retenu.
    public List<string> Why { get; } = [];
    /// Rapprochements possibles mais non retenus (proximité dans le temps seulement, ou démarrage inconnu).
    public List<string> Possible { get; } = [];
    public Observation Anchor => Members[0];
    public DateTime Start => Members.Min(m => m.Time);
    public DateTime End => Members.Max(m => m.End ?? m.Time);
    public bool Limited => Members.Any(m => m.Limited);
    public bool UnderLoad => Members.Any(m => m.Session != null);
    public long Comparisons => Members.Sum(m => m.Comparisons);
    public long Falsified => Members.Sum(m => m.Falsified);
    public bool HasProof => Members.Any(m => m.Proof);
    /// Meilleure confirmation parmi les preuves de l'incident.
    public Confirmation Confirmed => Members.Where(m => m.Proof).Select(m => m.Confirmed).DefaultIfEmpty(Confirmation.Unknown).Max();
    public IReadOnlyList<string> Targets => Members.Where(m => m.Target != null && m.TargetReliable).Select(m => m.Target!).Distinct().Order(StringComparer.Ordinal).ToList();

    /// Solidité de l'attribution, sans pourcentage inventé.
    public string Attribution => HasProof ? Proofs.Solidity(Confirmed, Comparisons + Falsified)
        : Targets.Count == 1 && Members.All(m => m.TargetReliable && m.Kind is not ("arret-pc" or "appli-plantee" or "arret-brutal" or "redemarrage" or "ecran-bleu")) ? Correlation.Lead
        : Correlation.Undetermined;

    /// Rôle d'une observation dans l'incident : conséquence probable d'une observation antérieure du même incident.
    public string Role(Observation o) => o != Anchor && o.Kind is "systeme-fichiers" or "test-plante" or "appli-plantee" or "redemarrage" ? Correlation.Secondary : "";
}

/// Regroupement pur et déterministe des observations en incidents. L'interface et le rapport n'en refont jamais le classement.
public static class Correlation
{
    public const string Undetermined = "Cause indéterminée", Lead = "Piste à vérifier", Secondary = "Effet secondaire possible", Reproduced = "Écart reproduit sur ce chemin de test";

    /// Fenêtre bornée par famille, pour deux observations du même composant. Le temps seul ne rapproche jamais deux composants différents.
    static TimeSpan Window(string kind) => kind switch
    {
        "stockage" or "systeme-fichiers" => TimeSpan.FromMinutes(2),
        _ => TimeSpan.FromMinutes(1),
    };
    static readonly TimeSpan RebootWindow = TimeSpan.FromMinutes(10), Loose = TimeSpan.FromMinutes(2), UnknownBoot = TimeSpan.FromMinutes(30);

    public static List<Incident> Group(IEnumerable<Observation> input)
    {
        // 1. Doublons certains : relecture du journal, copie gardée avec un test, données migrées. Une preuve ne compte jamais deux fois.
        var unique = new List<Observation>();
        foreach (var o in input.OrderBy(o => o, Canonical))
            if (!unique.Any(u => Same(u, o))) unique.Add(o);
        var sorted = unique.Select((o, i) => o with { Id = i + 1 }).ToList();

        // 2. Regroupement par ancre : une observation rejoint un incident seulement si elle est liée à sa première observation.
        // Pas de chaînage A–B–C : B proche de A et C proche de B ne mettent pas C avec A.
        var incidents = new List<Incident>();
        foreach (var o in sorted)
        {
            Incident? home = null; string why = "";
            foreach (var inc in incidents)
                if (Link(inc.Anchor, o) is { } w) { home = inc; why = w; break; }
            if (home != null) { home.Members.Add(o); if (!home.Why.Contains(why)) home.Why.Add(why); continue; }
            var fresh = new Incident { Id = incidents.Count + 1 };
            fresh.Members.Add(o);
            foreach (var inc in incidents)
                if (Maybe(inc.Anchor, o) is { } p)
                {
                    inc.Possible.Add($"{p} : rapprochement possible avec l'incident du {o.Time.ToLocalTime():dd/MM à HH:mm:ss}, non retenu");
                    fresh.Possible.Add($"{p} : rapprochement possible avec l'incident du {inc.Start.ToLocalTime():dd/MM à HH:mm:ss}, non retenu");
                }
            incidents.Add(fresh);
        }
        return incidents;
    }

    static readonly Comparer<Observation> Canonical = Comparer<Observation>.Create((a, b) =>
    {
        int c = a.Time.CompareTo(b.Time);
        if (c == 0) c = a.Source.CompareTo(b.Source);
        if (c == 0) c = string.CompareOrdinal(a.Provider, b.Provider);
        if (c == 0) c = a.Code.CompareTo(b.Code);
        if (c == 0) c = a.Record.CompareTo(b.Record);
        if (c == 0) c = string.CompareOrdinal(a.Target, b.Target);
        if (c == 0) c = string.CompareOrdinal(a.Kind, b.Kind);
        if (c == 0) c = string.CompareOrdinal(a.Session, b.Session);
        if (c == 0) c = string.CompareOrdinal(a.Text, b.Text);
        return c;
    });

    static bool Same(Observation a, Observation b)
    {
        if (a.Source != b.Source) return false;
        // Même enregistrement Windows : même source, même numéro, même heure à la seconde (un numéro seul se réutilise après effacement).
        if (a.Record != 0 && b.Record != 0)
            return a.Record == b.Record && (a.Provider == null || b.Provider == null || a.Provider == b.Provider) && Math.Abs((a.Time - b.Time).TotalSeconds) < 1;
        return a.Kind == b.Kind && a.Target == b.Target && a.Session == b.Session && a.Time == b.Time && a.Text == b.Text && a.BugCheck == b.BugCheck;
    }

    static bool Within(DateTime t, Observation session) => session.End is { } end && t >= session.Time && t <= end.AddSeconds(5);

    /// Lien solide entre l'ancre d'un incident et une nouvelle observation, avec sa raison ; null sinon.
    static string? Link(Observation a, Observation o)
    {
        if (a.Session != null && a.Session == o.Session) return "même session de test";
        if (a.Session != null && o.Source != ObservationSource.Test && Within(o.Time, a))
            return $"pendant le test{(a.Phase is { Length: > 0 } p ? $", à l'étape « {p} »" : "")}";
        // Même redémarrage : démarrage connu après un arrêt pendant un test, ou code d'écran bleu identique dans le redémarrage noté par Windows.
        if (a.Boot is { } boot && o.Kind is "redemarrage" or "arret-brutal" or "ecran-bleu" && Math.Abs((o.Time - boot).TotalMinutes) <= RebootWindow.TotalMinutes)
            return "même redémarrage : arrêt pendant le test, puis démarrage suivant";
        if (a.BugCheck != 0 && a.BugCheck == o.BugCheck && a.Source != o.Source && (a.Source, o.Source) is (ObservationSource.BlueScreen, ObservationSource.Restart) or (ObservationSource.Restart, ObservationSource.BlueScreen)
            && (o.Time - a.Time).Duration() <= RebootWindow)
            return $"même redémarrage : même code d'écran bleu (0x{a.BugCheck:X}) dans le rapport et dans le redémarrage noté par Windows";
        if (a.Limited || o.Limited) return null; // identité incomplète : seul le rattachement à une session est sûr
        // Même composant identifié, même famille, fenêtre bornée.
        if (a.Target != null && a.TargetReliable && o.TargetReliable && a.Target == o.Target && Family(a) == Family(o) && (o.Time - a.Time).Duration() <= Window(o.Kind))
            return "même composant, même famille, à moins de " + (Window(o.Kind).TotalMinutes >= 2 ? "2 minutes" : "1 minute");
        // Identifiants concordants : un port partagé et un disque précis qu'il dessert.
        if (Family(a) == "stockage" && Family(o) == "stockage" && (o.Time - a.Time).Duration() <= Window("stockage")
            && (a.Candidates.Contains(o.Target ?? "") || o.Candidates.Contains(a.Target ?? "")))
            return "identifiants concordants : le disque fait partie de ceux du contrôleur réinitialisé";
        return null;
    }

    /// Rapprochement seulement possible : signalé, jamais retenu.
    static string? Maybe(Observation a, Observation o)
    {
        if (a.Source == ObservationSource.Test && a.Kind == "arret-pc" && a.Boot == null && a.End is { } end && o.Kind is "redemarrage" or "arret-brutal" or "ecran-bleu" && o.Time > end && o.Time - end <= UnknownBoot)
            return "démarrage suivant l'arrêt inconnu (données d'une version précédente)";
        if ((o.Time - a.Time).Duration() <= Loose) return "proches dans le temps seulement";
        return null;
    }

    static string Family(Observation o) => o.Kind switch
    {
        "systeme-fichiers" or "ralentissement" => "stockage",
        _ => o.Kind,
    };
}

/// Textes d'un incident, communs à la fenêtre et au rapport HTML (échappé par le rapport).
public static class IncidentText
{
    public static string Title(Incident i)
    {
        string what = i.HasProof ? "écart vérifié" : i.Attribution switch
        {
            Correlation.Lead => "piste à vérifier",
            _ => "cause à isoler",
        };
        return $"1 incident{(i.UnderLoad ? " sous charge" : "")} · {what}";
    }

    /// Ce qui s'est passé, en une ligne : la première observation de l'incident.
    public static string What(Incident i) => i.Anchor.Text;

    public static IEnumerable<string> Timeline(Incident i) =>
        i.Members.Select(m => $"{m.Time.ToLocalTime():dd/MM HH:mm:ss} · {m.Text}" + (i.Role(m) is { Length: > 0 } r ? $" ({r.ToLowerInvariant()})" : ""));

    /// Ce qu'on sait : ce qui reste solide, et ce qui ne l'est pas.
    public static IEnumerable<string> Known(Incident i, string coverage, Func<string, string>? title = null)
    {
        yield return i.HasProof ? $"{Verified(i.Comparisons, i.Falsified)} : c'est une observation solide, sur ce chemin de test. {Again(i.Confirmed)}"
            : "Aucun calcul faux n'a été vérifié pendant cet incident : aucun composant n'est désigné par une preuve.";
        int sources = i.Members.Select(m => m.Source).Distinct().Count();
        yield return $"{Diagnosis.Plural(i.Members.Count, "observation", "observations")} de {Diagnosis.Plural(sources, "source", "sources")}, comptées comme un seul incident.";
        if (i.Targets.Count > 1) yield return $"Composants cités : {string.Join(", ", i.Targets.Select(t => title?.Invoke(t) ?? t))}. Ils ne sont pas comptés comme des pannes indépendantes.";
        if (i.Members.Any(m => !m.TargetReliable)) yield return "Une partie des observations ne désigne aucun composant précis.";
        if (i.Members.Any(m => m.Kind == "arret-brutal") && !i.Members.Any(m => m.Kind == "ecran-bleu"))
            yield return "Un redémarrage brutal seul ne prouve pas une panne d'alimentation.";
        if (i.Limited) yield return "Certaines données n'ont pas d'identité complète (ancienne version) : seul leur rattachement au test est sûr.";
        if (coverage != "") yield return coverage;
    }

    /// Comptes séparés : calculs ou mémoire d'un côté, données relues d'un support de l'autre.
    public static string Verified(long comparisons, long data)
    {
        static int I(long n) => (int)Math.Min(n, int.MaxValue);
        var l = new List<string>();
        if (comparisons > 0) l.Add(Diagnosis.Plural(I(comparisons), "comparaison fausse vérifiée", "comparaisons fausses vérifiées"));
        if (data > 0) l.Add(Diagnosis.Plural(I(data), "donnée relue fausse", "données relues fausses"));
        return l.Count == 0 ? "0 comparaison fausse vérifiée" : string.Join(" et ", l);
    }

    /// Ce qui a été fait, ou non, pour retrouver l'écart.
    static string Again(Confirmation c) => c switch
    {
        Confirmation.Independent => "Un contrôle indépendant l'a retrouvé.",
        Confirmation.Confirmed => "Il a été retrouvé en recommençant.",
        Confirmation.Negative => "Il n'a pas été retrouvé en recommençant : il est peut-être intermittent.",
        Confirmation.NotTried => "Personne n'a encore essayé de le retrouver.",
        _ => "On ne sait pas s'il a été retrouvé.",
    };

    /// Ce que cet incident peut vouloir dire pour les fichiers de l'utilisateur, et le geste utile. Jamais rassurant sans raison.
    public static string Risk(Incident i)
    {
        var kinds = i.Members.Select(m => m.Kind).ToHashSet();
        string near = i.Possible.Count > 0 ? " Regardez aussi les incidents proches dans le temps." : "";
        if (i.Members.Any(m => m.FalseData)) return "Élevé : une donnée relue était différente de celle écrite. Sauvegardez vos fichiers importants sur un autre disque et n'écrivez plus sur celui-ci en attendant." + near;
        if (kinds.Contains("systeme-fichiers")) return "Élevé : Windows signale une écriture perdue ou un système de fichiers abîmé. Sauvegardez vos fichiers importants sur un autre disque avant tout nouveau test." + near;
        if (kinds.Contains("stockage") || i.Members.Any(m => m.Kind == "erreurs" && m.Target?.StartsWith("disk", StringComparison.Ordinal) == true))
            return "Possible : un disque ou sa liaison a cessé de répondre correctement. Aucune donnée fausse n'est prouvée, mais sauvegardez vos fichiers importants avant tout nouveau test." + near;
        if (kinds.Contains("memoire") || kinds.Contains("processeur") || kinds.Contains("reference") || i.Members.Any(m => m.Proof && m.Target is "cpu" or "ram"))
            return "Indirect : un calcul ou une mémoire fautifs peuvent abîmer un fichier au moment où il est écrit. Évitez les grosses copies, et gardez une sauvegarde à jour." + near;
        if (kinds.Overlaps(["arret-pc", "arret-brutal", "ecran-bleu", "redemarrage"])) return "Limité aux fichiers ouverts au moment de l'arrêt : vérifiez les derniers fichiers modifiés." + near;
        return "Aucun signe de risque pour vos fichiers dans cet incident." + near;
    }

    /// À vérifier en premier, du plus simple au plus long. Aucune action automatique : seulement des propositions.
    public static IEnumerable<string> Checks(Incident i)
    {
        var kinds = i.Members.Select(m => m.Kind).ToHashSet();
        var session = i.Members.FirstOrDefault(m => m.Session != null);
        if (i.Members.Any(m => m.FalseData)) yield return "Sauvegarder les fichiers importants de ce disque sur un autre support, avant toute nouvelle écriture ou tout nouveau test.";
        if (kinds.Contains("stockage") || kinds.Contains("systeme-fichiers"))
            yield return "Sauvegarder les données importantes, vérifier le câble ou l'emplacement du disque concerné, puis tester ce disque seul.";
        // Seulement un bouton qui existe pour cette preuve : une mémoire ou une cible incertaine n'en ont pas. Un disque passe après la sauvegarde.
        foreach (var m in i.Members.Where(m => m.Proof && !m.FalseData).DistinctBy(m => m.Target))
            yield return m.Target == "ram" ? "Refaire le test de la mémoire vive seul, réglages XMP/EXPO retirés dans le BIOS, puis comparer les deux résultats."
                : m.Replay != "" ? $"Refaire le cas en écart avec le bouton « {m.Replay} » de l'historique, puis tester le composant seul plus longtemps." : "Tester seul, plus longtemps, le composant où l'écart est apparu.";
        if (i.Members.FirstOrDefault(m => m.FalseData && m.Replay != "") is { } d) yield return $"Une fois la sauvegarde faite, refaire l'essai avec le bouton « {d.Replay} » de l'historique.";
        if (kinds.Contains("arret-pc") && session?.Target == "power")
            yield return "Tester chaque composant seul (processeur, mémoire, carte graphique) avant de soupçonner l'alimentation : le test combiné ne désigne pas de cause.";
        else if (kinds.Contains("arret-pc"))
            yield return "Refaire ce test seul, plus court, en surveillant les températures ; puis tester le processeur et la mémoire séparément.";
        if (kinds.Contains("appli-plantee")) yield return "Refaire le même test : si l'application s'arrête encore à la même étape, le signaler ; sinon, noter si d'autres programmes plantent aussi.";
        if (kinds.Contains("graphique")) yield return "Réinstaller proprement le pilote graphique et retirer tout overclocking, puis refaire le test de la carte seule.";
        if (kinds.Contains("reference")) yield return "La référence du processeur a flanché : tester d'abord le processeur et la mémoire, la carte n'est pas en cause pour ces calculs.";
        if (kinds.Contains("liaison")) yield return "Vérifier que la carte ou le disque concerné est bien enfoncé dans son emplacement, et mettre à jour le BIOS.";
        if (kinds.Contains("ecran-bleu") && !kinds.Contains("arret-pc")) yield return "Tester séparément la mémoire et le processeur ; un pilote reste possible.";
        if (kinds.Contains("arret-brutal")) yield return "Vérifier les connecteurs d'alimentation et la prise électrique ; noter si l'arrêt se répète sous charge.";
        if (kinds.Contains("ralentissement")) yield return "Un ralentissement seul n'est pas une corruption : surveiller s'il se répète, et vérifier l'espace libre et la température du disque.";
    }

    /// Les rapprochements possibles (non retenus) sont toujours montrés, même pour une observation seule dans son incident.
    public static IEnumerable<string> Why(Incident i) => (i.Why.Count == 0
        ? [i.Members.Count == 1 ? (i.Possible.Count == 0 ? "Observation isolée : rien ne la rattache à une autre." : "Observation seule dans cet incident, mais proche d'autres incidents.") : "Rapprochement direct."]
        : i.Why.Select(w => char.ToUpperInvariant(w[0]) + w[1..] + "."))
        .Concat(i.Possible.Select(p => char.ToUpperInvariant(p[0]) + p[1..] + "."));

    /// Clé d'un composant à afficher : celle d'un disque contient son numéro de série, remplacé par un repère haché.
    public static string Safe(string key) => key.StartsWith("disk:", StringComparison.Ordinal) ? $"disque {GpuDevice.Digest("d", key)}" : key;

    public static IEnumerable<string> Proofs(Incident i) => i.Members.Select(m =>
        $"#{m.Id} {m.Source switch { ObservationSource.Test => "Test", ObservationSource.Windows => "Journal de Windows", ObservationSource.BlueScreen => "Écran bleu", _ => "Redémarrage noté par Windows" }}"
        + (m.Provider != null ? $" · {m.Provider} {m.Code}" : "") + (m.Record != 0 ? $" · enregistrement {m.Record}" : "") + (m.BugCheck != 0 ? $" · code 0x{m.BugCheck:X}" : "")
        + (m.Target != null ? $" · {(m.TargetReliable ? "cible" : "cible incertaine")} {Safe(m.Target)}" : "") + (m.Candidates.Length > 0 ? $" · candidats {string.Join(", ", m.Candidates.Select(Safe))}" : "")
        + (m.Phase is { Length: > 0 } p ? $" · étape « {p} »" : "") + $" · gravité {m.Weight}");
}
