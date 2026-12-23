// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Text.RegularExpressions;

namespace Saumon.Core.Updates;

/// Version publiée du canal stable : trois nombres, comparés un par un (0.2.10 est après 0.2.9). Tout autre format est refusé.
public readonly partial record struct AppVersion(int Major, int Minor, int Patch) : IComparable<AppVersion>
{
    [GeneratedRegex(@"\Av?(0|[1-9][0-9]{0,5})\.(0|[1-9][0-9]{0,5})\.(0|[1-9][0-9]{0,5})\z", RegexOptions.CultureInvariant)] private static partial Regex Strict();

    /// « v1.2.3 » ou « 1.2.3 ». Null : préversion, zéro initial, espace, quatrième nombre ou tout autre doute.
    public static AppVersion? Parse(string? tag) => tag != null && Strict().Match(tag) is { Success: true } m
        ? new(int.Parse(m.Groups[1].ValueSpan), int.Parse(m.Groups[2].ValueSpan), int.Parse(m.Groups[3].ValueSpan)) : null;

    /// Version de ce programme, d'après les métadonnées posées à la compilation.
    public static AppVersion Local { get; } = typeof(AppVersion).Assembly.GetName().Version is { } v ? new(v.Major, v.Minor, v.Build) : default;

    public int CompareTo(AppVersion o) => (Major, Minor, Patch).CompareTo((o.Major, o.Minor, o.Patch));
    public static bool operator >(AppVersion a, AppVersion b) => a.CompareTo(b) > 0;
    public static bool operator <(AppVersion a, AppVersion b) => a.CompareTo(b) < 0;
    public override string ToString() => $"{Major}.{Minor}.{Patch}";
}
