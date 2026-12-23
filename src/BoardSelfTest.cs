// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using Saumon.Core;
using Saumon.Workers;

namespace Saumon;

/// Recette simulée du parcours « Carte mère et interconnexions » : aucun processus réel, aucune charge, aucun fichier sur un vrai lecteur.
static partial class BoardSelfTest
{
    sealed class SimClock : IBoardClock
    {
        public double Now { get; private set; }
        public Func<double, bool> StopAt = _ => false;
        public bool Stop => StopAt(Now);
        public readonly List<SimWorker> Workers = [];
        public void Sleep(double seconds)
        {
            Now += seconds;
            foreach (var w in Workers.ToList()) w.Advance(Now, seconds);
        }
    }

    /// Script d'un processus : temps de compilation ou de préparation, cadence, gel, arrêt, erreurs datées (relatives au lancement).
    sealed record Script(double Compile = 1, double Rate = 4, double? FreezeAt = null, double? ExitAt = null, (double At, Msg Msg)[]? Errors = null, double SlowWithGpu = 1,
        string? Refusal = null, bool IgnoresStop = false, double KillLag = 0, Msg? OnStop = null, int? Code = null, bool Mute = false, string Broken = "");

    sealed class SimWorker(SimClock clock, string kind, Script s, Func<bool> gpuBusy) : IBoardWorker
    {
        readonly double _t0 = clock.Now;
        double _beats;
        bool _stopped, _paused = true;
        double? _killedAt;
        long _read;
        double _reading;
        public string Kind => kind;
        // Comme un vrai processus : seul du travail terminé fait avancer le compteur, jamais l'horloge ni une pause.
        public long Beats => (long)_beats;
        public bool Ready => kind == "disk" && clock.Now >= _t0 + s.Compile;
        public (long Bytes, double Seconds) Reads => (_read, _reading);
        public string? Refusal => Exited ? s.Refusal : null;
        public bool Exited => clock.Now >= _killedAt + s.KillLag || _stopped && !s.IgnoresStop || s.ExitAt is { } x && clock.Now >= _t0 + x;
        /// Sans autre consigne : 0 après une demande d'arrêt, 3 après un refus, et un accès mémoire impossible pour une disparition spontanée.
        public int? ExitCode => !Exited ? null : _killedAt != null ? -1 : s.Code ?? (_stopped && !Vanished ? 0 : s.Refusal != null ? 3 : unchecked((int)0xC0000005));
        bool Vanished => s.ExitAt is { } x && clock.Now >= _t0 + x;
        public bool Reported => Exited && !s.Mute && (s.Refusal != null || _stopped && _killedAt == null);
        public string Broken => s.Broken;
        public IReadOnlyList<Msg> Errors => [.. (s.Errors ?? []).Where(e => clock.Now >= _t0 + e.At).Select(e => e.Msg), .. _stopped && s.OnStop != null ? new[] { s.OnStop } : []];
        public int Kills;
        public void Send(string line)
        {
            if (line == "stop") _stopped = true;
            if (line == "read") _paused = false;
            if (line == "rest") _paused = true;
        }
        public void Kill() { _killedAt ??= clock.Now; Kills++; }
        public void Advance(double now, double dt)
        {
            if (Exited || now < _t0 + s.Compile || s.FreezeAt is { } f && now >= _t0 + f) return;
            if (kind == "disk" && _paused) return;
            double work = dt * s.Rate / (kind == "disk" && gpuBusy() ? s.SlowWithGpu : 1);
            _beats += work;
            if (kind is "disk" or "gpu") { _read += (long)(work * DiskEngine.Block); _reading += dt; }
        }
    }

    sealed class SimLauncher(SimClock clock, Func<string, Script> scripts) : IBoardLauncher
    {
        public IBoardWorker Start(string kind, string args, int seconds)
        {
            var w = new SimWorker(clock, kind, scripts(kind), () => clock.Workers.Any(x => x.Kind == "gpu" && !x.Exited && x.Beats > 0));
            clock.Workers.Add(w);
            return w;
        }
    }

    /// Parcours entièrement simulé, pour les rapports de démonstration (marqué comme tel).
    internal static BoardSummary Simulate(int total, bool contention)
    {
        var s = Run(total, k => k == "disk" ? new Script(Rate: 300, SlowWithGpu: contention ? 4 : 1) : k == "gpu" ? new Script(Compile: 6, Rate: 900) : new Script()).Sum;
        s.Simulated = true;
        return s;
    }

    static (BoardSummary Sum, SimClock Clock, BoardCampaign Camp) Run(int total, Func<string, Script>? scripts = null, string? gpu = null, string? disk = null, Func<double, bool>? stopAt = null, Func<string?>? watch = null)
    {
        var clock = new SimClock();
        if (stopAt != null) clock.StopAt = stopAt;
        var camp = new BoardCampaign(new SimLauncher(clock, scripts ?? (_ => new Script())), clock)
        {
            Tick = 0.5, StallSeconds = 10, DiskArgs = disk == null ? @"path=T:\ sizegb=2 maxgb=2 mode=serve" : null, Watch = watch ?? (() => null),
        };
        var sum = camp.Run(BoardPlan.Build(total, gpu, disk), Diagnosis.Duration(total));
        return (sum, clock, camp);
    }

    static Msg Err(DiskFault? d = null, GpuFault? g = null, string kind = "") => new() { T = "error", Text = "écart simulé", DiskFault = d, Gpu = g, Kind = kind };

    public static void Run(Action<string, bool> check)
    {
        void C(string name, bool ok) => check("Carte mère : " + name, ok);

        // Quatre durées, totaux exacts ; toute autre durée refusée.
        foreach (int t in BoardPlan.Durations)
        {
            var phases = BoardPlan.Build(t, null, null);
            C($"plan de {Diagnosis.Duration(t)} : sept phases, total exact", phases.Count == 7 && phases.Sum(p => p.Seconds) == t);
            var (sum, clock, camp) = Run(t);
            C($"parcours simulé de {Diagnosis.Duration(t)} : terminé, meilleur constat sans crédit, aucun processus restant",
                sum is { Complete: true, Anomaly: false, Orphans: 0, Verdict: BoardSummary.Best } && camp.Started.All(w => w.Exited) && Math.Abs(sum.Actual - t) < t * 0.1 + 15);
            C($"parcours de {Diagnosis.Duration(t)} : un seul processus disque pour toute la campagne", camp.Started.Count(w => w.Kind == "disk") == 1);
        }
        bool refused;
        try { BoardPlan.Build(300, null, null); refused = false; } catch (ArgumentException) { refused = true; }
        C("durée hors table refusée", refused);

        // Recouvrement réel : une carte qui compile encore ne compte pas comme une charge parallèle.
        var late = Run(480, k => k == "gpu" ? new Script(Compile: 60) : new Script());
        var both = late.Sum.Phases.Single(p => p.Key == "gpu+ssd");
        C("compilation tardive : recouvrement mesuré après le premier travail terminé, pas sur la durée de la phase", both.Overlap <= both.Planned - 59 && both.Overlap > 0);

        // Sans carte graphique : phases exclues avec leur raison, chemin déclaré non exercé, alternance SSD / processeur.
        var nogpu = Run(120, gpu: "aucune carte graphique vue par OpenCL");
        C("sans carte graphique : phases de la carte exclues avec la raison", nogpu.Sum.Phases.Where(p => p.Paths.Contains("gpu")).All(p => p.State.Contains("OpenCL"))
            && nogpu.Sum.Paths.Single(p => p.Name == "Carte graphique").State == "non exercé" && nogpu.Sum.Phases.Single(p => p.Key == "alt").Paths.SequenceEqual(["disk", "cpu"]));
        var nodisk = Run(120, disk: "écriture non autorisée : choisissez le test sur fichier temporaire d'un SSD");
        C("écriture refusée : relectures du SSD non exécutées, raison donnée", nodisk.Sum.Phases.Where(p => p.Paths.Contains("disk")).All(p => p.State.Contains("écriture non autorisée")) && nodisk.Camp.Started.All(w => w.Kind != "disk"));

        C("SSD non autorisé : la raison reste sur la ligne du SSD, celle de la carte cite seulement la phase commune manquante",
            nodisk.Sum.Paths.Single(p => p.Name == "Carte graphique") is { } card && card.State.StartsWith("exercé") && !card.Detail.Contains("écriture") && card.Detail.Contains("Carte graphique et SSD ensemble")
            && nodisk.Sum.Paths.Single(p => p.Name.StartsWith("SSD")).Detail.Contains("écriture non autorisée"));

        var entered = new List<string>();
        var clk = new SimClock();
        new BoardCampaign(new SimLauncher(clk, _ => new Script()), clk) { DiskArgs = "mode=serve", Entering = entered.Add }.Run(BoardPlan.Build(120, null, null), "2 min");
        C("préparation annoncée à part, puis étape en cours annoncée avant chaque phase, pour être retrouvée après un plantage", entered.SequenceEqual(BoardPlan.Build(120, null, null).Select(p => p.Name).Prepend(BoardCampaign.Preparation)));

        // Processus figé : arrêté, chemin en défaut, aucune charge plus forte ensuite.
        var frozen = Run(120, k => k == "gpu" ? new Script(FreezeAt: 8) : new Script());
        C("carte figée : processus arrêté, phases plus fortes non lancées", frozen.Sum.Phases.Single(p => p.Key == "gpu+ssd").State.Contains("pas de charge plus forte")
            && frozen.Sum.Anomaly && frozen.Sum.Orphans == 0 && frozen.Sum.Verdict.Contains("Cause non localisée"));

        // Horloge : les processus lancés tard ou mis au repos ne passent jamais pour figés, et le temps commun est vraiment compté.
        foreach (int t in BoardPlan.Durations)
        {
            var (sum, _, camp) = Run(t);
            C($"parcours de {Diagnosis.Duration(t)} : aucun processus sain arrêté de force, charge commune mesurée dans chaque phase",
                camp.Started.Cast<SimWorker>().All(w => w.Kills == 0) && sum.Phases.Where(p => p.Paths.Length > 0).All(p => p.Overlap >= p.Planned * (p.Key == "alt" ? 0.35 : 0.8) && p.Overlap <= p.Planned));
        }
        var mute = Run(120, k => k == "gpu" ? new Script(Compile: 1000) : new Script());
        C("chemin qui ne termine aucun travail : jamais présenté comme exercé ni parcours complet", !mute.Sum.Complete && mute.Sum.Verdict != BoardSummary.Best
            && mute.Sum.Phases.Single(p => p.Key == "gpu").State == "terminée avec réserve" && mute.Sum.Paths.Single(p => p.Name == "Carte graphique").State == "non exercé");
        var noram = Run(120, k => k == "ram" ? new Script(ExitAt: 1, Refusal: "Pas assez de mémoire libre") : new Script());
        C("mémoire libre insuffisante : chemin non exercé avec sa raison, pas une anomalie", noram.Sum is { Anomaly: false, Complete: false } && noram.Sum.Paths[0] is { State: "non exercé" } pm && pm.Detail.Contains("Pas assez de mémoire"));
        var slowKill = Run(120, k => k == "gpu" ? new Script(IgnoresStop: true, KillLag: 1) : new Script());
        C("arrêt forcé qui prend un instant : pas compté comme processus orphelin", slowKill.Sum.Orphans == 0 && slowKill.Camp.Started.All(w => w.Exited));
        var survivor = Run(120, k => k == "gpu" ? new Script(IgnoresStop: true, KillLag: 1e6) : new Script());
        C("processus réellement impossible à arrêter : signalé", survivor.Sum.Orphans > 0 && !survivor.Sum.Complete);
        var lastWord = Run(120, k => k == "gpu" ? new Script(OnStop: Err(g: new GpuFault { Count = 1 })) : new Script());
        C("erreur envoyée pendant l'arrêt d'un processus : gardée, phases suivantes non lancées", lastWord.Camp.Errors.Count == 1 && lastWord.Sum.Halt.Contains("carte graphique") && lastWord.Sum.Anomaly);

        // Vrais messages d'un processus, tels qu'ils arrivent sur sa sortie.
        var feed = new TestRunner.WorkerFeed();
        foreach (var m in new Msg[] { new() { T = "progress", Beat = 3 }, new() { T = "progress", Beat = 3 }, new() { T = "step", Text = @"D:\ jeu de données prêt" }, new() { T = "progress", Beat = 9, ReadBytes = 1 << 24, ReadSeconds = 0.5 }, Err(), new() { T = "skip", Text = "refus" } })
            feed.Handle(Msg.Parse(m.ToJson())!);
        C("messages d'un vrai processus : travail, relectures, jeu de données prêt, erreur et refus reconnus", feed is { Beats: 9, Ready: true, Refusal: "refus" } && feed.Reads == (1 << 24, 0.5) && feed.Errors.Count == 1);
        using (var quiet = new MemoryStream())
        using (var ctx = new WorkerContext(["seconds=20"], quiet))
        {
            unsafe { MemoryTest.Each(ctx, Native.Cores(), [0, 0, 0], (_, _, _) => { }); }
            C("mémoire : chaque segment terminé est signalé au parcours", ctx.Beats == 3);
        }

        // Support perdu : arrêt de sécurité, retour au repos, plus aucune phase.
        var lost = Run(480, k => k == "disk" ? new Script(ExitAt: 40, Errors: [(39, Err(new DiskFault { Kind = DiskFault.Removed }))]) : new Script());
        C("support disparu : arrêt de sécurité, phases suivantes non lancées, aucun processus restant", lost.Sum.Halt.Contains("disparu")
            && lost.Sum.Phases.Where(p => p.Key is "gpu+ssd" or "alt").All(p => p.State.StartsWith("non lancée : arrêt de sécurité", StringComparison.Ordinal)) && lost.Camp.Started.All(w => w.Exited));

        // Intégrité perdue et référence de l'hôte : arrêt des phases dépendantes.
        var data = Run(120, k => k == "disk" ? new Script(Errors: [(5, Err(new DiskFault { Kind = DiskFault.Data }))]) : new Script());
        C("donnée relue fausse : arrêt, jamais de charge plus forte", data.Sum.Halt.Contains("intégrité") && data.Sum.Phases.Single(p => p.Key == "gpu+ssd").State.StartsWith("non lancée", StringComparison.Ordinal));
        var host = Run(120, k => k == "disk" ? new Script(Errors: [(5, Err(new DiskFault { Kind = DiskFault.Data, Origin = DiskFault.Reference }))]) : new Script());
        C("référence de l'hôte invalide : résultats dépendants suspendus", host.Sum.Halt.Contains("référence"));
        var inj = Run(120, k => k == "gpu" ? new Script(Errors: [(3, Err(g: new GpuFault { Origin = CpuFault.Injection }))]) : new Script());
        C("injection volontaire : aucun arrêt", inj.Sum.Halt == "" && inj.Sum.Complete);
        var alert = Run(120, watch: () => "alerte critique du SSD pendant le parcours (lecture seule)");
        C("alerte critique : arrêt au premier contrôle", alert.Sum.Halt.Contains("alerte critique") && alert.Camp.Started.All(w => w.Exited));

        // Arrêt demandé à chaque phase : rien d'orphelin, aucune conclusion.
        var phases120 = BoardPlan.Build(120, null, null);
        double at = 0;
        foreach (var ph in phases120)
        {
            double mid = at + ph.Seconds / 2.0;
            var stopped = Run(120, stopAt: now => now >= mid);
            C($"arrêt demandé pendant « {ph.Name} » : interrompu, phases suivantes non lancées, aucun processus restant",
                stopped.Sum is { Stopped: true, Complete: false, Orphans: 0 } && stopped.Camp.Started.All(w => w.Exited) && stopped.Sum.Phases.SkipWhile(p => p.Key != ph.Key).Skip(1).All(p => p.State == "non lancée : arrêt demandé"));
            at += ph.Seconds;
        }

        // Le SSD ralentit seulement pendant les transferts de la carte : contention possible, jamais une panne.
        var cont = Run(480, k => k == "disk" ? new Script(Rate: 40, SlowWithGpu: 4) : new Script());
        C("SSD plus lent seulement avec la carte : hypothèse de contention, pas d'anomalie", cont.Sum.Hypotheses.Any(h => h.Contains("contention possible") && h.Contains("pas une panne")) && !cont.Sum.Anomaly);
        var steady = Run(480, k => k == "disk" ? new Script(Rate: 40) : new Script()).Sum;
        C("SSD au même débit avec et sans la carte : débit exact, aucune contention inventée", steady.Hypotheses.Count == 0 && Math.Abs(steady.Phases.Single(p => p.Key == "ssd").DiskRate!.Value - 40 * DiskEngine.Block / 1e6) < 1);

        // Statut, crédit et carte du diagnostic.
        var ok = Run(120);
        var res = new TestResult { Id = "board", Key = "platform", Title = "Carte mère et interconnexions", Start = DateTime.Now.AddMinutes(-3), Board = ok.Sum };
        TestRunner.BoardConclude(res, ok.Camp.Errors, "disk:SA", new EventHistory(), DateTime.Now);
        C("parcours complet : statut réussi mais aucun crédit individuel", res is { Status: TestStatus.Ok, Credit: 0 });
        List<DiskInfo> disks = [new(0, "SSD", "", 1L << 40, "C", @"C:\", 0, 0, null, "SA") { Bus = 17, Media = "SSD" }];
        var d = Diagnosis.Build(new SystemInfo { Disks = disks }, new(), [res], null, DateTime.Now);
        var pl = d.Components.Single(c => c.Key == "platform");
        C("carte « Carte mère et interconnexions » : meilleur constat et résumé par chemin", pl.Title == "Carte mère et interconnexions" && pl.VerdictText == BoardSummary.Best && pl.Paths.Any(p => p.StartsWith("SSD")));
        C("aucun crédit transféré au processeur, à la carte ou au SSD", d.Components.Where(c => c.Key != "platform").All(c => c.Passed.Count == 0 && c.Verdict == Verdict.Untested));
        var bad = Run(120, k => k == "gpu" ? new Script(Errors: [(3, Err(g: new GpuFault { Count = 1 }))]) : new Script());
        var res2 = new TestResult { Id = "board", Key = "platform", Title = "Carte mère", Start = DateTime.Now.AddMinutes(-3), Board = bad.Sum };
        TestRunner.BoardConclude(res2, bad.Camp.Errors, "disk:SA", new EventHistory(), DateTime.Now);
        C("écart de la carte pendant le parcours : rangé sous la carte, pas sous la carte mère", res2.Status == TestStatus.Errors && res2.Errors.All(e => e.Key == "gpu"));

        Topology(C);
        Regressions(C);
        Orchestration(C);
        Exits(C);
        Evidence(C, disks);
        Privacy(C);
        Incidents(C, disks);
    }

    static void Topology(Action<string, bool> C)
    {
        List<DevNode> nodes =
        [
            new(@"ACPI\PNP0A08\0", null, "System", "Complexe racine PCI Express"),
            new(@"PCI\VEN_8086&DEV_A70D\3&1", @"ACPI\PNP0A08\0", "System", "Port racine PCIe A", Speed: 4, Width: 16, MaxSpeed: 5, MaxWidth: 16),
            new(@"PCI\VEN_10DE&DEV_2684\4&1", @"PCI\VEN_8086&DEV_A70D\3&1", "Display", "Carte graphique X", Speed: 4, Width: 8, MaxSpeed: 4, MaxWidth: 16),
            new(@"PCI\VEN_8086&DEV_A74D\3&2", @"ACPI\PNP0A08\0", "System", "Port racine PCIe B"),
            new(@"PCI\VEN_144D&DEV_A80A\4&2", @"PCI\VEN_8086&DEV_A74D\3&2", "SCSIAdapter", "Contrôleur NVMe Y", Speed: 4, Width: 4, MaxSpeed: 4, MaxWidth: 4),
            new(@"SCSI\DISK&VEN_NVME\5&1", @"PCI\VEN_144D&DEV_A80A\4&2", "DiskDrive", "Disque NVMe Y"),
            new(@"PCI\VEN_8086&DEV_7AE0\3&3", @"ACPI\PNP0A08\0", "USB", "Contrôleur hôte USB xHCI"),
        ];
        var disks = new List<DiskInfo> { new(0, "SSD Y", "", 1L << 40, "C", @"C:\", 3, 0, null, "SY") { Pnp = @"SCSI\DISK&VEN_NVME\5&1" }, new(1, "SSD Z", "", 1L << 40, "D", @"D:\", 3, 0, null, "SZ") };
        var lines = Saumon.Core.Topology.Describe(nodes, disks);
        C("topologie : liaison réduite décrite sans parler de panne", lines.Any(l => l.Contains("Carte graphique X") && l.Contains("x8 (maximum Gen4 x16)") && l.Contains("pas une panne")));
        C("topologie : disque relié à son contrôleur ; sinon contrôleur non identifié, le port SCSI ne désigne pas un SSD",
            lines.Any(l => l.Contains("SSD Y") && l.Contains("Contrôleur NVMe Y")) && lines.Any(l => l.Contains("SSD Z") && l.Contains("port SCSI ne désigne pas")));
        C("topologie : ancêtre commun lointain → liaison non identifiée, aucune dépendance déduite", lines.Any(l => l.Contains("non identifiée") && l.Contains("ne prouve aucune dépendance")));
        C("topologie : USB observé passivement, non exercé ; aucun numéro d'emplacement M.2 inventé", lines.Any(l => l.Contains("USB") && l.Contains("non exercé")) && !lines.Any(l => l.Contains("M.2")));
        var sharedNodes = nodes.Select(n => n.Id == @"PCI\VEN_144D&DEV_A80A\4&2" ? n with { Parent = @"PCI\VEN_8086&DEV_A70D\3&1" } : n).ToList();
        C("topologie : pont commun proche → chemin commun identifié", Saumon.Core.Topology.Describe(sharedNodes, []).Any(l => l.Contains("même pont") && l.Contains("Port racine PCIe A")));
        var cand = Saumon.Core.Topology.Candidates(nodes, "10DE", "2684");
        C("WHEA 17 derrière un port : candidats listés, aucune propagation aux autres ports", cand.Count == 2 && cand[1].Contains("Port racine PCIe A") && !cand.Any(c => c.Contains("NVMe")));
    }

    static void Incidents(Action<string, bool> C, List<DiskInfo> disks)
    {
        var t = DateTime.Now.AddHours(-2);
        long rec = 9000;
        RawEvent Ev(DateTime at, string p, int id, int level, params string[] v) => new(at, p, id, level, v, [], ++rec);
        List<DevNode> nodes =
        [
            new(@"ACPI\PNP0A08\0", null, "System", "Complexe racine"),
            new(@"PCI\VEN_8086&DEV_A70D\3&1", @"ACPI\PNP0A08\0", "System", "Port racine PCIe A"),
            new(@"PCI\VEN_10DE&DEV_2684\4&1", @"PCI\VEN_8086&DEV_A70D\3&1", "Display", "Carte graphique X"),
        ];
        // Cas guide : réinitialisation du contrôleur de stockage, erreur PCI Express, redémarrage du pilote graphique, en moins d'une minute.
        RawEvent[] guide = [Ev(t, "stornvme", 129, 3, @"\Device\RaidPort0"), Ev(t.AddSeconds(15), "Microsoft-Windows-WHEA-Logger", 17, 3, "PCI\\VEN_10DE&DEV_2684"), Ev(t.AddSeconds(30), "Display", 4101, 3)];
        Diagnosis D(IEnumerable<RawEvent> e, List<TestResult>? r = null, Saumon.Core.Period? p = null) =>
            Diagnosis.Build(new SystemInfo { Disks = disks, Devices = nodes }, EventHistory.Classify(e, disks), r ?? [], null, DateTime.Now, p);
        string Sig(Diagnosis d) => d.Headline + "#" + string.Join("|", d.Components.OrderBy(c => c.Key).Select(c => $"{c.Key}:{c.Verdict}:{string.Join(";", c.Evidence.Select(x => x.Text).Order())}"));
        var g = D(guide);
        C("cas guide : trois observations de sous-systèmes différents reliées comme possiblement liées, sans fusion abusive, aucune pièce déclarée morte",
            g.Incidents.Count == 3 && g.Incidents.All(i => i.Possible.Count == 2) && g.Components.All(c => c.Verdict != Verdict.Faulty));
        C("cas guide : erreur PCI Express avec candidats à vérifier, aucun déclaré défaillant",
            g.Components.Single(c => c.Key == "platform").Evidence.Any(e => e.Text.Contains("Candidats à vérifier") && e.Text.Contains("Carte graphique X") && e.Text.Contains("aucun n'est déclaré défaillant")));
        C("cas guide : les rapprochements possibles sont montrés, jamais « observation isolée »", g.Incidents.All(i => IncidentText.Why(i).Any(w => w.Contains("rapprochement possible")) && !IncidentText.Why(i).Any(w => w.Contains("isolée"))));
        C("cas guide : rejoué dans l'ordre inverse, même diagnostic", Sig(D(guide.Reverse())) == Sig(g));
        var reset = Saumon.Core.Period.Resolve(new PeriodFile { Resets = [new ResetEntry { Id = "rz", At = Saumon.Core.Period.ToUtc(t.AddMinutes(5)) }] }, PeriodState.Active, Saumon.Core.Period.ToUtc(DateTime.Now));
        C("cas guide : après une réinitialisation, l'incident est archivé", D(guide, null, reset).Incidents.Count == 0);

        // SSD en alerte critique et écart reproduit sur la carte graphique : les deux restent visibles, écritures du SSD bloquées.
        var crit = disks.Select(x => x with { Nvme = new(0x04, 45, 100, 10, 3, 0, 0, 100) }).ToList();
        var gpuRes = new TestResult { Id = "gpu:n0123456789", Key = "gpu:n0123456789", Title = "Carte", Start = t, Seconds = 480, Status = TestStatus.Errors,
            Errors = [new("gpu:n0123456789", "écart") { Gpu = new GpuFault { Count = 3 } }] };
        var both = Diagnosis.Build(new SystemInfo { Disks = crit }, new(), [gpuRes], null, DateTime.Now);
        C("SSD critique et écart de la carte : les deux restent visibles", both.Components.Any(c => c.Key == "disk:SA" && c.Evidence.Any(e => e.Text.Contains("alerte critique")))
            && both.Components.Any(c => c.Key == "gpu:n0123456789" && c.Verdict == Verdict.Faulty));
        C("SSD critique : écritures de test bloquées", DiskSafety.WriteBlock(crit[0], crit[0].Nvme, null) != null);

        // Historique croisé : un parcours carte mère ancien n'efface ni ne transfère un écart du disque plus récent.
        var diskRes = new TestResult { Id = "disk:SA", Key = "disk:SA", Title = "Disque", Start = t.AddMinutes(30), Seconds = 180, Status = TestStatus.Errors, Disk = new DiskSummary { Mode = "full" },
            Errors = [new("disk:SA", "donnée fausse") { Kind = DiskFault.Data, Disk = new DiskFault { Kind = DiskFault.Data, Reread = "identique : écart persistant", Expected = 1, Read = 3 } }] };
        var boardRes = new TestResult { Id = "board", Key = "platform", Title = "Carte mère", Start = t, Seconds = 120, Status = TestStatus.Ok, Board = new BoardSummary { Complete = true, Verdict = BoardSummary.Best } };
        var cross = Diagnosis.Build(new SystemInfo { Disks = disks }, new(), [boardRes, diskRes], null, DateTime.Now);
        C("historique croisé : l'écart du disque reste sur le disque, le parcours carte mère ne le couvre pas",
            cross.Components.Single(c => c.Key == "disk:SA").Verdict == Verdict.Faulty && (cross.Components.FirstOrDefault(c => c.Key == "platform")?.Evidence.Count ?? 0) == 0);
    }
}
