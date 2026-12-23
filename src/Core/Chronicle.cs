// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Saumon.Core;

/// Une transition d'un essai. Jamais de chemin, de numéro de série, d'argument complet ni de contenu de mémoire.
public sealed class ChronicleLine
{
    /// Essai concerné ; même repère que le résultat enregistré.
    public string Run { get; set; } = "";
    public DateTime Utc { get; set; }
    /// Secondes depuis le début de l'essai, horloge monotone : un changement d'heure ne la trouble pas.
    public double At { get; set; }
    /// Processus concerné : fenêtre (l'application elle-même), cpu, ram, gpu ou disk.
    public string Role { get; set; } = "";
    public int Pid { get; set; }
    public string Mode { get; set; } = "";
    public string What { get; set; } = "";
    public string Why { get; set; } = "";
    public string? Code { get; set; }

    [JsonIgnore] public string Text => $"{Utc.ToLocalTime():HH:mm:ss} (+{At:0.0} s) {Role}{(Pid > 0 ? $" {Pid}" : "")}{(Mode != "" ? $" {Mode}" : "")} : {What}{(Why != "" ? $" ({Why})" : "")}{(Code != null ? $", code {Code}" : "")}";
}

/// Chronologie locale et bornée des transitions d'un essai, écrite jusqu'au disque : elle dit ce qui venait de se passer si l'application ou le PC disparaît.
/// Rien n'est écrit pour l'avancement ordinaire. Une écriture impossible n'arrête jamais un essai.
public sealed class Chronicle(string run)
{
    const int PerRun = 400, Kept = 1200;
    static readonly JsonSerializerOptions Opt = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };
    static readonly object Gate = new();
    static string File => Path.Combine(Store.Dir, "chronologie.jsonl");
    readonly Stopwatch _sw = Stopwatch.StartNew();
    readonly Dictionary<string, int> _count = [];
    int _lines;

    /// max : nombre de lignes gardées pour cette sorte de transition, afin qu'un relevé périodique ne remplisse pas le fichier.
    public void Add(string what, string role = "fenêtre", int pid = 0, string mode = "", string why = "", int? code = null, int max = PerRun)
    {
        lock (Gate)
        {
            int n = _count[what] = _count.GetValueOrDefault(what) + 1;
            if (n > max || _lines >= PerRun) return;
            _lines++;
            var line = new ChronicleLine
            {
                Run = run, Utc = DateTime.UtcNow, At = Math.Round(_sw.Elapsed.TotalSeconds, 3), Role = role, Pid = pid == 0 && role == "fenêtre" ? Environment.ProcessId : pid,
                Mode = mode, What = what, Why = GpuText.Clean(why, 200), Code = code is { } c ? $"{(uint)c:X8}" : null,
            };
            try
            {
                Directory.CreateDirectory(Store.Dir);
                if (_lines == 1) Trim();
                using var f = new FileStream(File, FileMode.Append, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough);
                f.Write(JsonSerializer.SerializeToUtf8Bytes(line, Opt));
                f.WriteByte((byte)'\n');
                f.Flush(true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// Au début d'un essai : seules les dernières lignes sont gardées.
    static void Trim()
    {
        if (!System.IO.File.Exists(File)) return;
        var all = System.IO.File.ReadAllLines(File);
        if (all.Length <= Kept) return;
        System.IO.File.WriteAllLines(File + ".tmp", all[^(Kept - PerRun)..]);
        System.IO.File.Move(File + ".tmp", File, true);
    }

    /// Dernières transitions notées pour un essai. Une ligne coupée par un arrêt brutal est ignorée.
    public static List<ChronicleLine> Of(string run)
    {
        if (run == "") return [];
        try
        {
            if (!System.IO.File.Exists(File)) return [];
            return System.IO.File.ReadAllLines(File).Select(Parse).OfType<ChronicleLine>().Where(l => l.Run == run).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    static ChronicleLine? Parse(string line)
    {
        try { return JsonSerializer.Deserialize<ChronicleLine>(line, Opt); }
        catch (JsonException) { return null; }
    }
}
