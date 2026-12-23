// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

namespace Saumon.Core.Updates;

/// Contenu de « mises-a-jour.json » : réglages et cadence, toutes les dates en UTC. Une version plus ancienne de l'application l'ignore.
public sealed class UpdatePrefsFile
{
    public const int CurrentVersion = 1;
    public int Version { get; set; } = CurrentVersion;
    /// Null : la question n'a pas encore reçu de réponse, donc non.
    public bool? Automatic { get; set; }
    /// Dernière tentative, réussie ou non : elle seule règle la cadence.
    public DateTime? LastAttempt { get; set; }
    public DateTime? LastSuccess { get; set; }
    /// GitHub a demandé d'attendre jusque-là, demandes manuelles comprises.
    public DateTime? NotBefore { get; set; }
    /// Dernière version publiée connue et taille de son paquet, pour la rappeler sans nouvelle requête.
    public string? Known { get; set; }
    public long KnownSize { get; set; }
    public string? Ignored { get; set; }
    public string? Postponed { get; set; }
    public DateTime? PostponedUntil { get; set; }
    /// Version qui n'a pas démarré ici : plus jamais proposée d'elle-même.
    public string? Faulty { get; set; }
}

/// Lecture et écriture des réglages, partagées entre plusieurs fenêtres. Fichier illisible : aucun accord n'est supposé, l'application reste hors ligne.
public static class UpdatePrefs
{
    public static readonly TimeSpan Period = TimeSpan.FromHours(24), Delay = TimeSpan.FromDays(7);
    static string File => Path.Combine(Store.Dir, "mises-a-jour.json");

    public static (UpdatePrefsFile Prefs, bool Readable) Load()
    {
        if (!System.IO.File.Exists(File)) return (new(), true);
        return Store.Load<UpdatePrefsFile>(File) is { Version: UpdatePrefsFile.CurrentVersion } p ? (p, true) : (new(), false);
    }

    /// Modifie les réglages sous un verrou commun à toutes les fenêtres. Renvoie null si c'est durable, sinon la raison.
    /// change renvoie faux pour ne rien écrire.
    public static string? Change(Func<UpdatePrefsFile, bool> change, bool replaceUnreadable = true)
    {
        using var m = new Mutex(false, @"Local\Saumon-TestHardware-maj-reglages-" + Package.Hash(System.Text.Encoding.UTF8.GetBytes(Store.Dir.ToUpperInvariant()))[..16]);
        bool mine = false;
        try
        {
            try { mine = m.WaitOne(3000); } catch (AbandonedMutexException) { mine = true; }
            if (!mine) return "les réglages sont tenus par une autre fenêtre";
            var (p, readable) = Load();
            if (!readable && !replaceUnreadable) return "les réglages des mises à jour sont illisibles";
            if (!change(p)) return null;
            if (!readable)
            {
                try { System.IO.File.Copy(File, Path.Combine(Store.Dir, $"mises-a-jour.illisible-{DateTime.Now:yyyyMMdd-HHmmss-fff}.json"), false); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return $"l'ancien fichier illisible n'a pas pu être mis de côté ({e.Message})"; }
            }
            return Store.WriteThrough(File, p);
        }
        finally { if (mine) m.ReleaseMutex(); }
    }

    /// Prend le droit de faire une recherche automatique. Vrai une seule fois par 24 heures glissantes, toutes fenêtres confondues, échecs compris.
    /// Sans accord lisible, ou si la tentative ne peut pas être notée d'abord : non.
    public static bool TryReserve(DateTime nowUtc)
    {
        bool go = false;
        var why = Change(p =>
        {
            if (p.Automatic != true || p.NotBefore > nowUtc && p.NotBefore <= nowUtc.AddDays(1)) return false;
            // Horloge reculée : on repart d'aujourd'hui, sans requête. L'attente reste ainsi d'un jour au plus.
            if (p.LastAttempt > nowUtc) { p.LastAttempt = nowUtc; return true; }
            if (nowUtc - p.LastAttempt < Period) return false;
            p.LastAttempt = nowUtc;
            return go = true;
        }, replaceUnreadable: false);
        return go && why == null;
    }
}

