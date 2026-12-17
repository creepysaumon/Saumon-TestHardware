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
    /// Profil du test processeur, gardé dans l'historique et le rapport.
    public string? Profile { get; init; }

    /// cpuSeconds remplace la durée du test processeur seul ; null suit le profil choisi. Aucune autre durée ne change.
    public static List<TestDef> Plan(SystemInfo sys, Depth depth, int? cpuSeconds = null)
    {
        int S(int quick, int standard, int deep) => 60 * (depth switch { Depth.Quick => quick, Depth.Standard => standard, _ => deep });
        int cpu = cpuSeconds ?? S(2, 12, 60);
        var list = new List<TestDef>
        {
            new("cpu", "cpu", "Processeur", "Chaque cœur seul, tous ensemble, à-coups, puis retour au calme", cpu, [("cpu", "")]) { Profile = CpuPlan.ProfileName(cpu) },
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
        var res = new TestResult { Id = test.Id, Key = test.Key, Title = test.Title, Start = DateTime.Now, Profile = test.Profile, Planned = test.Seconds };
        var running = new RunningTest { Id = test.Id, Key = test.Key, Title = test.Title, Start = res.Start, Step = "Démarrage", Profile = test.Profile, Planned = test.Seconds };
        Store.SaveRunning(running);
        var sw = Stopwatch.StartNew();
        var codes = await Task.WhenAll(test.Workers.Select(w => RunWorker(test, w.Kind, w.Args, res, running, stop)));
        res.Seconds = sw.Elapsed.TotalSeconds;
        res.LastStep = running.Step;

        // Windows a-t-il relevé des erreurs matérielles pendant ce test ?
        await Task.Delay(500, CancellationToken.None);
        var seen = await Task.Run(() => EventHistory.Read(res.Start, disks));
        Conclude(test, res, codes, stop.IsCancellationRequested, seen, DateTime.Now);
        return res;
    }

    public enum Outcome { Finished, Skipped, Crashed }

    /// Classe le test et fixe la durée acquise. Un incident Windows garde sa gravité propre et empêche seulement la validation.
    public static void Conclude(TestDef test, TestResult res, IReadOnlyCollection<Outcome> codes, bool stopped, EventHistory seen, DateTime end)
    {
        var events = seen.Events.Where(e => e.Weight >= 2 && e.Time >= res.Start && e.Time <= end).ToList();
        if (events.Count > 0) res.Windows = events;
        foreach (var g in events.GroupBy(e => e.Text)) res.Notes.Add($"Signalé par Windows pendant le test : {g.Key}" + (g.Count() > 1 ? $", {g.Count()} fois" : ""));
        if (!seen.Readable) res.Notes.Add("Journal de Windows illisible : ses erreurs matérielles éventuelles pendant ce test n'ont pas pu être vérifiées");
        bool flagged = events.Any(e => e.Key == test.Key || test.Workers.Any(w => w.Kind == e.Key));

        res.Status = codes.Contains(Outcome.Crashed) ? TestStatus.Crashed
            : res.Errors.Count > 0 ? TestStatus.Errors
            : stopped ? TestStatus.Stopped
            : codes.Contains(Outcome.Skipped) || flagged ? TestStatus.Skipped
            : TestStatus.Ok;
        if (flagged && res.Status == TestStatus.Skipped) res.Notes.Add("Test non validé : Windows a relevé un incident matériel pendant qu'il tournait");
        // Durée nominale, sans les retards de lancement ou de fermeture. Le test processeur annonce lui-même ce qu'il a couvert.
        res.Credit = res.Status != TestStatus.Ok ? 0 : test.Id == "cpu" ? res.Cpu!.Credit : res.Seconds >= test.Seconds - 2 ? test.Seconds : res.Seconds;
    }

    /// Recoupe le code de sortie d'un processus de test avec ce qu'il a réellement transmis.
    public static Outcome Assess(string kind, string key, int code, bool killed, bool stopped, bool ended, int errors, string step, TestResult res)
    {
        Outcome Odd(string why) { res.Notes.Add($"Anomalie de protocole, test non validé : {why}. Cela seul ne prouve aucune panne"); return Outcome.Skipped; }
        if (killed) { res.Errors.Add(new TestError(key, $"Le test s'est figé pendant « {step} »")); return Outcome.Crashed; }
        switch (code)
        {
            case 0 when errors > 0 || kind == "cpu" && res.Cpu?.Faults > 0: return Odd("le processus annonce une réussite après avoir signalé des erreurs");
            case 0 when !ended: return Odd("le processus s'est terminé sans compte rendu");
            case 0 when kind == "cpu" && !stopped && res.Cpu is not { Complete: true }: return Odd("le résumé du test processeur manque ou reste incomplet");
            case 0: return Outcome.Finished;
            case 2 when errors == 0: return Odd("le processus signale des erreurs, mais leur détail n'est pas arrivé");
            case 2: return Outcome.Finished;
            case 3: return Outcome.Skipped;
            case unchecked((int)0xE0434352):
                res.Notes.Add($"Erreur interne de l'application pendant « {step} », résultat non concluant");
                return Outcome.Skipped;
            default:
                res.Errors.Add(new TestError(key, $"Le processus de test a planté (code {(uint)code:X8}) pendant « {step} »"));
                return Outcome.Crashed;
        }
    }

    async Task<Outcome> RunWorker(TestDef test, string kind, string args, TestResult res, RunningTest running, CancellationToken stop)
    {
        using var p = Launch(Arguments(test, kind, args));
        bool killed = false;
        using var reg = stop.Register(() => { try { p.StandardInput.WriteLine("stop"); p.StandardInput.Flush(); } catch (Exception e) when (e is IOException or InvalidOperationException) { } });
        // Garde-fou : un test figé bien au-delà de sa durée est arrêté.
        using var watchdog = new Timer(_ => { killed = true; try { p.Kill(); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { } },
            null, TimeSpan.FromSeconds(test.Seconds + 120), Timeout.InfiniteTimeSpan);

        string key = kind == "disk" ? test.Key : kind;
        string step = "";
        bool ended = false;
        int errors = 0;
        while (await p.StandardOutput.ReadLineAsync(CancellationToken.None) is { } line)
        {
            if (Msg.Parse(line) is not { } m) continue;
            lock (res)
                switch (m.T)
                {
                    case "step": step = m.Text; running.Step = m.Text; Store.SaveRunning(running); break;
                    case "error": errors++; res.Errors.Add(new TestError(key, m.Text, m.Core) { Fault = m.Fault }); break;
                    case "replay" when m.Fault is { } f:
                        foreach (var e in res.Errors) if (e.Fault?.Id == f.Id && e.Fault.Session == f.Session) e.Fault = f;
                        break;
                    case "note": res.Notes.Add(m.Text); break;
                    case "skip": res.Notes.Add(m.Text); ended = true; break;
                    case "done":
                        ended = true;
                        if (m.Cpu == null) break;
                        res.Cpu = m.Cpu;
                        res.Notes.RemoveAll(n => n.StartsWith("Test processeur incomplet", StringComparison.Ordinal)); // le résumé le dit déjà, en détail
                        break;
                }
            Message?.Invoke(test, m);
        }
        await p.WaitForExitAsync(CancellationToken.None);

        lock (res) return Assess(kind, key, p.ExitCode, killed, stop.IsCancellationRequested, ended, errors, step, res);
    }

    /// Arguments d'un processus de test : les mêmes que ceux à taper en ligne de commande.
    public static List<string> Arguments(TestDef test, string kind, string args) =>
        ["--worker", kind, $"seconds={test.Seconds.ToString(CultureInfo.InvariantCulture)}", .. args.Split(' ', StringSplitOptions.RemoveEmptyEntries)];

    static Process Launch(IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return Process.Start(psi)!;
    }

    /// Rejoue un calcul en écart. Le résultat est affiché, jamais enregistré : il ne change pas le diagnostic.
    public static async Task<string> ReplayAsync(CpuFault fault)
    {
        using var p = Launch(fault.Arguments);
        CpuSummary? sum = null;
        string why = "";
        while (await p.StandardOutput.ReadLineAsync() is { } line)
            if (Msg.Parse(line) is { } m) { if (m.T == "done") sum = m.Cpu; else if (m.T is "skip" or "note") why = m.Text; }
        await p.WaitForExitAsync();
        return p.ExitCode switch
        {
            0 when sum != null => $"Le même calcul a réussi {CpuText.Number(sum.Blocks)} fois de suite. L'erreur d'origine reste valable : une panne intermittente ne revient pas toujours.",
            2 when sum != null => $"Le même calcul a de nouveau échoué : {CpuText.Number(sum.Faults)} fois sur {CpuText.Number(sum.Faults + sum.Blocks)}.",
            3 => $"Le rejeu n'a pas pu être mené : {why}",
            _ => $"Le rejeu s'est interrompu anormalement (code {(uint)p.ExitCode:X8}).",
        };
    }
}
