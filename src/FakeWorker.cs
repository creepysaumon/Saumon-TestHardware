// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Text;
using System.Text.Json;
using Saumon.Core;
using Saumon.Workers;

namespace Saumon;

/// Consigne d'un processus factice de la recette, lue dans un fichier privé.
public sealed class FakeSpec
{
    /// Support simulé : numéro, modèle, numéro de série, empreinte du volume, espace libre au lancement.
    public int Number { get; set; }
    public string Model { get; set; } = "";
    public string Serial { get; set; } = "";
    public string Volume { get; set; } = "";
    public long Free { get; set; }
    /// Journal des écritures simulées : seule mesure des octets soumis par la recette.
    public string Ledger { get; set; } = "";
    /// Octets écrits avant une disparition brutale ; null : fin normale.
    public long? CrashAfter { get; set; }
    /// Bilan falsifié : « sans envoi » (compteur absent) ou « double » (deux bilans).
    public string Lie { get; set; } = "";
    /// Comportement scénarisé, à la place du test disque : processus de charge fictif, sans aucun calcul.
    public FakeScript? Script { get; set; }
}

/// Vie d'un processus de charge fictif. Les heures sont absolues : elles visent un instant précis d'une phase du coordinateur.
public sealed class FakeScript
{
    /// Temps de préparation avant le premier travail, en secondes.
    public double Compile { get; set; } = 0.1;
    public DateTime? ExitAt { get; set; }
    /// Fin normale, bilan envoyé.
    public DateTime? DoneAt { get; set; }
    /// Code de sortie de cette fin spontanée.
    public int Code { get; set; } = unchecked((int)0xC0000005);
    /// Ce qui suit la demande d'arrêt : disparition brutale, attente, silence, dernier message d'erreur, ou aucune réponse.
    public bool CrashOnStop { get; set; }
    public double StopDelay { get; set; }
    public bool Mute { get; set; }
    public bool LateError { get; set; }
    public bool IgnoreStop { get; set; }
    /// Ferme sa sortie à cette heure et continue de tourner.
    public DateTime? CutAt { get; set; }
    /// Se tait et ne répond plus, ce délai après son premier travail : un démarrage lent ne se confond pas avec un blocage.
    public double? FreezeAfter { get; set; }
    /// Lignes envoyées telles quelles au démarrage.
    public string Raw { get; set; } = "";
    public string StdErr { get; set; } = "";
    /// Dernier message, envoyé tel quel à la place du bilan vide.
    public string Final { get; set; } = "";
    /// Code de sortie qui accompagne ce dernier message.
    public int EndCode { get; set; }
    /// Conclut dès qu'on lui demande de confirmer un écart, comme le vrai test du processeur.
    public bool Confirms { get; set; }
}

/// Processus de test factice : vrais arguments, vrai protocole, vrai moteur de test, mais support simulé. Aucun lecteur n'est ouvert.
/// Lancé seulement par la recette (« --faux-worker consigne.json disk … »).
public static class FakeWorker
{
    public static int Run(string file, string kind, string[] args)
    {
        Native.SetErrorMode(0x8003);
        var spec = JsonSerializer.Deserialize<FakeSpec>(File.ReadAllText(file))!;
        var o = Console.OpenStandardOutput();
        if (spec.Script is { } script) return Play(script, kind, o);
        int code = Disk(spec, args, o, listen: true).Code;
        return kind == "disk" ? code : 3;
    }

    static int Play(FakeScript s, string kind, Stream o)
    {
        bool stop = false, paused = kind == "disk";
        object gate = new();
        var input = new Thread(() =>
        {
            while (Console.In.ReadLine() is { } line) { if (line == "stop" || line == "confirm" && s.Confirms) break; if (line == "read") paused = false; else if (line == "rest") paused = true; }
            Volatile.Write(ref stop, true);
        }) { IsBackground = true };
        input.Start();
        void Send(string line)
        {
            lock (gate) try { o.Write(Encoding.UTF8.GetBytes(line + "\n")); o.Flush(); } catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        }
        if (s.Raw != "") Send(s.Raw);
        if (s.StdErr != "") { Console.Error.WriteLine(s.StdErr); Console.Error.Flush(); }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        long beat = 0;
        bool ready = false;
        double worked = 0;
        while (!Volatile.Read(ref stop) || s.IgnoreStop)
        {
            if (DateTime.UtcNow >= s.ExitAt) return s.Code;
            if (DateTime.UtcNow >= s.DoneAt) break;
            if (DateTime.UtcNow >= s.CutAt) { s.CutAt = null; lock (gate) { o.Dispose(); Native.CloseStandardOutput(); } }
            if (sw.Elapsed.TotalSeconds >= s.Compile)
            {
                if (!ready) { ready = true; worked = sw.Elapsed.TotalSeconds; Send(new Msg { T = "step", Text = kind == "disk" ? "T:\\ jeu de données prêt" : "travail factice" }.ToJson()); }
                if (!paused && !(sw.Elapsed.TotalSeconds >= worked + s.FreezeAfter)) Send(new Msg { T = "progress", Beat = ++beat }.ToJson());
            }
            Thread.Sleep(20);
        }
        if (s.CrashOnStop) return unchecked((int)0xC0000005);
        Thread.Sleep((int)(s.StopDelay * 1000));
        if (s.LateError) { Send(new Msg { T = "error", Component = kind, Text = "dernier écart", Fault = new CpuFault() }.ToJson()); Send(new Msg { T = "done", P = 1 }.ToJson()); return 2; }
        if (!s.Mute) Send(s.Final != "" ? s.Final : new Msg { T = "done" }.ToJson());
        return s.EndCode;
    }

    /// Vrai test disque sur le support simulé. listen : arrêt demandé par l'entrée standard, comme un vrai processus.
    public static (DiskSummary? Sum, int Code, List<string> Lines) Disk(FakeSpec spec, string[] args, Stream? output, bool listen = false)
    {
        var ms = new MemoryStream();
        using var ctx = new WorkerContext(args, ms);
        if (listen) new Thread(() => { Console.In.ReadLine(); ctx.Stop = true; }) { IsBackground = true }.Start();
        DiskSummary? sum = null;
        int code = 3;
        try { sum = DiskTest.Run(ctx, new SimSite(spec)); code = WorkerHost.Code(ctx.Errors, null, null, sum); }
        catch (Exception e) when (e is NotSupportedException or ArgumentException) { ctx.Send(new Msg { T = "skip", Text = e.Message }); }
        if (sum != null) ctx.Send(new Msg { T = "done", Disk = sum });
        var lines = Encoding.UTF8.GetString(ms.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (spec.Lie == "sans envoi") lines = lines.Select(l => System.Text.RegularExpressions.Regex.Replace(l, "\"Submitted\":\\d+,", "")).ToList();
        if (spec.Lie == "double" && sum != null) lines.Add(lines[^1]);
        foreach (var l in lines) output?.Write(Encoding.UTF8.GetBytes(l + "\n"));
        output?.Flush();
        // Bilan tel que l'application le recevrait, après le passage par le protocole.
        return (lines.Select(Msg.Parse).LastOrDefault(m => m?.Disk != null)?.Disk, code, lines);
    }

    sealed class SimSite(FakeSpec s) : DiskSite
    {
        SimFile? _io;
        public override Native.DiskId? Disk(string root) => new(s.Number, s.Model, "", 17, s.Serial);
        public override bool Spread(string root) => false;
        public override string Volume(string root) => s.Volume;
        public override int? Health(int disk) => 0;
        public override Native.NvmeHealth? Nvme(int disk) => null;
        public override long Free(string root) => s.Free;
        public override long Reserve(string root) => 5L << 30;
        public override (int, int, int)? Alignment(string root) => (512, 4096, 0);
        public override PatternFill Fill => (buf, _, _, _) => buf.Clear();
        public override DiskFile Open(string root, string? folder, (int Logical, int Physical, int Offset)? align)
        {
            Note($"ouvert\t{folder ?? root}");
            _io = new SimFile(this, s);
            return new DiskFile(_io, _io, s.Volume, "NTFS simulé");
        }
        public override IDiskClock Clock(WorkerContext ctx) => new Ticks(ctx, _io!);
        public override TextReader Commands() => new OnlyRead();
        public void Note(string line) => File.AppendAllText(s.Ledger, line + "\n");
    }

    /// Fichier simulé : rien n'est gardé, les octets soumis sont comptés. Dès la première passe complète, le temps simulé saute à la fin.
    sealed class SimFile(SimSite site, FakeSpec s) : IDiskIo, IDisposable
    {
        public double Now;
        long _sent, _reads;
        public int LogicalSector => 512;
        public int PhysicalSector => 4096;
        public int Write(long at, ReadOnlySpan<byte> data)
        {
            Now += 0.02;
            _sent += data.Length;
            if (_sent >= s.CrashAfter) { Dispose(); Environment.Exit(unchecked((int)0xC0000005)); }
            return data.Length;
        }
        public int Read(long at, Span<byte> data) { Now += ++_reads <= _sent / DiskEngine.Block ? 0.01 : 1; data.Clear(); return data.Length; }
        public string? Check() { if (_sent > 0 && _reads > _sent / DiskEngine.Block) Now += 10_000; return null; }
        public long? Free() => s.Free - _sent;
        public void Dispose() => site.Note($"envoyé\t{_sent}");
    }

    sealed class Ticks(WorkerContext ctx, SimFile io) : IDiskClock
    {
        public double Elapsed => io.Now;
        public bool Stop => ctx.Stop;
        public void Wait(double until) { if (!Stop) Thread.Sleep(5); }
    }

    /// Coordinateur simulé du mode serve : autorise les relectures, puis ne dit plus rien.
    sealed class OnlyRead : TextReader
    {
        bool _said;
        public override string? ReadLine() { if (!_said) { _said = true; return "read"; } Thread.Sleep(60_000); return null; }
    }
}
