// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Diagnostics;
using System.Globalization;
using System.Text;
using Saumon.Workers;

namespace Saumon.Core;

public sealed partial class TestRunner
{
    /// Parcours carte mère sollicité : un coordinateur, des processus bornés, un seul processus disque. Jamais de crédit individuel.
    TestResult RunBoard(TestDef test, TestResult res, List<TestResult> history, CancellationToken stop)
    {
        var running = new RunningTest { Id = test.Id, Key = test.Key, Title = test.Title, Start = res.Start, Step = "Préparation", Profile = test.Profile, Planned = test.Seconds };
        Store.SaveRunning(running);
        var nodes = Topology.Read();
        var disk = test.BoardDisk is { } key ? disks.FirstOrDefault(d => d.Key == key) : null;
        string? diskWhy = test.BoardDiskWhy == "" ? null : test.BoardDiskWhy, diskArgs = null;
        long granted = 0;
        Native.NvmeHealth? before = null;
        if (disk != null)
        {
            before = Native.ReadNvmeHealth(disk.Number);
            var last = history.LastOrDefault(r => r.Key == disk.Key && r.Disk?.After != null)?.Disk?.After ?? disk.Nvme;
            if (DiskSafety.WriteBlock(disk, before ?? disk.Nvme, last) is { } why) diskWhy = why;
            else
            {
                // Parcours seul : au plus 2 Gio préparés ; budget partagé avec le test SSD du même support, jamais un second budget.
                Budget.Cap(disk.Key, 2L << 30);
                granted = Budget.Reserve(disk.Key, 2L << 30);
                if (granted < DiskTest.MinBytes) { Budget.Settle(disk.Key, granted, 0); diskWhy = "budget d'écriture de la campagne épuisé pour ce support"; }
                else diskArgs = BoardDiskArgs(disk.TestPath, granted);
            }
        }
        var phases = BoardPlan.Build(test.Seconds, test.BoardGpu == null ? test.BoardGpuWhy : null, diskArgs == null ? diskWhy ?? "SSD non exercé" : null);
        var launcher = new ProcessLauncher(m => Message?.Invoke(test, m));
        var watchClock = Stopwatch.StartNew();
        double nextCheck = 0;
        string? Watch()
        {
            if (disk == null || diskArgs == null || watchClock.Elapsed.TotalSeconds < nextCheck) return null;
            nextCheck = watchClock.Elapsed.TotalSeconds + 10;
            if (!Directory.Exists(disk.TestPath)) return "le support de stockage a disparu";
            return Native.ReadNvmeHealth(disk.Number) is { CriticalWarning: not 0 } h ? $"alerte critique du SSD pendant le parcours ({string.Join(", ", h.Warnings)})" : null;
        }
        var campaign = new BoardCampaign(launcher, new RealClock(stop))
        {
            StallSeconds = StallSeconds, CpuCores = HalfCores(), GpuDevice = test.BoardGpu, DiskArgs = diskArgs, Watch = Watch,
        };
        running.Step = "Parcours carte mère et interconnexions";
        Store.SaveRunning(running);
        var sum = campaign.Run(phases, test.Profile ?? "");
        sum.Topology = Topology.Describe(nodes, disks);
        if (disk != null && diskArgs != null)
        {
            // Une écriture d'issue inconnue reste décomptée.
            Budget.Settle(disk.Key, granted, launcher.DiskDone?.Submitted);
            if (launcher.DiskDone is { } dd) sum.Limits.Add($"SSD : jeu de données de {DiskSummary.Size(dd.Written)}, {dd.Coverage}");
        }
        res.Board = sum;
        res.Seconds = (DateTime.Now - res.Start).TotalSeconds;
        res.LastStep = running.Step;
        Thread.Sleep(500);
        BoardConclude(res, campaign.Errors, disk?.Key, EventHistory.Read(res.Start, disks), DateTime.Now);
        return res;
    }

    public static string BoardDiskArgs(string root, long bytes) =>
        FormattableString.Invariant($"path={root} sizegb={bytes / (double)(1L << 30):0.###} maxgb={bytes / (double)(1L << 30):0.###} mode=serve");

    static string HalfCores()
    {
        int n = Math.Max(1, Native.Cores().Count / 2);
        return string.Join(",", Enumerable.Range(0, n));
    }

    /// Statut du parcours : écarts rangés sous leur composant, aucun crédit individuel, un parcours partiel ne conclut rien.
    public static void BoardConclude(TestResult res, IEnumerable<(string Path, Msg Msg)> errors, string? diskKey, EventHistory seen, DateTime end)
    {
        foreach (var (path, m) in errors)
        {
            string where = path == "disk" ? diskKey ?? "platform" : path == "gpu" && m.Component.StartsWith("gpu:", StringComparison.Ordinal) ? m.Component : path;
            res.Errors.Add(new TestError(where, m.Text, m.Core) { Fault = m.Fault, Gpu = m.Gpu, Kind = m.Kind, Disk = m.DiskFault });
        }
        var events = seen.Events.Where(e => e.Weight >= 2 && e.Time >= res.Start && e.Time <= end).ToList();
        if (events.Count > 0) res.Windows = events;
        foreach (var g in events.GroupBy(e => e.Text)) res.Notes.Add($"Signalé par Windows pendant le parcours : {g.Key}" + (g.Count() > 1 ? $", {g.Count()} fois" : ""));
        var b = res.Board!;
        bool real = res.Errors.Any(e => e.Fault?.Origin != CpuFault.Injection && e.Gpu?.Origin != CpuFault.Injection && e.Disk?.Origin is not (CpuFault.Injection or DiskFault.Reference) && e.Kind != "stall");
        res.Status = real ? TestStatus.Errors : b.Stopped ? TestStatus.Stopped : b.Complete && events.Count == 0 ? TestStatus.Ok : TestStatus.Skipped;
        res.Credit = 0;
        if (b.Halt != "") res.Notes.Add(b.Verdict);
    }

    /// Horloge réelle : arrêt demandé par l'utilisateur, attente par pas.
    sealed class RealClock(CancellationToken stop) : IBoardClock
    {
        readonly Stopwatch _sw = Stopwatch.StartNew();
        public double Now => _sw.Elapsed.TotalSeconds;
        public bool Stop => stop.IsCancellationRequested;
        public void Sleep(double seconds) => stop.WaitHandle.WaitOne(TimeSpan.FromSeconds(seconds));
    }

    /// Vrais processus de test, lancés avec les mêmes arguments que la ligne de commande. Leur entrée standard reste ouverte : si l'application disparaît, ils s'arrêtent.
    sealed class ProcessLauncher(Action<Msg> forward) : IBoardLauncher
    {
        public DiskSummary? DiskDone { get; private set; }
        public IBoardWorker Start(string kind, string args, int seconds)
        {
            var psi = new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8,
            };
            foreach (var a in (string[])["--worker", kind, $"seconds={seconds.ToString(CultureInfo.InvariantCulture)}", .. args.Split(' ', StringSplitOptions.RemoveEmptyEntries)]) psi.ArgumentList.Add(a);
            var w = new ProcessWorker(kind, Process.Start(psi)!, forward, d => DiskDone = d);
            return w;
        }
    }

    sealed class ProcessWorker : IBoardWorker
    {
        readonly Process _p;
        readonly Stopwatch _clock = Stopwatch.StartNew();
        readonly List<Msg> _errors = [];
        long _beat;
        public string Kind { get; }
        public double? FirstBeat { get; private set; }
        public double LastBeat { get; private set; }
        public long Beats => Interlocked.Read(ref _beat);
        public bool Ready { get; private set; }
        public bool Exited => _p.HasExited;
        public IReadOnlyList<Msg> Errors { get { lock (_errors) return [.. _errors]; } }

        public ProcessWorker(string kind, Process p, Action<Msg> forward, Action<DiskSummary> diskDone)
        {
            Kind = kind;
            _p = p;
            new Thread(() =>
            {
                try
                {
                    while (_p.StandardOutput.ReadLine() is { } line)
                    {
                        if (Msg.Parse(line) is not { } m) continue;
                        if (m.T == "progress" && m.Beat > Interlocked.Read(ref _beat))
                        {
                            Interlocked.Exchange(ref _beat, m.Beat);
                            double now = _clock.Elapsed.TotalSeconds;
                            FirstBeat ??= now;
                            LastBeat = now;
                        }
                        if (m.T == "step" && m.Text.EndsWith("jeu de données prêt", StringComparison.Ordinal)) Ready = true;
                        if (m.T == "error") lock (_errors) if (_errors.Count < 200) _errors.Add(m);
                        if (m.T == "done" && m.Disk != null) diskDone(m.Disk);
                        forward(m);
                    }
                }
                catch (IOException) { }
            }) { IsBackground = true }.Start();
        }

        public void Send(string line)
        {
            try { if (!_p.HasExited) { _p.StandardInput.WriteLine(line); _p.StandardInput.Flush(); } }
            catch (Exception e) when (e is IOException or InvalidOperationException) { }
        }

        public void Kill()
        {
            try { if (!_p.HasExited) _p.Kill(entireProcessTree: true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
    }
}
