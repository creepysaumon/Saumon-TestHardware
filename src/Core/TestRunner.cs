// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Diagnostics;
using System.Globalization;
using System.Text;
using Saumon.Workers;

namespace Saumon.Core;

public enum Depth { Quick, Standard, Deep }

/// Un test affiché : un ou plusieurs processus lancés ensemble.
public sealed record TestDef(string Id, string Key, string Title, string Description, int Seconds, (string Kind, string Args)[] Workers)
{
    public static List<TestDef> Plan(SystemInfo sys, Depth depth)
    {
        int S(int quick, int standard, int deep) => 60 * (depth switch { Depth.Quick => quick, Depth.Standard => standard, _ => deep });
        var list = new List<TestDef>
        {
            new("cpu", "cpu", "Processeur", "Chaque cœur seul, puis tous ensemble, puis à-coups", S(2, 12, 60), [("cpu", "")]),
            new("ram", "ram", "Mémoire vive", "Motifs écrits et relus dans la mémoire libre", S(1, 12, 90), [("ram", "")]),
            new("gpu", "gpu", "Carte graphique", "Transferts, mémoire vidéo et calcul vérifié", S(1, 8, 30), [("gpu", "")]),
        };
        string gb = depth switch { Depth.Quick => "2", Depth.Standard => "8", _ => "24" };
        foreach (var d in sys.Disks)
            list.Add(new(d.Key, d.Key, "Disque " + d.Title, $"Écrit {gb} Go, relit et compare", S(1, 3, 12), [("disk", $"path={d.TestPath} sizegb={gb}")]));
        list.Add(new("power", "power", "Alimentation et carte mère", "Processeur, mémoire et carte graphique ensemble", S(1, 6, 30),
            [("cpu", "mode=all"), ("gpu", "mode=burn"), ("ram", "maxgb=8")]));
        return list;
    }
}

public sealed class TestRunner(List<DiskInfo> disks)
{
    /// Appelés depuis des fils d'arrière-plan.
    public event Action<TestDef, Msg>? Message;
    public event Action<TestResult>? Finished;

    public async Task RunAsync(IReadOnlyList<TestDef> tests, List<TestResult> results, CancellationToken stop)
    {
        foreach (var t in tests)
        {
            if (stop.IsCancellationRequested) break;
            var r = await RunOne(t, stop);
            results.Add(r);
            Store.SaveResults(results);
            Store.ClearRunning();
            Finished?.Invoke(r);
        }
    }

    async Task<TestResult> RunOne(TestDef test, CancellationToken stop)
    {
        var res = new TestResult { Id = test.Id, Key = test.Key, Title = test.Title, Start = DateTime.Now };
        var running = new RunningTest { Id = test.Id, Key = test.Key, Title = test.Title, Start = res.Start, Step = "Démarrage" };
        Store.SaveRunning(running);
        var sw = Stopwatch.StartNew();
        var codes = await Task.WhenAll(test.Workers.Select(w => RunWorker(test, w.Kind, w.Args, res, running, stop)));
        res.Seconds = sw.Elapsed.TotalSeconds;
        res.LastStep = running.Step;

        // Windows a-t-il relevé des erreurs matérielles pendant ce test ?
        await Task.Delay(500, CancellationToken.None);
        var seen = await Task.Run(() => EventHistory.Read(res.Start, disks));
        foreach (var g in seen.Events.Where(e => e.Weight >= 2).GroupBy(e => (e.Key, e.Text)))
            res.Errors.Add(new TestError(g.Key.Key, $"Signalé par Windows pendant le test : {g.Key.Text}" + (g.Count() > 1 ? $", {g.Count()} fois" : "")));

        res.Status = codes.Contains(Outcome.Crashed) ? TestStatus.Crashed
            : res.Errors.Count > 0 ? TestStatus.Errors
            : stop.IsCancellationRequested ? TestStatus.Stopped
            : codes.Contains(Outcome.Skipped) ? TestStatus.Skipped
            : TestStatus.Ok;
        return res;
    }

    enum Outcome { Finished, Skipped, Crashed }

    async Task<Outcome> RunWorker(TestDef test, string kind, string args, TestResult res, RunningTest running, CancellationToken stop)
    {
        var psi = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("--worker");
        psi.ArgumentList.Add(kind);
        psi.ArgumentList.Add($"seconds={test.Seconds.ToString(CultureInfo.InvariantCulture)}");
        foreach (var a in args.Split(' ', StringSplitOptions.RemoveEmptyEntries)) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi)!;
        bool killed = false;
        using var reg = stop.Register(() => { try { p.StandardInput.WriteLine("stop"); p.StandardInput.Flush(); } catch (Exception e) when (e is IOException or InvalidOperationException) { } });
        // Garde-fou : un test figé bien au-delà de sa durée est arrêté.
        using var watchdog = new Timer(_ => { killed = true; try { p.Kill(); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { } },
            null, TimeSpan.FromSeconds(test.Seconds + 120), Timeout.InfiniteTimeSpan);

        string key = kind == "disk" ? test.Key : kind;
        string step = "";
        while (await p.StandardOutput.ReadLineAsync(CancellationToken.None) is { } line)
        {
            if (Msg.Parse(line) is not { } m) continue;
            lock (res)
                switch (m.T)
                {
                    case "step": step = m.Text; running.Step = m.Text; Store.SaveRunning(running); break;
                    case "error": res.Errors.Add(new TestError(key, m.Text, m.Core)); break;
                    case "note" or "skip": res.Notes.Add(m.Text); break;
                }
            Message?.Invoke(test, m);
        }
        await p.WaitForExitAsync(CancellationToken.None);

        if (p.ExitCode is 0 or 2) return Outcome.Finished;
        if (p.ExitCode == 3) return Outcome.Skipped;
        lock (res)
        {
            if (killed) { res.Errors.Add(new TestError(key, $"Le test s'est figé pendant « {step} »")); return Outcome.Crashed; }
            if ((uint)p.ExitCode == 0xE0434352) { res.Notes.Add($"Erreur interne de l'application pendant « {step} », résultat non concluant"); return Outcome.Skipped; }
            res.Errors.Add(new TestError(key, $"Le processus de test a planté (code {(uint)p.ExitCode:X8}) pendant « {step} »"));
        }
        return Outcome.Crashed;
    }
}
