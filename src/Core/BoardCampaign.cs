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
    IReadOnlyList<Msg> Errors { get; }
    void Send(string line);
    void Kill();
}

public interface IBoardLauncher { IBoardWorker Start(string kind, string args, int seconds); }

public interface IBoardClock
{
    double Now { get; }
    bool Stop { get; }
    void Sleep(double seconds);
}

/// Coordinateur du parcours carte mère : un seul processus disque garde le jeu de données, les autres chemins sont lancés phase par phase.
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
    /// Tous les processus lancés, pour vérifier qu'aucun ne survit.
    public List<IBoardWorker> Started { get; } = [];
    /// Messages d'erreur reçus, avec le chemin qui les a émis.
    public List<(string Path, Msg Msg)> Errors { get; } = [];

    IBoardWorker? _disk;
    bool _diskLost;
    readonly HashSet<string> _faulty = [];

    public BoardSummary Run(IReadOnlyList<BoardPhase> phases, string profile)
    {
        var s = new BoardSummary { Profile = profile, Planned = phases.Sum(p => p.Seconds) };
        double t0 = clock.Now;
        string? halt = null;
        try
        {
            foreach (var ph in phases)
            {
                var r = new BoardPhaseResult { Key = ph.Key, Name = ph.Name, Planned = ph.Seconds, Paths = ph.Paths };
                s.Phases.Add(r);
                if (halt != null) { r.State = $"non lancée : arrêt de sécurité ({halt})"; continue; }
                if (s.Stopped) { r.State = "non lancée : arrêt demandé"; continue; }
                if (ph.Excluded != "") { r.State = $"exclue : {ph.Excluded}"; continue; }
                if (ph.Paths.FirstOrDefault(_faulty.Contains) is { } bad) { r.State = $"non lancée : chemin {Name(bad)} en défaut, pas de charge plus forte"; continue; }
                if (ph.Paths.Contains("disk") && _diskLost) { r.State = "contrôle de stockage non exécuté : jeu de données invalidé, il n'est pas recréé"; continue; }
                Entering(ph.Name);
                halt = RunPhase(ph, r, s);
            }
            if (halt != null)
            {
                // Retour au repos, sans charge, avant de rendre la main.
                StopAll(keepDisk: false);
                double until = clock.Now + Math.Min(10, phases.LastOrDefault()?.Seconds ?? 10);
                while (clock.Now < until && !clock.Stop) clock.Sleep(Tick);
                s.Halt = halt;
            }
        }
        finally
        {
            StopAll(keepDisk: false);
            double grace = clock.Now + 5;
            while (Started.Any(w => !w.Exited) && clock.Now < grace) clock.Sleep(Tick);
            foreach (var w in Started.Where(w => !w.Exited)) w.Kill();
            // Windows met un instant à terminer un processus arrêté de force : ce n'est pas un orphelin.
            grace = clock.Now + 5;
            while (Started.Any(w => !w.Exited) && clock.Now < grace) clock.Sleep(Tick);
            s.Orphans = Started.Count(w => !w.Exited);
            int before = Errors.Count;
            Collect();
            foreach (var (path, m) in Errors.Skip(before)) if (Severe(m) != null) _faulty.Add(path);
            s.Actual = clock.Now - t0;
        }
        Conclude(s);
        return s;
    }

    static string Name(string path) => path switch { "cpu" => "processeur", "ram" => "mémoire", "gpu" => "carte graphique", "disk" => "SSD", _ => path };

    string? RunPhase(BoardPhase ph, BoardPhaseResult r, BoardSummary s)
    {
        var running = new Dictionary<string, IBoardWorker>();
        void Launch(string path)
        {
            if (path == "disk")
            {
                if (_disk == null && DiskArgs != null) { _disk = launcher.Start("disk", DiskArgs, s.Planned + 120); Track("disk", _disk); }
                if (_disk != null) running["disk"] = _disk;
                return;
            }
            foreach (var (kind, args) in BoardPlan.Workers(path, CpuCores, GpuDevice))
            {
                var w = launcher.Start(kind, args, ph.Seconds + 30);
                Track(path, w);
                running[path] = w;
            }
        }
        // Alternances : le premier chemin travaille toute la phase, le second s'allume et s'éteint par tranches.
        bool alt = ph.Key == "alt" && ph.Paths.Length == 2;
        double slice = Math.Max(5, ph.Seconds / 6.0);
        foreach (var p in ph.Paths) Launch(p);
        if (ph.Paths.Contains("disk") && _disk == null) { r.State = "contrôle de stockage non exécuté : écriture du jeu de données refusée ou impossible"; return null; }
        Disk(ph.Paths.Contains("disk"));
        r.State = "en cours";
        double start = clock.Now, end = start + ph.Seconds;
        var reads0 = _disk?.Reads ?? default;
        bool second = true;
        int seen = Errors.Count;
        while (clock.Now < end)
        {
            if (clock.Stop) { s.Stopped = true; r.State = "interrompue à votre demande"; break; }
            if (alt)
            {
                bool on = ((int)((clock.Now - start) / slice)) % 2 == 0;
                if (on != second)
                {
                    second = on;
                    string p = ph.Paths[1];
                    if (p == "disk") Disk(on);
                    else if (on) Launch(p);
                    else if (running.Remove(p, out var w)) Retire([w]);
                }
            }
            clock.Sleep(Tick);
            double now = clock.Now;
            // Arrêts relevés avant la lecture des messages : la dernière erreur d'un processus terminé n'est jamais perdue.
            var gone = running.Values.Where(w => w.Exited).ToHashSet();
            foreach (var w in running.Values) Observe(w, now);
            if (Serious(ref seen) is { } why0) { r.State = "arrêtée"; r.Detail = why0; Finish(r, start); return why0; }
            if (Watch() is { } why) { r.State = "arrêtée"; r.Detail = why; Finish(r, start); return why; }
            // Processus arrêtés ou figés.
            foreach (var (path, w) in running.ToList())
            {
                bool resting = alt && path == ph.Paths[1] && !second;
                if (gone.Contains(w) && !resting)
                {
                    running.Remove(path);
                    if (path == "disk")
                    {
                        _diskLost = true;
                        bool removed = w.Errors.Any(e => e.DiskFault?.Kind == DiskFault.Removed || e.Kind == DiskFault.Removed);
                        if (removed) { r.State = "arrêtée"; r.Detail = "support disparu pendant la phase"; Finish(r, start); return "le support de stockage a disparu"; }
                        r.Detail = Join(r.Detail, "processus de stockage arrêté : jeu de données invalidé, il n'est pas recréé");
                    }
                    else if (w.Refusal is { } refusal) r.Detail = Join(r.Detail, $"chemin {Name(path)} non exercé : {refusal}");
                    else if (clock.Now < end - 1) { _faulty.Add(path); r.Detail = Join(r.Detail, $"chemin {Name(path)} arrêté avant la fin de la phase"); }
                }
                else if (!resting && Stalled(w, now))
                {
                    w.Kill();
                    running.Remove(path);
                    _faulty.Add(path);
                    if (path == "disk") _diskLost = true;
                    r.Detail = Join(r.Detail, $"chemin {Name(path)} figé plus de {StallSeconds:0} s, processus arrêté");
                }
            }
            // Recouvrement réel : chaque chemin de la phase a terminé du travail récemment (un processus qui compile ne compte pas).
            bool secondOn = !alt || second;
            if (ph.Paths.Length > 0 && ph.Paths.All(p => Active(running, p, now, alt && p == ph.Paths[1] ? secondOn : true))) r.Overlap += Tick;
        }
        // Débit des seules relectures séquentielles : ni la préparation, ni les petits accès aléatoires, ni les pauses n'y entrent. Trop peu de données : pas de débit.
        if (_disk != null && ph.Paths.Contains("disk") && _disk.Reads is var (bytes, seconds) && bytes - reads0.Bytes >= 32L * DiskEngine.Block && seconds > reads0.Seconds)
            r.DiskRate = (bytes - reads0.Bytes) / 1e6 / (seconds - reads0.Seconds);
        Retire(running.Where(kv => kv.Key != "disk").Select(kv => kv.Value).ToList());
        Disk(false);
        Finish(r, start);
        if (Serious(ref seen) is { } late) { r.State = "arrêtée"; r.Detail = Join(r.Detail, late); return late; }
        if (r.State == "en cours" && ph.Paths.Length > 0 && r.Overlap == 0) r.Detail = Join(r.Detail, "aucun travail effectif mesuré sur tous les chemins de la phase en même temps");
        if (r.State == "en cours") r.State = r.Detail == "" ? "terminée" : "terminée avec réserve";
        return null;
    }

    sealed class Pulse { public required string Path; public long Beats; public double WorkedAt, AwakeAt; public int Errors; }
    readonly Dictionary<IBoardWorker, Pulse> _pulse = new(ReferenceEqualityComparer.Instance);

    void Track(string path, IBoardWorker w)
    {
        Started.Add(w);
        _pulse[w] = new Pulse { Path = path, WorkedAt = double.NegativeInfinity, AwakeAt = clock.Now };
    }

    /// Date le travail nouvellement terminé, toujours avec l'horloge du parcours.
    void Observe(IBoardWorker w, double now)
    {
        var p = _pulse[w];
        if (w.Beats <= p.Beats) return;
        p.Beats = w.Beats;
        p.WorkedAt = now;
    }

    /// Figé : a déjà travaillé, puis plus rien depuis trop longtemps. Un repos demandé ne compte pas.
    bool Stalled(IBoardWorker w, double now) => _pulse[w] is { Beats: > 0 } p && now - Math.Max(p.WorkedAt, p.AwakeAt) > StallSeconds;

    void Disk(bool read)
    {
        if (_disk == null) return;
        if (read) _pulse[_disk].AwakeAt = clock.Now;
        _disk.Send(read ? "read" : "rest");
    }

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

    bool Active(Dictionary<string, IBoardWorker> running, string p, double now, bool on)
    {
        var w = running.GetValueOrDefault(p);
        if (!on || w == null || w.Exited || now - _pulse[w].WorkedAt >= 5) return false;
        return p != "disk" || w.Ready;
    }

    void Finish(BoardPhaseResult r, double start) => r.Actual = clock.Now - start;
    static string Join(string a, string b) => a == "" ? b : $"{a} ; {b}";

    /// Raison d'arrêter les phases dépendantes, ou null. Une injection volontaire ou un simple ralentissement n'arrêtent rien.
    static string? Severe(Msg m)
    {
        if (m.Fault?.Origin == CpuFault.Injection || m.Gpu?.Origin == CpuFault.Injection || m.DiskFault?.Origin == CpuFault.Injection) return null;
        if (m.DiskFault?.Origin == DiskFault.Reference) return "référence de calcul de l'hôte invalide : résultats dépendants suspendus";
        if (m.DiskFault is { Kind: DiskFault.Data }) return "donnée relue fausse sur le SSD : intégrité perdue";
        if (m.DiskFault is { Kind: DiskFault.Removed }) return "le support de stockage a disparu";
        if (m.Fault != null) return "écart de calcul vérifié sur le processeur";
        if (m.Gpu != null) return "écart de calcul vérifié sur la carte graphique";
        return null;
    }

    void StopAll(bool keepDisk) => Retire(Started.Where(w => !w.Exited && (!keepDisk || w != _disk)).ToList());

    /// Arrêt propre demandé, puis arrêt forcé après 5 s : un calcul de carte graphique interrompu brutalement peut faire redémarrer le pilote.
    void Retire(IReadOnlyCollection<IBoardWorker> ws)
    {
        foreach (var w in ws) w.Send("stop");
        double grace = clock.Now + 5;
        while (ws.Any(w => !w.Exited) && clock.Now < grace) clock.Sleep(Tick);
        foreach (var w in ws.Where(w => !w.Exited)) w.Kill();
    }

    void Conclude(BoardSummary s)
    {
        var ran = s.Phases.Where(p => p.State.StartsWith("terminée", StringComparison.Ordinal)).ToList();
        var load = s.Phases.Where(p => p.Paths.Length > 0).ToList();
        foreach (var (path, label) in new[] { ("cpu", "Processeur et mémoire"), ("gpu", "Carte graphique"), ("disk", "SSD (relectures vérifiées)") })
        {
            var mine = load.Where(p => p.Paths.Contains(path) || path == "cpu" && p.Paths.Contains("ram")).ToList();
            double active = mine.Sum(p => p.Overlap);
            var excluded = mine.FirstOrDefault(p => p.State.StartsWith("exclue", StringComparison.Ordinal) || p.State.StartsWith("contrôle de stockage", StringComparison.Ordinal));
            s.Paths.Add(mine.Count == 0 ? new(label, "non exercé")
                : _faulty.Contains(path) ? new(label, "anomalie observée", string.Join(" ; ", mine.Select(p => p.Detail).Where(d => d != "")))
                // La raison d'une exclusion appartient au chemin qui manque : ici, seulement le nom de la phase non faite.
                : active > 0 ? new(label, $"exercé, {Diagnosis.Duration((int)active)} de charge effective", excluded != null ? $"sans la phase « {excluded.Name} »" : "")
                : new(label, "non exercé", excluded?.State ?? mine.Select(p => p.Detail).FirstOrDefault(d => d != "") ?? "aucune phase menée à terme"));
        }
        s.Paths.Add(new("USB, réseau, audio", "observés passivement, non exercés"));
        var solo = s.Phases.FirstOrDefault(p => p.Key == "ssd")?.DiskRate;
        var shared = s.Phases.FirstOrDefault(p => p.Key == "gpu+ssd")?.DiskRate;
        if (solo is > 0 && shared is { } sh && sh < solo * 0.5)
            s.Hypotheses.Add($"Le SSD relit à {sh:0} Mo/s pendant la charge de la carte graphique contre {solo:0} Mo/s seul : contention possible sur un chemin partagé. "
                + "À vérifier en refaisant le parcours avec la carte graphique sur un autre emplacement ou le SSD sur un autre connecteur, si la carte mère le permet. Ce n'est pas une panne prouvée.");
        s.Anomaly = _faulty.Count > 0 || s.Halt != "";
        s.Complete = s.Halt == "" && !s.Stopped && s.Orphans == 0 && load.Where(p => !p.State.StartsWith("exclue", StringComparison.Ordinal)).All(p => p.State == "terminée") && ran.Any(p => p.Paths.Length > 0);
        s.Verdict = s.Halt != "" ? $"Parcours arrêté par sécurité : {s.Halt}. Les phases suivantes n'ont pas été lancées"
            : s.Stopped ? "Parcours interrompu à votre demande : couverture partielle, rien n'est conclu"
            : _faulty.Count > 0 ? $"Anomalie observée sur : {string.Join(", ", _faulty.Select(Name))}. Cause non localisée : voir les hypothèses à vérifier"
            : s.Complete ? BoardSummary.Best
            : "Couverture partielle : certains chemins n'ont pas été exercés, rien n'est conclu pour eux";
        if (s.Orphans > 0) s.Limits.Add($"{s.Orphans} processus de test encore présent(s) après l'arrêt");
    }
}
