// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Text.RegularExpressions;

namespace Saumon.Core;

/// Un rapport se partage : le nom du compte Windows n'a pas à y figurer.
public static partial class Mask
{
    /// « C:\Users\nom\… » devient « C:\Users\…\… », avec des barres simples, doubles ou droites. Les comptes communs restent lisibles.
    public static string Paths(string text) => UserFolder().Replace(text, m => m.Groups["who"].Value.ToLowerInvariant() is "public" or "default" or "all users" ? m.Value : m.Groups["root"].Value + "…");

    [GeneratedRegex("""(?<root>\b[A-Za-z]:(?:\\{1,2}|/)(?:Users|Utilisateurs|Documents and Settings)(?:\\{1,2}|/))(?<who>[^\\/:*?"<>|\r\n]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex UserFolder();
}
