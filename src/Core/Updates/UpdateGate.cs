// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

namespace Saumon.Core.Updates;

/// Exclusion entre les essais matériels et le remplacement des fichiers, pour une installation donnée : toutes fenêtres, tous processus et toutes sessions de Windows.
/// Chaque occupation est un objet nommé du noyau : il disparaît avec le processus qui le tient, même après un plantage. Rien n'est laissé sur le disque.
public sealed class UpdateGate(string key)
{
    const string Test = "essai", Update = "maj", Work = "travail", Helper = "auxiliaire", Campaign = "campagne";

    /// Installation désignée par son vrai emplacement : une lettre substituée ou une jonction ne crée pas une deuxième installation.
    public static UpdateGate For(string dir)
    {
        string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));
        using (var h = Native.OpenDirectory(path)) if (!h.IsInvalid && Native.FinalPathByGuid(h) is { } real) path = real;
        return new(Package.Hash(System.Text.Encoding.UTF8.GetBytes(path.ToUpperInvariant()))[..20]);
    }

    string Name(string what) => $@"Global\Saumon-TestHardware-{key}-{what}";

    static readonly System.Security.Principal.SecurityIdentifier Users = new(System.Security.Principal.WellKnownSidType.AuthenticatedUserSid, null);

    bool Exists(string what)
    {
        try { if (!EventWaitHandle.TryOpenExisting(Name(what), out var h)) return false; h.Dispose(); return true; }
        catch (UnauthorizedAccessException) { return true; } // présent, tenu par quelqu'un d'autre
    }

    EventWaitHandle Hold(string what)
    {
        var s = new System.Security.AccessControl.EventWaitHandleSecurity();
        s.AddAccessRule(new(Users, System.Security.AccessControl.EventWaitHandleRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
        return EventWaitHandleAcl.Create(false, EventResetMode.ManualReset, Name(what), out _, s);
    }

    /// Regarder puis occuper se fait d'un seul tenant. Null : la place n'est pas libre, ou un doute subsiste.
    IDisposable? Enter(string what, params string[] against)
    {
        try
        {
            var s = new System.Security.AccessControl.MutexSecurity();
            s.AddAccessRule(new(Users, System.Security.AccessControl.MutexRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
            using var door = MutexAcl.Create(false, Name("porte"), out _, s);
            bool mine;
            try { mine = door.WaitOne(5000); } catch (AbandonedMutexException) { mine = true; }
            if (!mine) return null;
            try { return against.Any(Exists) ? null : Hold(what); }
            finally { door.ReleaseMutex(); }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException) { return null; }
    }

    /// Un essai commence. Plusieurs peuvent coexister, jamais avec un remplacement de fichiers.
    /// Seul un remplacement en cours refuse un essai : un verrou inutilisable pour une autre raison ne bloque pas le diagnostic.
    public IDisposable? EnterTest() => Enter(Test, Update) ?? (UpdateActive ? null : new Nothing());
    sealed class Nothing : IDisposable { public void Dispose() { } }
    /// Remplacement des fichiers : de l'accord de l'utilisateur jusqu'à la confirmation de la nouvelle version.
    public IDisposable? EnterUpdate() => Enter(Update, Update, Test);
    /// L'auxiliaire prend le relais avant que la fenêtre ne lâche prise : il n'y a aucun intervalle.
    public IDisposable? JoinUpdate() => Enter(Update, Test);
    /// Dossier de travail : un seul téléchargement ou nettoyage à la fois.
    public IDisposable? EnterWork() => Enter(Work, Work);
    public IDisposable? EnterHelper() => Enter(Helper, Helper);

    /// Dossier des données, et non de l'installation : un seul programme à la fois écrit un même historique.
    public IDisposable? EnterCampaign() => Enter(Campaign, Campaign);
    public bool CampaignActive => Exists(Campaign);

    public bool TestActive => Exists(Test);
    public bool UpdateActive => Exists(Update);
    public bool HelperActive => Exists(Helper);
}
