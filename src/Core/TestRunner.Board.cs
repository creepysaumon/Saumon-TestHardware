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
        var running = new RunningTest { Id = test.Id, Key = test.Key, Title = test.Title, Run = _run, Start = res.Start, Step = "Préparation", Campaign = _campaign, Profile = test.Profile, Planned = test.Seconds, Machine = Context };
        using var guard = CancellationTokenSource.CreateLinkedTokenSource(stop);
        using var trace = Begin(running, guard);
        var nodes = Host.Devices();
        var disk = test.BoardDisk is { } key ? disks.FirstOrDefault(d => d.Key == key) : null;
        string? diskWhy = test.BoardDiskWhy == "" ? null : test.BoardDiskWhy, diskArgs = null;
        long granted = 0;
        if (disk != null)
        {
            // Parcours seul : au plus 2 Gio préparés ; budget partagé avec le test SSD du même support, jamais un second budget.
            (var why, _, var ok) = Clearance(disk, test, history);
            if (why == null) (granted, why) = Grant(disk, test);
            if (why != null) diskWhy = why;
            else diskArgs = BoardDiskArgs(disk.TestPath, granted, test.Folder, ok!.Support, ok.Volume);
        }
        var phases = BoardPlan.Build(test.Seconds, test.BoardGpu == null ? test.BoardGpuWhy : null, diskArgs == null ? diskWhy ?? "SSD non exercé" : null);
        using var launcher = Host.BoardLauncher(m =>
        {
            trace.See(m.From, Proofs.Where(m.From, m, test.BoardDisk), m);
            Message?.Invoke(test, m);
        });
        var watchClock = Stopwatch.StartNew();
        var devices = new BoardWatch(nodes);
        double nextCheck = 10;
        string? Watch()
        {
            if (watchClock.Elapsed.TotalSeconds < nextCheck) return null;
            nextCheck = watchClock.Elapsed.TotalSeconds + 10;
            // Les premiers relevés seulement : assez pour savoir s'il y en avait un en cours au moment d'un arrêt brutal.
            _log.Add("relevé de surveillance commencé", max: 24);
            try { return Check(); }
            finally { _log.Add("relevé de surveillance fini", max: 24); }
        }
        string? Check()
        {
            devices.See(Host.Devices(), false);
            // Incident matériel noté par Windows pendant l'essai : arrêt, sans attendre la fin. Une erreur corrigée isolée est seulement relevée.
            if (Host.Events(res.Start, disks).Events.FirstOrDefault(e => e.Weight >= 2 && e.Time >= res.Start) is { } seen) return $"Windows signale un incident matériel ({seen.Text})";
            if (disk == null || diskArgs == null) return null;
            if (!Host.Present(disk.TestPath)) return "le support de stockage a disparu";
            return Host.Health(disk) is { CriticalWarning: not 0 } h ? $"alerte critique du SSD pendant le parcours ({string.Join(", ", h.Warnings)})" : null;
        }
        var campaign = new BoardCampaign(launcher, Host.BoardClock(guard.Token))
        {
            StallSeconds = StallSeconds, CpuCores = HalfCores(), GpuDevice = test.BoardGpu, DiskArgs = diskArgs, Watch = Watch,
            Entering = phase => { trace.Enter(phase, sure: true); Message?.Invoke(test, new Msg { T = "phase", Text = phase }); _log.Add("phase commencée", why: phase); },
            Finished = phase => { trace.Enter(trace.Step, $"{phase.Name} ({phase.State})"); _log.Add("phase finie", why: $"{phase.Name}, {phase.State}"); },
            Trace = t => _log.Add(t.What, t.Path, t.Pid, t.Mode, t.Why, t.Code),
            Loaded = _ => devices.See(Host.Devices(), true),
        };
        var sum = campaign.Run(phases, test.Profile ?? "");
        devices.See(Host.Devices(), false);
        sum.Topology = [Host.BoardLine(), .. Topology.Describe(nodes, disks)];
        sum.Links = devices.Links();
        sum.Lost = devices.Lost();
        if (disk != null && diskArgs != null)
        {
            // Une écriture d'issue inconnue reste décomptée.
            Budget.Settle(disk.Key, granted, Sent(launcher.DiskDone, launcher.DiskFinals, false, disk.TestPath));
            BoardDiskCheck(sum, launcher.DiskDone, disk.TestPath);
        }
        res.Board = sum;
        foreach (var log in sum.CrashLogs) res.Notes.Add($"Dernières lignes écrites par le processus avant son arrêt : {log}");
        res.Seconds = (DateTime.Now - res.Start).TotalSeconds;
        res.LastStep = trace.Step;
        Thread.Sleep(Host.JournalDelayMs);
        BoardConclude(res, campaign.Errors, disk?.Key, Host.Events(res.Start, disks), DateTime.Now);
        return res;
    }

    public static string BoardDiskArgs(string root, long bytes, string folder = "", string support = "", string volume = "") =>
        $"path={root} sizegb={DiskProfile.Gb(bytes)} maxgb={DiskProfile.Gb(bytes)} mode=serve" + DiskProfile.Where(folder, support, volume);

    /// Bilan final du processus du SSD : sans lui, ou sans relecture complète des données préparées, le chemin du SSD reste partiel.
    public static void BoardDiskCheck(BoardSummary b, DiskSummary? d, string root)
    {
        if (d != null) b.Limits.Add($"SSD : jeu de données de {DiskSummary.Size(d.Written)}, {d.Coverage}");
        // Une reprise de lecture par phase où le SSD a travaillé, dans l'ordre. Un compte différent : aucune mesure n'est attribuée.
        var read = b.Phases.Where(p => p.DiskRate != null).OrderBy(p => p.From).ToList();
        if (d?.Rounds is { } rounds && rounds.Count == read.Count) for (int i = 0; i < read.Count; i++) read[i].DiskLatency = rounds[i];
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
            res.Errors.Add(Proofs.Read(Proofs.Where(path, m, diskKey), m));
        }
        // Tous les signes de Windows comptent ici, même corrigés : ils empêchent le meilleur constat, sans désigner de composant.
        var events = seen.Events.Where(e => e.Weight >= 1 && e.Time >= res.Start && e.Time <= end).ToList();
        if (events.Count > 0) res.Windows = events;
        res.WindowsReadable = seen.Readable;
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
        bool real = res.Errors.Any(e => Proofs.Real(e) && !Proofs.Stall(e));
        List<string> signs = [.. events.Where(e => e.Weight < 2).Select(e => e.Text).Distinct(), .. b.Lost];
        if (res.Errors.Any(e => Proofs.Stall(e) && !Proofs.Injected(e))) signs.Add("le SSD s'est figé plus de 3 s");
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
    internal sealed class RealClock(CancellationToken stop) : IBoardClock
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
    internal sealed class ProcessLauncher(RunnerHost host, Action<Msg> forward) : IBoardLauncher
    {
        public DiskSummary? DiskDone { get; private set; }
        public int DiskFinals { get; private set; }
        readonly List<ProcessWorker> _started = [];
        public IBoardWorker Start(string kind, string args, int seconds)
        {
            Process p;
            try { p = Launch(host, ["--worker", kind, $"seconds={seconds.ToString(CultureInfo.InvariantCulture)}", .. Split(args)], keepErrors: true); }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) { return new NotStarted(kind, $"le processus de test n'a pas pu démarrer ({e.Message})"); }
            var w = new ProcessWorker(kind, p, forward, d => { DiskDone = d; DiskFinals++; });
            _started.Add(w);
            return w;
        }
        /// Rend les processus et leurs flux ; ceux qui vivraient encore voient leur entrée se fermer et s'arrêtent.
        public void Dispose() { foreach (var w in _started) w.Dispose(); }
    }

    /// Processus que Windows n'a pas voulu lancer : un refus avec sa raison, pas une panne.
    sealed class NotStarted(string kind, string why) : IBoardWorker
    {
        public string Kind => kind;
        public long Beats => 0;
        public (long Bytes, double Seconds) Reads => (0, 0);
        public string? Refusal => why;
        public bool Ready => false;
        public bool Exited => true;
        public int? ExitCode => 3;
        public bool Reported => true;
        public IReadOnlyList<Msg> Errors => [];
        public void Send(string line) { }
        public void Kill() { }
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
        bool _reported;
        public bool Reported { get { lock (_gate) return _reported; } }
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
                    // Lecteur de mémoire déplacé pendant la lecture : la même preuve revient sans désigner de cœur.
                    case "replay" when m.RamFault is { } f && _errors.FindIndex(e => e.RamFault?.Id == f.Id) is >= 0 and var i: (_errors[i].RamFault, _errors[i].Core, _errors[i].Text) = (f, f.Core, m.Text); break;
                    case "skip": _refusal = m.Text; _reported = true; break;
                    case "done": _reported = true; break;
                }
        }
    }

    sealed class ProcessWorker : IBoardWorker, IDisposable
    {
        readonly Process _p;
        readonly WorkerFeed _feed = new();
        readonly StringBuilder _tail = new();
        volatile bool _drained;
        volatile string _broken = "";
        int? _code;
        bool _disposed;
        public int Pid { get; }
        public bool Reported => _feed.Reported;
        public string Broken => _broken;
        public string CrashLog { get { lock (_tail) return _tail.ToString(); } }
        public string Kind { get; }
        public long Beats => _feed.Beats;
        public (long Bytes, double Seconds) Reads => _feed.Reads;
        public string? Refusal => _feed.Refusal;
        public bool Ready => _feed.Ready;
        public bool Exited => _code != null || Gone();
        /// Lu une seule fois, après la fin des messages : il reste connu une fois le processus rendu.
        public int? ExitCode => Exited ? _code : null;
        bool Gone()
        {
            if (_disposed || !_drained || !_p.HasExited) return false;
            _code = _p.ExitCode;
            return true;
        }
        public IReadOnlyList<Msg> Errors => _feed.Errors;

        public ProcessWorker(string kind, Process p, Action<Msg> forward, Action<DiskSummary> diskDone)
        {
            Kind = kind;
            _p = p;
            Pid = p.Id;
            // Sortie d'erreur lue à part : pleine, elle bloquerait le processus. Les 4 derniers Kio sont gardés.
            new Thread(() =>
            {
                var buf = new char[1024];
                try
                {
                    for (int n; (n = _p.StandardError.Read(buf, 0, buf.Length)) > 0;)
                        lock (_tail) { _tail.Append(buf, 0, n); if (_tail.Length > 4096) _tail.Remove(0, _tail.Length - 4096); }
                }
                catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
            }) { IsBackground = true }.Start();
            new Thread(() =>
            {
                try
                {
                    while (_p.StandardOutput.ReadLine() is { } line)
                    {
                        if (Msg.Parse(line) is not { } m) continue;
                        m.From = kind;
                        _feed.Handle(m);
                        if (m.T == "done" && m.Disk != null) diskDone(m.Disk);
                        forward(m);
                    }
                }
                // Une exception sur ce fil fermerait toute l'application : la lecture s'arrête, et le parcours le dit.
                catch (Exception e) when (e is not OutOfMemoryException) { _broken = e.GetType().Name; }
                finally { _drained = true; }
            }) { IsBackground = true }.Start();
        }

        public void Send(string line)
        {
            try { if (!_disposed && !_p.HasExited) { _p.StandardInput.WriteLine(line); _p.StandardInput.Flush(); } }
            catch (Exception e) when (e is IOException or InvalidOperationException) { }
        }

        public void Kill()
        {
            try { if (!_disposed && !_p.HasExited) _p.Kill(entireProcessTree: true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _ = Exited;
            _disposed = true;
            try { _p.StandardInput.Close(); } catch (Exception e) when (e is IOException or InvalidOperationException) { } // un processus encore en vie y voit la demande d'arrêt
            _p.Dispose();
        }
    }
}
