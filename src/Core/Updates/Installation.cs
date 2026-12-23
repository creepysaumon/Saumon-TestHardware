// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

namespace Saumon.Core.Updates;

/// Installation en cours : le dossier du programme lancé, et rien d'autre.
public sealed record Installation(string Dir)
{
    public string Exe => Path.Combine(Dir, Package.Exe);

    /// Dossier de ce programme. Le fichier unique publié n'a pas d'emplacement d'assembly : une compilation de développement n'est jamais remplacée.
    public static Installation Current { get; } = new(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
#pragma warning disable IL3000 // vide dans un fichier unique : c'est justement ce qu'on veut savoir
    public static bool Published { get; } = typeof(Installation).Assembly.Location == "";
#pragma warning restore IL3000

    /// Empreinte de la licence distribuée avec cette version, pour reconnaître notre fichier LICENSE parmi ceux de l'utilisateur.
    public static string OwnLicense { get; } = Embedded();
    static string Embedded()
    {
        using var s = typeof(Installation).Assembly.GetManifestResourceStream("LICENSE");
        if (s == null) return "";
        var b = new byte[s.Length];
        s.ReadExactly(b);
        return Package.Hash(b);
    }

    /// Raison pour laquelle l'application ne doit pas remplacer ses propres fichiers ici ; vide si tout est réuni.
    public string Obstacle(string? process, bool published, bool admin, string temp)
    {
        if (!published) return "cette copie est une compilation de développement";
        // Un processus privilégié ne remplace jamais des fichiers qu'un programme ordinaire peut modifier.
        if (admin) return "l'application tourne avec les droits d'administrateur. Fermez-la et rouvrez-la normalement";
        if (process == null || !string.Equals(Path.GetFullPath(process), Exe, StringComparison.OrdinalIgnoreCase)) return $"le programme a été renommé. Il doit s'appeler « {Package.Exe} »";
        try
        {
            if (Dir.StartsWith(@"\\", StringComparison.Ordinal)) return "l'application est sur un emplacement réseau. Copiez-la sur ce PC";
            if ((Dir + @"\").StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(temp)) + @"\", StringComparison.OrdinalIgnoreCase)) return "l'application a été ouverte depuis un dossier temporaire ou depuis le fichier .zip. Décompressez-la d'abord dans un dossier à vous";
            var drive = new DriveInfo(Path.GetPathRoot(Dir)!);
            if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable)) return "l'application n'est pas sur un disque de ce PC";
            if (drive.DriveFormat is not ("NTFS" or "ReFS")) return $"ce disque est au format {drive.DriveFormat}, qui ne permet pas un remplacement sûr";
            if (new DirectoryInfo(Dir).LinkTarget != null) return "le dossier de l'application est un lien vers un autre dossier";
            foreach (var n in Package.Names)
            {
                string f = Path.Combine(Dir, n);
                if (!File.Exists(f)) continue;
                if (new FileInfo(f).LinkTarget != null) return $"{n} est un lien vers un autre fichier";
                if (n == Package.Exe && (File.GetAttributes(f) & FileAttributes.ReadOnly) != 0) return $"{n} est en lecture seule";
            }
            if (!Native.CanDelete(Exe)) return "Windows ne vous laisse pas remplacer le programme dans ce dossier";
            // Droit d'écrire dans le dossier : seul un essai réel le prouve. Le fichier disparaît à sa fermeture.
            using (new FileStream(Path.Combine(Dir, $"saumon-essai-{Guid.NewGuid():N}.tmp"), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
            return UpdateTransaction.Open(Dir).State switch
            {
                FolderState.Foreign => $"un dossier « {UpdateTransaction.FolderName} » qui n'appartient pas à l'application occupe la place. Déplacez-le ou renommez-le",
                FolderState.Unreadable => $"le journal d'une mise à jour précédente est illisible. Il est conservé dans « {UpdateTransaction.FolderName} »",
                _ => "",
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException) { return $"le dossier de l'application n'est pas modifiable ({e.Message.TrimEnd('.')})"; }
    }

    public string Obstacle() => Obstacle(Environment.ProcessPath, Published, Environment.IsPrivilegedProcess, Path.GetTempPath());

    /// Vrai si un processus exécute encore ce fichier ou le tient ouvert : Windows refuse alors de l'ouvrir en écriture.
    public static bool InUse(string file)
    {
        try { using var f = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return false; }
        catch (FileNotFoundException) { return false; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }
}
