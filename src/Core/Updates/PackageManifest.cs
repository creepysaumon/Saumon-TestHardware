// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Saumon.Core.Updates;

/// Ce qu'une version distribue : noms, plafonds et plateforme. Partagé par l'application et par l'outil de publication.
public static partial class Package
{
    public const string Product = "Saumon-TestHardware", Platform = "win-x64";
    public const string Exe = "Saumon-TestHardware.exe", License = "LICENSE";
    /// Seuls fichiers que l'application accepte d'installer. Un paquet qui en contient d'autres demande une installation manuelle.
    public static readonly string[] Names = [License, Exe];

    /// Plafonds absolus : au-delà, rien n'est téléchargé ni extrait, même signé.
    public const long MaxZip = 256L << 20, MaxExpanded = 512L << 20;
    public const int MaxManifest = 64 << 10, SignatureBytes = 64;

    public static string ZipName(AppVersion v) => $"{Product}-v{v}-{Platform}.zip";
    public static string ManifestName(AppVersion v) => $"{Product}-v{v}-{Platform}.manifest.json";
    public static string SignatureName(AppVersion v) => ManifestName(v) + ".sig";

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,63}\z", RegexOptions.CultureInvariant)] private static partial Regex Plain();
    [GeneratedRegex(@"\A(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(\..*)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Device();
    /// Nom de fichier simple : ni dossier, ni chemin absolu, ni flux alternatif, ni nom réservé, ni nom que Windows réécrirait (point ou espace final).
    public static bool SafeName(string? n) => n != null && Plain().IsMatch(n) && !n.EndsWith('.') && !Device().IsMatch(n);

    [GeneratedRegex(@"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant)] private static partial Regex Hex();
    public static bool IsHash(string? s) => s != null && Hex().IsMatch(s);

    public static string Hash(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));
    public static string Hash(string file) { using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete); return Convert.ToHexStringLower(SHA256.HashData(f)); }
}

/// Un fichier décrit par le manifeste.
public sealed class PackageFile
{
    public required string Name { get; init; }
    public required long Size { get; init; }
    /// SHA-256, 64 chiffres hexadécimaux en minuscules.
    public required string Sha256 { get; init; }
}

/// Manifeste d'une version, schéma 1. Ce sont ses octets exacts qui sont signés : il n'est jamais réécrit après la signature.
public sealed class PackageManifest
{
    public const int CurrentSchema = 1;
    public required int Schema { get; init; }
    public required string Product { get; init; }
    public required string Version { get; init; }
    public required string Platform { get; init; }
    public required PackageFile Archive { get; init; }
    public required List<PackageFile> Files { get; init; }

    static readonly JsonSerializerOptions Opt = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, WriteIndented = true, NewLine = "\n", MaxDepth = 8,
        RespectNullableAnnotations = true,
    };

    [JsonIgnore] public AppVersion Number => AppVersion.Parse(Version)!.Value;
    [JsonIgnore] public long Expanded => Files.Sum(f => f.Size);

    public byte[] ToBytes() => [.. JsonSerializer.SerializeToUtf8Bytes(this, Opt), (byte)'\n'];

    /// Lecture stricte : champ inconnu, absent, hors limites ou incohérent, et tout est refusé.
    public static (PackageManifest? Manifest, string Why) Read(byte[] bytes)
    {
        if (bytes.Length is 0 or > Package.MaxManifest) return (null, "manifeste vide ou trop grand");
        PackageManifest? m;
        try { m = JsonSerializer.Deserialize<PackageManifest>(bytes, Opt); }
        catch (JsonException) { return (null, "manifeste illisible"); }
        if (m == null) return (null, "manifeste vide");
        string why = m.Schema != CurrentSchema ? $"schéma {m.Schema} inconnu"
            : m.Product != Package.Product ? "autre produit"
            : m.Platform != Package.Platform ? "autre plateforme"
            : AppVersion.Parse(m.Version) is not { } v || m.Version != v.ToString() ? "version ambiguë"
            : m.Archive.Name != Package.ZipName(v) ? "nom d'archive inattendu"
            : m.Archive.Size is <= 0 or > Package.MaxZip || !Package.IsHash(m.Archive.Sha256) ? "archive hors limites"
            : m.Files.Any(f => f == null || !Package.SafeName(f.Name) || f.Size is <= 0 or > Package.MaxExpanded || !Package.IsHash(f.Sha256)) ? "fichier au nom, à la taille ou à l'empreinte invalide"
            : m.Files.Select(f => f.Name.ToUpperInvariant()).Distinct().Count() != m.Files.Count ? "deux fichiers de même nom"
            : !m.Files.Select(f => f.Name).Order(StringComparer.Ordinal).SequenceEqual(Package.Names.Order(StringComparer.Ordinal)) ? "liste de fichiers différente de celle que cette version sait installer"
            : m.Expanded > Package.MaxExpanded ? "taille décompressée hors limites" : "";
        return why == "" ? (m, "") : (null, why);
    }
}

/// Signature du mainteneur : ECDSA P-256 avec SHA-256, sur les octets exacts du manifeste.
/// Fichier « .sig » : 64 octets bruts, r puis s, 32 octets chacun, gros-boutistes (IEEE P1363). Aucun en-tête, aucun saut de ligne.
/// Elle atteste l'origine du paquet. Ce n'est pas une signature Windows Authenticode de l'exécutable.
public static class ManifestSignature
{
    const DSASignatureFormat Format = DSASignatureFormat.IeeeP1363FixedFieldConcatenation;

    public static byte[] Sign(byte[] manifest, ECDsa key) => IsP256(key) ? key.SignData(manifest, HashAlgorithmName.SHA256, Format) : throw new CryptographicException("La clé doit être une clé ECDSA P-256.");

    public static bool Verify(byte[] manifest, byte[] signature, TrustedKeys keys)
    {
        if (signature.Length != Package.SignatureBytes) return false;
        foreach (var spki in keys.Spki)
        {
            using var k = ECDsa.Create();
            k.ImportSubjectPublicKeyInfo(spki, out _);
            if (k.VerifyData(manifest, signature, HashAlgorithmName.SHA256, Format)) return true;
        }
        return false;
    }

    public static bool IsP256(ECDsa key)
    {
        try { return key.ExportParameters(false).Curve.Oid is { } o && (o.Value == "1.2.840.10045.3.1.7" || o.FriendlyName is "nistP256" or "ECDSA_P256"); }
        catch (CryptographicException) { return false; }
    }
}

/// Clés publiques de confiance, embarquées à la compilation (src/cles-publiques.pem). Plusieurs clés : période de rotation.
/// Aucune clé : les nouvelles versions restent annoncées, mais l'installation intégrée est indisponible.
public sealed class TrustedKeys
{
    public IReadOnlyList<byte[]> Spki { get; }
    /// Fichier de clés inutilisable : aucune n'est alors retenue.
    public string Problem { get; }
    TrustedKeys(IReadOnlyList<byte[]> spki, string problem = "") { Spki = spki; Problem = problem; }
    public bool Any => Spki.Count > 0;
    public static TrustedKeys None { get; } = new([]);

    /// Texte libre et blocs « PUBLIC KEY ». Un seul bloc d'une autre nature invalide tout le fichier.
    public static TrustedKeys Parse(string text)
    {
        var found = new List<byte[]>();
        for (ReadOnlySpan<char> rest = text; PemEncoding.TryFind(rest, out var at); rest = rest[at.Location.End..])
        {
            if (!rest[at.Label].SequenceEqual("PUBLIC KEY")) return new([], "le fichier des clés publiques contient autre chose qu'une clé publique");
            var der = Convert.FromBase64String(rest[at.Base64Data].ToString());
            try
            {
                using var k = ECDsa.Create();
                k.ImportSubjectPublicKeyInfo(der, out int read);
                if (read != der.Length || !ManifestSignature.IsP256(k)) return new([], "une clé publique n'est pas une clé ECDSA P-256");
            }
            catch (CryptographicException) { return new([], "une clé publique est illisible"); }
            found.Add(der);
        }
        return new(found, text.Contains("-----BEGIN", StringComparison.Ordinal) && found.Count == 0 ? "le fichier des clés publiques est illisible" : "");
    }

    /// Clés de ce programme.
    public static TrustedKeys Embedded { get; } = Load();
    static TrustedKeys Load()
    {
        using var s = typeof(TrustedKeys).Assembly.GetManifestResourceStream("cles-publiques.pem");
        if (s == null) return None;
        using var r = new StreamReader(s, Encoding.UTF8);
        return Parse(r.ReadToEnd());
    }

    /// Repère court d'une clé, pour comparer deux copies à l'œil.
    public static string Fingerprint(byte[] spki) => Package.Hash(spki)[..16];
}
