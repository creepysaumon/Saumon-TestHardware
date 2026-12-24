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
    /// Parcours carte mère seul : au plus 2 Gio de préparation par support.
    public const long BoardCap = 2L << 30;
    /// Part gardée pour le parcours carte mère quand il partage le budget d'un test SSD de la même campagne.
    public static long BoardShare(long cap) => Math.Min(BoardCap, Math.Max(Saumon.Workers.DiskTest.MinBytes, cap / 4));

    public string Label => $"{Name} · {Diagnosis.Duration(Seconds)}, au plus {DiskSummary.Size(Cap)} écrits";

    /// Arguments du processus de test, identiques à la ligne de commande.
    public string Args(string root, long budget, string folder = "", string support = "", string volume = "") =>
        $"path={root} sizegb={Gb(Cap)} maxgb={Gb(budget)}" + (Depth > 1 ? $" depth={Depth}" : "") + (Rest > 0 ? FormattableString.Invariant($" rest={Rest:0}") : "") + Where(folder, support, volume);

    /// Disque à plateaux : le processus reste sur des parcours en ligne, sans rafales d'accès dispersés.
    public static string Spin(DiskInfo d) => d.Media == "HDD" ? " media=hdd" : "";

    /// Gio avec assez de décimales pour un bloc de 8 Mio exact (1/128) : la limite transmise est celle qui a été acceptée, sans arrondi.
    public static string Gb(long bytes) => (bytes / (double)(1L << 30)).ToString("0.#######", CultureInfo.InvariantCulture);

    /// Emplacement et identités attendues : le processus de test refuse d'écrire si l'une d'elles a changé.
    public static string Where(string folder, string support, string volume) =>
        (folder != "" ? $" \"folder={folder}\"" : "") + (support != "" ? $" support={support}" : "") + (volume != "" ? $" volume={volume}" : "");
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

    /// Repère du support physique (jamais le numéro de série brut) : le processus de test refuse d'écrire si la lettre désigne un autre disque.
    public static string Tag(Native.DiskId id) => GpuDevice.Digest("d", $"{id.Number}/{id.Model}/{id.Serial}");

    /// Le volume visé est-il toujours sur le support choisi ? Null si oui, sinon la raison de ne pas écrire.
    public static string? Moved(DiskInfo d, Native.DiskId? volume, Native.DiskId? physical)
    {
        if (volume == null || physical == null) return "le disque ne répond plus ou n'est plus identifiable";
        if (volume.Number != d.Number || d.Serial != "" && (volume.Serial != d.Serial || physical.Serial != d.Serial) || volume.Model != physical.Model)
            return $"{d.TestPath} ne désigne plus le disque choisi : relancez l'application pour relire la liste des disques";
        return null;
    }

    /// Santé du support, seulement si le numéro Windows désigne toujours le même disque : jamais les relevés d'un autre.
    public static Native.NvmeHealth? Health(DiskInfo d) =>
        d.Serial != "" && Native.DiskOfPhysical(d.Number)?.Serial != d.Serial ? null : Native.ReadNvmeHealth(d.Number);

    /// Donnée fausse vérifiée par un essai précédent de l'application sur ce support, sans essai complet réussi depuis. since : dernière réparation déclarée.
    public static string? HistoryBlock(IEnumerable<TestResult> history, string key, DateTime? since) =>
        OpenFault(history, key, since) is { } bad ? $"l'essai du {bad.Start:dd/MM/yyyy à HH:mm} a relu des données fausses sur ce disque : sauvegardez d'abord vos fichiers importants, puis confirmez avant tout nouvel essai" : null;

    /// Dernier essai qui a relu une donnée fausse sur ce disque, si rien ne l'a levé depuis.
    public static TestResult? OpenFault(IEnumerable<TestResult> history, string key, DateTime? since)
    {
        TestResult? bad = null;
        foreach (var r in history.Where(r => After(r.Start, since)).OrderBy(r => Period.ToUtc(r.Start)))
        {
            if (r.Errors.Any(e => e.Key == key && Proofs.Data(e)) && !Proofs.Simulated(r)) bad = r;
            else if (Cleared(r, key)) bad = null;
        }
        return bad;
    }

    static bool After(DateTime t, DateTime? since) => since is not { } s || Period.ToUtc(t) > Period.ToUtc(s);
    /// Plus strict qu'un essai qui compte : le bilan doit être là, pas seulement ne rien contredire.
    static bool Cleared(TestResult r, string key) => r.Key == key && r.Disk is { Complete: true, Mode: "full", Simulated: false } && Diagnosis.Earned(r) > 0;

    /// Pourquoi demander d'abord la confirmation des sauvegardes, ou null : un écart connu, ou un historique dont une partie est illisible depuis lost.
    /// Un doute ne lève jamais la question ; une réparation déclarée ou un essai complet réussi depuis, si.
    public static string? BackupFirst(IReadOnlyCollection<TestResult> history, string key, DateTime? since, DateTime? lost) => HistoryBlock(history, key, since)
        ?? (lost is { } l && After(l, since) && !history.Any(r => Cleared(r, key) && After(r.Start, l))
            ? "une partie de l'historique des tests est illisible : une donnée fausse déjà relevée sur ce disque peut manquer. Sauvegardez d'abord vos fichiers importants, puis confirmez avant tout nouvel essai" : null);

    /// Ce que l'utilisateur doit savoir avant de lancer une écriture de test : affiché, jamais implicite.
    /// cap : limite calculée par WriteApproval.Limit, en octets. C'est elle qui est acceptée, puis appliquée ; ce texte n'est jamais relu.
    public static string Announce(DiskInfo d, long cap, string duration, long reserve, string folder = "") =>
        $"{d.Title}{(d.Number >= 0 ? $" (disque n° {d.Number} de Windows{(d.Size > 0 ? $", {d.Size / 1e9:0} Go" : "")})" : "")} : fichier temporaire neuf sur {(folder == "" ? d.TestPath : folder)}, {duration}, au plus {DiskSummary.Exact(cap)} écrits par l'application, "
            + $"au moins {DiskSummary.Size(reserve)} laissés libres. Vos fichiers ne sont ni lus ni modifiés.";
}
