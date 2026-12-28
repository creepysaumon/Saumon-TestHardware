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
    /// Parcours carte mère : disque dont l'utilisateur a autorisé l'écriture d'un fichier temporaire (clé), carte graphique (repère) ; null si non exercé.
    public string? BoardDisk { get; init; }
    public string? BoardGpu { get; init; }
    public string BoardDiskWhy { get; init; } = "";
    public string BoardGpuWhy { get; init; } = "";
    /// Charge combinée : cartes attendues (repères), fixées avant le lancement, et raison de l'absence de carte. LoadWhy vide avec aucune carte : inventaire inconnu.
    public string[] LoadGpus { get; init; } = [];
    public string LoadWhy { get; init; } = "";
    /// PC sans carte exploitable : le processeur et la mémoire suffisent. Faux quand une carte demandée manque.
    public bool LoadWithoutGpu { get; init; }
    /// Dossier accessible choisi par l'utilisateur sur le même disque, quand la racine est refusée ; vide : racine du volume.
    public string Folder { get; init; } = "";

    /// Choix explicite : aucun SSD dans le parcours carte mère.
    public const string NoBoardDisk = "aucun";

    /// Durées proposées pour la carte graphique, en plus de « Selon le profil » (1, 8 ou 30 min selon la profondeur choisie).
    public static readonly int[] GpuDurations = [60, 480, 1800, 3600];

    /// cpuSeconds et gpuSeconds remplacent la durée de leur seul test ; null suit le profil choisi. Aucune autre durée ne change.
    /// gpuCard : repère d'une carte, ou null pour toutes. Chaque carte est un test séparé, lancé après la précédente.
    /// diskLevels : niveau choisi par disque (« État du support » par défaut, sans écriture) ; diskSeconds : profil SSD choisi (1, 3, 12, 30 ou 60 min).
    /// boardSeconds : parcours « Carte mère et interconnexions » (0 : analyse passive seule ; 120, 480, 1 800 ou 3 600 s).
    /// boardDiskKey : SSD du parcours carte mère. null : le premier SSD coché pour un fichier d'essai ; « aucun » : jamais de SSD ; sinon cette clé précise, et aucune autre.
    public static List<TestDef> Plan(SystemInfo sys, Depth depth, int? cpuSeconds = null, int? gpuSeconds = null, string? gpuCard = null,
        IReadOnlyDictionary<string, DiskLevel>? diskLevels = null, int? diskSeconds = null, int boardSeconds = 0, string? boardDiskKey = null)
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
        var dp = diskSeconds is { } ds ? DiskProfile.For(ds) : DiskProfile.For(depth);
        foreach (var d in sys.Disks)
        {
            // Consultation de l'état par défaut : aucune écriture tant que l'utilisateur n'a pas choisi le test sur fichier temporaire.
            if ((diskLevels?.GetValueOrDefault(d.Key) ?? DiskLevel.State) == DiskLevel.State || !d.Testable)
                list.Add(new(d.Key, d.Key, $"Disque {d.Title} · état du support", d.Testable ? "Santé déclarée et journal de Windows, sans écriture ni fichier d'essai" : $"État seulement : {d.Untestable}", 5, []) { Profile = "état" });
            else
                list.Add(new(d.Key, d.Key, "Disque " + d.Title, $"Fichier temporaire écrit, relu et comparé ({dp.Label})", dp.Seconds, [("disk", dp.Args(d.TestPath, dp.Cap) + DiskProfile.Spin(d))]) { Profile = dp.Name });
        }
        list.Add(Power(sys, S(1, 6, 30), gpuCard));
        // Le SSD n'est exercé que sur un disque dont l'utilisateur a choisi le test sur fichier temporaire ; la carte, seulement si OpenCL la voit.
        var boardDisk = boardDiskKey == NoBoardDisk ? null : boardDiskKey != null ? sys.Disks.FirstOrDefault(d => d.Key == boardDiskKey && d.Testable && d.Media != "HDD")
            : sys.Disks.FirstOrDefault(d => d.Testable && diskLevels?.GetValueOrDefault(d.Key) == DiskLevel.File && d.Media != "HDD");
        var boardGpu = sys.GpuCards?.FirstOrDefault(c => c.Available && (gpuCard == null || c.Id == gpuCard));
        list.Add(new("board", "platform", "Carte mère et interconnexions", boardSeconds == 0 ? "Inventaire des contrôleurs et des liaisons, sans charge" : "Chemins sollicités séparément puis ensemble, puis contrôle final" + (boardGpu != null ? $". Carte utilisée : {boardGpu.Name}" : "") + (boardDisk != null ? $". SSD utilisé : {boardDisk.Title}, où un fichier temporaire est d'abord préparé à part (3 min au plus)" : ". Aucun SSD utilisé"), boardSeconds == 0 ? 10 : boardSeconds, [])
        {
            Profile = boardSeconds == 0 ? "analyse passive" : Diagnosis.Duration(boardSeconds), BoardDisk = boardDisk?.Key, BoardGpu = boardGpu?.Id,
            BoardDiskWhy = boardDisk != null ? "" : boardDiskKey == NoBoardDisk ? "SSD écarté de ce parcours, à votre demande" : boardDiskKey != null ? "le SSD choisi pour ce parcours n'est plus disponible, aucun autre n'est utilisé à sa place" : sys.Disks.Any(d => d.Testable && d.Media != "HDD") ? "écriture non autorisée : choisissez le test sur fichier temporaire d'un SSD" : "aucun SSD testable",
            BoardGpuWhy = boardGpu != null ? "" : gpuCard != null ? "la carte graphique choisie n'est pas disponible, aucune autre n'est utilisée à sa place" : "aucune carte graphique vue par OpenCL",
        });
        return list;
    }

    /// Charge combinée : exactement la carte choisie, ou toutes à tour de rôle si aucune ne l'est. Une carte absente est dite, jamais remplacée par une autre.
    static TestDef Power(SystemInfo sys, int seconds, string? gpuCard)
    {
        const string title = "Alimentation et stabilité sous charge combinée", limit = ". Ne localise pas un défaut de carte mère";
        (string, string) cpu = ("cpu", "mode=all"), ram = ("ram", "mode=load maxgb=8");
        TestDef Of(string with, (string, string)[] workers) => new("power", "power", title, with + limit, seconds, workers);
        // Inventaire pas encore reçu : la carte précise n'est pas connue, le bilan dira lesquelles ont travaillé.
        if (sys.GpuCards == null && gpuCard == null) return Of("Processeur, mémoire et carte graphique ensemble", [cpu, ("gpu", "mode=burn"), ram]);
        var all = (sys.GpuCards ?? []).Where(c => c.Available).ToList();
        var cards = all.Where(c => gpuCard == null || c.Id == gpuCard).ToList();
        if (cards.Count == 0)
            return Of("Processeur et mémoire ensemble, sans carte graphique", [cpu, ram]) with
            { LoadWhy = gpuCard != null ? "la carte graphique choisie n'est pas disponible, aucune autre n'a été utilisée à sa place" : "aucune carte graphique exploitable sur ce PC", LoadWithoutGpu = gpuCard == null };
        string which = cards.Count == 1 ? $"Processeur, mémoire et {CardTitle(cards[0], all)} ensemble" : $"Processeur et mémoire avec {cards.Count} cartes graphiques, une carte après l'autre";
        return Of(which, [cpu, ("gpu", cards.Count == 1 ? $"mode=burn device={cards[0].Id}" : "mode=burn device=all"), ram]) with { LoadGpus = [.. cards.Select(c => c.Id)] };
    }

    /// Essais à deux, pour départager : ils ne valent jamais la charge combinée complète.
    public const string CpuGpu = "pair-cpu-gpu", RamGpu = "pair-ram-gpu", CpuRam = "pair-cpu-ram";
    public static TestDef? Paired(SystemInfo sys, string id, GpuDevice? card)
    {
        (string, string) cpu = ("cpu", "mode=all"), ram = ("ram", "mode=load maxgb=8");
        if (id == CpuRam) return new(id, "power", "Processeur et mémoire ensemble", "Processeur et mémoire vive, sans carte graphique", Isolation.Seconds, [cpu, ram]) { LoadWithoutGpu = true };
        if (card == null || id is not (CpuGpu or RamGpu)) return null;
        (string, string) gpu = ("gpu", $"mode=burn device={card.Id}");
        return new(id, "power", id == CpuGpu ? "Processeur et carte graphique ensemble" : "Mémoire vive et carte graphique ensemble", $"{(id == CpuGpu ? "Processeur" : "Mémoire vive")} et {card.Name}", Isolation.Seconds, id == CpuGpu ? [cpu, gpu] : [gpu, ram]) { LoadGpus = [card.Id] };
    }

    /// Deux cartes du même modèle se distinguent par leur rang dans la liste et leur repère local, jamais par leur seul nom.
    public static string CardTitle(GpuDevice c, List<GpuDevice> all)
    {
        int i = all.IndexOf(c);
        bool twin = all.Count(x => x.Name == c.Name) > 1;
        return all.Count > 1 ? $"Carte graphique {i + 1} · {c.Name}" + (twin ? $" ({c.Id[..5]})" : "") : $"Carte graphique · {c.Name}";
    }
}

public sealed partial class TestRunner(List<DiskInfo> disks)
{
    /// Accès au système ; la recette le remplace par des supports, des journaux et des processus simulés.
    public RunnerHost Host { get; init; } = RunnerHost.Real;
    /// Repère de l'essai en cours, et sa chronologie locale.
    string _run = "";
    Chronicle _log = new("");
    double StopSeconds => Host.StopSeconds;

    /// Appelés depuis des fils d'arrière-plan.
    public event Action<TestDef, Msg>? Message;
    public event Action<TestResult>? Finished;
    /// Un test de la campagne commence ; rang à partir de 0.
    public event Action<TestDef, int>? Started;
    /// Délai sans travail terminé au-delà duquel un test de carte graphique est déclaré figé, même si son minuteur tourne encore.
    public static double StallSeconds { get; set; } = 90;

    /// Délai laissé avant le tout premier travail : compiler les calculs d'une carte ou préparer un fichier prend du temps, mais pas indéfiniment.
    public static double StartSeconds { get; set; } = 300;

    /// Arrêt de sécurité : la campagne s'arrête proprement, sans enchaîner de charge plus lourde. Texte prêt à afficher.
    public event Action<string>? Halted;
    /// Pourquoi la campagne ne s'est pas déroulée jusqu'au bout ; None : tout ce qui était prévu a été lancé, ou l'arrêt a été demandé.
    public enum Halt { None, Refused, Recovery, Safety, Persistence, Internal }
    public Halt Ending { get; private set; }
    void Stop(Halt why, string text) { Ending = why; Halted?.Invoke(text); }
    /// La trace de l'essai ne s'écrit plus (raison), ou de nouveau (texte vide) : ce qui arrive entre-temps serait perdu avec l'application.
    public event Action<string>? Unsaved;
    /// Trace réellement écrite sur le disque.
    public event Action<RunningTest>? Traced;
    /// Un écart vérifié met fin à son essai, après ses relectures. Faux : l'essai va au bout de sa durée, et la suite n'est pas lancée non plus.
    public bool StopOnVerified { get; init; }
    /// La place de cette campagne est déjà tenue par l'appelant.
    public bool PlaceHeld { get; init; }
    RunTrace? _trace;
    int _rank;
    List<PlannedTest> _planned = [];
    /// Une preuve n'a pas pu atteindre le disque : l'essai s'arrête, et la campagne aussi.
    volatile string? _exposed;

    DateTime? _campaign;
    /// Tests de la campagne pas encore lancés : le test SSD laisse sa part de budget au parcours carte mère qui suit.
    IReadOnlyList<TestDef> _next = [];
    /// Dernière réparation déclarée pour un composant : les essais plus anciens ne bloquent plus rien.
    public Func<string, DateTime?> Since { get; init; } = _ => null;
    /// Inventaire du PC : seules les pièces présentes sont jointes à chaque résultat.
    public SystemInfo? Machine { get; init; }
    MachineContext? Context => Machine is { } m ? MachineContext.Of(m) : null;

    /// Plafonds fixés avant le premier test : la limite acceptée par l'utilisateur, et jamais plus que celle du profil (2 Gio pour le parcours carte mère seul).
    /// Sans autorisation, pas de plafond : aucun octet ne peut être réservé.
    public static void SetCaps(WriteBudget b, IReadOnlyList<TestDef> tests, IReadOnlyDictionary<string, WriteConsent> consents)
    {
        foreach (var t in tests) if (WriteApproval.IsSsd(t) && consents.GetValueOrDefault(t.Key) is { Ssd: true } c) b.Cap(t.Key, Math.Min(DiskProfile.For(t.Seconds).Cap, c.Cap));
        foreach (var t in tests) if (WriteApproval.IsActiveBoard(t) && t.BoardDisk is { } k && consents.GetValueOrDefault(k) is { Board: true } c) b.Cap(k, Math.Min(DiskProfile.BoardCap, c.Cap));
    }

    /// Octets à demander pour un test : le test SSD ne prend jamais la part du parcours carte mère encore à faire sur le même support, et inversement.
    public static long Wanted(WriteBudget b, TestDef test, IReadOnlyList<TestDef> next)
    {
        if (test.Id == "board")
        {
            long cap = b.CapOf(test.BoardDisk!);
            return next.Any(t => WriteApproval.IsSsd(t) && t.Key == test.BoardDisk) ? DiskProfile.BoardShare(cap) : Math.Min(DiskProfile.BoardCap, cap);
        }
        long left = b.Remaining(test.Key);
        return next.Any(t => WriteApproval.IsActiveBoard(t) && t.BoardDisk == test.Key) ? left - DiskProfile.BoardShare(b.CapOf(test.Key)) : left;
    }

    /// Octets réellement envoyés d'après un bilan recevable. Null : issue inconnue (bilan absent, répété, incohérent, processus planté), rien n'est rendu au budget.
    public static long? Sent(DiskSummary? d, int finals, bool crashed, string root) =>
        d == null || finals != 1 || crashed || !d.SubmittedKnown || d.Submitted < 0 || d.Problems(root, 0).Count > 0 ? null : d.Submitted;

    /// Lance une campagne acceptée. Un plan ne sert qu'une fois : le relancer demande une nouvelle décision, donc un nouveau budget.
    public async Task RunAsync(CampaignPlan plan, List<TestResult> results, CancellationToken stop)
    {
        if (!plan.TryStart()) { Stop(Halt.Refused, "Campagne non lancée : ces autorisations ont déjà servi. Relancez les tests pour en donner de nouvelles."); return; }
        // Une seule campagne à la fois sur un même historique, toutes sessions de Windows confondues.
        using var place = PlaceHeld ? null : CampaignPlace.Enter();
        if (!PlaceHeld && place == null) { Stop(Halt.Refused, $"Campagne non lancée : {CampaignPlace.Taken}. Attendez la fin de ses tests, ou fermez-le, puis relancez les tests."); return; }
        Store.Join(results);
        // Trace d'un essai précédent encore en attente : rangée d'abord, sinon rien n'est lancé, car le premier essai l'écraserait.
        // Historique que Windows refuse encore de lire : aucun résultat ne pourrait le rejoindre.
        if (Store.SettleResults(results) is { } locked)
        {
            Stop(Halt.Recovery, $"Campagne non lancée : l'historique des tests ne peut pas être lu ({locked}). Fermez le programme qui l'utilise, puis relancez les tests.");
            return;
        }
        if (Store.RecoverInterrupted(results).Problem is { } pending)
        {
            Stop(Halt.Recovery, $"Campagne non lancée : la trace d'un essai précédent n'a pas pu être enregistrée dans l'historique ({pending}). Elle est conservée. Libérez de l'espace ou rendez l'accès au dossier {Mask.Paths(Store.Dir)}, puis relancez les tests.");
            return;
        }
        var tests = plan.Tests;
        _plan = plan;
        _campaign = DateTime.Now;
        Budget = new WriteBudget();
        SetCaps(Budget, tests, plan.Consents);
        _planned = [.. tests.Select(t => new PlannedTest(t.Id, t.Title, t.Profile, t.Seconds))];
        for (int i = 0; i < tests.Count; i++)
        {
            if (stop.IsCancellationRequested) break;
            _next = tests.Skip(i + 1).ToList();
            _rank = i;
            (_trace, _exposed) = (null, null);
            _run = Guid.NewGuid().ToString("N")[..12];
            _log = new Chronicle(_run);
            _log.Add("essai commencé", mode: $"{typeof(TestRunner).Assembly.GetName().Version?.ToString(3)}, .NET {Environment.Version}", why: tests[i].Title);
            Started?.Invoke(tests[i], i);
            TestResult r;
            var whole = Stopwatch.StartNew();
            string? broken = null;
            var kind = Halt.Internal;
            _stepLost = null;
            try { r = await RunOne(tests[i], stop, results); }
            catch (TraceException e)
            {
                kind = Halt.Persistence;
                broken = $"la trace de l'essai ne peut pas être écrite ({e.Message}), un arrêt brutal ne laisserait donc rien";
                r = new TestResult { Id = tests[i].Id, Key = tests[i].Key, Title = tests[i].Title, Profile = tests[i].Profile, Planned = tests[i].Seconds, Start = DateTime.Now, Status = TestStatus.Skipped, Credit = 0,
                    Notes = ["Non lancé : la trace de l'essai ne peut pas être écrite. Cela ne dit rien du composant"] };
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // Défaut de l'application pendant un essai : dit et gardé, jamais imputé au composant, et la campagne ne continue pas à l'aveugle.
                broken = $"erreur interne de l'application pendant « {tests[i].Title} »";
                r = new TestResult { Id = tests[i].Id, Key = tests[i].Key, Title = tests[i].Title, Profile = tests[i].Profile, Planned = tests[i].Seconds, Start = DateTime.Now, Status = TestStatus.Skipped, Credit = 0,
                    Notes = [$"Erreur interne de l'application ({e.GetType().Name}) : résultat non concluant, cela ne dit rien du composant"] };
                // Un écart déjà reçu reste un fait mesuré : le défaut de l'application ne l'efface pas.
                if (_trace?.Errors is { Count: > 0 } found) { r.Errors = found; (r.Start, r.LastStep) = (_trace.Start, _trace.Step); if (found.Any(Proofs.Verified)) r.Status = TestStatus.Errors; }
            }
            // Plus aucune mise à jour ne peut partir : le résultat final a la place pour lui seul.
            _trace?.Close();
            if (_exposed is { } lost)
            {
                (kind, broken) = (Halt.Persistence, $"un écart trouvé pendant « {tests[i].Title} » n'a pas pu être enregistré pendant le test ({lost})");
                r.Notes.Add("Test arrêté avant la fin par l'application : un écart ne pouvait plus être protégé sur le disque");
            }
            _log.Add("essai fini", why: r.Status.ToString());
            r.Campaign = _campaign;
            r.Run = _run;
            r.Took = Math.Round(whole.Elapsed.TotalSeconds, 1);
            r.Machine = Context;
            if (_stepLost != null) r.Notes.Add($"Certaines étapes n'ont pas pu être notées pendant l'essai ({_stepLost})");
            results.Add(r);
            string? traced = Store.SaveEnded(r), unsaved = Store.SaveResults(results);
            if (unsaved == null) Store.ClearRunning();
            Finished?.Invoke(r);
            if (unsaved != null)
            {
                Stop(Halt.Persistence, $"Campagne arrêtée : le résultat de « {r.Name} » n'a pas pu être enregistré dans l'historique ({unsaved}). "
                    + (traced == null ? "Il est conservé à part et sera repris à la prochaine ouverture ou au prochain test. " : "Il reste affiché ici, mais sera perdu à la fermeture : exportez le rapport. ")
                    + (i + 1 < tests.Count ? "Les tests suivants n'ont pas été lancés." : ""));
                break;
            }
            if (broken != null) { Stop(kind, $"Campagne arrêtée : {broken}." + (i + 1 < tests.Count ? " Les tests suivants n'ont pas été lancés." : "") + (_exposed == null ? "" : " Le résultat est affiché ici : exportez le rapport.")); break; }
            if (i + 1 < tests.Count && SafetyStop(r, tests.Skip(i + 1).ToList()) is { } why) { Stop(Halt.Safety, why); break; }
        }
    }

    sealed class TraceException(string why) : Exception(why);
    string? _stepLost;
    /// Avant tout lancement : sans trace durable, un écran bleu ne laisserait rien, ou laisserait la trace d'un autre essai.
    RunTrace Begin(RunningTest t, CancellationTokenSource guard)
    {
        (t.Rank, t.Plan) = (_rank, _planned);
        var trace = new RunTrace(t);
        if (trace.Refused is { } why) throw new TraceException(why);
        // Pendant l'essai, un échec n'arrête pas la mesure : il est dit tout de suite, et dans le résultat. Seule une preuve sans protection l'arrête.
        trace.Degraded += w => { if (w != "") _stepLost = w; _log.Add(w == "" ? "trace de nouveau écrite" : "trace non écrite", why: w); Unsaved?.Invoke(w); };
        trace.ProofLost += w => { _exposed = w; _log.Add("arrêt : preuve non protégée", why: w); try { guard.Cancel(); } catch (ObjectDisposedException) { } };
        trace.Saved += t => Traced?.Invoke(t);
        return _trace = trace;
    }

    /// Après un incident grave, la suite n'est pas lancée : un arrêt de sécurité n'est pas une erreur de calcul. Aucun seuil de température arbitraire.
    /// Une dépendance cassée (référence du processeur inutilisable) ne rend que son étape non concluante : la campagne continue.
    public static string? SafetyStop(TestResult r, IReadOnlyList<TestDef> next)
    {
        // Erreur volontaire ou référence douteuse : ni un danger, ni une preuve contre le composant.
        bool simulated = Proofs.Simulated(r);
        var real = simulated ? [] : r.Errors.Where(Proofs.Real).ToList();
        string? cause = r.Status == TestStatus.Crashed ? "le processus de test s'est arrêté anormalement"
            : real.Any(Proofs.Calculation) ? "un écart de calcul a été vérifié"
            : r.Status == TestStatus.Errors && real.Any(e => !Proofs.Stall(e)) ? "des erreurs ont été trouvées"
            : r.Board?.Exits.Any(e => e.Kind == BoardCampaign.Crashed) == true ? "un processus de test s'est arrêté brutalement"
            : r.Windows?.FirstOrDefault(e => e.Weight >= 2) is { } w ? $"Windows a signalé un incident pendant le test ({w.Text})"
            : null;
        if (cause == null) return null;
        return $"Campagne arrêtée par sécurité après « {r.Name} » : {cause}. Ce n'est pas une erreur de calcul en soi : les tests suivants ({string.Join(", ", next.Select(t => t.Title))}) n'ont pas été lancés pour ne pas charger davantage un PC instable. "
            + "Rien n'est relancé automatiquement : vous pourrez reprendre ces tests quand vous le souhaitez.";
    }

    /// Budget d'écriture de la campagne, par support : partagé par le test SSD et le parcours carte mère.
    public WriteBudget Budget { get; private set; } = new();
    CampaignPlan? _plan;

    async Task<TestResult> RunOne(TestDef test, CancellationToken stop, List<TestResult> history)
    {
        var res = new TestResult { Id = test.Id, Key = test.Key, Title = test.Title, Start = DateTime.Now, Profile = test.Profile, Planned = test.Seconds };
        if (test.Id == "board" && test.Seconds > 10) return await Task.Run(() => RunBoard(test, res, history, stop));
        if (test.Workers.Length == 0) return await Task.Run(() => Observe(test, res, history));
        // Disque : garde-fous et budget avant tout lancement ; relevés de santé avant et après, pris par l'application.
        var disk = WriteApproval.IsSsd(test) ? disks.FirstOrDefault(d => d.Key == test.Key) : null;
        Native.NvmeHealth? before = null;
        long granted = 0;
        if (disk != null)
        {
            (var why, before, var ok) = await Task.Run(() => Clearance(disk, test, history));
            if (why == null) (granted, why) = Grant(disk, test);
            if (why != null) return Blocked(res, test, why, before);
            test = test with { Workers = [("disk", DiskProfile.For(test.Seconds).Args(disk.TestPath, granted, test.Folder, ok!.Support, ok.Volume) + DiskProfile.Spin(disk))] };
        }
        var running = new RunningTest { Id = test.Id, Key = test.Key, Title = test.Title, Run = _run, Start = res.Start, Step = "Démarrage", Campaign = _campaign, Profile = test.Profile, Planned = test.Seconds, Machine = Context };
        using var guard = CancellationTokenSource.CreateLinkedTokenSource(stop);
        using var trace = Begin(running, guard);
        var sw = Stopwatch.StartNew();
        using var sampling = new CancellationTokenSource();
        var sensors = Target(test) is { } target ? Task.Run(() => Sample(target, sampling.Token)) : Task.FromResult<GpuSensors?>(null);
        var temps = disk != null && before?.TemperatureC != null ? Task.Run(() => DiskTemps(disk, sampling.Token)) : Task.FromResult<int?>(null);
        // Charge combinée : le travail simultané est mesuré ici, et un incident grave arrête aussi les autres processus, chacun avec le temps de rendre la main.
        bool combined = test.Key == "power";
        var meter = combined ? new LoadMeter() : null;
        using var halt = CancellationTokenSource.CreateLinkedTokenSource(guard.Token);
        string halted = "";
        void Grave(string why) { lock (halt) { if (!combined || halted != "" || stop.IsCancellationRequested || sw.Elapsed.TotalSeconds >= test.Seconds - 2) return; halted = why; } _log.Add("arrêt coordonné", why: why); halt.Cancel(); }
        var codes = await Task.WhenAll(test.Workers.Select(w => RunWorker(test, w.Kind, w.Args, res, trace, combined ? halt.Token : guard.Token, meter, sw, Grave, () => halted != "" ? halted : _exposed != null ? "preuve non protégée" : "")));
        sampling.Cancel();
        res.Sensors = await sensors;
        res.Seconds = sw.Elapsed.TotalSeconds;
        res.LastStep = trace.Step;
        if (meter != null) res.Load = Combined(test, res, codes, meter, halted);
        if (disk != null)
        {
            // Une écriture d'issue inconnue reste décomptée du budget.
            Budget.Settle(disk.Key, granted, Sent(res.Disk, _diskFinals, codes.Contains(Outcome.Crashed), disk.TestPath));
            var after = await Task.Run(() => Host.Health(disk));
            if (res.Disk != null)
            {
                res.Disk.Before = before; res.Disk.After = after; res.Disk.MaxTempC = await temps;
                // Emplacement haché, seulement pour un disque identifié : il sert à comparer plusieurs disques ou plusieurs emplacements.
                if (disk.Serial != "") res.Disk.Path = await Task.Run(() => Host.PathTag(disk)) ?? "";
            }
        }

        // Windows a-t-il relevé des erreurs matérielles pendant ce test ?
        await Task.Delay(Host.JournalDelayMs, CancellationToken.None);
        var seen = await Task.Run(() => Host.Events(res.Start, disks));
        Conclude(test, res, codes, guard.IsCancellationRequested, seen, DateTime.Now);
        return res;
    }

    /// Bilan de la charge combinée : chaque processus doit avoir rendu le bilan du bon mode et de la bonne carte, puis le recouvrement mesuré décide.
    public static LoadSummary Combined(TestDef test, TestResult res, IReadOnlyList<Outcome> codes, LoadMeter meter, string halted)
    {
        bool Whole(string kind) => kind switch
        {
            "cpu" => res.Cpu is { Complete: true, Mode: "all" },
            "ram" => res.Ram is { Complete: true, Mode: "load" },
            _ => res.Gpus is { Count: > 0 } g && g.All(x => x is { Complete: true, Mode: "burn" }),
        };
        var parts = test.Workers.Select((w, i) => (w.Kind, codes[i] == Outcome.Finished && Whole(w.Kind))).ToList();
        var s = LoadSummary.Of(meter, test.Seconds, res.Seconds, parts, test.LoadGpus, [.. (res.Gpus ?? []).Where(g => g.RoundTrips + g.Families.Sum(f => f.Blocks) > 0).Select(g => g.Target.Id).Distinct()], test.LoadWithoutGpu ? "" : test.LoadWhy, halted);
        s.Simulated = res.Cpu?.Simulated == true || res.Ram?.Simulated == true || res.Gpus?.Any(g => g.Simulated) == true;
        return s;
    }

    /// Bilans finaux reçus du dernier processus disque : un seul est recevable.
    int _diskFinals;

    /// Feu vert juste avant toute réservation : autorisation de cette campagne, même disque et même volume derrière la lettre, santé, historique. Why null : autorisé.
    (string? Why, Native.NvmeHealth? Health, WriteConsent? Consent) Clearance(DiskInfo disk, TestDef test, List<TestResult> history)
    {
        if (!disk.Testable) return (disk.Untestable, null, null);
        if (_plan?.Consents.GetValueOrDefault(disk.Key) is not { } ok) return (_plan?.Refused.GetValueOrDefault(disk.Key) ?? "vous n'avez pas autorisé d'écriture sur ce disque pour cette campagne", null, null);
        var volume = Host.DiskOfVolume(disk.TestPath);
        if (DiskSafety.Moved(disk, volume, Host.DiskOfPhysical(disk.Number)) is { } moved) return (moved, null, null);
        if (ok.Mismatch(_plan.Id, WriteApproval.IsActiveBoard(test), disk, test.Folder, DiskSafety.Tag(volume!), Host.VolumeTag(disk.TestPath)) is { } stale) return (stale, null, null);
        if (test.Folder != "" && Host.CheckFolder(disk.TestPath, test.Folder) is { } folder) return (folder, null, null);
        var now = Host.Health(disk);
        // Sans numéro de série, un ancien relevé peut venir d'un autre disque : seule la lecture faite à l'ouverture est comparable.
        var last = (disk.Serial == "" ? null : history.LastOrDefault(r => r.Key == disk.Key && r.Disk?.After != null)?.Disk?.After) ?? disk.Nvme;
        // Les sauvegardes confirmées couvrent les écarts connus à ce moment, pas ceux relevés depuis.
        var since = Since(disk.Key);
        if (ok.BackupConfirmed && (since == null || ok.At > since)) since = ok.At;
        return (DiskSafety.WriteBlock(disk, now ?? disk.Nvme, last) ?? DiskSafety.BackupFirst(history, disk.Key, since, Host.HistoryLost), now, ok);
    }

    /// Réserve les octets d'un essai : sa part du plafond accepté, réduite si l'espace libre a baissé depuis. Un espace qui a grandi ne change rien.
    (long Granted, string? Why) Grant(DiskInfo disk, TestDef test)
    {
        const string spent = "budget d'écriture de la campagne épuisé pour ce support";
        long wanted = Wanted(Budget, test, _next);
        if (Math.Min(wanted, Budget.Remaining(disk.Key)) < DiskTest.MinBytes) return (0, spent);
        var (room, why) = WriteApproval.Limit(wanted, Host.Free(disk.TestPath), Host.Reserve(disk.TestPath));
        if (why != null) return (0, why);
        long granted = Budget.Reserve(disk.Key, room);
        if (granted >= DiskTest.MinBytes) return (granted, null);
        Budget.Settle(disk.Key, granted, 0);
        return (0, spent);
    }

    /// Écritures de test refusées : rien n'est lancé, la raison est gardée. Ce n'est ni un succès ni une panne.
    static TestResult Blocked(TestResult res, TestDef test, string why, Native.NvmeHealth? health)
    {
        res.Status = TestStatus.Skipped;
        res.Credit = 0;
        res.Notes.Add($"Aucune écriture de test : {why}.");
        res.Disk = new DiskSummary { Target = DiskPath(test.Workers[0].Args) ?? "", End = DiskSummary.Refused, Missing = [why], Before = health };
        return res;
    }

    /// Consultation sans charge : état d'un support, ou analyse passive de la carte mère. Jamais une validation, jamais un crédit.
    TestResult Observe(TestDef test, TestResult res, List<TestResult> history)
    {
        res.Status = TestStatus.Inventory;
        res.Credit = 0;
        if (disks.FirstOrDefault(d => d.Key == test.Key) is { } d)
        {
            var now = Host.Health(d);
            res.Disk = new DiskSummary { Target = d.TestPath, Mode = "state", End = "consultation", Before = now, After = now, MaxTempC = now?.TemperatureC };
            res.Notes.Add("Consultation de l'état du support : aucune écriture, aucun fichier d'essai. Ce n'est pas un test d'intégrité des données.");
            res.Notes.AddRange(DiskText.State(d, now));
        }
        else if (test.Id == "board")
        {
            var nodes = Host.Devices();
            res.Board = new BoardSummary { Profile = "analyse passive", Topology = [Host.BoardLine(), .. Topology.Describe(nodes, disks)], Verdict = "Inventaire passif : aucun chemin exercé, rien n'est conclu sur leur stabilité" };
            res.Board.Paths.Add(new("Processeur, mémoire, carte graphique, SSD", "non exercés", "choisissez une durée pour les solliciter"));
            res.Board.Paths.Add(new("USB, réseau, audio", "observés passivement, non exercés"));
            if (nodes.Count == 0) res.Board.Limits.Add("arbre des périphériques illisible");
        }
        res.Seconds = (DateTime.Now - res.Start).TotalSeconds;
        res.LastStep = "Consultation";
        return res;
    }

    /// Température du disque toutes les 10 s pendant l'essai, si la source la donne ; null sinon.
    async Task<int?> DiskTemps(DiskInfo disk, CancellationToken stop)
    {
        int? max = null;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                if (Host.Health(disk)?.TemperatureC is { } t) max = Math.Max(max ?? t, t);
                await Task.Delay(10_000, stop);
            }
        }
        catch (OperationCanceledException) { }
        return max;
    }

    /// Volume visé par un test disque (paramètre path), ou null.
    public static string? DiskPath(string args) => Split(args).FirstOrDefault(a => a.StartsWith("path=", StringComparison.Ordinal))?[5..];

    /// Découpe des arguments ; un argument entre guillemets garde ses espaces (dossier choisi par l'utilisateur).
    public static List<string> Split(string args)
    {
        var list = new List<string>();
        var cur = new StringBuilder();
        bool quoted = false;
        foreach (char c in args)
            if (c == '"') quoted = !quoted;
            else if (c == ' ' && !quoted) { if (cur.Length > 0) list.Add(cur.ToString()); cur.Clear(); }
            else cur.Append(c);
        if (cur.Length > 0) list.Add(cur.ToString());
        return list;
    }

    /// Carte visée par un test de carte graphique, ou null.
    public static string? Target(TestDef test) =>
        test.Workers.Where(w => w.Kind == "gpu").SelectMany(w => w.Args.Split(' ')).FirstOrDefault(a => a.StartsWith("device=", StringComparison.Ordinal))?[7..] is { } id && id != "all" ? id : null;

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
        res.WindowsReadable = seen.Readable;
        foreach (var g in events.GroupBy(e => e.Text)) res.Notes.Add($"Signalé par Windows pendant le test : {g.Key}" + (g.Count() > 1 ? $", {g.Count()} fois" : ""));
        bool gpuTest = test.Workers.All(w => w.Kind == "gpu");
        if (!seen.Readable) res.Notes.Add(gpuTest ? "Journal de Windows illisible : seuls les calculs ont été vérifiés, une réinitialisation du pilote n'aurait pas pu être vue"
            : "Journal de Windows illisible : ses erreurs matérielles éventuelles pendant ce test n'ont pas pu être vérifiées");
        bool flagged = events.Any(e => e.Key == test.Key || test.Workers.Any(w => w.Kind == e.Key));

        // Écart relevé avec une référence de l'hôte douteuse : gardé, mais l'essai du disque n'est pas concluant, ni réussi ni en erreur.
        bool doubt = res.Errors.Count > 0 && res.Errors.All(Proofs.Doubtful);
        bool partial = test.Key == "power" && res.Load is not { Complete: true };
        res.Status = codes.Contains(Outcome.Crashed) ? TestStatus.Crashed
            : res.Errors.Count > 0 && !doubt ? TestStatus.Errors
            : stopped ? TestStatus.Stopped
            : codes.Contains(Outcome.Skipped) || flagged || doubt || partial ? TestStatus.Skipped
            : TestStatus.Ok;
        if (doubt && res.Errors.All(e => e.Ram != null)) res.Notes.Add("Test non validé : la référence de contrôle s'est contredite, rien n'est attribué à la mémoire vive");
        if (flagged && res.Status == TestStatus.Skipped) res.Notes.Add(gpuTest ? "Test non validé : incident du système graphique pendant le test, sans écart numérique démontré"
            : "Test non validé : Windows a relevé un incident matériel pendant qu'il tournait");
        // Durée nominale, sans les retards de lancement ou de fermeture. Les tests processeur et graphique annoncent eux-mêmes ce qu'ils ont couvert.
        res.Credit = res.Status != TestStatus.Ok ? 0
            : test.Id == "cpu" ? res.Cpu!.Credit
            : gpuTest ? (res.Gpus is [{ Complete: true, Mode: "full" } one] && one.Problems(Target(test), 0).Count == 0 ? one.Credit : 0)
            // Disque : seuls les essais autonomes, complets et attribuables au volume demandé valent une durée ; la seule durée écoulée ne prouve rien.
            : test.Workers is [("disk", _)] ? (res.Disk is { Complete: true, Mode: "full", Simulated: false } ds && DiskPath(test.Workers[0].Args) is { } p && ds.Problems(p, 0).Count == 0 ? test.Seconds : 0)
            // Mémoire : la durée ne vaut que si toutes les étapes ont été vérifiées sur la zone prévue. Charge combinée : seulement avec un recouvrement mesuré suffisant.
            : test.Id == "ram" ? (res.Ram is { Complete: true, Mode: "full" } rs && rs.Problems("full", test.Seconds, 0).Count == 0 ? rs.Credit : 0)
            // Essai à deux : il compare, il ne remplace pas la charge combinée complète.
            : test.Id == "power" ? (res.Load is { Simulated: false } ? test.Seconds : 0)
            : 0;
        if (test.Key == "power" && test.Id != "power") res.Notes.Add("Essai de comparaison : il ne compte pas comme une charge combinée complète");
        if (res.Load is { } ls) res.Notes.Insert(0, LoadText.Conclusion(ls, res.Errors.Count == 0 && events.Count == 0));
    }

    /// Recoupe le code de sortie d'un processus de test avec ce qu'il a réellement transmis.
    /// dones : messages finaux reçus ; gpuTarget : carte demandée ; gpuMode : full, burn ou replay.
    public static Outcome Assess(string kind, string key, int code, bool killed, bool stopped, bool ended, int errors, string step, TestResult res,
        int dones = 1, string? gpuTarget = null, string gpuMode = "full", bool stalled = false, string crashLog = "", string? diskTarget = null, string ramMode = "full", double? seconds = null, bool started = true)
    {
        Outcome Odd(string why) { res.Notes.Add($"Anomalie de protocole, test non validé : {why}. Cela seul ne prouve aucune panne"); return Outcome.Skipped; }
        if (killed)
        {
            var (freeze, text) = Frozen(kind, step, started, stalled);
            res.Errors.Add(new TestError(key, text) { Kind = freeze });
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
        // Disque : un bilan structuré, unique, du volume demandé. Le parent recoupe le plan et la couverture lui-même.
        if (kind == "disk" && code is 0 or 2)
        {
            if (res.Disk is not { } ds) return Odd("le bilan du test disque manque");
            if (diskTarget != null && ds.Problems(diskTarget, res.Errors.Count(e => e.Disk is { Kind: DiskFault.Data })) is { Count: > 0 } dp) return Odd(dp[0]);
            if (code == 0 && !stopped && !ds.Complete) return Odd("le bilan du test disque reste incomplet");
        }
        // Mémoire : même exigence, bilan unique du mode demandé. Les écarts déjà reçus restent, quel que soit le sort du bilan.
        if (kind == "ram" && code is 0 or 2)
        {
            if (res.Ram is not { } rs) return Odd("le bilan de la mémoire vive manque");
            if (rs.Problems(ramMode, seconds ?? rs.Planned, res.Errors.Count(e => e.Ram != null)) is { Count: > 0 } rp) return Odd(rp[0]);
            if (code == 0 && !stopped && !rs.Complete) return Odd("le bilan de la mémoire vive reste incomplet");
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

    public const string NeverStarted = "never-started", Stuck = "frozen", TooLong = "too-long";

    /// Trois blocages différents, jamais confondus : rien n'a commencé, le travail s'est arrêté, ou la durée est largement dépassée. Aucun n'accuse un pilote sans raison.
    public static (string Kind, string Text) Frozen(string kind, string step, bool started, bool stalled)
    {
        string what = kind switch { "gpu" => "La carte graphique ou son pilote", "disk" => "Le disque ou sa liaison", "ram" => "Le test de la mémoire vive", _ => "Le test du processeur" };
        string at = step == "" ? "" : $" pendant « {step} »";
        return !started ? (NeverStarted, $"{what} n'a terminé aucun travail{at} : blocage au démarrage, test arrêté. Cause inconnue, rien n'a été vérifié")
            : stalled ? (Stuck, $"{what} ne répond plus{at} : aucun travail terminé depuis {StallSeconds:0} s, test arrêté")
            : (TooLong, $"Le test a largement dépassé sa durée{at} : il a été arrêté");
    }

    async Task<Outcome> RunWorker(TestDef test, string kind, string args, TestResult res, RunTrace trace, CancellationToken stop, LoadMeter? meter = null, Stopwatch? clock = null, Action<string>? grave = null, Func<string>? cause = null)
    {
        Process p;
        try { p = Launch(Host, Arguments(test, kind, args), keepErrors: true); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            lock (res) res.Notes.Add($"Le processus de test n'a pas pu démarrer ({e.Message}). Ce n'est pas une panne du matériel");
            return Outcome.Skipped;
        }
        using var owned = p;
        int pid = p.Id;
        _log.Add("lancé", kind, pid, args.Split(' ').FirstOrDefault(a => a.StartsWith("mode=", StringComparison.Ordinal)) ?? "");
        // Sortie d'erreur : seule trace d'un plantage du processus (les rapports d'erreur de Windows y sont désactivés). Les 4 derniers Kio sont gardés.
        var tail = new StringBuilder();
        var errTask = Task.Run(async () =>
        {
            var buf = new char[1024];
            for (int n; (n = await p.StandardError.ReadAsync(buf, CancellationToken.None)) > 0;)
                lock (tail) { tail.Append(buf, 0, n); if (tail.Length > 4096) tail.Remove(0, tail.Length - 4096); }
        });
        bool killed = false, stalled = false, forced = false;
        // Demande d'arrêt de l'utilisateur sans réponse : le processus est fermé, sans rien reprocher au composant.
        using var late = new Timer(_ => { if (Alive()) { forced = true; _log.Add("arrêt forcé", kind, pid, why: $"pas de réponse à la demande d'arrêt en {StopSeconds:0} s"); End(); } });
        using var reg = stop.Register(() => { if (!Alive()) return; _log.Add("arrêt demandé", kind, pid, why: cause?.Invoke() is { Length: > 0 } c ? $"arrêt coordonné : {c}" : "demande de l'utilisateur"); late.Change(TimeSpan.FromSeconds(StopSeconds), Timeout.InfiniteTimeSpan); try { p.StandardInput.WriteLine("stop"); p.StandardInput.Flush(); } catch (Exception e) when (e is IOException or InvalidOperationException) { } });
        // Ces deux fonctions servent sur des fils de minuterie : un processus déjà rendu ne doit pas y lever d'exception, elle fermerait l'application.
        bool Alive() { try { return !p.HasExited; } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { return false; } }
        void End() { try { p.Kill(); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { } }
        void Kill(string why) { if (forced || !Alive()) return; killed = true; _log.Add("arrêt forcé", kind, pid, why: why); End(); }
        // Garde-fou : un test figé bien au-delà de sa durée est arrêté.
        using var watchdog = new Timer(_ => Kill("durée largement dépassée"), null, TimeSpan.FromSeconds(test.Seconds + 120), Timeout.InfiniteTimeSpan);
        // Carte graphique : le minuteur peut avancer alors que le pilote ne rend plus la main. Seul le travail terminé compte.
        long lastBeat = 0;
        var beatSeen = Stopwatch.StartNew();
        // Processeur et mémoire ont leurs propres échéances et des repos voulus : ce garde-fou ne les concerne pas.
        using var stallDog = new Timer(_ => { if (kind is "gpu" or "disk" && (lastBeat > 0 || beatSeen.Elapsed.TotalSeconds > StartSeconds) && beatSeen.Elapsed.TotalSeconds > StallSeconds && Alive()) { stalled = true; Kill("aucun travail terminé"); } }, null, 5000, 5000);

        // Écart vérifié, si la campagne doit s'y arrêter : le processeur passe à son rejeu puis conclut ; les autres ont le temps de finir la relecture en cours.
        bool concluding = false;
        void Finish() { if (!Alive()) return; _log.Add("arrêt demandé", kind, pid, why: "écart vérifié, relectures faites"); late.Change(TimeSpan.FromSeconds(StopSeconds), Timeout.InfiniteTimeSpan); Tell("stop"); }
        void Tell(string what) { try { p.StandardInput.WriteLine(what); p.StandardInput.Flush(); } catch (Exception e) when (e is IOException or InvalidOperationException) { } }
        using var conclude = new Timer(_ =>
        {
            // Une relecture a pu montrer que la référence était douteuse : l'essai continue alors normalement.
            lock (res) if (!res.Errors.Any(Proofs.Verified)) { concluding = false; return; }
            Finish();
        });
        void Conclusion()
        {
            if (!StopOnVerified || concluding || meter != null) return; // une charge combinée a déjà son arrêt coordonné
            concluding = true;
            if (kind == "cpu") Tell("confirm");
            conclude.Change(TimeSpan.FromSeconds(kind == "cpu" ? CpuTest.ConfirmSeconds + 15 : 5), Timeout.InfiniteTimeSpan);
        }

        string key = kind == "disk" ? test.Key : kind;
        string step = "";
        bool ended = false;
        int errors = 0, dones = 0;
        while (await p.StandardOutput.ReadLineAsync(CancellationToken.None) is { } line)
        {
            if (Msg.Parse(line) is not { } m) continue;
            // Protégé d'abord : l'écriture se fait à part, cette lecture n'attend jamais le disque.
            if (m.T == "step") trace.Enter(m.Text, kind == "disk" && step != "" && step != m.Text ? step : null);
            trace.See(kind, Proofs.Where(kind, m, test.Key), m);
            lock (res)
                switch (m.T)
                {
                    case "progress" when m.Beat != lastBeat: lastBeat = m.Beat; beatSeen.Restart(); if (meter != null) lock (meter) meter.See(kind, m.Beat, clock!.Elapsed.TotalSeconds); break;
                    case "step": step = m.Text; break;
                    case "error":
                        errors++;
                        res.Errors.Add(Proofs.Read(Proofs.Where(kind, m, test.Key), m));
                        if (Proofs.Verified(res.Errors[^1])) { grave?.Invoke($"écart vérifié pendant le travail de {LoadSummary.NameOf(kind)}"); Conclusion(); }
                        break;
                    case "replay": Proofs.Complete(res.Errors, key, m); break;
                    case "note": res.Notes.Add(m.Text); break;
                    case "skip": res.Notes.Add(m.Text); ended = true; break;
                    case "done":
                        ended = true;
                        dones++;
                        if (m.Gpus != null) (res.Gpus ??= []).AddRange(m.Gpus);
                        if (m.Disk != null) res.Disk = m.Disk;
                        if (m.Ram != null)
                        {
                            res.Ram = m.Ram;
                            res.Notes.RemoveAll(n => n.StartsWith("Test de la mémoire incomplet", StringComparison.Ordinal)); // le bilan le dit déjà, en détail
                        }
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
        _log.Add("terminé", kind, pid, code: p.ExitCode);
        if (forced && !killed)
        {
            lock (res) res.Notes.Add($"Le processus de test n'a pas répondu à la demande d'arrêt en {StopSeconds:0} s : il a été fermé de force. Cela ne dit rien du composant");
            if (kind == "disk") _diskFinals = 0;
            return Outcome.Skipped;
        }

        string gpuMode = args.Contains("mode=burn") ? "burn" : args.Contains("mode=link") ? "link" : "full";
        if (kind == "disk") _diskFinals = dones;
        string ramMode = args.Contains("mode=load") ? "load" : args.Contains("mode=board") ? "board" : "full";
        Outcome outcome;
        lock (res) outcome = Assess(kind, key, p.ExitCode, killed, stop.IsCancellationRequested, ended, errors, step, res, dones, kind == "gpu" ? Target(test) : null, gpuMode, stalled, crashLog, kind == "disk" ? DiskPath(args) : null, ramMode, test.Seconds, lastBeat > 0);
        if (outcome != Outcome.Finished) grave?.Invoke(outcome == Outcome.Crashed ? $"{LoadSummary.NameOf(kind)} s'est arrêté anormalement" : $"{LoadSummary.NameOf(kind)} n'a pas pu continuer");
        return outcome;
    }

    /// Arguments d'un processus de test : les mêmes que ceux à taper en ligne de commande.
    public static List<string> Arguments(TestDef test, string kind, string args) =>
        ["--worker", kind, $"seconds={test.Seconds.ToString(CultureInfo.InvariantCulture)}", .. Split(args)];

    static Process Launch(IReadOnlyList<string> args) => Launch(RunnerHost.Real, args);
    internal static Process Launch(RunnerHost host, IReadOnlyList<string> args, bool keepErrors = false)
    {
        var (file, list) = host.Command(args);
        var psi = new ProcessStartInfo(file)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = keepErrors, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = keepErrors ? Encoding.UTF8 : null,
        };
        foreach (var a in list) psi.ArgumentList.Add(a);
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

    /// Refait un motif disque sur un fichier temporaire neuf (256 Mio, 30 s), avec l'autorisation donnée par WriteApproval.DecideReplay.
    /// Affiché, jamais enregistré : n'efface pas l'écart, ne donne aucun crédit.
    public static async Task<string> ReplayAsync(DiskFault fault, DiskInfo disk, WriteConsent ok, RunnerHost? host = null)
    {
        host ??= RunnerHost.Real;
        // Recontrôlé juste avant l'écriture : l'écart d'origine ne bloque pas le rejeu, un support en danger ou remplacé si.
        var volume = host.DiskOfVolume(disk.TestPath);
        if ((DiskSafety.Moved(disk, volume, host.DiskOfPhysical(disk.Number)) ?? ok.Mismatch(ok.Campaign, false, disk, ok.Folder, DiskSafety.Tag(volume!), host.VolumeTag(disk.TestPath))
            ?? DiskSafety.WriteBlock(disk, host.Health(disk) ?? disk.Nvme, disk.Nvme)) is { } why0) return $"Rejeu refusé : {why0}.";
        using var p = Launch(host, [.. ReplayArgs(fault, disk.TestPath), $"support={ok.Support}", $"volume={ok.Volume}", .. ok.Folder == "" ? Array.Empty<string>() : [$"folder={ok.Folder}"]]);
        DiskSummary? sum = null;
        int faults = 0;
        string why = "";
        while (await p.StandardOutput.ReadLineAsync() is { } line)
            if (Msg.Parse(line) is { } m) { if (m.T == "done") sum = m.Disk; else if (m.T == "error" && m.DiskFault?.Kind == DiskFault.Data) faults++; else if (m.T == "skip") why = m.Text; }
        await p.WaitForExitAsync();
        const string keep = " L'écart d'origine reste dans l'historique ; ce rejeu ne donne aucune durée acquise.";
        return p.ExitCode switch
        {
            0 when sum != null => $"Motif refait sur un fichier neuf sans écart ({sum.Coverage}). Un nouveau fichier n'occupe pas forcément les mêmes cellules.{keep}",
            2 when faults > 0 => $"L'écart s'est reproduit sur un fichier neuf ({faults} donnée(s) fausse(s)). {DiskText.DataFirst}{keep}",
            3 or 2 => $"Le rejeu n'a pas pu être mené : {(why != "" ? why : sum?.Missing.FirstOrDefault() ?? "raison inconnue")}.{keep}",
            _ => $"Le rejeu s'est interrompu anormalement (code {(uint)p.ExitCode:X8}).{keep}",
        };
    }

    public static List<string> ReplayArgs(DiskFault f, string root) =>
        ["--worker", "disk", "seconds=30", $"path={root}", "sizegb=0.25", "maxgb=0.25", "mode=replay", $"pattern={f.Pattern}", $"seed=0x{f.Seed:X16}"];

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
