// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using Saumon.Core;

namespace Saumon.Workers;

/// Volume visé, identifié par son GUID et son numéro de série : une lettre seule peut changer de support.
public sealed record VolumeId(string Root, string Guid, uint Serial, string FileSystem)
{
    public string Digest => GpuDevice.Digest("v", $"{Guid}/{Serial:X8}");
}

/// Fichier d'essai laissé sur un volume, tel que l'application l'a créé. Ledger : registre privé dans les données de l'application.
public sealed class LedgerEntry
{
    public string Guid { get; set; } = "";
    public uint Serial { get; set; }
    /// Dossier relatif à la racine du volume.
    public string Dir { get; set; } = "";
    public string Name { get; set; } = "";
    public ulong FileId { get; set; }
    public int Pid { get; set; }
    public long ProcessStart { get; set; }
    /// Vrai seulement si l'application a créé le dossier elle-même : un dossier préexistant n'est jamais supprimé.
    public bool CreatedDir { get; set; }
    public DateTime At { get; set; }
    public string Doubt { get; set; } = "";
}

/// Une session d'essai disque : un fichier neuf, au nom aléatoire, créé de façon exclusive, vérifié sur son handle avant toute écriture.
public sealed class DiskSession : IDisposable
{
    public const string FolderName = "Saumon-TestHardware.tmp";
    static string LedgerPath => System.IO.Path.Combine(Store.Dir, "sessions-disque.json");
    static readonly object Gate = new();

    public VolumeId Volume { get; }
    public SafeFileHandle Handle { get; }
    public string Path { get; }
    readonly LedgerEntry _entry;
    readonly string _dir;
    bool _disposed;

    DiskSession(VolumeId v, SafeFileHandle h, string path, string dir, LedgerEntry e) { Volume = v; Handle = h; Path = path; _dir = dir; _entry = e; }

    static readonly Regex RootForm = new(@"^[A-Za-z]:\\$", RegexOptions.CultureInvariant);

    /// Contrôle de forme d'une cible, avant tout accès : racine de lecteur local « X:\ », dossier éventuel sur ce même lecteur, sans détour.
    public static string? CheckForm(string root, string? folder)
    {
        if (!RootForm.IsMatch(root)) return $"cible refusée : « {root} ». Indiquez la racine d'un lecteur local, par exemple D:\\";
        if (folder == null) return null;
        if (folder.StartsWith(@"\\", StringComparison.Ordinal) || folder.Contains("..", StringComparison.Ordinal) || folder.Contains('~') || folder.Length > 240
            || !folder.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !System.IO.Path.IsPathFullyQualified(folder) || folder.IndexOfAny(System.IO.Path.GetInvalidPathChars()) >= 0)
            return $"dossier refusé : « {folder} ». Il doit être un chemin complet sur {root}, sans raccourci ni lien réseau";
        return null;
    }

    /// Dossier proposé à la place de la racine : même volume, existant, sans lien ni point de réanalyse. Null : accepté, sinon la raison du refus.
    public static string? CheckFolder(string root, string folder)
    {
        if (CheckForm(root, folder) is { } why) return why;
        if (!Directory.Exists(folder)) return $"le dossier {folder} n'existe pas";
        if (!string.Equals(Native.VolumePath(folder), root, StringComparison.OrdinalIgnoreCase)) return $"{folder} n'est pas sur le volume {root} (point de montage ou lien) : essai refusé";
        return Redirected(folder, root);
    }

    /// Aucun élément du chemin ne doit être un lien ou un point de réanalyse.
    static string? Redirected(string dir, string root)
    {
        for (var d = new DirectoryInfo(dir); d != null && d.FullName.Length > root.Length; d = d.Parent)
            if (d.Exists && d.Attributes.HasFlag(FileAttributes.ReparsePoint)) return $"{d.FullName} est un lien ou un point de réanalyse : essai refusé";
        return null;
    }

    /// Identifie le volume d'une racine : lecteur fixe local, monté directement (pas de lettre substituée), avec un GUID.
    public static VolumeId Identify(string root)
    {
        if (CheckForm(root, null) is { } why) throw new ArgumentException(why);
        var drive = new DriveInfo(root);
        if (drive.DriveType != DriveType.Fixed) throw new NotSupportedException($"{root} n'est pas un lecteur fixe local ({drive.DriveType}) : essai refusé");
        if (!drive.IsReady) throw new NotSupportedException($"{root} n'est pas prêt");
        string? dos = Native.DosDevice(root[0]);
        if (dos == null || dos.StartsWith(@"\??\", StringComparison.Ordinal)) throw new NotSupportedException($"{root} est une redirection vers un dossier (lettre substituée) : cible ambiguë, essai refusé");
        string guid = Native.VolumeGuid(root) ?? throw new NotSupportedException($"{root} : identité du volume illisible, essai refusé");
        using var h = Native.OpenDirectory(root);
        if (h.IsInvalid) throw new NotSupportedException($"{root} : racine illisible, essai refusé");
        var info = Native.VolumeInfo(h) ?? throw new NotSupportedException($"{root} : numéro de série du volume illisible, essai refusé");
        return new VolumeId(root, guid, info.Serial, info.FileSystem);
    }

    /// Crée le fichier d'essai. folder : emplacement accessible sur le même volume, proposé si la racine est refusée ; validé de la même façon.
    /// keep : recette seulement, pour simuler un fichier laissé par un arrêt brutal.
    public static DiskSession Create(string root, string? folder = null, bool keep = false)
    {
        if (CheckForm(root, folder) is { } why) throw new ArgumentException(why);
        var v = Identify(root);
        string dir = folder ?? System.IO.Path.Combine(root, FolderName);
        if ((folder != null ? CheckFolder(root, folder) : Redirected(dir, root)) is { } refused) throw new NotSupportedException(refused);
        bool created = false;
        if (!Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
            created = true;
        }
        string name = $"s-{RandomNumberGenerator.GetHexString(16, true)}.bin";
        string path = System.IO.Path.Combine(dir, name);
        const FileOptions noBuffering = (FileOptions)0x20000000;
        var opts = noBuffering | FileOptions.WriteThrough | FileOptions.Asynchronous | (keep ? 0 : FileOptions.DeleteOnClose);
        var h = File.OpenHandle(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, opts);
        try
        {
            // Vérifié sur le handle obtenu, avant toute écriture : même volume, fichier ordinaire, un seul nom.
            var info = Native.FileInfo(h) ?? throw new NotSupportedException("identité du fichier d'essai illisible");
            // Chemin réel comparé à celui du dossier ouvert : les noms courts (8.3) sont admis, une redirection ne l'est pas.
            string? final = Native.FinalPathByGuid(h), dirFinal;
            using (var dh = Native.OpenDirectory(dir)) dirFinal = dh.IsInvalid ? null : Native.FinalPathByGuid(dh);
            string? problem = info.VolumeSerial != v.Serial ? "autre volume" : info.Links != 1 ? "plusieurs noms pour ce fichier" : (info.Attributes & 0x400) != 0 ? "point de réanalyse"
                : final == null || dirFinal == null ? "chemin réel illisible" : !final.StartsWith(v.Guid, StringComparison.OrdinalIgnoreCase) ? "hors du volume vérifié"
                : !string.Equals(final, dirFinal.TrimEnd('\\') + "\\" + name, StringComparison.OrdinalIgnoreCase) ? "hors du dossier prévu" : null;
            if (problem != null) throw new NotSupportedException($"le fichier d'essai ouvert n'est pas à l'endroit prévu ({problem}) : essai refusé");
            var me = Process.GetCurrentProcess();
            var e = new LedgerEntry
            {
                Guid = v.Guid, Serial = v.Serial, Dir = dir[root.Length..], Name = name, FileId = info.FileId, Pid = me.Id,
                ProcessStart = me.StartTime.ToUniversalTime().Ticks, CreatedDir = created, At = DateTime.UtcNow,
            };
            Change(l => l.Add(e));
            return new DiskSession(v, h, path, dir, e);
        }
        catch
        {
            h.Dispose();
            if (created) TryRemoveDir(dir);
            throw;
        }
    }

    /// Contrôle pendant l'essai : même volume sous le handle, même volume derrière la lettre. null si tout va bien.
    public string? Check()
    {
        if (Native.FileInfo(Handle) is not { } i || i.VolumeSerial != Volume.Serial) return "le fichier d'essai n'est plus sur le volume vérifié au départ";
        if (!string.Equals(Native.VolumeGuid(Volume.Root), Volume.Guid, StringComparison.OrdinalIgnoreCase)) return $"la lettre {Volume.Root} désigne maintenant un autre volume";
        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Handle.Dispose(); // DeleteOnClose : le système supprime ce fichier, et lui seul
        // Registre occupé : l'inscription reste, le prochain démarrage constatera que le fichier n'existe plus.
        try { if (!File.Exists(Path)) Change(l => l.RemoveAll(x => x.Guid == _entry.Guid && x.FileId == _entry.FileId && x.Name == _entry.Name)); }
        catch (IOException) { }
        if (_entry.CreatedDir) TryRemoveDir(_dir);
    }

    /// Suppression d'un dossier vide créé par l'application ; jamais récursive. Un dossier non vide ou lié reste.
    static void TryRemoveDir(string dir)
    {
        try { if (!new DirectoryInfo(dir).Attributes.HasFlag(FileAttributes.ReparsePoint)) Directory.Delete(dir, false); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static List<LedgerEntry> Ledger() { lock (Gate) return Store.Load<List<LedgerEntry>>(LedgerPath) ?? []; }

    /// Un seul essai à la fois sur un même support, toutes instances et lignes de commande confondues. Null : un autre essai est en cours.
    /// À libérer sur le même fil. Le verrou disparaît avec le processus.
    public static IDisposable? Claim(string support)
    {
        Mutex m;
        try { m = new Mutex(false, $@"Global\Saumon-TestHardware-essai-{support}"); }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException) { return null; } // tenu par un autre compte
        try { if (m.WaitOne(0)) return new Hold(m); }
        catch (AbandonedMutexException) { return new Hold(m); } // l'essai précédent s'est arrêté brutalement : la place est libre
        m.Dispose();
        return null;
    }

    sealed class Hold(Mutex m) : IDisposable
    {
        public void Dispose() { m.ReleaseMutex(); m.Dispose(); }
    }

    /// Modifie le registre sous verrou, inter-processus compris. Sans le verrou, rien n'est modifié : IOException.
    public static void Change(Action<List<LedgerEntry>> edit)
    {
        lock (Gate)
        {
            using var m = new Mutex(false, @"Local\Saumon-TestHardware-sessions-disque");
            bool owned = false;
            try
            {
                try { owned = m.WaitOne(5000); } catch (AbandonedMutexException) { owned = true; }
                if (!owned) throw new IOException("le registre des fichiers d'essai est occupé par une autre instance de l'application");
                var l = Store.Load<List<LedgerEntry>>(LedgerPath) ?? [];
                edit(l);
                Store.WriteThrough(LedgerPath, l);
            }
            finally { if (owned) m.ReleaseMutex(); }
        }
    }

    /// Bilan d'un nettoyage : ce qui a été supprimé, ce qui a été préservé et pourquoi.
    public sealed record CleanReport(int Deleted, List<string> Kept);

    /// Après un arrêt brutal : ne supprime que les fichiers inscrits au registre dont la session est terminée et dont le volume, l'identité et
    /// la propriété sont établis. Aucun lecteur n'est parcouru, aucun nom de fichier ne suffit. Tout élément douteux est préservé.
    public static CleanReport CleanLeftovers()
    {
        int deleted = 0;
        var kept = new List<string>();
        try { Change(Clean); }
        catch (IOException e) { kept.Add($"nettoyage remis à plus tard : {e.Message}"); }
        return new CleanReport(deleted, kept);

        void Clean(List<LedgerEntry> list)
        {
            foreach (var e in list.ToList())
            {
                string where = $"{e.Dir}\\{e.Name}";
                if (Alive(e.Pid, e.ProcessStart)) { kept.Add($"{where} : session encore en cours"); continue; }
                string dir = e.Guid + e.Dir.TrimStart('\\'), path = System.IO.Path.Combine(dir, e.Name);
                if (!Directory.Exists(e.Guid)) { kept.Add($"{where} : volume absent pour l'instant"); continue; }
                FileAttributes attrs;
                try { attrs = File.GetAttributes(path); }
                catch (FileNotFoundException) { list.Remove(e); if (e.CreatedDir) TryRemoveDir(dir); continue; }
                catch (DirectoryNotFoundException) { list.Remove(e); continue; }
                catch (Exception x) when (x is IOException or UnauthorizedAccessException) { kept.Add($"{where} : illisible ({x.Message})"); continue; }
                string? doubt = attrs.HasFlag(FileAttributes.ReparsePoint) || attrs.HasFlag(FileAttributes.Directory) ? "c'est un lien ou un dossier, pas le fichier créé" : null;
                if (doubt == null)
                {
                    using var h = Native.OpenForInspection(path);
                    if (h.IsInvalid) doubt = "impossible de l'ouvrir pour vérifier son identité";
                    else if (Native.FileInfo(h) is not { } i) doubt = "identité illisible";
                    else if (i.VolumeSerial != e.Serial) doubt = "autre volume que celui du registre";
                    else if (i.FileId != e.FileId) doubt = "ce n'est plus le fichier créé par l'application (identité différente)";
                    else if (i.Links != 1 || (i.Attributes & 0x400) != 0) doubt = "fichier lié ou point de réanalyse";
                    else if (!Native.DeleteOpened(h)) doubt = "suppression refusée par Windows";
                    else { deleted++; list.Remove(e); }
                    if (doubt == null) { h.Dispose(); if (e.CreatedDir) TryRemoveDir(dir); }
                }
                if (doubt != null) { e.Doubt = doubt; kept.Add($"{where} : préservé, {doubt}"); }
            }
        }
    }

    static bool Alive(int pid, long start)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited && Math.Abs(p.StartTime.ToUniversalTime().Ticks - start) < TimeSpan.TicksPerSecond;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }
}
