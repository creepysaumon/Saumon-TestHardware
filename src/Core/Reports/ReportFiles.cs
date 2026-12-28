// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Saumon.Core.Reports;

[Flags] public enum ReportFormats { Html = 1, Json = 2, Both = Html | Json }

/// Fichiers réellement publiés, chemins complets. Problem : rien n'a été publié, et pourquoi.
public sealed record ReportOutcome(string? Html, string? Json, string? Folder, string? Problem = null)
{
    public bool Ok => Problem == null;
    public IEnumerable<string> Files => new[] { Html, Json }.OfType<string>();
}

/// Écriture des rapports. Rien n'apparaît sous son nom définitif avant d'avoir été écrit jusqu'au disque, relu et contrôlé.
/// Une paire est publiée d'un coup, par le renommage de son dossier : il ne peut pas en rester une moitié présentée comme un rapport.
public static class ReportFiles
{
    /// Recette seulement : fait échouer « écrire », « contrôler » ou « publier » sur un fichier ou un dossier.
    internal static Action<string, string>? Fault;

    static readonly Regex Ours = new(@"^\.saumon-rapport-(?<pid>\d{1,10})-(?<at>\d{1,19})-[0-9a-f]{32}\.tmp$", RegexOptions.CultureInvariant);
    static string Temporary()
    {
        using var me = Process.GetCurrentProcess();
        return $".saumon-rapport-{Environment.ProcessId}-{me.StartTime.ToUniversalTime().Ticks}-{Guid.NewGuid():N}.tmp";
    }

    static bool Expected(Exception e) => e is IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException or ArgumentException or InvalidDataException or JsonException;

    /// Dossier neuf de parent, contenant les deux formats. Un ancien rapport n'est jamais touché : un nom déjà pris en donne un autre.
    public static ReportOutcome SavePair(ReportSnapshot s, string parent)
    {
        string? work = null;
        try
        {
            parent = Path.GetFullPath(parent);
            Directory.CreateDirectory(parent);
            Clean(parent);
            work = Path.Combine(parent, Temporary());
            Directory.CreateDirectory(work);
            string name = $"rapport-{Safe(s.Id)}";
            Write(Path.Combine(work, name + ".html"), Page(s), b => CheckHtml(b, s));
            Write(Path.Combine(work, name + ".json"), ReportJson.Bytes(s), b => CheckJson(b, s));
            string title = $"Rapport Saumon {s.Utc.ToLocalTime():yyyy-MM-dd HH-mm} {Short(s.Id)}";
            for (int i = 1; ; i++)
            {
                string final = Path.Combine(parent, i == 1 ? title : $"{title} ({i})");
                if (Directory.Exists(final) || File.Exists(final)) { if (i < 100) continue; throw new IOException("trop de rapports portent déjà ce nom dans ce dossier"); }
                Fault?.Invoke("publier", final);
                try { Rename(() => Directory.Move(work, final)); }
                catch (IOException) when (i < 100 && (Directory.Exists(final) || File.Exists(final))) { continue; } // pris à l'instant par un autre programme
                work = null;
                return new(Path.Combine(final, name + ".html"), Path.Combine(final, name + ".json"), final);
            }
        }
        catch (Exception e) when (Expected(e)) { return new(null, null, null, Why(e)); }
        finally { if (work != null) Drop(work); }
    }

    /// Un seul format, à l'endroit choisi. L'ancien fichier de ce nom n'est remplacé qu'une fois le nouveau écrit et contrôlé.
    public static ReportOutcome SaveOne(ReportSnapshot s, string file, ReportFormats format)
    {
        string? work = null;
        try
        {
            file = Path.GetFullPath(file);
            string parent = Path.GetDirectoryName(file) ?? throw new IOException("ce chemin désigne un lecteur, pas un fichier");
            if (Directory.Exists(file)) throw new IOException("un dossier porte déjà ce nom");
            Directory.CreateDirectory(parent);
            Clean(parent);
            work = Path.Combine(parent, Temporary());
            if (format == ReportFormats.Json) Write(work, ReportJson.Bytes(s), b => CheckJson(b, s)); else Write(work, Page(s), b => CheckHtml(b, s));
            Fault?.Invoke("publier", file);
            Rename(() => File.Move(work, file, true));
            work = null;
            return format == ReportFormats.Json ? new(null, file, parent) : new(file, null, parent);
        }
        catch (Exception e) when (Expected(e)) { return new(null, null, null, Why(e)); }
        finally { if (work != null) Drop(work); }
    }

    /// Un seul format dans un dossier, sous un nom neuf : pour une campagne sans interface, qui ne remplace jamais rien.
    public static ReportOutcome Save(ReportSnapshot s, string parent, ReportFormats formats)
    {
        if (formats == ReportFormats.Both) return SavePair(s, parent);
        string ext = formats == ReportFormats.Json ? ".json" : ".html", name = Path.Combine(parent, $"rapport-{Safe(s.Id)}");
        for (int i = 1; i < 100; i++)
        {
            string file = i == 1 ? name + ext : $"{name} ({i}){ext}";
            if (!File.Exists(file) && !Directory.Exists(file)) return SaveOne(s, file, formats);
        }
        return new(null, null, null, "trop de rapports portent déjà ce nom dans ce dossier");
    }

    /// Dossier prêt à recevoir un rapport ? Un petit fichier à nous y est créé puis retiré. Null : oui.
    public static string? Probe(string parent)
    {
        try
        {
            Directory.CreateDirectory(parent);
            using var f = new FileStream(Path.Combine(parent, Temporary()), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            f.WriteByte(0);
            f.Flush(true);
            return null;
        }
        catch (Exception e) when (Expected(e)) { return Why(e); }
    }

    static byte[] Page(ReportSnapshot s) => new UTF8Encoding(false).GetBytes(Report.Html(s));
    static string Safe(string id) => Regex.Replace(id, @"[^\w\-]", "_");
    static string Short(string id) => Safe(id) is var t && t.Length > 8 ? t[^8..] : t;
    static string Why(Exception e) => e.Message.TrimEnd('.', ' ');

    static void Write(string file, byte[] bytes, Action<byte[]> check)
    {
        using (var f = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.WriteThrough))
        {
            f.Write(bytes);
            Fault?.Invoke("écrire", file);
            f.Flush(true);
        }
        Fault?.Invoke("contrôler", file);
        var back = File.ReadAllBytes(file);
        if (!back.AsSpan().SequenceEqual(bytes)) throw new InvalidDataException("le fichier relu diffère de celui qui a été écrit");
        check(back);
    }

    /// Un antivirus tient souvent un fichier neuf un court instant.
    static void Rename(Action move)
    {
        for (int i = 0; ; i++)
        {
            try { move(); return; }
            catch (Exception e) when (i < 4 && e is UnauthorizedAccessException or IOException { HResult: unchecked((int)0x80070020) }) { Thread.Sleep(60 << i); }
        }
    }

    public static void CheckHtml(byte[] bytes, ReportSnapshot s)
    {
        string t = new UTF8Encoding(false, true).GetString(bytes);
        if (!t.StartsWith("<!DOCTYPE html>", StringComparison.Ordinal) || !t.TrimEnd().EndsWith("</html>", StringComparison.Ordinal) || !t.Contains(System.Net.WebUtility.HtmlEncode(s.Id), StringComparison.Ordinal)) throw new InvalidDataException("la page est incomplète");
    }

    public static void CheckJson(byte[] bytes, ReportSnapshot s)
    {
        var (doc, problems) = JsonRules.Read(bytes);
        using (doc)
        {
            if (doc != null) problems = [.. problems, .. Problems(doc.RootElement)];
            if (problems.Count > 0) throw new InvalidDataException($"le rapport JSON ne respecte pas son schéma ({problems[0]})");
            if (doc!.RootElement.GetProperty("reportId").GetString() != s.Id) throw new InvalidDataException("le rapport JSON porte un autre identifiant");
        }
    }

    /// Schéma, puis ce qu'un schéma ne sait pas dire : chaque repère cité existe, et n'est donné qu'une fois.
    public static List<JsonProblem> Problems(JsonElement r)
    {
        var l = JsonRules.Of(JsonRules.Report).Check(r);
        if (l.Count > 0) return l;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (string list in (string[])["campaigns", "tests", "proofs", "incidents", "recommendations", "components"])
            foreach (var x in r.GetProperty(list).EnumerateArray())
                if (!ids.Add(x.GetProperty("id").GetString()!)) l.Add(new($"$.{list}", $"repère donné deux fois : {x.GetProperty("id").GetString()}"));
        void Look(JsonElement e, string at)
        {
            if (e.ValueKind == JsonValueKind.Array) { int i = 0; foreach (var x in e.EnumerateArray()) Look(x, $"{at}[{i++}]"); return; }
            if (e.ValueKind != JsonValueKind.Object) return;
            foreach (var p in e.EnumerateObject())
            {
                string here = $"{at}.{p.Name}";
                if (p.Name is "testId" or "campaignId") Cite(p.Value, here);
                else if (p.Name is "testIds" or "proofIds" or "incidentIds" or "adviceIds" or "testsWithoutWindowsLog") foreach (var x in p.Value.EnumerateArray()) Cite(x, here);
                else Look(p.Value, here);
            }
        }
        void Cite(JsonElement v, string at) { if (v.ValueKind == JsonValueKind.String && !ids.Contains(v.GetString()!)) l.Add(new(at, $"repère inconnu : {v.GetString()}")); }
        Look(r, "$");
        return l;
    }

    // ---- Restes d'un export coupé

    /// Restes laissés par cette application, dont le programme a disparu. Seuls nos noms exacts sont touchés ; un dossier qui contient autre chose est laissé.
    internal static void Clean(string parent)
    {
        try
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(parent, ".saumon-rapport-*.tmp").ToList())
                if (Ours.Match(Path.GetFileName(path)) is { Success: true } m && !Alive(m.Groups["pid"].Value, m.Groups["at"].Value)) Drop(path);
        }
        catch (Exception e) when (Expected(e)) { }
    }

    static bool Alive(string pid, string at)
    {
        if (!int.TryParse(pid, out int id)) return false;
        try { using var p = Process.GetProcessById(id); return p.StartTime.ToUniversalTime().Ticks.ToString() == at; }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return true; } // impossible de savoir : on n'y touche pas
    }

    static void Drop(string path)
    {
        try
        {
            if (File.Exists(path)) { File.Delete(path); return; }
            if (!Directory.Exists(path) || new DirectoryInfo(path).LinkTarget != null) return;
            foreach (var f in Directory.GetFiles(path)) if (Regex.IsMatch(Path.GetFileName(f), @"^rapport-[\w\-]+\.(html|json)$")) File.Delete(f);
            Directory.Delete(path); // refusé s'il reste un fichier qui n'est pas à nous
        }
        catch (Exception e) when (Expected(e)) { }
    }
}
