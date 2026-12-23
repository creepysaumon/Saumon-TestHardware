// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

namespace Saumon.Core;

/// Compteur cumulatif d'un disque relevé au moment d'une réinitialisation. MediaErrors null : illisible à ce moment.
public sealed record DiskBaseline(string Key, string Serial, UInt128? MediaErrors);

/// Une réinitialisation des alertes matérielles. Dates en UTC ; Undone : annulée depuis l'historique.
public sealed class ResetEntry
{
    public string Id { get; set; } = "";
    public DateTime At { get; set; }
    public DateTime? Undone { get; set; }
    public List<DiskBaseline> Disks { get; set; } = [];
}

/// Contenu de « periode.json ». Distinct de « reparations.json » : une réinitialisation n'est pas une réparation.
public sealed class PeriodFile
{
    public const int CurrentVersion = 1;
    public int Version { get; set; } = CurrentVersion;
    /// Toutes les réinitialisations, la plus récente en dernier. La période active part de la dernière non annulée.
    public List<ResetEntry> Resets { get; set; } = [];
}

public enum PeriodState
{
    /// Aucun fichier : comportement d'origine, tout compte.
    None,
    /// Une réinitialisation s'applique.
    Active,
    /// Fichier présent mais illisible ou tronqué : gardé tel quel, rien n'est archivé, l'utilisateur est prévenu.
    Corrupt,
    /// Fichier d'une version plus récente de l'application : gardé, ignoré, l'utilisateur est prévenu.
    Unsupported,
    /// Limite postérieure à l'horloge actuelle (horloge reculée) : ignorée pour ne jamais masquer un incident à venir.
    Future,
}

/// Période active du diagnostic. Tout ce qui est daté au plus tard à la limite est archivé ; ce qui la suit compte.
/// Conversion des dates : une date « Utc » est prise telle quelle ; une date « Local » (fichiers de résultats, journal Windows) est convertie
/// par le fuseau de Windows, qui garde l'heure ambiguë du passage à l'heure d'hiver quand elle vient d'une conversion ; une date sans fuseau
/// (« Unspecified », fichiers anciens ou modifiés à la main) est lue comme une heure locale.
public sealed class Period
{
    /// Écart d'horloge toléré avant de déclarer une limite « dans le futur » (resynchronisation de l'heure juste après la réinitialisation).
    public static readonly TimeSpan Skew = TimeSpan.FromMinutes(2);

    public PeriodFile File { get; }
    public PeriodState State { get; }
    public string Warning { get; }

    Period(PeriodFile file, PeriodState state, string warning) { File = file; State = state; Warning = warning; }

    public static Period Empty { get; } = new(new PeriodFile(), PeriodState.None, "");

    /// Dernière réinitialisation non annulée, même si elle ne s'applique pas (horloge reculée).
    public ResetEntry? Latest => File.Resets.LastOrDefault(r => r.Undone == null);
    /// Réinitialisation effectivement appliquée au diagnostic.
    public ResetEntry? Applied => State == PeriodState.Active ? Latest : null;
    public DateTime? StartUtc => Applied?.At is { } t ? ToUtc(t) : null;

    public static DateTime ToUtc(DateTime t) => t.Kind switch
    {
        DateTimeKind.Utc => t,
        DateTimeKind.Local => t.ToUniversalTime(),
        _ => DateTime.SpecifyKind(t, DateTimeKind.Local).ToUniversalTime(),
    };

    /// Archivé par la réinitialisation globale : daté au plus tard à la limite. Deux éléments de même heure ont toujours le même sort.
    public bool Archived(DateTime t) => StartUtc is { } s && ToUtc(t) <= s;

    public static Period Resolve(PeriodFile? file, PeriodState loaded, DateTime nowUtc, string warning = "")
    {
        if (loaded is PeriodState.Corrupt or PeriodState.Unsupported) return new(file ?? new(), loaded, warning);
        if (file == null) return Empty;
        var latest = file.Resets.LastOrDefault(r => r.Undone == null);
        if (latest == null) return new(file, PeriodState.None, "");
        if (ToUtc(latest.At) > ToUtc(nowUtc) + Skew)
            return new(file, PeriodState.Future, $"La dernière réinitialisation est datée du {ToUtc(latest.At).ToLocalTime():dd/MM/yyyy à HH:mm}, après l'heure actuelle du PC. "
                + "L'horloge a probablement reculé : la réinitialisation est ignorée pour ne masquer aucun incident récent. Elle reprendra effet quand l'horloge aura dépassé cette date, ou annulez-la depuis l'historique.");
        return new(file, PeriodState.Active, "");
    }

    /// Nouveau contenu après une réinitialisation confirmée maintenant. Le fichier d'origine n'est pas modifié.
    public PeriodFile WithReset(DateTime nowUtc, IEnumerable<DiskInfo> disks, string id)
    {
        var next = Copy();
        next.Resets.Add(new ResetEntry
        {
            Id = id, At = ToUtc(nowUtc),
            Disks = disks.Select(d => new DiskBaseline(d.Key, d.Serial, d.Nvme?.MediaErrors)).ToList(),
        });
        return next;
    }

    /// Annule la dernière réinitialisation non annulée. Les observations faites depuis ne sont pas touchées : elles comptent de nouveau, avec les anciennes.
    public PeriodFile? WithUndo(DateTime nowUtc)
    {
        var next = Copy();
        var last = next.Resets.LastOrDefault(r => r.Undone == null);
        if (last == null) return null;
        last.Undone = ToUtc(nowUtc);
        return next;
    }

    PeriodFile Copy() => new()
    {
        Version = PeriodFile.CurrentVersion,
        Resets = File.Resets.Select(r => new ResetEntry { Id = r.Id, At = r.At, Undone = r.Undone, Disks = [.. r.Disks] }).ToList(),
    };

    /// Relevé du disque au moment de la réinitialisation appliquée, s'il était présent.
    public DiskBaseline? Baseline(string key) => Applied?.Disks.FirstOrDefault(b => b.Key == key);
}

/// Garde-fou de l'interface : une seule écriture à la fois, jamais pendant une campagne, un rejeu ou une reprise après coupure.
/// Le numéro de génération écarte le résultat d'une analyse plus ancienne arrivée après une plus récente.
public sealed class ResetGuard
{
    int _generation;
    public bool Loading { get; set; } = true;
    public bool Campaign { get; set; }
    public bool Replay { get; set; }
    public bool Saving { get; private set; }

    public bool Idle => !Loading && !Campaign && !Replay && !Saving;
    public string Why => Loading ? "Lecture de l'historique en cours" : Campaign ? "Tests en cours" : Replay ? "Rejeu en cours" : Saving ? "Enregistrement en cours" : "";

    public bool TryBeginSave() { if (!Idle) return false; Saving = true; return true; }
    public void EndSave() => Saving = false;

    public int NextGeneration() => ++_generation;
    public bool IsCurrent(int generation) => generation == _generation;
}

public enum ResetOutcome { Busy, Cancelled, Failed, Done }

/// Déroulé commun à « Réinitialiser » et « Annuler la dernière réinitialisation » : garde-fou, confirmation, écriture.
/// Rien ne change en mémoire si l'écriture échoue : l'appelant ne remplace son état qu'après « Done ».
public static class ResetFlow
{
    public static (ResetOutcome Outcome, string Detail, PeriodFile? Saved) Run(ResetGuard guard, Func<bool> confirm, Func<PeriodFile?> build, Func<PeriodFile, string?> save)
    {
        if (!guard.TryBeginSave()) return (ResetOutcome.Busy, guard.Why, null);
        try
        {
            if (!confirm()) return (ResetOutcome.Cancelled, "", null);
            if (build() is not { } next) return (ResetOutcome.Failed, "aucune réinitialisation à annuler", null);
            return save(next) is { } error ? (ResetOutcome.Failed, error, null) : (ResetOutcome.Done, "", next);
        }
        finally { guard.EndSave(); }
    }
}
