// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using Saumon.Workers;

namespace Saumon.Core;

/// Processus de charge vu par le coordinateur. Simulable : la recette remplace les vrais processus.
public interface IBoardWorker
{
    string Kind { get; }
    /// Travaux réellement terminés (0 tant que le processus prépare ou compile). Aucune heure ici : seul le coordinateur date, avec sa propre horloge.
    long Beats { get; }
    /// Relectures séquentielles du SSD : octets relus et secondes passées dans ces lectures seulement.
    (long Bytes, double Seconds) Reads { get; }
    /// Raison donnée par un processus qui n'a pas pu faire son essai (mémoire libre insuffisante, OpenCL absent…). Ce n'est pas une anomalie du matériel.
    string? Refusal { get; }
    /// Disque en mode serve : jeu de données prêt.
    bool Ready { get; }
    /// Arrêté, et tous ses messages lus.
    bool Exited { get; }
    /// Code de sortie, connu seulement après l'arrêt.
    int? ExitCode { get; }
    /// Le processus a envoyé son bilan ou son refus : sans cela, une fin « propre » ne dit pas ce qui a été vérifié.
    bool Reported { get; }
    /// Ses messages n'ont pas pu être lus jusqu'au bout ; vide si tout va bien.
    string Broken => "";
    /// Dernières lignes de sa sortie d'erreur, seule trace d'un plantage.
    string CrashLog => "";
    int Pid => 0;
    IReadOnlyList<Msg> Errors { get; }
    void Send(string line);
    void Kill();
}

/// Fin d'un processus, vue par le coordinateur. Kind : l'une des constantes de BoardCampaign.
public sealed record BoardExit(string Path, string Phase, double At, string Kind, int? Code, string Why = "");

/// Transition notée pour la chronologie : lancement, demande d'arrêt et sa cause, fin.
public sealed record BoardStep(string What, string Path, int Pid = 0, string Mode = "", string Why = "", int? Code = null);

public interface IBoardLauncher : IDisposable
{
    IBoardWorker Start(string kind, string args, int seconds);
    /// Bilan final du processus disque, et nombre de bilans reçus : un seul est recevable.
    DiskSummary? DiskDone => null;
    int DiskFinals => 0;
    void IDisposable.Dispose() { }
}

public interface IBoardClock
{
    double Now { get; }
    bool Stop { get; }
    void Sleep(double seconds);
}

/// Coordinateur du parcours carte mère : un seul processus disque garde le jeu de données, les autres chemins sont lancés phase par phase.
/// Contrat de sortie, le même pour toutes les phases : un processus de charge ne s'arrête jamais de lui-même avant qu'on le lui demande, sauf refus motivé (code 3).
/// Après la demande, 0, 2 et 3 sont normaux : son propre profil peut rester inachevé. Tout autre code est un plantage, où qu'il tombe dans la phase.
/// Une coupure de processus ne prouve aucune panne de composant : elle empêche seulement un constat favorable.
/// Arrêt des phases dépendantes sur intégrité perdue, alerte critique, disparition ou référence de l'hôte invalide ; jamais de charge plus forte ensuite.
public sealed class BoardCampaign(IBoardLauncher launcher, IBoardClock clock)
{
    public double Tick { get; init; } = 0.5;
    public double StallSeconds { get; init; } = 90;
    public string CpuCores { get; init; } = "0";
    public string? GpuDevice { get; init; }
    /// Arguments du processus disque (mode serve), ou null si le SSD n'est pas exercé.
    public string? DiskArgs { get; init; }
    /// Contrôle de sécurité appelé à chaque pas : alerte critique, support disparu… null si rien à signaler.
    public Func<string?> Watch { get; init; } = () => null;
    /// Appelé au début de chaque phase : l'étape est écrite sur le disque avant la charge, pour être retrouvée après un plantage.
    public Action<string> Entering { get; init; } = _ => { };
    /// Appelé à la fin de chaque phase réellement lancée, avec son bilan.
    public Action<BoardPhaseResult> Finished { get; init; } = _ => { };
    /// Appelé une fois par phase, quand tous ses chemins travaillent vraiment : moment utile pour relever les liaisons sous charge.
    public Action<BoardPhase> Loaded { get; init; } = _ => { };
    public Func<DateTime> Today { get; init; } = () => DateTime.Now;
    /// Durée maximale de la préparation du fichier temporaire, en plus de la durée des phases.
    public const double PrepareMax = 180;
    public double PrepareSeconds { get; init; } = PrepareMax;
    public const string Preparation = "Préparation du fichier temporaire du SSD";
    /// Tous les processus lancés, pour vérifier qu'aucun ne survit.
    public List<IBoardWorker> Started { get; } = [];
    /// Messages d'erreur reçus, avec le chemin qui les a émis.
    public List<(string Path, Msg Msg)> Errors { get; } = [];

    /// Transitions, pour la chronologie locale.
    public Action<BoardStep> Trace { get; init; } = _ => { };
    /// Délai laissé à un processus pour s'arrêter de lui-même avant l'arrêt forcé.
    public double Grace { get; init; } = 5;
    public const string Requested = "arrêt demandé", Refused = "refus", Forced = "arrêt forcé", Crashed = "plantage", Early = "fin spontanée", Silent = "fin sans bilan";

    /// Fins déjà classées : la première observation d'un processus n'est jamais remplacée.
    readonly Dictionary<IBoardWorker, BoardExit> _ends = new(ReferenceEqualityComparer.Instance);
    readonly HashSet<IBoardWorker> _asked = new(ReferenceEqualityComparer.Instance), _killed = new(ReferenceEqualityComparer.Instance);
    /// Chemins mis en défaut par la seule fin de leur processus, sans écart de calcul.
    readonly HashSet<string> _cut = [];
    string _phase = "";
    double _t0;
    IBoardWorker? _disk;
    /// Raison pour laquelle le SSD n'est plus exercé ; null tant qu'il l'est.
    string? _diskWhy;
    readonly HashSet<string> _faulty = [];

    public BoardSummary Run(IReadOnlyList<BoardPhase> phases, string profile)
    {
        var s = new BoardSummary { Profile = profile, Planned = phases.Sum(p => p.Seconds) };
        string? halt = null;
        double t0 = clock.Now;
        try
        {
            halt = Prepare(phases, s);
            t0 = _t0 = clock.Now;
            s.StartAt = Today();
            foreach (var ph in phases)
            {
                var r = new BoardPhaseResult { Key = ph.Key, Name = ph.Name, Planned = ph.Seconds, Paths = ph.Paths };
                s.Phases.Add(r);
                if (halt != null) { r.State = $"non lancée : arrêt de sécurité ({halt})"; continue; }
                if (s.Stopped) { r.State = "non lancée : arrêt demandé"; continue; }
                if (ph.Excluded != "") { r.State = $"exclue : {ph.Excluded}"; continue; }
                if (ph.Key == "final")
                {
                    // Reprise séparée des seuls chemins encore sains : un chemin en défaut n'est jamais relancé.
                    foreach (var p in ph.Paths.Where(p => _faulty.Contains(p) || p == "disk" && _diskWhy != null))
                        r.Detail = Join(r.Detail, p == "disk" && _diskWhy != null ? $"sans le SSD : {_diskWhy}" : $"sans le chemin {Name(p)}, en défaut");
                    r.Paths = ph.Paths.Where(p => !_faulty.Contains(p) && !(p == "disk" && _diskWhy != null)).ToArray();
                    if (ph.Paths.Length > 0 && r.Paths.Length == 0) { r.State = $"non lancée : {r.Detail}"; continue; }
                }
                else
                {
                    if (ph.Paths.FirstOrDefault(p => p != "disk" && _faulty.Contains(p)) is { } bad) { r.State = $"non lancée : chemin {Name(bad)} en défaut, pas de charge plus forte"; continue; }
                    if (ph.Paths.Contains("disk") && _diskWhy != null) { r.State = $"contrôle de stockage non exécuté : {_diskWhy}"; continue; }
                }
                Entering(_phase = ph.Name);
                halt = RunPhase(ph, r, t0, s);
                Finished(r);
            }
            if (halt != null)
            {
                // Retour au repos, sans charge, avant de rendre la main.
                StopAll($"arrêt de sécurité : {halt}");
                double until = clock.Now + Math.Min(10, phases.LastOrDefault()?.Seconds ?? 10);
                while (clock.Now < until && !clock.Stop) clock.Sleep(Tick);
                s.Halt = halt;
            }
        }
        finally
        {
            StopAll(s.Stopped ? "demande de l'utilisateur" : "fin du parcours");
            // Windows met un instant à terminer un processus arrêté de force : ce n'est pas un orphelin.
            double grace = clock.Now + 5;
            while (Started.Any(w => !w.Exited) && clock.Now < grace) clock.Sleep(Tick);
            s.Orphans = Started.Count(w => !w.Exited);
            int before = Errors.Count;
            Collect();
            foreach (var (path, m) in Errors.Skip(before)) if (Severe(m) != null) _faulty.Add(path);
            // Fins que nulle phase n'a encore dites : le plus souvent celle du processus du SSD, gardé jusqu'au bout.
            foreach (var w in Started.Where(w => w.Exited)) if (Judge(w) is { } odd) { s.Limits.Add(odd); _unclear = true; }
            s.Exits = _ends.Values.Where(e => e.Kind != Requested).OrderBy(e => e.At).ToList();
            s.CrashLogs = Started.Where(w => _ends.GetValueOrDefault(w)?.Kind == Crashed && w.CrashLog.Trim() != "").Select(w => GpuText.Clean(w.CrashLog, 2000)).ToList();
            s.Actual = clock.Now - t0;
        }
        Conclude(s);
        return s;
    }

    static string Name(string path) => path switch { "cpu" => "processeur", "ram" => "mémoire", "gpu" => "carte graphique", "disk" => "SSD", _ => path };

    /// Préparation du fichier temporaire, annoncée à part, bornée, et hors de la durée des phases. Jamais recommencée ni réduite ensuite.
    string? Prepare(IReadOnlyList<BoardPhase> phases, BoardSummary s)
    {
        if (DiskArgs == null || !phases.Any(p => p.Excluded == "" && p.Paths.Contains("disk"))) return null;
        Entering(_phase = Preparation);
        _t0 = clock.Now;
        double from = clock.Now;
        var disk = _disk = launcher.Start("disk", DiskArgs, (int)(s.Planned + PrepareSeconds + 120));
        Track("disk", disk, "mode=serve");
        int seen = Errors.Count;
        string? halt = null, why = null;
        while (!disk.Ready)
        {
            if (clock.Stop) { s.Stopped = true; why = "arrêt demandé pendant la préparation"; break; }
            bool gone = disk.Exited; // relevé avant les messages : la dernière erreur n'est jamais perdue
            if ((halt = Serious(ref seen) ?? Watch()) != null) break;
            if (gone) { string? odd = Judge(disk); why = disk.Refusal ?? odd ?? "le fichier temporaire n'a pas pu être préparé"; break; }
            if (clock.Now - from >= PrepareSeconds) { why = $"préparation du fichier temporaire non terminée en {PrepareSeconds:0} s, l'essai du SSD n'est pas lancé"; break; }
            clock.Sleep(Tick);
        }
        s.PreparationSeconds = clock.Now - from;
        s.Preparation = halt != null ? $"arrêtée : {halt}" : why ?? "terminée";
        if (halt == null && why == null) return null;
        _diskWhy = why ?? halt;
        Retire([disk], s.Stopped ? "demande de l'utilisateur" : $"préparation abandonnée : {_diskWhy}");
        return halt;
    }

    /// Travail d'un chemin pendant une phase : temps où il terminait vraiment quelque chose, opérations, octets échangés et temps de ces seuls accès.
    sealed class Meter { public double Active, From = -1, ReadSeconds; public long Beats, Bytes; }

    string? RunPhase(BoardPhase ph, BoardPhaseResult r, double t0, BoardSummary s)
    {
        string[] paths = r.Paths;
        // Alternances : le premier chemin travaille toute la phase, le second s'allume et s'éteint par tranches. Contrôle final : un seul chemin à la fois.
        bool alt = ph.Key == "alt" && paths.Length == 2, final = ph.Key == "final" && paths.Length > 0;
        double slice = Math.Max(5, ph.Seconds / 6.0);
        double[] ends = final ? BoardPlan.FinalEnds(paths, ph.Seconds) : [];
        int turn = 0;
        var running = new Dictionary<string, IBoardWorker>();
        var lit = new HashSet<string>();
        var dropped = new HashSet<string>();
        var meters = paths.ToDictionary(p => p, _ => new Meter());
        double start = clock.Now, end = start + ph.Seconds;
        r.From = start - t0;
        r.State = "en cours";
        int seen = Errors.Count;
        bool loaded = false;

        void Light(string p)
        {
            if (p == "disk") running[p] = _disk!;
            else
                foreach (var (kind, args) in BoardPlan.Workers(p, CpuCores, GpuDevice))
                {
                    running[p] = launcher.Start(kind, args, ph.Seconds + 30);
                    Track(p, running[p], args.Split(' ')[0]);
                }
            // Rien de ce qui a été fait avant cet allumage n'est compté dans la phase.
            if (running.TryGetValue(p, out var w)) { var pulse = _pulse[w]; (pulse.Beats, pulse.Reads, pulse.WorkedAt, pulse.AwakeAt) = (w.Beats, w.Reads, double.NegativeInfinity, clock.Now); }
            if (p == "disk") _disk!.Send("read");
        }
        void Rest(string p)
        {
            if (!running.Remove(p, out var w)) return;
            Observe(w, clock.Now, meters[p]);
            string? odd = null;
            if (p != "disk") { Retire([w], s.Stopped ? "demande de l'utilisateur" : final || alt && clock.Now < end ? "fin de la tranche" : "fin de la phase"); odd = Judge(w); }
            else if (w.Exited) LostDisk();
            else w.Send("rest");
            if (odd != null) r.Detail = Join(r.Detail, odd);
        }
        void LostDisk()
        {
            if (_diskWhy != null) return;
            _diskWhy = "processus de stockage arrêté : jeu de données invalidé, il n'est pas recréé" + (Judge(_disk!) is { } odd ? $" ({odd})" : "");
            if (paths.Contains("disk")) r.Detail = Join(r.Detail, _diskWhy);
        }
        void Drop(string p) { running.Remove(p); lit.Remove(p); dropped.Add(p); }
        void Sync()
        {
            double t = clock.Now - start;
            while (final && turn < paths.Length - 1 && t >= ends[turn]) turn++;
            for (int i = 0; i < paths.Length; i++)
            {
                bool want = !dropped.Contains(paths[i]) && (final ? i == turn : !alt || i == 0 || (int)(t / slice) % 2 == 0);
                if (want && lit.Add(paths[i])) Light(paths[i]);
                else if (!want && lit.Remove(paths[i])) Rest(paths[i]);
            }
        }
        // La carte graphique doit d'abord préparer ses programmes : le dernier contrôle peut attendre un peu son premier vrai travail, jamais plus de 10 s.
        bool Late() => final && clock.Now < end + 10 && !dropped.Contains(paths[^1]) && meters[paths[^1]].Active < 2;

        string? halt = null;
        while (clock.Now < end || Late())
        {
            if (clock.Stop) { s.Stopped = true; r.State = "interrompue à votre demande"; break; }
            Sync();
            clock.Sleep(Tick);
            double now = clock.Now;
            // Arrêts relevés avant la lecture des messages : la dernière erreur d'un processus terminé n'est jamais perdue.
            var gone = running.Values.Where(w => w.Exited).ToHashSet();
            bool diskGone = _disk is { Exited: true };
            foreach (var (p, w) in running) Observe(w, now, meters[p]);
            if ((halt = Serious(ref seen) ?? Watch()) != null) break;
            if (diskGone && _diskWhy == null)
            {
                // Même au repos : le jeu de données est perdu avec son processus.
                LostDisk();
                if (_disk!.Errors.Any(e => e.DiskFault?.Kind == DiskFault.Removed || e.Kind == DiskFault.Removed)) { halt = "le support de stockage a disparu"; break; }
                if (paths.Contains("disk")) Drop("disk");
            }
            foreach (var (p, w) in running.Where(kv => kv.Key != "disk" || _diskWhy == null).ToList())
            {
                if (gone.Contains(w))
                {
                    if (p == "disk") continue;
                    Drop(p);
                    r.Detail = Join(r.Detail, Judge(w)!);
                }
                else if (Stalled(w, now))
                {
                    string why = $"chemin {Name(p)} figé plus de {StallSeconds:0} s, processus arrêté";
                    Stop(w, why);
                    _ends[w] = new(p, _phase, now - t0, Forced, null, why);
                    Drop(p);
                    _faulty.Add(p);
                    if (p == "disk") _diskWhy = why;
                    r.Detail = Join(r.Detail, why);
                }
            }
            // Travail réel : un processus qui compile, qui prépare ou qui se repose ne compte pas.
            int active = 0;
            foreach (var p in lit)
                if (Active(running, p, now))
                {
                    active++;
                    var m = meters[p];
                    if (m.From < 0) m.From = now - Tick - t0;
                    m.Active += Tick;
                }
            if (paths.Length > 0 && active == (final ? 1 : paths.Length)) r.Overlap += Tick;
            if (!loaded && r.Overlap >= 3) { loaded = true; Loaded(ph); }
        }
        foreach (var p in lit.ToList()) Rest(p);
        r.Actual = clock.Now - start;
        foreach (var p in paths)
        {
            var m = meters[p];
            r.Work.Add(new(Name(p), Math.Max(0, m.From), m.Active, m.Active > 0 ? Done(p, m) : "aucun travail terminé"));
            // Débit des seuls accès utiles : ni préparation, ni petits accès aléatoires, ni pauses. Trop peu de données : pas de débit.
            if (p is "disk" or "gpu" && m.Bytes >= 32L * DiskEngine.Block && m.ReadSeconds > 0)
            {
                double rate = m.Bytes / 1e6 / m.ReadSeconds;
                if (p == "disk") r.DiskRate = rate; else r.GpuRate = rate;
            }
        }
        halt ??= Serious(ref seen);
        if (halt != null) { r.State = "arrêtée"; r.Detail = Join(r.Detail, halt); return halt; }
        if (r.State != "en cours") return null;
        if (final)
        {
            foreach (var p in paths.Where(p => meters[p].Active == 0 && !dropped.Contains(p))) r.Detail = Join(r.Detail, $"chemin {Name(p)} non contrôlé : aucun travail terminé à temps");
        }
        else if (paths.Length > 0 && r.Overlap == 0) r.Detail = Join(r.Detail, "aucun travail effectif mesuré sur tous les chemins de la phase en même temps");
        r.State = r.Detail == "" ? "terminée" : "terminée avec réserve";
        return null;
    }

    static string Done(string path, Meter m) => path switch
    {
        "disk" when m.Bytes > 0 => $"{DiskSummary.Size(m.Bytes)} relus et comparés",
        "gpu" when m.Bytes > 0 => $"{DiskSummary.Size(m.Bytes)} échangés et comparés, {Diagnosis.Plural((int)Math.Min(m.Beats, int.MaxValue), "opération vérifiée", "opérations vérifiées")}",
        _ => Diagnosis.Plural((int)Math.Min(m.Beats, int.MaxValue), "opération vérifiée", "opérations vérifiées"),
    };

    sealed class Pulse { public required string Path; public long Beats; public (long Bytes, double Seconds) Reads; public double WorkedAt, AwakeAt; public int Errors; }
    readonly Dictionary<IBoardWorker, Pulse> _pulse = new(ReferenceEqualityComparer.Instance);

    void Track(string path, IBoardWorker w, string mode)
    {
        Trace(new("lancé", path, w.Pid, mode));
        Started.Add(w);
        _pulse[w] = new Pulse { Path = path, WorkedAt = double.NegativeInfinity, AwakeAt = clock.Now };
    }

    /// Date le travail nouvellement terminé, toujours avec l'horloge du parcours, et l'ajoute au compte de la phase.
    void Observe(IBoardWorker w, double now, Meter m)
    {
        var p = _pulse[w];
        var (bytes, seconds) = w.Reads;
        if (bytes > p.Reads.Bytes) { m.Bytes += bytes - p.Reads.Bytes; m.ReadSeconds += seconds - p.Reads.Seconds; p.Reads = (bytes, seconds); }
        if (w.Beats <= p.Beats) return;
        m.Beats += w.Beats - p.Beats;
        p.Beats = w.Beats;
        p.WorkedAt = now;
    }

    /// Figé : a déjà travaillé, puis plus rien depuis trop longtemps. Un repos demandé ne compte pas.
    bool Stalled(IBoardWorker w, double now) => _pulse[w] is { Beats: > 0 } p && now - Math.Max(p.WorkedAt, p.AwakeAt) > StallSeconds;

    /// Nouveaux messages d'erreur de tous les processus, rangés avec leur chemin.
    void Collect()
    {
        foreach (var w in Started)
        {
            var list = w.Errors;
            var p = _pulse[w];
            foreach (var m in list.Skip(p.Errors)) Errors.Add((p.Path, m));
            p.Errors = list.Count;
        }
    }

    /// Première erreur nouvelle qui impose l'arrêt, ou null.
    string? Serious(ref int seen)
    {
        Collect();
        for (; seen < Errors.Count; seen++)
            if (Severe(Errors[seen].Msg) is { } why) { _faulty.Add(Errors[seen].Path); return why; }
        return null;
    }

    bool Active(Dictionary<string, IBoardWorker> running, string p, double now) =>
        running.GetValueOrDefault(p) is { Exited: false } w && now - _pulse[w].WorkedAt < 5;

    static string Join(string a, string b) => a == "" ? b : a.Contains(b) ? a : $"{a} ; {b}";

    /// Raison d'arrêter les phases dépendantes, ou null. Une injection volontaire ou un simple ralentissement n'arrêtent rien.
    static string? Severe(Msg m)
    {
        var e = new TestError("", "") { Fault = m.Fault, Gpu = m.Gpu, Disk = m.DiskFault, Ram = m.RamFault };
        if (Proofs.Injected(e)) return null;
        if (Proofs.Doubtful(e)) return "référence de calcul de l'hôte invalide : résultats dépendants suspendus";
        if (m.DiskFault is { Kind: DiskFault.Data }) return "donnée relue fausse sur le SSD : intégrité perdue";
        if (m.DiskFault is { Kind: DiskFault.Removed }) return "le support de stockage a disparu";
        if (m.Fault != null) return "écart de calcul vérifié sur le processeur";
        if (m.Gpu != null) return "écart de calcul vérifié sur la carte graphique";
        if (m.RamFault != null) return "écart vérifié dans la mémoire vive";
        return null;
    }

    void StopAll(string cause) => Retire(Started.Where(w => !w.Exited).ToList(), cause);

    /// Arrêt propre demandé, puis arrêt forcé après 5 s : un calcul de carte graphique interrompu brutalement peut faire redémarrer le pilote.
    /// Un processus déjà arrêté ne reçoit pas de demande : sa fin reste spontanée.
    void Retire(IReadOnlyCollection<IBoardWorker> ws, string cause)
    {
        foreach (var w in ws.Where(w => !w.Exited))
        {
            if (_asked.Add(w)) Trace(new(Requested, _pulse[w].Path, w.Pid, Why: cause));
            w.Send("stop");
        }
        double grace = clock.Now + Grace;
        while (ws.Any(w => !w.Exited) && clock.Now < grace) clock.Sleep(Tick);
        foreach (var w in ws.Where(w => !w.Exited)) Stop(w, $"pas de réponse à la demande d'arrêt en {Grace:0} s");
    }

    /// Arrêt forcé par le coordinateur : jamais confondu avec un plantage, même si Windows met un instant à le terminer.
    void Stop(IBoardWorker w, string why)
    {
        if (_killed.Add(w)) Trace(new(Forced, _pulse[w].Path, w.Pid, Why: why));
        w.Kill();
    }

    /// Un bilan partiel, un arrêt forcé ou une fin sans bilan : rien n'est prouvé, mais le parcours n'est plus complet.
    bool _unclear;

    /// Classe la fin d'un processus, une seule fois. Renvoie ce qu'il faut en dire, ou null si elle était attendue ou déjà dite.
    string? Judge(IBoardWorker w)
    {
        if (_ends.ContainsKey(w)) return null;
        string p = _pulse[w].Path, name = $"processus « {Name(p)} »";
        int? code = w.Exited ? w.ExitCode : null;
        bool known = code is null or 0 or 2 or 3, asked = _asked.Contains(w);
        var (kind, say) = _killed.Contains(w) ? (Forced, $"{name} arrêté de force : il n'a pas répondu à la demande d'arrêt en {Grace:0} s, son bilan manque")
            : !known ? (Crashed, $"{name} arrêté brutalement (code {(uint)code!.Value:X8}){(asked ? " pendant son arrêt" : "")}")
            : w.Refusal is { } refusal && (!asked || w.Beats == 0) ? (Refused, $"chemin {Name(p)} non exercé : {refusal}")
            : !asked ? (Early, $"chemin {Name(p)} arrêté avant la fin de la phase, sans que ce soit demandé (code {code?.ToString() ?? "inconnu"})")
            : w.Broken != "" ? (Silent, $"{name} : messages illisibles jusqu'au bout ({w.Broken}), couverture partielle")
            : !w.Reported ? (Silent, $"{name} terminé sans envoyer son bilan, couverture partielle")
            : code == 2 && w.Errors.Count == 0 ? (Silent, $"{name} : des erreurs sont annoncées, mais leur détail n'est pas arrivé")
            : (Requested, (string?)null);
        if (kind is Crashed or Early) { _faulty.Add(p); _cut.Add(p); }
        _ends[w] = new(p, _phase, clock.Now - _t0, kind, code, say ?? "");
        Trace(new(kind == Requested ? "terminé" : kind, p, w.Pid, Why: say ?? "", Code: code));
        return say;
    }

    void Conclude(BoardSummary s)
    {
        // Contrôle final à part : il confirme les chemins, il ne remplace jamais une phase manquée.
        var load = s.Phases.Where(p => p.Paths.Length > 0).ToList();
        foreach (var (path, label) in new[] { ("cpu", "Processeur et mémoire"), ("gpu", "Carte graphique"), ("disk", "SSD (relectures vérifiées)") })
        {
            var mine = load.Where(p => p.Key != "final" && p.Paths.Contains(path)).ToList();
            double active = mine.Sum(p => p.Overlap);
            var excluded = mine.FirstOrDefault(p => p.State.StartsWith("exclue", StringComparison.Ordinal) || p.State.StartsWith("contrôle de stockage", StringComparison.Ordinal));
            s.Paths.Add(mine.Count == 0 ? new(label, "non exercé")
                : _faulty.Contains(path) || path == "cpu" && _faulty.Contains("ram") ? new(label, Cut(path) || path == "cpu" && !_faulty.Contains("cpu") && Cut("ram") ? "processus arrêté anormalement" : "anomalie observée", string.Join(" ; ", mine.Select(p => p.Detail).Where(d => d != "")))
                // La raison d'une exclusion appartient au chemin qui manque : ici, seulement le nom de la phase non faite.
                : active > 0 ? new(label, $"exercé, {Diagnosis.Duration((int)active)} de charge effective", excluded != null ? $"sans la phase « {excluded.Name} »" : "")
                : new(label, "non exercé", excluded?.State ?? mine.Select(p => p.Detail).FirstOrDefault(d => d != "") ?? "aucune phase menée à terme"));
        }
        s.Paths.Add(new("USB, réseau, audio", "observés passivement, non exercés"));
        double? Rate(string key, bool gpu) => s.Phases.FirstOrDefault(p => p.Key == key) is { } p ? gpu ? p.GpuRate : p.DiskRate : null;
        Compare(s, "Le SSD relit", "la charge de la carte graphique", Rate("ssd", false), Rate("gpu+ssd", false), Rate("final", false));
        Compare(s, "La carte graphique échange avec l'ordinateur", "les relectures du SSD", Rate("gpu", true), Rate("gpu+ssd", true), Rate("final", true));
        s.Anomaly = _faulty.Count > 0 || s.Halt != "";
        s.Complete = s.Halt == "" && !s.Stopped && !_unclear && _faulty.Count == 0 && s.Orphans == 0 && load.Where(p => !p.State.StartsWith("exclue", StringComparison.Ordinal)).All(p => p.State == "terminée") && load.Any(p => p.State == "terminée");
        s.Verdict = s.Halt != "" ? $"Parcours arrêté par sécurité : {s.Halt}. Les phases suivantes n'ont pas été lancées. {Unlocated}"
            : s.Stopped ? "Parcours interrompu à votre demande : couverture partielle, rien n'est conclu"
            : _faulty.Count > 0 && _faulty.All(Cut) ? $"Processus de test arrêté anormalement : {string.Join(", ", _faulty.Select(Name))}. {Unlocated} : cela seul ne prouve aucune panne de composant"
            : _faulty.Count > 0 ? $"Anomalie observée sur : {string.Join(", ", _faulty.Select(Name))}. {Unlocated} : voir les hypothèses à vérifier"
            : s.Complete ? BoardSummary.Best
            : BoardSummary.Partial;
        if (s.Orphans > 0) s.Limits.Add($"{s.Orphans} processus de test encore présent(s) après l'arrêt");
    }

    /// Chemin en défaut par la seule fin de son processus : aucun écart vérifié n'est venu de lui.
    bool Cut(string path) => _cut.Contains(path) && !Errors.Any(e => e.Path == path && Severe(e.Msg) != null);

    public const string Unlocated = "Cause non localisée";

    /// Même mesure sur les mêmes données : seul au début, pendant la charge commune, puis seul à la fin.
    static void Compare(BoardSummary s, string what, string other, double? alone, double? shared, double? after)
    {
        if (alone is not > 0) return;
        if (shared is { } sh && sh < alone * 0.5)
            s.Hypotheses.Add($"{what} à {sh:0} Mo/s pendant {other}, contre {alone:0} Mo/s seul au début : contention possible sur un chemin partagé. "
                + (after is not { } f ? "Le retour au niveau initial n'a pas pu être mesuré. "
                    : f >= alone * 0.8 ? $"Mesuré seul à la fin, le débit est revenu à {f:0} Mo/s : le ralentissement disparaît avec la charge commune. "
                    : $"Mesuré seul à la fin, le débit reste à {f:0} Mo/s : échauffement ou cache rempli possibles aussi. ")
                + "À vérifier en refaisant le parcours avec la carte graphique sur un autre emplacement ou le SSD sur un autre connecteur, si la carte mère le permet. Ce n'est pas une panne prouvée.");
        else if (after is { } end && end < alone * 0.5)
            s.Hypotheses.Add($"{what} à {end:0} Mo/s seul à la fin, contre {alone:0} Mo/s seul au début : échauffement, cache rempli ou économie d'énergie possibles. À vérifier en refaisant le même parcours après un temps de repos. Ce n'est pas une panne prouvée.");
    }
}
