// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

namespace Saumon.Core;

/// Où en est la confirmation d'un écart. Unknown : ancien fichier, ou test qui ne le dit pas.
public enum Confirmation { Unknown, NotTried, Negative, Confirmed, Independent }

/// Seul endroit qui dit ce qu'une erreur enregistrée prouve : arrêt de sécurité, incidents, résumé, historique et rapport lisent la même réponse.
public static class Proofs
{
    public static string? Origin(TestError e) => e.Fault?.Origin ?? e.Gpu?.Origin ?? e.Disk?.Origin ?? e.Ram?.Origin;
    public static bool Injected(TestError e) => Origin(e) == CpuFault.Injection;
    /// Écart relevé pendant que le calcul de contrôle se contredisait : gardé, jamais attribué au composant testé.
    public static bool Doubtful(TestError e) => Origin(e) == DiskFault.Reference;
    /// Compte pour la santé réelle : ni injection, ni référence douteuse.
    public static bool Real(TestError e) => !Injected(e) && !Doubtful(e);
    /// Passage simulé ou rejeu : jamais un signe de santé, quel que soit son contenu.
    public static bool Simulated(TestResult r) => r.Cpu is { Simulated: true } or { Mode: "replay" } || r.Gpus?.Any(g => g.Simulated || g.Mode == "replay") == true
        || r.Disk is { Simulated: true } or { Mode: "sim" or "replay" } || r.Ram is { Simulated: true } || r.Board is { Simulated: true } || r.Load is { Simulated: true };

    /// Écart annoncé par un processus de test. key : composant qui le concerne.
    public static TestError Read(string key, Workers.Msg m) => new(key, m.Text, m.Core) { Fault = m.Fault, Gpu = m.Gpu, Kind = m.Kind, Disk = m.DiskFault, Ram = m.RamFault };
    /// Composant sous lequel ranger un écart : la carte que désigne la preuve, le disque visé, ou la famille du processus.
    public static string Where(string role, Workers.Msg m, string? disk) => role == "disk" ? disk ?? "platform" : role == "" ? m.Component is "" or "disk" ? disk ?? "platform" : m.Component : role == "gpu" && m.Component.StartsWith("gpu:", StringComparison.Ordinal) ? m.Component : role;

    /// Relecture ou rejeu reçu après coup : complète la première observation du même essai, sans jamais effacer l'écart. Faux : rien ne correspond.
    public static bool Complete(List<TestError> errors, string key, Workers.Msg m)
    {
        bool hit = false;
        for (int i = 0; i < errors.Count; i++)
        {
            var e = errors[i];
            var next = m.DiskFault is { } d ? e.Disk?.Id == d.Id && e.Key == key ? e with { Disk = d } : null
                : m.RamFault is { } r ? e.Ram is { } o && o.Id == r.Id && o.Session == r.Session ? e with { Text = m.Text, Core = r.Core, Ram = r } : null
                : m.Fault is { } c && e.Fault is { } f && f.Id == c.Id && f.Session == c.Session ? e with { Fault = c } : null;
            if (next == null) continue;
            errors[i] = next;
            hit = true;
        }
        return hit;
    }

    /// Disque figé plus de 3 s. Les fichiers d'avant 0.1.3 n'ont pas la nature de l'erreur : on reconnaît alors le texte écrit par le test disque lui-même.
    public static bool Stall(TestError e) => e.Kind == "stall" || e.Kind == null && e.Key.StartsWith("disk", StringComparison.Ordinal) && e.Text.Contains("s'est figé", StringComparison.Ordinal);

    /// Calcul ou contenu de mémoire différent de la valeur attendue.
    public static bool Calculation(TestError e) => Real(e) && (e.Fault != null || e.Gpu != null || e.Ram != null);
    /// Donnée relue sur un support différente de celle écrite.
    public static bool Data(TestError e) => Real(e) && e.Disk is { Kind: DiskFault.Data };
    /// Écart vérifié par comparaison : il reste acquis même si le test s'arrête ensuite.
    public static bool Verified(TestError e) => Calculation(e) || Data(e);

    public static Confirmation State(TestError e)
    {
        static Confirmation Two(string same, string witness) => witness.StartsWith("échec", StringComparison.Ordinal) ? Confirmation.Independent
            : same.StartsWith("échec", StringComparison.Ordinal) ? Confirmation.Confirmed
            : same.StartsWith("réussi", StringComparison.Ordinal) || witness.StartsWith("réussi", StringComparison.Ordinal) ? Confirmation.Negative : Confirmation.NotTried;
        if (e.Fault is { } c) return Two(c.Same, c.Witness);
        // Carte graphique : l'écart est vérifié hors de la carte, mais le même calcul n'est pas refait pendant l'essai.
        if (e.Gpu != null) return Confirmation.NotTried;
        if (e.Disk is { } d) return d.Reread.StartsWith("identique", StringComparison.Ordinal) ? Confirmation.Confirmed : d.Reread.StartsWith("non faite", StringComparison.Ordinal) || d.Reread.StartsWith("impossible", StringComparison.Ordinal) ? Confirmation.NotTried : Confirmation.Negative;
        if (e.Ram is { } r) return r.Witness == Reread.SameWrong ? Confirmation.Independent : r.Same == Reread.SameWrong ? Confirmation.Confirmed
            : r.Same == Reread.NotTried && r.Witness == Reread.NotTried ? Confirmation.NotTried : Confirmation.Negative;
        return Confirmation.Unknown;
    }

    /// Test arrêté parce qu'il ne répondait plus, ou processus planté : une fin, pas une mesure.
    public static bool Halted(TestError e) => e.Kind is TestRunner.NeverStarted or TestRunner.Stuck or TestRunner.TooLong
        || e.Kind == null && !Verified(e) && (e.Text.StartsWith("Le processus de test a planté", StringComparison.Ordinal) || e.Text.StartsWith("Le test s'est figé", StringComparison.Ordinal) || e.Text.StartsWith("Le pilote graphique ne répond plus", StringComparison.Ordinal));

    /// Bouton de l'historique qui refait ce cas ; vide s'il n'y en a pas pour cette preuve.
    public static string ReplayLabel(TestError e) => e.Fault is { Arguments.Length: > 0 } ? "Refaire ce calcul" : e.Gpu is { Replay.Length: > 0 } g ? GpuReplay(g) : Data(e) ? "Refaire ce motif" : "";
    public static string GpuReplay(GpuFault g) => g.Kind == "mémoire" ? "Refaire ce motif" : g.Kind is "transfert" or "copie" ? "Refaire ce transfert" : "Refaire ce calcul";

    /// La meilleure confirmation d'une série : un seul écart retrouvé suffit pour dire qu'un écart a été retrouvé.
    public static Confirmation Best(IEnumerable<TestError> errors) => errors.Where(Verified).Select(State).DefaultIfEmpty(Confirmation.Unknown).Max();

    public const string Once = "Écart vérifié une fois, non reproduit à la relecture", Untried = "Écart vérifié, confirmation non tentée", Several = "Plusieurs écarts vérifiés, confirmation non tentée", Independent = "Écart confirmé par un contrôle indépendant";

    /// Solidité affichée avec un signe. count : comparaisons fausses de la série.
    public static string Solidity(Confirmation c, long count) => c switch
    {
        Confirmation.Independent => Independent,
        Confirmation.Confirmed => Correlation.Reproduced,
        Confirmation.Negative => count > 1 ? "Écarts vérifiés, non reproduits à la relecture" : Once,
        _ => count > 1 ? Several : Untried,
    };
}
