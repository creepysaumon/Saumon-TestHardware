// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Saumon.Core.Updates;

namespace Saumon.Livraison;

/// Prépare et contrôle les fichiers d'une version, sur le PC du mainteneur. N'accède pas au réseau et ne publie rien.
/// La phrase de passe se tape au clavier ou arrive par l'entrée standard : jamais en argument, ni dans une variable, ni affichée.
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
                case ["creer-cle", var dir]: CreateKey(dir); return 0;
                case ["empaqueter", var from, var to]: Pack(from, to); return 0;
                case ["manifeste", var zip]: Describe(zip); return 0;
                case ["signer", var manifest, var key]: Sign(manifest, key); return 0;
                case ["verifier", var dir]: Verify(dir, Repository(Directory.GetCurrentDirectory()) is { } r ? Path.Combine(r, "src", "cles-publiques.pem") : throw new Stop("lancez cette commande depuis le dépôt, ou donnez le fichier des clés publiques")); return 0;
                case ["verifier", var dir, var keys]: Verify(dir, keys); return 0;
                default:
                    Console.WriteLine("""
                        Fichiers d'une version de Saumon-TestHardware. Procédure complète : docs/livraison/publier.md
                          creer-cle  dossier-hors-du-depot            nouvelle clé de signature, protégée par une phrase de passe
                          empaqueter dossier-publie dossier-sortie    ZIP à partir de « dotnet publish »
                          manifeste  fichier.zip                      manifeste, à côté du ZIP définitif
                          signer     fichier.manifest.json  cle.pem   signature détachée, à côté du manifeste
                          verifier   dossier  [cles-publiques.pem]    dernier contrôle avant publication : les trois fichiers, comme l'application les contrôlera
                        """);
                    return args.Length == 0 ? 0 : 1;
            }
        }
        catch (Exception e) when (e is Stop or IOException or UnauthorizedAccessException or CryptographicException or ArgumentException or InvalidDataException)
        {
            Console.Error.WriteLine("REFUS  " + e.Message);
            return 1;
        }
    }

    /// Dossier de travail Git qui contient ce chemin, ou null.
    static string? Repository(string path)
    {
        for (var d = new DirectoryInfo(Path.GetFullPath(path)); d != null; d = d.Parent) if (Path.Exists(Path.Combine(d.FullName, ".git"))) return d.FullName;
        return null;
    }

    static void CreateKey(string dir)
    {
        if (Repository(dir) is { } r) throw new Stop($"une clé privée ne va jamais dans un dépôt ({r}). Choisissez un support chiffré hors du dépôt.");
        string pass = Ask("Phrase de passe (16 caractères au moins) : ");
        if (pass.Length < 16) throw new Stop("phrase de passe trop courte : 16 caractères au moins.");
        if (!Console.IsInputRedirected && Ask("Encore une fois : ") != pass) throw new Stop("les deux saisies diffèrent.");
        Directory.CreateDirectory(dir);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var spki = key.ExportSubjectPublicKeyInfo();
        string id = TrustedKeys.Fingerprint(spki), file = Path.Combine(dir, $"saumon-signature-{id}.prive.pem");
        using (var f = new StreamWriter(new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None), new UTF8Encoding(false)))
            f.Write(key.ExportEncryptedPkcs8PrivateKeyPem(pass, new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 600_000)) + "\n");
        Console.WriteLine($"Clé privée chiffrée : {file}\nGardez-en une copie hors ligne. Elle ne se partage pas et ne s'envoie nulle part.\n\nÀ coller dans src/cles-publiques.pem (repère {id}) :\n\n{key.ExportSubjectPublicKeyInfoPem()}");
    }

    /// Saisie masquée au clavier ; une ligne de l'entrée standard si elle est redirigée.
    static string Ask(string prompt)
    {
        if (Console.IsInputRedirected) return Console.In.ReadLine() ?? "";
        Console.Error.Write(prompt);
        var s = new StringBuilder();
        for (ConsoleKeyInfo k; (k = Console.ReadKey(true)).Key != ConsoleKey.Enter;)
        {
            if (k.Key == ConsoleKey.Backspace) { if (s.Length > 0) s.Length--; }
            else if (!char.IsControl(k.KeyChar)) s.Append(k.KeyChar);
        }
        Console.Error.WriteLine();
        return s.ToString();
    }

    /// Version portée par l'exécutable, qui doit être un programme de production.
    static AppVersion Built(string exe)
    {
        var i = FileVersionInfo.GetVersionInfo(exe);
        if (i.ProductName != Package.Product) throw new Stop($"{Path.GetFileName(exe)} n'est pas {Package.Product}.");
        if (i.ProductVersion?.Contains("recette", StringComparison.OrdinalIgnoreCase) != false) throw new Stop("cet exécutable est une version de recette. Il ne se publie jamais.");
        if (i.FilePrivatePart != 0) throw new Stop($"numéro de version inattendu : {i.FileVersion}.");
        return new(i.FileMajorPart, i.FileMinorPart, i.FileBuildPart);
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

    static void Describe(string zip)
    {
        string name = Path.GetFileName(zip), prefix = Package.Product + "-", suffix = $"-{Package.Platform}.zip";
        if (!name.StartsWith(prefix, StringComparison.Ordinal) || !name.EndsWith(suffix, StringComparison.Ordinal) || AppVersion.Parse(name[prefix.Length..^suffix.Length]) is not { } v || name != Package.ZipName(v))
            throw new Stop($"nom d'archive inattendu : {name}. Modèle : {Package.ZipName(new(1, 2, 3))}.");
        string file = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(zip))!, Package.ManifestName(v));
        if (File.Exists(file + ".sig")) throw new Stop("ce manifeste est déjà signé. Supprimez d'abord la signature et le manifeste si le ZIP a changé.");
        var files = new List<PackageFile>();
        using (var z = ZipFile.OpenRead(zip))
            foreach (var e in z.Entries.OrderBy(e => e.FullName, StringComparer.Ordinal))
            {
                using var s = e.Open();
                files.Add(new() { Name = e.FullName, Size = e.Length, Sha256 = Convert.ToHexStringLower(SHA256.HashData(s)) });
            }
        var m = new PackageManifest
        {
            Schema = PackageManifest.CurrentSchema, Product = Package.Product, Version = v.ToString(), Platform = Package.Platform,
            Archive = new() { Name = name, Size = new FileInfo(zip).Length, Sha256 = Package.Hash(zip) }, Files = files,
        };
        var bytes = m.ToBytes();
        if (PackageManifest.Read(bytes) is (null, var why)) throw new Stop($"l'application refuserait ce paquet : {why}.");
        File.WriteAllBytes(file, bytes);
        Console.WriteLine($"{file}\n{bytes.Length} octets, SHA-256 {Package.Hash(bytes)}");
    }

    static void Sign(string manifest, string keyFile)
    {
        if (Repository(keyFile) is { } r) throw new Stop($"cette clé privée est dans un dépôt ({r}). Sortez-la de là, et remplacez-la si elle a pu être envoyée.");
        var bytes = File.ReadAllBytes(manifest);
        var (m, why) = PackageManifest.Read(bytes);
        if (m == null) throw new Stop($"manifeste refusé : {why}.");
        if (Path.GetFileName(manifest) != Package.ManifestName(m.Number)) throw new Stop($"le manifeste doit s'appeler {Package.ManifestName(m.Number)}.");
        using var key = ECDsa.Create();
        try { key.ImportFromEncryptedPem(File.ReadAllText(keyFile), Ask("Phrase de passe : ")); }
        catch (Exception e) when (e is ArgumentException or CryptographicException) { throw new Stop("clé illisible : phrase de passe fausse, ou clé non chiffrée."); }
        var sig = ManifestSignature.Sign(bytes, key);
        string file = manifest + ".sig";
        using (var f = new FileStream(file, FileMode.CreateNew, FileAccess.Write)) f.Write(sig);
        Console.WriteLine($"{file}\n{sig.Length} octets, clé {TrustedKeys.Fingerprint(key.ExportSubjectPublicKeyInfo())}. Lancez maintenant « verifier ».");
    }

    static void Verify(string dir, string keysFile)
    {
        var keys = TrustedKeys.Parse(File.ReadAllText(keysFile));
        if (!keys.Any) throw new Stop(keys.Problem != "" ? keys.Problem + "." : $"aucune clé publique dans {keysFile} : l'application ne pourrait pas installer cette version.");
        var zips = Directory.GetFiles(dir, "*.zip");
        if (zips.Length != 1) throw new Stop($"un seul fichier .zip est attendu dans {dir}, {zips.Length} trouvé(s).");
        string name = Path.GetFileName(zips[0]);
        var manifests = Directory.GetFiles(dir, "*.manifest.json");
        if (manifests.Length != 1) throw new Stop("un seul manifeste est attendu.");
        var bytes = File.ReadAllBytes(manifests[0]);
        string sigFile = manifests[0] + ".sig";
        if (!File.Exists(sigFile)) throw new Stop("la signature manque.");
        if (!ManifestSignature.Verify(bytes, File.ReadAllBytes(sigFile), keys)) throw new Stop("la signature ne correspond à aucune clé publique de l'application.");
        Ok("signature valable");
        var (m, why) = PackageManifest.Read(bytes);
        if (m == null) throw new Stop($"manifeste refusé : {why}.");
        if (m.Archive.Name != name || Path.GetFileName(manifests[0]) != Package.ManifestName(m.Number)) throw new Stop("les noms des trois fichiers ne se correspondent pas.");
        if (new FileInfo(zips[0]).Length != m.Archive.Size || Package.Hash(zips[0]) != m.Archive.Sha256) throw new Stop("le ZIP a changé depuis le manifeste.");
        Ok("ZIP identique au manifeste");
        string temp = Directory.CreateTempSubdirectory("saumon-livraison-").FullName;
        try
        {
            using (var z = File.OpenRead(zips[0])) if (PackageArchive.Extract(z, m, temp) is { Length: > 0 } bad) throw new Stop($"contenu refusé : {bad}.");
            Ok("contenu : " + string.Join(", ", m.Files.Select(f => $"{f.Name} ({f.Size} octets)")));
            var v = Built(Path.Combine(temp, Package.Exe));
            if (v != m.Number) throw new Stop($"l'exécutable est en version {v}, le paquet annonce {m.Version}.");
            Ok($"exécutable en version {v}, sans recette");
        }
        finally { Directory.Delete(temp, true); }
        Console.WriteLine($"Prêt à publier : version {m.Version}. Clés acceptées : {string.Join(", ", keys.Spki.Select(TrustedKeys.Fingerprint))}.\nÀ joindre à la release v{m.Version}, sans les renommer : {name}, {Path.GetFileName(manifests[0])}, {Path.GetFileName(sigFile)}");
    }

    static void Ok(string what) => Console.WriteLine("OK     " + what);
}
