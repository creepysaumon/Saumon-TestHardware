// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.IO.Compression;
using System.Security.Cryptography;

namespace Saumon.Core.Updates;

/// Lecture du ZIP : seuls les fichiers de Package.Names sortent, un par un, vers un dossier neuf.
/// Aucun nom venu du ZIP ne sert jamais à construire un chemin.
public static class PackageArchive
{
    /// Raison du refus d'après la table du ZIP, avant toute écriture ; vide si elle est conforme.
    static string Inspect(ZipArchive zip)
    {
        if (zip.Entries.Count != Package.Names.Length) return "le nombre de fichiers du paquet n'est pas celui attendu";
        long total = 0;
        foreach (var e in zip.Entries)
        {
            // Comparaison exacte : un dossier, « .. », un chemin absolu, un flux « : », une autre casse ou un point final ne peuvent pas correspondre.
            if (!Package.Names.Contains(e.FullName)) return "un fichier imprévu est présent";
            if (e.Length is <= 0 or > Package.MaxExpanded || (total += e.Length) > Package.MaxExpanded) return $"la taille de {e.FullName} est hors limites";
            int unix = e.ExternalAttributes >> 16 & 0xF000;
            if (unix is not (0 or 0x8000) || (e.ExternalAttributes & (int)(FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0) return $"{e.FullName} n'est pas un fichier ordinaire";
        }
        return Package.Names.All(n => zip.Entries.Count(e => e.FullName == n) == 1) ? "" : "un fichier est présent deux fois ou manque";
    }

    /// dir : dossier vide, déjà créé par l'appelant ; null : contrôle seul, rien n'est écrit.
    /// Renvoie la taille et l'empreinte de chaque fichier sorti, ou la raison du refus.
    public static (List<PackageFile> Files, string Why) Extract(Stream source, string? dir, CancellationToken stop = default)
    {
        try
        {
            using var zip = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
            if (Inspect(zip) is { Length: > 0 } why) return ([], why);
            var files = new List<PackageFile>();
            foreach (var n in Package.Names)
            {
                var e = zip.Entries.Single(e => e.FullName == n);
                using var from = e.Open();
                using var to = dir == null ? Stream.Null : new FileStream(Path.Combine(dir, n), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buf = new byte[1 << 16];
                long total = 0;
                uint crc = 0;
                for (int read; (read = from.Read(buf)) > 0;)
                {
                    stop.ThrowIfCancellationRequested();
                    // La taille annoncée ne prouve rien : on compte ce qui sort réellement, et on n'écrit jamais au-delà.
                    if ((total += read) > e.Length) return ([], $"{n} est plus grand qu'annoncé");
                    crc = Crc(crc, buf.AsSpan(0, read));
                    sha.AppendData(buf, 0, read);
                    to.Write(buf, 0, read);
                }
                if (total != e.Length) return ([], $"{n} est incomplet");
                // .NET ne contrôle pas cette somme. Sur un PC instable, elle révèle une décompression fausse d'un ZIP pourtant intact.
                if (crc != e.Crc32) return ([], $"{n} est mal décompressé");
                if (to is FileStream file) file.Flush(true);
                files.Add(new() { Name = n, Size = total, Sha256 = Convert.ToHexStringLower(sha.GetHashAndReset()) });
            }
            return (files, "");
        }
        catch (InvalidDataException) { return ([], "l'archive est abîmée"); }
    }

    static readonly uint[] Table = [.. Enumerable.Range(0, 256).Select(i => { uint c = (uint)i; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ c >> 1 : c >> 1; return c; })];
    static uint Crc(uint crc, ReadOnlySpan<byte> data)
    {
        crc = ~crc;
        foreach (byte b in data) crc = Table[(byte)(crc ^ b)] ^ crc >> 8;
        return ~crc;
    }
}
