// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Saumon.Workers;

/// Message d'un processus de test vers l'application : une ligne JSON par message.
public sealed class Msg
{
    public string T { get; set; } = "";          // progress, step, core, error, note, skip, done
    public double P { get; set; }
    public string Text { get; set; } = "";
    public int Core { get; set; } = -1;
    public string State { get; set; } = "";      // pour core : run, ok, error
    public string Component { get; set; } = "";  // pour error : cpu, ram, gpu, disk

    static readonly JsonSerializerOptions Opt = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public string ToJson() => JsonSerializer.Serialize(this, Opt);
    public static Msg? Parse(string line)
    {
        try { return line.StartsWith('{') ? JsonSerializer.Deserialize<Msg>(line, Opt) : null; }
        catch (JsonException) { return null; }
    }
}

public sealed class WorkerContext
{
    readonly object _gate = new();
    readonly Stream _out = Console.OpenStandardOutput();
    readonly Stopwatch _sw = Stopwatch.StartNew();
    readonly Dictionary<string, string> _args;
    int _errors;
    const int MaxReported = 200;

    public volatile bool Stop;
    public double Seconds { get; }
    /// Injection volontaire d'erreurs, pour vérifier que le test sait les voir.
    public bool Inject { get; }
    public int Errors => _errors;
    public double Elapsed => _sw.Elapsed.TotalSeconds;
    public bool Expired => Stop || Elapsed >= Seconds;

    public WorkerContext(string[] args)
    {
        _args = args.Select(a => a.Split('=', 2)).ToDictionary(a => a[0], a => a.Length > 1 ? a[1] : "");
        Seconds = Number("seconds", 60);
        Inject = _args.ContainsKey("inject");
    }

    public string Arg(string key, string def) => _args.TryGetValue(key, out var v) ? v : def;
    public double Number(string key, double def) => _args.TryGetValue(key, out var v) ? double.Parse(v, CultureInfo.InvariantCulture) : def;

    public void Send(Msg m)
    {
        var bytes = Encoding.UTF8.GetBytes(m.ToJson() + "\n");
        lock (_gate)
        {
            try { _out.Write(bytes); _out.Flush(); }
            catch (IOException) { Stop = true; }
        }
    }
    public void Progress() => Send(new Msg { T = "progress", P = Math.Min(1, Elapsed / Seconds) });
    public void Step(string text) => Send(new Msg { T = "step", Text = text });
    public void Note(string text) => Send(new Msg { T = "note", Text = text });
    public void Core(int core, string state) => Send(new Msg { T = "core", Core = core, State = state });
    public void Error(string component, string text, int core = -1)
    {
        if (Interlocked.Increment(ref _errors) <= MaxReported)
            Send(new Msg { T = "error", Component = component, Text = text, Core = core });
    }
}

public static class WorkerHost
{
    /// Codes de sortie : 0 = aucun défaut, 2 = défauts trouvés, 3 = test impossible. Tout autre code = plantage.
    public static int Run(string kind, string[] args)
    {
        Native.SetErrorMode(0x8003); // pas de boîte de dialogue en cas de plantage
        var ctx = new WorkerContext(args);
        Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;

        // L'application tient l'entrée standard ouverte : si elle se ferme, le test s'arrête proprement.
        if (ctx.Arg("standalone", "non") == "non")
            new Thread(() =>
            {
                using var r = new StreamReader(Console.OpenStandardInput());
                r.ReadLine();
                ctx.Stop = true;
            }) { IsBackground = true }.Start();

        using var timer = new Timer(_ => ctx.Progress(), null, 250, 250);
        try
        {
            switch (kind)
            {
                case "cpu": CpuTest.Run(ctx); break;
                case "ram": MemoryTest.Run(ctx); break;
                case "gpu": GpuTest.Run(ctx); break;
                case "disk": DiskTest.Run(ctx); break;
                default: throw new NotSupportedException($"Test inconnu : {kind}");
            }
        }
        catch (Exception e) when (e is NotSupportedException or DllNotFoundException or OutOfMemoryException)
        {
            ctx.Send(new Msg { T = "skip", Text = e is DllNotFoundException ? "OpenCL n'est pas installé (pilote graphique manquant ?)." : e.Message });
            return ctx.Errors > 0 ? 2 : 3;
        }
        ctx.Send(new Msg { T = "done", P = ctx.Errors });
        return ctx.Errors > 0 ? 2 : 0;
    }
}
