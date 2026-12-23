// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using Saumon.Core.Updates;

namespace Saumon.Livraison;

/// Prépare et contrôle le fichier d'une version, sur le PC du mainteneur. N'accède pas au réseau et ne publie rien.
static class Program
{
    sealed class Stop(string why) : Exception(why);

    static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        try
        {
            switch (args)
            {
                case ["empaqueter", var from, var to]: Pack(from, to); return 0;
                case ["verifier", var dir]: Verify(dir); return 0;
                default:
                    Console.WriteLine("""
                        Fichier d'une version de Saumon-TestHardware. Procédure complète : docs/livraison/publier.md
                          empaqueter dossier-publie dossier-sortie    ZIP à partir de « dotnet publish »
                          verifier   dossier                          dernier contrôle du ZIP avant publication, comme l'application le contrôlera
                        """);
                    return args.Length == 0 ? 0 : 1;
            }
        }
        catch (Exception e) when (e is Stop or IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
        {
            Console.Error.WriteLine("REFUS  " + e.Message);
            return 1;
        }
    }

    /// Version portée par l'exécutable, qui doit être un programme de production.
    static AppVersion Built(string exe)
    {
        if (Package.VersionOf(exe) is not { } v) throw new Stop($"{Path.GetFileName(exe)} n'est pas {Package.Product}, ou son numéro de version est inattendu.");
        if (FileVersionInfo.GetVersionInfo(exe).ProductVersion?.Contains("recette", StringComparison.OrdinalIgnoreCase) != false) throw new Stop("cet exécutable est une version de recette. Il ne se publie jamais.");
        return v;
    }

    static void Pack(string from, string to)
    {
        var v = Built(Path.Combine(from, Package.Exe));
        Directory.CreateDirectory(to);
        string zip = Path.Combine(to, Package.ZipName(v));
        using (var f = new FileStream(zip, FileMode.CreateNew, FileAccess.ReadWrite))
        using (var z = new ZipArchive(f, ZipArchiveMode.Create))
            foreach (var n in Package.Names) z.CreateEntryFromFile(Path.Combine(from, n), n, CompressionLevel.Optimal);
        Console.WriteLine($"{zip}\n{new FileInfo(zip).Length} octets, SHA-256 {Package.Hash(zip)}");
    }

    static void Verify(string dir)
    {
        var zips = Directory.GetFiles(dir, "*.zip");
        if (zips.Length != 1) throw new Stop($"un seul fichier .zip est attendu dans {dir}, {zips.Length} trouvé(s).");
        string name = Path.GetFileName(zips[0]), temp = Directory.CreateTempSubdirectory("saumon-livraison-").FullName;
        long size = new FileInfo(zips[0]).Length;
        if (size > Package.MaxZip) throw new Stop($"le ZIP dépasse {Package.MaxZip >> 20} Mio.");
        try
        {
            List<PackageFile> files;
            using (var z = File.OpenRead(zips[0]))
            {
                (files, string bad) = PackageArchive.Extract(z, temp);
                if (bad != "") throw new Stop($"contenu refusé : {bad}.");
            }
            Ok("contenu : " + string.Join(", ", files.Select(f => $"{f.Name} ({f.Size} octets)")));
            foreach (var f in files) if (Package.Hash(Path.Combine(temp, f.Name)) != f.Sha256) throw new Stop($"{f.Name} relu sur le disque est différent.");
            var v = Built(Path.Combine(temp, Package.Exe));
            if (name != Package.ZipName(v)) throw new Stop($"l'exécutable est en version {v} : le ZIP doit s'appeler {Package.ZipName(v)}, pas {name}.");
            Ok($"exécutable en version {v}, sans recette");
            foreach (var f in files) Console.WriteLine($"       {f.Sha256}  {f.Name}");
            Console.WriteLine($"Prêt à publier : version {v}, {size} octets.\nÀ joindre à la release v{v}, sans le renommer : {name}\nSHA-256 : {Package.Hash(zips[0])}");
        }
        finally { Directory.Delete(temp, true); }
    }

    static void Ok(string what) => Console.WriteLine("OK     " + what);
}
