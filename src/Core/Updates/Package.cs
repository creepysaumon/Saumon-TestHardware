// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Saumon.Core.Updates;

/// Ce qu'une version distribue : noms, plafonds et plateforme. Partagé par l'application et par l'outil de publication.
public static partial class Package
{
    public const string Product = "Saumon-TestHardware", Platform = "win-x64";
    public const string Exe = "Saumon-TestHardware.exe", License = "LICENSE";
    /// Seuls fichiers que l'application accepte d'installer. Un paquet qui en contient d'autres demande une installation manuelle.
    public static readonly string[] Names = [License, Exe];

    /// Plafonds absolus : au-delà, rien n'est téléchargé ni extrait.
    public const long MaxZip = 256L << 20, MaxExpanded = 512L << 20;

    public static string ZipName(AppVersion v) => $"{Product}-v{v}-{Platform}.zip";

    [GeneratedRegex(@"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant)] private static partial Regex Hex();
    public static bool IsHash(string? s) => s != null && Hex().IsMatch(s);

    public static string Hash(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));
    public static string Hash(Stream data) => Convert.ToHexStringLower(SHA256.HashData(data));
    public static string Hash(string file) { using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete); return Hash(f); }

    /// Version écrite dans l'exécutable, lue sans le lancer. Null : autre programme, ou numéro inattendu.
    public static AppVersion? VersionOf(string exe) => FileVersionInfo.GetVersionInfo(exe) is { ProductName: Product, FilePrivatePart: 0 } i ? new(i.FileMajorPart, i.FileMinorPart, i.FileBuildPart) : null;
}

/// Un fichier sorti du paquet.
public sealed class PackageFile
{
    public required string Name { get; init; }
    public required long Size { get; init; }
    /// SHA-256, 64 chiffres hexadécimaux en minuscules.
    public required string Sha256 { get; init; }
}
