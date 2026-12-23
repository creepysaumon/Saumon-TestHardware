// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.IO.Compression;
using System.Security.Cryptography;

namespace Saumon.Core.Updates;

/// Lecture du ZIP : seuls les fichiers du manifeste sortent, un par un, vers un dossier neuf, à leur taille et à leur empreinte exactes.
/// Aucun nom venu du ZIP ne sert jamais à construire un chemin.
public static class PackageArchive
{
    /// Raison du refus d'après la table du ZIP, avant toute écriture ; vide si elle correspond au manifeste.
    static string Inspect(ZipArchive zip, PackageManifest m)
    {
        if (zip.Entries.Count != m.Files.Count) return "le nombre de fichiers ne correspond pas au manifeste";
        foreach (var e in zip.Entries)
        {
            // Comparaison exacte : un dossier, « .. », un chemin absolu, un flux « : », une autre casse ou un point final ne peuvent pas correspondre.
            if (m.Files.FirstOrDefault(f => f.Name == e.FullName) is not { } f) return "un fichier imprévu est présent";
            if (e.Length != f.Size) return $"la taille de {f.Name} ne correspond pas";
            int unix = e.ExternalAttributes >> 16 & 0xF000;
            if (unix is not (0 or 0x8000) || (e.ExternalAttributes & (int)(FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0) return $"{f.Name} n'est pas un fichier ordinaire";
        }
        return m.Files.All(f => zip.Entries.Count(e => e.FullName == f.Name) == 1) ? "" : "un fichier est présent deux fois ou manque";
    }

    /// dir : dossier vide, déjà créé par l'appelant ; null : contrôle seul, rien n'est écrit. Renvoie la raison du refus, ou une chaîne vide.
    public static string Extract(Stream source, PackageManifest m, string? dir, CancellationToken stop = default)
    {
        try
        {
            using var zip = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
            if (Inspect(zip, m) is { Length: > 0 } why) return why;
            foreach (var f in m.Files)
            {
                using var from = zip.Entries.Single(e => e.FullName == f.Name).Open();
                using var to = dir == null ? Stream.Null : new FileStream(Path.Combine(dir, f.Name), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buf = new byte[1 << 16];
                long total = 0;
                for (int n; (n = from.Read(buf)) > 0;)
                {
                    stop.ThrowIfCancellationRequested();
                    // La taille annoncée ne prouve rien : on compte ce qui sort réellement, et on n'écrit jamais au-delà.
                    if ((total += n) > f.Size) return $"{f.Name} est plus grand qu'annoncé";
                    sha.AppendData(buf, 0, n);
                    to.Write(buf, 0, n);
                }
                if (total != f.Size) return $"{f.Name} est incomplet";
                if (Convert.ToHexStringLower(sha.GetHashAndReset()) != f.Sha256) return $"l'empreinte de {f.Name} ne correspond pas";
                if (to is FileStream file) file.Flush(true);
            }
            return "";
        }
        catch (InvalidDataException) { return "l'archive est abîmée"; }
    }
}
