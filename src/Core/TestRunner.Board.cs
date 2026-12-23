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
        var running = new RunningTest { Id = test.Id, Key = test.Key, Title = test.Title, Start = res.Start, Step = "Préparation", Campaign = _campaign, Profile = test.Profile, Planned = test.Seconds };
        Store.SaveRunning(running);
        var nodes = Topology.Read();
        var disk = test.BoardDisk is { } key ? disks.FirstOrDefault(d => d.Key == key) : null;
        string? diskWhy = test.BoardDiskWhy == "" ? null : test.BoardDiskWhy, diskArgs = null;
        long granted = 0;
        Native.NvmeHealth? before = null;
        if (disk != null)
        {
            (var why, before, string tag) = Clearance(disk, history, test.DataSafe);
            if (why != null) diskWhy = why;
            else
            {
                // Parcours seul : au plus 2 Gio préparés ; budget partagé avec le test SSD du même support, jamais un second budget.
                granted = Budget.Reserve(disk.Key, Wanted(Budget, test, _next));
                if (granted < DiskTest.MinBytes) { Budget.Settle(disk.Key, granted, 0); diskWhy = "budget d'écriture de la campagne épuisé pour ce support"; }
                else diskArgs = BoardDiskArgs(disk.TestPath, granted, test.Folder, tag);
            }
        }
        var phases = BoardPlan.Build(test.Seconds, test.BoardGpu == null ? test.BoardGpuWhy : null, diskArgs == null ? diskWhy ?? "SSD non exercé" : null);
        var launcher = new ProcessLauncher(m => Message?.Invoke(test, m));
        var watchClock = Stopwatch.StartNew();
        var devices = new BoardWatch(nodes);
        double nextCheck = 10;
        string? Watch()
        {
            if (watchClock.Elapsed.TotalSeconds < nextCheck) return null;
            nextCheck = watchClock.Elapsed.TotalSeconds + 10;
            devices.See(Topology.Read(), false);
            // Incident matériel noté par Windows pendant l'essai : arrêt, sans attendre la fin. Une erreur corrigée isolée est seulement relevée.
            if (EventHistory.Read(res.Start, disks).Events.FirstOrDefault(e => e.Weight >= 2 && e.Time >= res.Start) is { } seen) return $"Windows signale un incident matériel ({seen.Text})";
            if (disk == null || diskArgs == null) return null;
            if (!Directory.Exists(disk.TestPath)) return "le support de stockage a disparu";
            return DiskSafety.Health(disk) is { CriticalWarning: not 0 } h ? $"alerte critique du SSD pendant le parcours ({string.Join(", ", h.Warnings)})" : null;
        }
        var campaign = new BoardCampaign(launcher, new RealClock(stop))
        {
            StallSeconds = StallSeconds, CpuCores = HalfCores(), GpuDevice = test.BoardGpu, DiskArgs = diskArgs, Watch = Watch,
            Entering = phase => { running.Step = phase; Store.SaveRunning(running); },
            Finished = phase => { running.Done.Add($"{phase.Name} ({phase.State})"); Store.SaveRunning(running); },
            Loaded = _ => devices.See(Topology.Read(), true),
        };
        var sum = campaign.Run(phases, test.Profile ?? "");
        devices.See(Topology.Read(), false);
        sum.Topology = [SystemInfo.BoardLine(), .. Topology.Describe(nodes, disks)];
        sum.Links = devices.Links();
        sum.Lost = devices.Lost();
        if (disk != null && diskArgs != null)
        {
            // Une écriture d'issue inconnue reste décomptée.
            Budget.Settle(disk.Key, granted, launcher.DiskDone?.Submitted);
            BoardDiskCheck(sum, launcher.DiskDone, disk.TestPath);
        }
        res.Board = sum;
        res.Seconds = (DateTime.Now - res.Start).TotalSeconds;
        res.LastStep = running.Step;
        Thread.Sleep(500);
        BoardConclude(res, campaign.Errors, disk?.Key, EventHistory.Read(res.Start, disks), DateTime.Now);
        return res;
    }

    public static string BoardDiskArgs(string root, long bytes, string folder = "", string support = "") =>
        FormattableString.Invariant($"path={root} sizegb={bytes / (double)(1L << 30):0.###} maxgb={bytes / (double)(1L << 30):0.###} mode=serve")
        + (folder != "" ? $" \"folder={folder}\"" : "") + (support != "" ? $" support={support}" : "");

    /// Bilan final du processus du SSD : sans lui, ou sans relecture complète des données préparées, le chemin du SSD reste partiel.
    public static void BoardDiskCheck(BoardSummary b, DiskSummary? d, string root)
    {
        if (d != null) b.Limits.Add($"SSD : jeu de données de {DiskSummary.Size(d.Written)}, {d.Coverage}");
        if (!b.Phases.Any(p => p.Paths.Contains("disk") && p.Actual > 0)) return;
        var why = d == null ? ["le bilan final du SSD n'a pas été reçu"] : d.Problems(root, 0);
        if (d != null && why.Count == 0 && (d.Written == 0 || d.Written < d.Planned || d.Verified < d.Written || d.Passes < 1)) why.Add("les données préparées n'ont pas toutes été relues au moins une fois");
        if (why.Count == 0) return;
        b.Limits.AddRange(why.Select(w => $"SSD : {w}, couverture partielle"));
        b.Complete = false;
        if (b.Verdict == BoardSummary.Best) b.Verdict = BoardSummary.Partial;
    }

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
        // Tous les signes de Windows comptent ici, même corrigés : ils empêchent le meilleur constat, sans désigner de composant.
        var events = seen.Events.Where(e => e.Weight >= 1 && e.Time >= res.Start && e.Time <= end).ToList();
        if (events.Count > 0) res.Windows = events;
        var b = res.Board!;
        BoardPhaseResult? During(DateTime t) => b.StartAt is { } at ? b.Phases.FirstOrDefault(p => p.Actual > 0 && t >= at.AddSeconds(p.From) && t <= at.AddSeconds(p.From + p.Actual)) : null;
        foreach (var g in events.GroupBy(e => e.Text))
        {
            var phases = g.Select(e => During(e.Time)).OfType<BoardPhaseResult>().Distinct().ToList();
            string where = phases.Count > 0 ? $", pendant {string.Join(" et ", phases.Select(p => $"« {p.Name} »"))}" : "";
            res.Notes.Add($"Signalé par Windows pendant le parcours : {g.Key}" + (g.Count() > 1 ? $", {g.Count()} fois" : "") + where);
            if (g.Count(e => During(e.Time) is { Paths.Length: > 0 }) >= 2)
                b.Hypotheses.Add($"« {g.Key} » est revenu {g.Count()} fois pendant le parcours{where} : cette piste est renforcée, sans désigner de composant. À vérifier en refaisant le même parcours après avoir contrôlé les emplacements et le BIOS");
        }
        if (!seen.Readable) b.Limits.Add("journal de Windows illisible : ses erreurs matérielles éventuelles pendant le parcours n'ont pas pu être vues");
        bool Injected(TestError e) => e.Fault?.Origin == CpuFault.Injection || e.Gpu?.Origin == CpuFault.Injection || e.Disk?.Origin == CpuFault.Injection;
        bool real = res.Errors.Any(e => !Injected(e) && e.Disk?.Origin != DiskFault.Reference && e.Kind != "stall");
        List<string> signs = [.. events.Where(e => e.Weight < 2).Select(e => e.Text).Distinct(), .. b.Lost];
        if (res.Errors.Any(e => e.Kind == "stall" && !Injected(e))) signs.Add("le SSD s'est figé plus de 3 s");
        if (b.Halt == "" && !b.Stopped)
        {
            if (events.Where(e => e.Weight >= 2).Select(e => e.Text).Distinct().ToList() is { Count: > 0 } strong)
            {
                b.Verdict = $"Windows a signalé un incident matériel pendant le parcours : {string.Join(" ; ", strong)}. {BoardCampaign.Unlocated}, aucun composant n'est désigné";
                b.Anomaly = true;
            }
            else if (signs.Count > 0 && !b.Anomaly) b.Verdict = $"Signes à surveiller pendant le parcours : {string.Join(" ; ", signs)}. {BoardCampaign.Unlocated}, aucun composant n'est désigné";
        }
        res.Status = real ? TestStatus.Errors : b.Stopped ? TestStatus.Stopped : b.Complete && !b.Anomaly && events.Count == 0 && signs.Count == 0 ? TestStatus.Ok : TestStatus.Skipped;
        res.Credit = 0;
        if (b.Halt != "") res.Notes.Add(b.Verdict);
    }

    /// Horloge réelle : arrêt demandé par l'utilisateur, attente par pas.
    sealed class RealClock(CancellationToken stop) : IBoardClock
    {
        readonly Stopwatch _sw = Stopwatch.StartNew();
        public double Now => _sw.Elapsed.TotalSeconds;
        public bool Stop => stop.IsCancellationRequested;
        public void Sleep(double seconds)
        {
            // Arrêt déjà demandé : les attentes de fin restent de vraies attentes, pas une boucle active.
            if (Stop) Thread.Sleep(TimeSpan.FromSeconds(seconds));
            else stop.WaitHandle.WaitOne(TimeSpan.FromSeconds(seconds));
        }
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
            foreach (var a in (string[])["--worker", kind, $"seconds={seconds.ToString(CultureInfo.InvariantCulture)}", .. Split(args)]) psi.ArgumentList.Add(a);
            var w = new ProcessWorker(kind, Process.Start(psi)!, forward, d => DiskDone = d);
            return w;
        }
    }

    /// Ce que disent les messages d'un processus : travail terminé, relectures, erreurs, refus. Volontairement sans horloge.
    public sealed class WorkerFeed
    {
        readonly object _gate = new();
        readonly List<Msg> _errors = [];
        long _beats;
        (long, double) _reads;
        bool _ready;
        string? _refusal;
        public long Beats { get { lock (_gate) return _beats; } }
        public (long Bytes, double Seconds) Reads { get { lock (_gate) return _reads; } }
        public bool Ready { get { lock (_gate) return _ready; } }
        public string? Refusal { get { lock (_gate) return _refusal; } }
        public IReadOnlyList<Msg> Errors { get { lock (_gate) return [.. _errors]; } }
        public void Handle(Msg m)
        {
            lock (_gate)
                switch (m.T)
                {
                    case "progress":
                        _beats = Math.Max(_beats, m.Beat);
                        if (m.ReadBytes is { } b) _reads = (b, m.ReadSeconds ?? 0);
                        break;
                    case "step" when m.Text.EndsWith("jeu de données prêt", StringComparison.Ordinal): _ready = true; break;
                    case "error" when _errors.Count < 200: _errors.Add(m); break;
                    case "skip": _refusal = m.Text; break;
                }
        }
    }

    sealed class ProcessWorker : IBoardWorker
    {
        readonly Process _p;
        readonly WorkerFeed _feed = new();
        volatile bool _drained;
        public string Kind { get; }
        public long Beats => _feed.Beats;
        public (long Bytes, double Seconds) Reads => _feed.Reads;
        public string? Refusal => _feed.Refusal;
        public bool Ready => _feed.Ready;
        public bool Exited => _p.HasExited && _drained;
        public IReadOnlyList<Msg> Errors => _feed.Errors;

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
                        _feed.Handle(m);
                        if (m.T == "done" && m.Disk != null) diskDone(m.Disk);
                        forward(m);
                    }
                }
                catch (IOException) { }
                finally { _drained = true; }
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
