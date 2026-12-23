// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.IO;
using System.Text.RegularExpressions;

namespace Saumon.Core;

/// Un rapport se partage : le nom du compte Windows n'a pas à y figurer.
public static class Mask
{
    /// Nom du compte : celui de ce PC, espaces compris ; sinon jusqu'à la barre suivante ; sinon un seul mot, pour ne pas avaler la phrase.
    static readonly Regex UserFolder = new(
        """(?<root>\b[A-Z]:(?:\\{1,2}|/)(?:Users|Utilisateurs|Documents and Settings)(?:\\{1,2}|/))(?<who>"""
        + (Path.GetFileName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) is { Length: > 0 } me ? Regex.Escape(me) + @"(?!\w)|" : "")
        + """[^\\/:*?"<>|\r\n&]+(?=[\\/])|[^\\/:*?"<>|\s&,;)]+)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// « C:\Users\nom\… » devient « C:\Users\…\… », avec des barres simples, doubles ou droites. Les dossiers communs restent lisibles.
    public static string Paths(string text) => UserFolder.Replace(text, m => m.Groups["who"].Value.ToLowerInvariant() is "public" or "default" ? m.Value : m.Groups["root"].Value + "…");
}
