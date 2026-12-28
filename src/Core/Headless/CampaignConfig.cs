// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Text.Json;
using System.Text.RegularExpressions;
using Saumon.Core.Reports;

namespace Saumon.Core.Headless;

/// Autorisation d'écriture déclarée : repère du disque, lettre attendue, octets, dossier.
public sealed record ConfigWrite(string Target, string Volume, long MaxBytes, string Folder);

/// Test demandé. Target : « all », repère d'une carte ou d'un disque ; vide : sans objet.
public sealed record ConfigTest(int Index, string Kind, string Profile, string Target, ConfigWrite? Write)
{
    public string Path => $"$.tests[{Index}]";
    /// Durée prévue du profil, par cible.
    public int Seconds => CampaignConfig.Durations.GetValueOrDefault((Kind, Profile), CampaignConfig.StateSeconds);
}

/// Fichier de campagne lu et contrôlé. Le schéma livré avec l'application dit les formes admises ; les règles entre champs sont ici. Aucun accès au matériel.
public sealed class CampaignConfig
{
    public required List<ConfigTest> Tests { get; init; }
    public bool StopOnVerified { get; init; } = true;
    /// Demandée ; null : calculée sur le plan résolu.
    public int? TimeoutSeconds { get; init; }
    public bool DiskWrites { get; init; }
    public bool CombinedLoad { get; init; }
    public bool Full { get; init; }
    public ReportFormats Formats { get; init; } = ReportFormats.Both;
    /// Chemin complet, résolu depuis le dossier du fichier.
    public required string Directory { get; init; }

    public const int StateSeconds = 5;
    /// Durées des profils de l'application, sous leurs noms stables.
    public static readonly IReadOnlyDictionary<(string Kind, string Profile), int> Durations = new Dictionary<(string, string), int>
    {
        [("cpu", "quick")] = 120, [("cpu", "standard")] = 720, [("cpu", "extended")] = 1800, [("cpu", "deep")] = 3600,
        [("ram", "quick")] = 60, [("ram", "standard")] = 720, [("ram", "deep")] = 5400,
        [("gpu", "quick")] = 60, [("gpu", "standard")] = 480, [("gpu", "extended")] = 1800, [("gpu", "deep")] = 3600,
        [("disk-write", "quick")] = 60, [("disk-write", "standard")] = 180, [("disk-write", "deep")] = 720, [("disk-write", "extended")] = 1800, [("disk-write", "long")] = 3600,
        [("board", "quick")] = 120, [("board", "standard")] = 480, [("board", "extended")] = 1800, [("board", "deep")] = 3600,
        [("combined-load", "quick")] = 60, [("combined-load", "standard")] = 360, [("combined-load", "deep")] = 1800,
    };
    /// Sans délai demandé : la durée prévue, un quart en plus pour les préparations, et cinq minutes.
    public static int DefaultTimeout(int planned) => planned + planned / 4 + 300;

    const long MaxFile = 1 << 20;

    public static (CampaignConfig? Config, List<JsonProblem> Problems) Load(string file)
    {
        string full;
        byte[] bytes;
        try
        {
            full = Path.GetFullPath(file);
            using var f = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (f.Length > MaxFile) return (null, [new("$", "fichier trop gros pour une configuration (1 Mio au plus)")]);
            using var m = new MemoryStream();
            f.CopyTo(m);
            bytes = m.ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return (null, [new("$", $"fichier illisible : {e.Message.TrimEnd('.')}")]); }
        return Parse(bytes, Path.GetDirectoryName(full)!);
    }

    /// folder : dossier du fichier, d'où partent les chemins relatifs.
    public static (CampaignConfig? Config, List<JsonProblem> Problems) Parse(ReadOnlyMemory<byte> bytes, string folder)
    {
        var (doc, problems) = JsonRules.Read(bytes, 16);
        if (doc == null || problems.Count > 0) return (null, problems);
        using (doc)
        {
            var r = doc.RootElement;
            // Une autre version peut avoir d'autres champs : les autres erreurs n'auraient pas de sens.
            if (r.ValueKind == JsonValueKind.Object && r.TryGetProperty("schemaVersion", out var v) && v.ValueKind == JsonValueKind.Number && !(v.TryGetInt32(out int n) && n == 1))
                return (null, [new("$.schemaVersion", $"version {v.GetRawText()} inconnue : cette application lit la version 1")]);
            problems = JsonRules.Of(JsonRules.Config).Check(r);
            return problems.Count > 0 ? (null, problems) : Read(r, folder);
        }
    }

    static (CampaignConfig?, List<JsonProblem>) Read(JsonElement r, string folder)
    {
        var l = new List<JsonProblem>();
        static JsonElement? At(JsonElement? e, string name) => e is { } x && x.TryGetProperty(name, out var v) ? v : null;
        static string Text(JsonElement? e, string name) => At(e, name)?.GetString() ?? "";
        static bool Flag(JsonElement? e, string name, bool otherwise) => At(e, name)?.GetBoolean() ?? otherwise;
        var tests = r.GetProperty("tests").EnumerateArray().Select((t, i) => new ConfigTest(i, Text(t, "kind"), Text(t, "profile"), Text(t, "kind") is "combined-load" or "board" ? Text(t, "gpuTarget") is { Length: > 0 } g ? g : "all" : Text(t, "target"),
            At(t, "write") is { } w ? new(Text(w, "target"), Text(w, "volume"), (long)w.GetProperty("maxBytes").GetDecimal(), Text(w, "folder")) : null)).ToList();
        JsonElement? safety = At(r, "safety"), execution = At(r, "execution"), report = At(r, "report");
        bool writes = Flag(safety, "allowDiskTestWrites", false), combined = Flag(safety, "allowCombinedLoad", false);

        foreach (var t in tests)
        {
            if (t.Write != null && !writes) l.Add(new(t.Path + ".write", "ce test écrit sur un disque, mais $.safety.allowDiskTestWrites ne l'autorise pas"));
            if (t.Kind is "combined-load" or "board" && !combined) l.Add(new(t.Path + ".kind", "ce test charge plusieurs composants à la fois, mais $.safety.allowCombinedLoad ne l'autorise pas"));
            if (t.Write is { Folder: { Length: > 0 } f } w && !(f.StartsWith(w.Volume + "\\", StringComparison.OrdinalIgnoreCase) && f.IndexOfAny(['/', '"', '*', '?', '<', '>', '|']) < 0 && !f.Split('\\').Any(p => p is "." or "..") && f.LastIndexOf(':') == 1))
                l.Add(new(t.Path + ".write.folder", $"dossier complet de {w.Volume} attendu, par exemple {w.Volume}\\Essais"));
            // Même pièce demandée deux fois, ou « toutes » en plus d'une seule : l'intention n'est pas claire.
            if (tests.Take(t.Index).FirstOrDefault(o => Clash(o, t)) is { } twin) l.Add(new(t.Path, $"même test que {twin.Path}, ou cible déjà comprise dans celui-ci"));
        }
        int planned = tests.Sum(t => t.Seconds);
        int? timeout = At(execution, "timeoutSeconds") is { } x ? (int)x.GetDecimal() : null;
        if (timeout < planned) l.Add(new("$.execution.timeoutSeconds", $"{timeout} s ne suffisent pas : les tests demandés durent {planned} s"));

        string directory = At(report, "directory")?.GetString() ?? "./rapports", resolved = "";
        if (Regex.IsMatch(directory, @"^[\\/]{2}[.?][\\/]") || Regex.IsMatch(directory, @"^[A-Za-z]:(?![\\/])") || directory.Any(char.IsControl) || directory.Trim() == "") l.Add(new("$.report.directory", "chemin de dossier refusé : donnez un chemin relatif, ou un chemin complet comme C:\\Rapports"));
        else
            try { resolved = Path.GetFullPath(directory, folder); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException) { l.Add(new("$.report.directory", $"chemin de dossier invalide : {e.Message.TrimEnd('.')}")); }
        if (l.Count > 0) return (null, l);

        var formats = At(report, "formats")?.EnumerateArray().Aggregate((ReportFormats)0, (f, e) => f | (e.GetString() == "json" ? ReportFormats.Json : ReportFormats.Html)) ?? ReportFormats.Both;
        return (new CampaignConfig { Tests = tests, StopOnVerified = Flag(execution, "stopOnVerifiedError", true), TimeoutSeconds = timeout, DiskWrites = writes, CombinedLoad = combined, Full = Text(report, "scope") == "full", Formats = formats, Directory = resolved }, l);
    }

    static bool Clash(ConfigTest a, ConfigTest b)
    {
        static string Family(ConfigTest t) => t.Kind switch { "disk-state" or "disk-write" => "disk", "board" or "board-inventory" => "board", _ => t.Kind };
        static string Target(ConfigTest t) => t.Kind == "disk-write" ? t.Write!.Target : t.Kind is "gpu" or "disk-state" ? t.Target : "";
        return Family(a) == Family(b) && (Target(a) == Target(b) || Target(a) == "all" || Target(b) == "all");
    }
}
