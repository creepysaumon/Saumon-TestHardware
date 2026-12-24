// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

namespace Saumon.Core;

/// Note écrite par l'utilisateur : test fait hors de l'application, essai de barrette, vérification à l'œil. Jamais mélangée aux mesures ni comptée en minutes.
public sealed class NoteEntry
{
    public const string External = "test-externe", Module = "barrettes", Check = "controle";
    public const string Bad = "problème", Good = "aucun problème", Absent = "absent";
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public DateTime At { get; set; } = DateTime.Now;
    public string Kind { get; set; } = "";
    /// Outil utilisé, configuration de barrettes, ou élément vérifié.
    public string Subject { get; set; } = "";
    public string Outcome { get; set; } = "";
}

/// Tests de mémoire faits au démarrage du PC, notés à la main.
public static class ExternalTests
{
    public static readonly string[] Tools = ["Diagnostic mémoire de Windows", "MemTest86", "Autre outil de mémoire"];
    public static string Line(NoteEntry n) => $"{n.Subject}, le {n.At:dd/MM/yyyy} : {(n.Outcome == NoteEntry.Bad ? "erreurs signalées" : "aucune erreur signalée")}. Noté par vous, non vérifié par l'application ; aucune minute de test n'est comptée.";
}

/// Essais croisés de deux barrettes. Les noms A et B sont ceux que l'utilisateur a donnés : l'application ne sait pas où est une barrette.
public static class ModuleTrial
{
    public const string A1 = "Barrette A seule, emplacement 1", B1 = "Barrette B seule, emplacement 1", A2 = "Barrette A seule, emplacement 2", B2 = "Barrette B seule, emplacement 2", Both = "Les deux barrettes ensemble";
    /// Ordre conseillé : chaque essai ne change qu'une chose.
    public static readonly string[] Order = [Both, A1, B1, A2, B2];
    public const string Safety = "Toujours PC éteint, prise débranchée, puis bouton d'allumage pressé quelques secondes pour vider l'énergie restante. Jamais de barrette retirée ou posée PC allumé. Collez une étiquette A et B sur vos barrettes. Consultez le manuel de la carte mère : certaines n'acceptent une seule barrette que dans un emplacement précis.";

    public static (string Finding, string Next) Conclude(IEnumerable<NoteEntry> notes)
    {
        var all = notes.Where(n => n.Kind == NoteEntry.Module && n.Outcome is NoteEntry.Good or NoteEntry.Bad).ToList();
        bool? S(string c) => all.Where(n => n.Subject == c).Select(n => n.Outcome).Distinct().ToList() is [var one] ? one == NoteEntry.Bad : null;
        var clash = Order.Where(c => all.Where(n => n.Subject == c).Select(n => n.Outcome).Distinct().Count() > 1).ToList();
        string next = Order.FirstOrDefault(c => all.All(n => n.Subject != c)) is { } todo ? $"Prochain essai utile : « {todo} », avec le même test et la même durée." : "";
        const string keep = " Aucune réparation n'est déclarée : c'est une piste, à confirmer en refaisant l'essai.";
        if (all.Count == 0) return ("Aucun essai noté pour l'instant.", next);
        if (clash.Count > 0) return ($"Observations contradictoires pour {string.Join(" et ", clash.Select(c => $"« {c} »"))} : le défaut va et vient. Les deux restent notées, rien n'est départagé.", "Refaites cet essai plus longtemps avant de changer autre chose.");
        var (a1, b1, a2, b2, both) = (S(A1), S(B1), S(A2), S(B2), S(Both));
        if (new[] { a1, b1, a2, b2 }.All(x => x == true)) return ("Toutes les combinaisons montrent des erreurs : les deux barrettes seraient en cause en même temps, ce qui est rare. Le processeur, les réglages de la mémoire et la carte mère sont des pistes plus probables." + keep, "Revenez aux réglages d'origine de la mémoire dans le BIOS, puis refaites un essai.");
        foreach (var (name, one, two, o1, o2) in new[] { ("A", a1, a2, b1, b2), ("B", b1, b2, a1, a2) })
            if (one == true && two == true && (o1 == false || o2 == false) && o1 != true && o2 != true) return ($"Les erreurs suivent la barrette {name} dans les deux emplacements : la piste de cette barrette est renforcée." + keep, next);
        foreach (var (slot, a, b, a0, b0) in new[] { (1, a1, b1, a2, b2), (2, a2, b2, a1, b1) })
            if (a == true && b == true && (a0 == false || b0 == false) && a0 != true && b0 != true) return ($"Les erreurs restent sur l'emplacement {slot}, quelle que soit la barrette : emplacement, canal, carte mère ou contrôleur mémoire du processeur restent possibles." + keep, next);
        if (both == true && a1 == false && b1 == false && a2 != true && b2 != true) return ("Chaque barrette passe seule, les erreurs ne viennent qu'à deux : c'est la configuration commune qu'il faut explorer (vitesse et réglages de la mémoire, contrôleur du processeur, second emplacement)." + keep, next != "" ? next : "Refaites l'essai à deux avec les réglages d'origine du BIOS.");
        if (all.All(n => n.Outcome == NoteEntry.Good)) return ("Aucune erreur dans les essais notés : le problème ne s'est pas reproduit. Cela ne prouve pas que les barrettes sont saines.", next);
        return ("Des erreurs ont été vues, mais les essais notés ne départagent pas encore la barrette et l'emplacement.", next);
    }
}

/// Vérifications qu'aucun logiciel ne peut faire seul, cochées par l'utilisateur.
public static class HumanChecks
{
    public static readonly (string Name, string How)[] All =
    [
        ("Écran", "Affichez une image toute blanche puis toute noire : cherchez points, taches et coupures."),
        ("Jeu ou rendu 3D", "Lancez un jeu connu une demi-heure : cherchez artefacts, coupures et ralentissements."),
        ("Prises USB avant", "Branchez la même clé sur chaque prise avant, l'une après l'autre."),
        ("Prises USB arrière", "Branchez la même clé sur chaque prise arrière, l'une après l'autre."),
        ("Réseau par câble", "Branchez un câble et ouvrez une page web."),
        ("Wi-Fi", "Connectez-vous et ouvrez une page web, à la distance d'usage."),
        ("Bluetooth", "Utilisez un appareil déjà associé quelques minutes."),
        ("Son", "Écoutez chaque haut-parleur ou écouteur séparément, à faible volume."),
        ("Clavier, souris, manette", "Essayez chaque touche et chaque bouton."),
        ("Batterie", "Débranchez le secteur et utilisez le PC normalement ; notez l'autonomie réelle."),
        ("Ventilateurs et bruit", "Écoutez au repos puis pendant un test. Un ventilateur arrêté au repos peut être normal."),
    ];
    /// Dernière réponse pour cet élément ; null : jamais vérifié.
    public static NoteEntry? Last(IEnumerable<NoteEntry> notes, string name) => notes.Where(n => n.Kind == NoteEntry.Check && n.Subject == name).OrderBy(n => n.At).LastOrDefault();
}
