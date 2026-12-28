// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Saumon.Core;

namespace Saumon.Workers;

/// Message d'un processus de test vers l'application : une ligne JSON par message.
public sealed class Msg
{
    public string T { get; set; } = "";          // progress, step, core, error, replay, note, skip, done
    public double P { get; set; }
    public string Text { get; set; } = "";
    public int Core { get; set; } = -1;
    public string State { get; set; } = "";      // pour core : run, ok, error, none (rien de vérifié)
    public string Component { get; set; } = "";  // pour error : cpu, ram, gpu, disk
    public CpuFault? Fault { get; set; }         // pour error et replay : preuve détaillée d'un écart du processeur
    public CpuSummary? Cpu { get; set; }         // pour done : résumé unique du test processeur
    public GpuFault? Gpu { get; set; }           // pour error : preuve détaillée d'un écart d'une carte graphique
    public string? Kind { get; set; }            // pour error : nature (stall, data, io), si le test la connaît
    public List<GpuSummary>? Gpus { get; set; }  // pour done : un bilan par carte testée
    public List<GpuDevice>? Inventory { get; set; } // pour inventory : cartes vues
    public DiskSummary? Disk { get; set; }       // pour done : bilan du test disque
    public DiskFault? DiskFault { get; set; }    // pour error et replay : preuve d'un écart du test disque
    public RamSummary? Ram { get; set; }         // pour done : bilan du test de la mémoire vive
    public RamFault? RamFault { get; set; }      // pour error et replay : preuve d'un écart de mémoire
    /// Pour progress : travail réellement terminé. Le minuteur peut continuer alors qu'un appel au pilote reste bloqué.
    public long Beat { get; set; }
    /// Pour progress : relectures séquentielles complètes du disque, ou échanges vérifiés avec la carte graphique, et temps passé dans ces seuls accès.
    public long? ReadBytes { get; set; }
    public double? ReadSeconds { get; set; }
    /// Processus d'où vient ce message ; posé par l'application qui le lit, jamais transmis.
    [JsonIgnore] public string From { get; set; } = "";

    static readonly JsonSerializerOptions Opt = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    public string ToJson() => JsonSerializer.Serialize(this, Opt);
    public static Msg? Parse(string line)
    {
        try
        {
            if (!line.StartsWith('{') || JsonSerializer.Deserialize<Msg>(line, Opt) is not { } m) return null;
            // Un texte nul dans un message abîmé ne doit pas faire tomber l'application qui le lit.
            m.T ??= ""; m.Text ??= ""; m.State ??= ""; m.Component ??= "";
            return m;
        }
        catch (JsonException) { return null; }
    }
}

public sealed class WorkerContext : IDisposable
{
    readonly object _gate = new();
    readonly Stream _out;
    readonly ManualResetEvent _halt = new(false);
    readonly Stopwatch _sw = Stopwatch.StartNew();
    readonly Dictionary<string, string> _args = [];
    int _errors;
    long _beat, _readBytes;
    double _readSeconds;
    volatile bool _stop;
    double _stopAt = -1;
    const int MaxReported = 200;

    /// Une fois demandé, l'arrêt est définitif et réveille les attentes.
    /// Demandé après la fin du travail, il est sans effet : une exception sur le fil qui écoute les commandes fermerait tout le processus.
    public bool Stop
    {
        get => _stop;
        set
        {
            if (!value || _stop) return;
            Interlocked.CompareExchange(ref _stopAt, Elapsed, -1);
            _stop = true;
            try { _halt.Set(); } catch (ObjectDisposedException) { }
        }
    }
    /// Conclure maintenant : les écarts déjà relevés sont rejoués, puis le bilan est rendu. Sans effet sur un test sans rejeu.
    public bool Conclude { get => _conclude; set => _conclude |= value; }
    volatile bool _conclude;
    /// Instant de la première demande d'arrêt, pour mesurer le délai de prise en compte.
    public double? StopRequested => _stopAt >= 0 ? _stopAt : null;
    /// Signale une opération terminée : les attentes du pilote ne font pas avancer ce compteur.
    public void Tick() => Interlocked.Increment(ref _beat);
    public long Beats => Interlocked.Read(ref _beat);
    /// Relecture séquentielle ou échange avec la carte terminé, pour mesurer un débit sans y mêler préparation, petits accès ni pauses.
    public void SequentialRead(long bytes, double seconds) { lock (_gate) { _readBytes += bytes; _readSeconds += seconds; } }
    public double Seconds { get; }
    /// Injection volontaire d'erreurs, pour vérifier que le test sait les voir.
    public bool Inject { get; }
    public int Errors => _errors;
    /// Erreurs comptées mais non détaillées, au-delà du plafond de messages.
    public int Omitted => Math.Max(0, _errors - MaxReported);
    public double Elapsed => _sw.Elapsed.TotalSeconds;
    public bool Expired => Stop || Elapsed >= Seconds;

    public WorkerContext(string[] args, Stream? output = null)
    {
        _out = output ?? Console.OpenStandardOutput();
        foreach (var a in args.Select(a => a.Split('=', 2)))
            if (!_args.TryAdd(a[0], a.Length > 1 ? a[1] : "")) throw new ArgumentException($"Argument répété : {a[0]}");
        Seconds = Number("seconds", 60);
        if (Seconds <= 0 || Seconds > 86400) throw new ArgumentException($"Durée refusée : {Arg("seconds", "")} s (entre 0 et 86 400)");
        Inject = _args.ContainsKey("inject");
    }
    public void Dispose() => _halt.Dispose();

    public string Arg(string key, string def) => _args.TryGetValue(key, out var v) ? v : def;
    public IEnumerable<string> Keys => _args.Keys;
    public double Number(string key, double def) => !_args.TryGetValue(key, out var v) ? def
        : double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : throw new ArgumentException($"Nombre illisible : {key}={v}");
    public ulong Integer(string key, ulong def) => !_args.TryGetValue(key, out var v) ? def
        : ulong.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : throw new ArgumentException($"Entier positif attendu : {key}={v}");

    /// Attend une date du chronomètre sans occuper le processeur ; l'arrêt interrompt l'attente.
    public void Wait(double until)
    {
        for (double left; !_stop && (left = until - Elapsed) > 0;) _halt.WaitOne((int)Math.Min(60_000, Math.Ceiling(left * 1000)));
    }

    public void Send(Msg m)
    {
        var bytes = Encoding.UTF8.GetBytes(m.ToJson() + "\n");
        lock (_gate)
        {
            try { _out.Write(bytes); _out.Flush(); }
            catch (IOException) { Stop = true; }
        }
    }
    public void Progress()
    {
        var m = new Msg { T = "progress", P = Math.Min(1, Elapsed / Seconds), Beat = Beats };
        lock (_gate) if (_readBytes > 0) (m.ReadBytes, m.ReadSeconds) = (_readBytes, _readSeconds);
        Send(m);
    }
    public void Step(string text) => Send(new Msg { T = "step", Text = text });
    public void Note(string text) => Send(new Msg { T = "note", Text = text });
    public void Core(int core, string state) => Send(new Msg { T = "core", Core = core, State = state });
    public void Error(string component, string text, int core = -1, CpuFault? fault = null, GpuFault? gpu = null, string? kind = null, DiskFault? disk = null, RamFault? ram = null)
    {
        if (Interlocked.Increment(ref _errors) <= MaxReported)
            Send(new Msg { T = "error", Component = component, Text = text, Core = core, Fault = fault, Gpu = gpu, Kind = kind, DiskFault = disk, RamFault = ram });
    }
}

public static class WorkerHost
{
    /// Codes de sortie : 0 = test complet sans défaut, 2 = défauts trouvés, 3 = test impossible ou incomplet. Tout autre code = plantage.
    public static int Run(string kind, string[] args)
    {
        Native.SetErrorMode(0x8003); // pas de boîte de dialogue en cas de plantage
        WorkerContext ctx;
        try { ctx = new WorkerContext(args); }
        catch (ArgumentException e) { return Refuse(e.Message); } // rien n'est lancé sur une demande douteuse
        Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;

        // L'application tient l'entrée standard ouverte : si elle se ferme, le test s'arrête proprement.
        // Le disque en mode serve lit lui-même ses commandes (read, rest, stop) sur cette entrée.
        if (ctx.Arg("standalone", "non") == "non" && !(kind == "disk" && ctx.Arg("mode", "full") == "serve"))
            new Thread(() =>
            {
                using var r = new StreamReader(Console.OpenStandardInput());
                while (r.ReadLine() == "confirm") ctx.Conclude = true;
                ctx.Stop = true;
            }) { IsBackground = true }.Start();

        using var timer = new Timer(_ => ctx.Progress(), null, 250, 250);
        CpuSummary? cpu = null;
        List<GpuSummary>? gpus = null;
        DiskSummary? disk = null;
        RamSummary? ram = null;
        try
        {
            switch (kind)
            {
                case "cpu": cpu = CpuTest.Run(ctx); break;
                case "ram": ram = MemoryTest.Run(ctx); break;
                case "gpu": gpus = GpuTest.Run(ctx); break;
                case "disk": disk = DiskTest.Run(ctx); break;
                default: throw new NotSupportedException($"Test inconnu : {kind}");
            }
        }
        catch (Exception e) when (e is NotSupportedException or DllNotFoundException or OutOfMemoryException or ArgumentException or InvalidDataException or InconclusiveException
            || kind == "disk" && e is IOException or UnauthorizedAccessException)
        {
            ctx.Send(new Msg { T = "skip", Text = e is DllNotFoundException ? "OpenCL n'est pas installé (pilote graphique manquant ?)." : e.Message });
            return ctx.Errors > 0 ? 2 : 3;
        }
        if (cpu is { Complete: false } && !ctx.Stop) ctx.Send(new Msg { T = "skip", Text = "Test processeur incomplet. " + string.Join(". ", cpu.Missing) });
        if (kind == "gpu" && ctx.Arg("mode", "full") == "list") { ctx.Send(new Msg { T = "done" }); return 0; }
        if (disk is { Complete: false } && !ctx.Stop) ctx.Send(new Msg { T = "skip", Text = $"Test disque incomplet : {string.Join(" ; ", disk.Missing)}" });
        if (ram is { Complete: false } && !ctx.Stop) ctx.Send(new Msg { T = "skip", Text = $"Test de la mémoire incomplet : {string.Join(" ; ", ram.Missing.Count > 0 ? ram.Missing : [ram.End])}" });
        ctx.Send(new Msg { T = "done", P = ctx.Errors, Cpu = cpu, Gpus = gpus, Disk = disk, Ram = ram });
        // Carte graphique : 0 seulement si chaque carte demandée a terminé son plan. Un rejeu n'est jamais un plan complet.
        return Code(ctx.Errors, cpu, gpus, disk, ram);
    }

    /// 0 : plan demandé complet sans écart ; 2 : écarts détectés ; 3 : essai impossible, incohérent ou incomplet. Un rejeu terminé sans écart vaut 0.
    public static int Code(int errors, CpuSummary? cpu, List<GpuSummary>? gpus, DiskSummary? disk = null, RamSummary? ram = null)
    {
        // Mémoire : une erreur volontaire vaut 2 comme un vrai écart ; une référence contredite rend l'essai non concluant.
        if (ram != null) return ram.Faults + ram.Injected > 0 ? 2 : ram.Complete ? 0 : 3;
        bool gpuIncomplete = gpus != null && (gpus.Count == 0 || gpus.Any(g => g.Mode == "replay" ? g.End != GpuSummary.Done : !g.Complete));
        // Disque : un écart observé avec une référence de l'hôte douteuse n'est pas une erreur démontrée du disque.
        int real = errors - (disk?.ReferenceFaults ?? 0);
        return real > 0 ? 2 : cpu is { Complete: false } || gpuIncomplete || disk is { Complete: false } || disk?.ReferenceFaults > 0 ? 3 : 0;
    }

    internal static int Refuse(string why)
    {
        using var o = Console.OpenStandardOutput();
        o.Write(Encoding.UTF8.GetBytes(new Msg { T = "skip", Text = why }.ToJson() + "\n"));
        return 3;
    }
}
