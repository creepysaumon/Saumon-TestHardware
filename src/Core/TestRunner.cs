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
    /// Profil du test processeur ou de la carte graphique, gardé dans l'historique et le rapport.
    public string? Profile { get; init; }

    /// Durées proposées pour la carte graphique, en plus de « Selon le profil » (1, 8 ou 30 min selon la profondeur choisie).
    public static readonly int[] GpuDurations = [60, 480, 1800, 3600];

    /// cpuSeconds et gpuSeconds remplacent la durée de leur seul test ; null suit le profil choisi. Aucune autre durée ne change.
    /// gpuCard : repère d'une carte, ou null pour toutes. Chaque carte est un test séparé, lancé après la précédente.
    public static List<TestDef> Plan(SystemInfo sys, Depth depth, int? cpuSeconds = null, int? gpuSeconds = null, string? gpuCard = null)
    {
        int S(int quick, int standard, int deep) => 60 * (depth switch { Depth.Quick => quick, Depth.Standard => standard, _ => deep });
        int cpu = cpuSeconds ?? S(2, 12, 60);
        int gpu = gpuSeconds ?? S(1, 8, 30);
        var list = new List<TestDef>
        {
            new("cpu", "cpu", "Processeur", "Chaque cœur seul, tous ensemble, à-coups, puis retour au calme", cpu, [("cpu", "")]) { Profile = CpuPlan.ProfileName(cpu) },
            new("ram", "ram", "Mémoire vive", "Motifs écrits et relus dans la mémoire libre", S(1, 12, 90), [("ram", "")]),
        };
        if (sys.GpuCards == null)
            list.Add(new("gpu", "gpu", "Carte graphique", "Transferts, mémoire vidéo et calcul vérifié", gpu, [("gpu", "")]) { Profile = GpuPlan.ProfileName(gpu) });
        else
        {
            var cards = sys.GpuCards.Where(c => c.Available && (gpuCard == null || c.Id == gpuCard)).ToList();
            var all = sys.GpuCards.Where(c => c.Available).ToList();
            foreach (var c in cards)
                list.Add(new(c.Key, c.Key, CardTitle(c, all), "Transferts, mémoire vidéo, calculs vérifiés hors de la carte, alternances de charge", gpu, [("gpu", $"device={c.Id}")]) { Profile = GpuPlan.ProfileName(gpu) });
        }
        string gb = depth switch { Depth.Quick => "2", Depth.Standard => "8", _ => "24" };
        foreach (var d in sys.Disks)
            list.Add(new(d.Key, d.Key, "Disque " + d.Title, $"Écrit {gb} Go, relit et compare", S(1, 3, 12), [("disk", $"path={d.TestPath} sizegb={gb}")]));
        list.Add(new("power", "power", "Alimentation et carte mère", "Processeur, mémoire et carte graphique ensemble", S(1, 6, 30),
            [("cpu", "mode=all"), ("gpu", "mode=burn"), ("ram", "maxgb=8")]));
        return list;
    }

    /// Deux cartes du même modèle se distinguent par leur rang dans la liste et leur repère local, jamais par leur seul nom.
    public static string CardTitle(GpuDevice c, List<GpuDevice> all)
    {
        int i = all.IndexOf(c);
        bool twin = all.Count(x => x.Name == c.Name) > 1;
        return all.Count > 1 ? $"Carte graphique {i + 1} · {c.Name}" + (twin ? $" ({c.Id[..5]})" : "") : $"Carte graphique · {c.Name}";
    }
}

public sealed class TestRunner(List<DiskInfo> disks)
{
    /// Appelés depuis des fils d'arrière-plan.
    public event Action<TestDef, Msg>? Message;
    public event Action<TestResult>? Finished;
    /// Délai sans travail terminé au-delà duquel un test de carte graphique est déclaré figé, même si son minuteur tourne encore.
    public static double StallSeconds { get; set; } = 90;

    /// Arrêt de sécurité : la campagne s'arrête proprement, sans enchaîner de charge plus lourde. Texte prêt à afficher.
    public event Action<string>? Halted;

    public async Task RunAsync(IReadOnlyList<TestDef> tests, List<TestResult> results, CancellationToken stop)
    {
        for (int i = 0; i < tests.Count; i++)
        {
            if (stop.IsCancellationRequested) break;
            var r = await RunOne(tests[i], stop);
            results.Add(r);
            Store.SaveResults(results);
            Store.ClearRunning();
            Finished?.Invoke(r);
            if (i + 1 < tests.Count && SafetyStop(r, tests.Skip(i + 1).ToList()) is { } why) { Halted?.Invoke(why); break; }
        }
    }

    /// Après un incident grave, la suite n'est pas lancée : un arrêt de sécurité n'est pas une erreur de calcul. Aucun seuil de température arbitraire.
    /// Une dépendance cassée (référence du processeur inutilisable) ne rend que son étape non concluante : la campagne continue.
    public static string? SafetyStop(TestResult r, IReadOnlyList<TestDef> next)
    {
        bool injected = r.Errors.Count > 0 && r.Errors.All(e => e.Fault?.Origin == CpuFault.Injection || e.Gpu?.Origin == CpuFault.Injection);
        string? cause = r.Status == TestStatus.Crashed ? "le processus de test s'est arrêté anormalement"
            : !injected && r.Errors.Any(e => e.Fault != null || e.Gpu != null) ? "un écart de calcul a été vérifié"
            : !injected && r.Status == TestStatus.Errors && r.Errors.Any(e => e.Kind != "stall") ? "des erreurs ont été trouvées"
            : r.Windows?.FirstOrDefault(e => e.Weight >= 2) is { } w ? $"Windows a signalé un incident pendant le test ({w.Text})"
            : null;
        if (cause == null) return null;
        return $"Campagne arrêtée par sécurité après « {r.Name} » : {cause}. Ce n'est pas une erreur de calcul en soi : les tests suivants ({string.Join(", ", next.Select(t => t.Title))}) n'ont pas été lancés pour ne pas charger davantage un PC instable. "
            + "Rien n'est relancé automatiquement : vous pourrez reprendre ces tests quand vous le souhaitez.";
    }

    async Task<TestResult> RunOne(TestDef test, CancellationToken stop)
    {
        var res = new TestResult { Id = test.Id, Key = test.Key, Title = test.Title, Start = DateTime.Now, Profile = test.Profile, Planned = test.Seconds };
        var running = new RunningTest { Id = test.Id, Key = test.Key, Title = test.Title, Start = res.Start, Step = "Démarrage", Profile = test.Profile, Planned = test.Seconds };
        Store.SaveRunning(running);
        var sw = Stopwatch.StartNew();
        using var sampling = new CancellationTokenSource();
        var sensors = Target(test) is { } target ? Task.Run(() => Sample(target, sampling.Token)) : Task.FromResult<GpuSensors?>(null);
        var codes = await Task.WhenAll(test.Workers.Select(w => RunWorker(test, w.Kind, w.Args, res, running, stop)));
        sampling.Cancel();
        res.Sensors = await sensors;
        res.Seconds = sw.Elapsed.TotalSeconds;
        res.LastStep = running.Step;

        // Windows a-t-il relevé des erreurs matérielles pendant ce test ?
        await Task.Delay(500, CancellationToken.None);
        var seen = await Task.Run(() => EventHistory.Read(res.Start, disks));
        Conclude(test, res, codes, stop.IsCancellationRequested, seen, DateTime.Now);
        return res;
    }

    /// Carte visée par un test de carte graphique, ou null.
    public static string? Target(TestDef test) =>
        test.Workers.Where(w => w.Kind == "gpu").SelectMany(w => w.Args.Split(' ')).FirstOrDefault(a => a.StartsWith("device=", StringComparison.Ordinal))?[7..];

    /// Relevés de la carte testée toutes les 5 s, si une source fiable la désigne (NVIDIA, même UUID). Sinon : indisponible.
    static async Task<GpuSensors?> Sample(string target, CancellationToken stop)
    {
        int n = 0;
        int? temp = null, lo = null, hi = null, load = null;
        double? watts = null;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                if (GpuInfo.Read(target) is { } g)
                {
                    n++;
                    if (g.TemperatureC is { } t) temp = Math.Max(temp ?? t, t);
                    if (g.Watts is { } w) watts = Math.Max(watts ?? w, w);
                    if (g.Mhz is { } m) { lo = Math.Min(lo ?? m, m); hi = Math.Max(hi ?? m, m); }
                    if (g.LoadPct is { } l) load = Math.Max(load ?? l, l);
                }
                await Task.Delay(5000, stop);
            }
        }
        catch (OperationCanceledException) { }
        return new GpuSensors(n, n > 0 ? "nvidia-smi, même UUID" : "aucune source fiable pour cette carte", temp, watts, lo, hi, load);
    }

    public enum Outcome { Finished, Skipped, Crashed }

    /// Classe le test et fixe la durée acquise. Un incident Windows garde sa gravité propre et empêche seulement la validation.
    public static void Conclude(TestDef test, TestResult res, IReadOnlyCollection<Outcome> codes, bool stopped, EventHistory seen, DateTime end)
    {
        var events = seen.Events.Where(e => e.Weight >= 2 && e.Time >= res.Start && e.Time <= end).ToList();
        if (events.Count > 0) res.Windows = events;
        foreach (var g in events.GroupBy(e => e.Text)) res.Notes.Add($"Signalé par Windows pendant le test : {g.Key}" + (g.Count() > 1 ? $", {g.Count()} fois" : ""));
        bool gpuTest = test.Workers.All(w => w.Kind == "gpu");
        if (!seen.Readable) res.Notes.Add(gpuTest ? "Journal de Windows illisible : seuls les calculs ont été vérifiés, une réinitialisation du pilote n'aurait pas pu être vue"
            : "Journal de Windows illisible : ses erreurs matérielles éventuelles pendant ce test n'ont pas pu être vérifiées");
        bool flagged = events.Any(e => e.Key == test.Key || test.Workers.Any(w => w.Kind == e.Key));

        res.Status = codes.Contains(Outcome.Crashed) ? TestStatus.Crashed
            : res.Errors.Count > 0 ? TestStatus.Errors
            : stopped ? TestStatus.Stopped
            : codes.Contains(Outcome.Skipped) || flagged ? TestStatus.Skipped
            : TestStatus.Ok;
        if (flagged && res.Status == TestStatus.Skipped) res.Notes.Add(gpuTest ? "Test non validé : incident du système graphique pendant le test, sans écart numérique démontré"
            : "Test non validé : Windows a relevé un incident matériel pendant qu'il tournait");
        // Durée nominale, sans les retards de lancement ou de fermeture. Les tests processeur et graphique annoncent eux-mêmes ce qu'ils ont couvert.
        res.Credit = res.Status != TestStatus.Ok ? 0
            : test.Id == "cpu" ? res.Cpu!.Credit
            : gpuTest ? (res.Gpus is [{ Complete: true, Mode: "full" } one] && one.Problems(Target(test), 0).Count == 0 ? one.Credit : 0)
            : res.Seconds >= test.Seconds - 2 ? test.Seconds : res.Seconds;
    }

    /// Recoupe le code de sortie d'un processus de test avec ce qu'il a réellement transmis.
    /// dones : messages finaux reçus ; gpuTarget : carte demandée ; gpuMode : full, burn ou replay.
    public static Outcome Assess(string kind, string key, int code, bool killed, bool stopped, bool ended, int errors, string step, TestResult res,
        int dones = 1, string? gpuTarget = null, string gpuMode = "full", bool stalled = false, string crashLog = "")
    {
        Outcome Odd(string why) { res.Notes.Add($"Anomalie de protocole, test non validé : {why}. Cela seul ne prouve aucune panne"); return Outcome.Skipped; }
        if (killed)
        {
            res.Errors.Add(new TestError(key, stalled ? $"Le pilote graphique ne répond plus pendant « {step} » : aucun travail terminé depuis {StallSeconds:0} s, test arrêté" : $"Le test s'est figé pendant « {step} »"));
            return Outcome.Crashed;
        }
        if (dones > 1) return Odd("message final reçu plusieurs fois");
        List<GpuSummary> gpus = kind == "gpu" ? res.Gpus ?? [] : [];
        if (kind == "gpu" && code is 0 or 2)
        {
            if (gpus.Count == 0) return Odd("le bilan de la carte graphique manque");
            if (gpuTarget != null && gpus.Count != 1) return Odd("plusieurs bilans pour une seule carte demandée");
            if (gpus.Any(g => g.Mode != gpuMode)) return Odd("bilan d'un autre mode que celui demandé");
            int gpuErrors = res.Errors.Count(e => e.Gpu != null);
            if (gpuTarget != null && gpus[0].Problems(gpuTarget, gpuErrors) is { Count: > 0 } p) return Odd(p[0]);
            if (gpuTarget == null && gpus.Count == 1 && gpus[0].Problems(null, gpuErrors) is { Count: > 0 } q) return Odd(q[0]);
        }
        switch (code)
        {
            case 0 when errors > 0 || kind == "cpu" && res.Cpu?.Faults > 0 || gpus.Any(g => g.Faults > 0): return Odd("le processus annonce une réussite après avoir signalé des erreurs");
            case 0 when !ended: return Odd("le processus s'est terminé sans compte rendu");
            case 0 when kind == "cpu" && !stopped && res.Cpu is not { Complete: true }: return Odd("le résumé du test processeur manque ou reste incomplet");
            case 0 when kind == "gpu" && gpuMode != "replay" && !stopped && gpus.Any(g => !g.Complete): return Odd("le bilan de la carte graphique reste incomplet");
            case 0: return Outcome.Finished;
            case 2 when errors == 0: return Odd("le processus signale des erreurs, mais leur détail n'est pas arrivé");
            case 2 when kind == "gpu" && gpus.Sum(g => g.Faults) == 0: return Odd("des erreurs sont signalées, mais le bilan de la carte n'en compte aucune");
            case 2: return Outcome.Finished;
            case 3: return Outcome.Skipped;
            case unchecked((int)0xE0434352):
                res.Notes.Add($"Erreur interne de l'application pendant « {step} », résultat non concluant");
                return Outcome.Skipped;
            default:
                res.Errors.Add(new TestError(key, $"Le processus de test a planté (code {(uint)code:X8}) pendant « {step} »"));
                if (crashLog.Trim() != "") res.Notes.Add($"Dernières lignes écrites par le processus avant son arrêt : {GpuText.Clean(crashLog, 2000)}");
                return Outcome.Crashed;
        }
    }

    async Task<Outcome> RunWorker(TestDef test, string kind, string args, TestResult res, RunningTest running, CancellationToken stop)
    {
        using var p = Launch(Arguments(test, kind, args), keepErrors: true);
        // Sortie d'erreur : seule trace d'un plantage du processus (les rapports d'erreur de Windows y sont désactivés). Les 4 derniers Kio sont gardés.
        var tail = new StringBuilder();
        var errTask = Task.Run(async () =>
        {
            var buf = new char[1024];
            for (int n; (n = await p.StandardError.ReadAsync(buf, CancellationToken.None)) > 0;)
                lock (tail) { tail.Append(buf, 0, n); if (tail.Length > 4096) tail.Remove(0, tail.Length - 4096); }
        });
        bool killed = false, stalled = false;
        using var reg = stop.Register(() => { try { p.StandardInput.WriteLine("stop"); p.StandardInput.Flush(); } catch (Exception e) when (e is IOException or InvalidOperationException) { } });
        void Kill() { killed = true; try { p.Kill(); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { } }
        // Garde-fou : un test figé bien au-delà de sa durée est arrêté.
        using var watchdog = new Timer(_ => Kill(), null, TimeSpan.FromSeconds(test.Seconds + 120), Timeout.InfiniteTimeSpan);
        // Carte graphique : le minuteur peut avancer alors que le pilote ne rend plus la main. Seul le travail terminé compte.
        long lastBeat = 0;
        var beatSeen = Stopwatch.StartNew();
        using var stallDog = new Timer(_ => { if (lastBeat > 0 && beatSeen.Elapsed.TotalSeconds > StallSeconds && !p.HasExited) { stalled = true; Kill(); } }, null, 5000, 5000);

        string key = kind == "disk" ? test.Key : kind;
        string step = "";
        bool ended = false;
        int errors = 0, dones = 0;
        while (await p.StandardOutput.ReadLineAsync(CancellationToken.None) is { } line)
        {
            if (Msg.Parse(line) is not { } m) continue;
            lock (res)
                switch (m.T)
                {
                    case "progress" when m.Beat != lastBeat: lastBeat = m.Beat; beatSeen.Restart(); break;
                    case "step": step = m.Text; running.Step = m.Text; Store.SaveRunning(running); break;
                    case "error":
                        errors++;
                        // Une preuve de carte graphique est rangée sous la carte qu'elle désigne, pas sous toutes.
                        string where = kind == "gpu" && m.Component.StartsWith("gpu:", StringComparison.Ordinal) ? m.Component : key;
                        res.Errors.Add(new TestError(where, m.Text, m.Core) { Fault = m.Fault, Gpu = m.Gpu, Kind = m.Kind });
                        break;
                    case "replay" when m.Fault is { } f:
                        foreach (var e in res.Errors) if (e.Fault?.Id == f.Id && e.Fault.Session == f.Session) e.Fault = f;
                        break;
                    case "note": res.Notes.Add(m.Text); break;
                    case "skip": res.Notes.Add(m.Text); ended = true; break;
                    case "done":
                        ended = true;
                        dones++;
                        if (m.Gpus != null) (res.Gpus ??= []).AddRange(m.Gpus);
                        if (m.Cpu == null) break;
                        res.Cpu = m.Cpu;
                        res.Notes.RemoveAll(n => n.StartsWith("Test processeur incomplet", StringComparison.Ordinal)); // le résumé le dit déjà, en détail
                        break;
                }
            Message?.Invoke(test, m);
        }
        await p.WaitForExitAsync(CancellationToken.None);
        await errTask.WaitAsync(TimeSpan.FromSeconds(5)).ContinueWith(_ => { }, TaskScheduler.Default);
        string crashLog; lock (tail) crashLog = tail.ToString();

        string gpuMode = args.Contains("mode=burn") ? "burn" : "full";
        lock (res) return Assess(kind, key, p.ExitCode, killed, stop.IsCancellationRequested, ended, errors, step, res, dones, kind == "gpu" ? Target(test) : null, gpuMode, stalled, crashLog);
    }

    /// Arguments d'un processus de test : les mêmes que ceux à taper en ligne de commande.
    public static List<string> Arguments(TestDef test, string kind, string args) =>
        ["--worker", kind, $"seconds={test.Seconds.ToString(CultureInfo.InvariantCulture)}", .. args.Split(' ', StringSplitOptions.RemoveEmptyEntries)];

    static Process Launch(IEnumerable<string> args, bool keepErrors = false)
    {
        var psi = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = keepErrors, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = keepErrors ? Encoding.UTF8 : null,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return Process.Start(psi)!;
    }

    /// Inventaire des cartes dans un processus séparé : un pilote défaillant ne peut pas faire tomber l'interface. Borné à 20 s.
    public static async Task<(List<GpuDevice> Cards, string Note)> InventoryAsync()
    {
        try
        {
            using var p = Launch(["--worker", "gpu", "mode=list", "seconds=20"]);
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            List<GpuDevice>? cards = null;
            string note = "", why = "";
            try
            {
                while (await p.StandardOutput.ReadLineAsync(limit.Token) is { } line)
                    if (Msg.Parse(line) is { } m) { if (m.T == "inventory") { cards = m.Inventory; note = m.Text; } else if (m.T == "skip") why = m.Text; }
                await p.WaitForExitAsync(limit.Token);
            }
            catch (OperationCanceledException) { try { p.Kill(); } catch (InvalidOperationException) { } return ([], "La détection des cartes graphiques n'a pas répondu en 20 s."); }
            return cards == null ? ([], why == "" ? $"La détection des cartes graphiques a échoué (code {p.ExitCode:X})." : why) : (cards, note);
        }
        catch (System.ComponentModel.Win32Exception e) { return ([], $"La détection des cartes graphiques n'a pas pu démarrer : {e.Message}"); }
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

    /// Rejoue un motif ou un calcul d'une carte graphique dans une nouvelle allocation. Affiché, jamais enregistré.
    public static async Task<string> ReplayAsync(GpuFault fault)
    {
        if (fault.Replay.Length == 0) return "Données insuffisantes : ce cas ne peut pas être rejoué.";
        using var p = Launch(fault.Replay);
        GpuSummary? sum = null;
        string why = "";
        while (await p.StandardOutput.ReadLineAsync() is { } line)
            if (Msg.Parse(line) is { } m) { if (m.T == "done") sum = m.Gpus?.FirstOrDefault(); else if (m.T is "skip") why = m.Text; }
        await p.WaitForExitAsync();
        string changed = sum?.Limits.FirstOrDefault(l => l.Contains("pilote graphique a changé")) is { } c ? $" {c}." : "";
        return p.ExitCode switch
        {
            0 when sum != null => $"Rejoué {GpuText.Number(sum.RoundTrips)} fois sans écart. Une nouvelle allocation ne garantit ni les mêmes cellules, ni la même unité de calcul, ni la même température : l'observation d'origine reste valable.{changed}",
            2 when sum != null => $"L'écart s'est reproduit : {GpuText.Number(sum.Faults)} comparaison(s) fausse(s) en {GpuText.Number(sum.RoundTrips)} répétition(s).{changed}",
            3 => $"Le rejeu n'a pas pu être mené : {(why != "" ? why : sum?.Missing.FirstOrDefault() ?? "raison inconnue")}",
            _ => $"Le rejeu s'est interrompu anormalement (code {(uint)p.ExitCode:X8}).",
        };
    }
}
