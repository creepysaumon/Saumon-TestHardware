// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Diagnostics;
using System.Globalization;
using Saumon.Core;

namespace Saumon.Workers;

/// Le test ne peut rien conclure : ni réussite, ni défaut.
public sealed class InconclusiveException(string reason) : Exception(reason);

/// Accès du moteur à l'horloge, au placement et au calcul. Les autotests le remplacent pour simuler des processeurs et des heures de test.
public class CpuEnv(WorkerContext ctx)
{
    public virtual double Now => ctx.Elapsed;
    /// Rend la main à l'échéance ou dès l'arrêt, sans attente active.
    public virtual void Wait(double until) => ctx.Wait(until);
    public virtual int Pin(CpuTarget t) => Native.TryPin(t.Core.Group, 1UL << t.Logical);
    public virtual (ushort Group, int Logical) Observed() => Native.CurrentProcessor();
    public virtual Mismatch? Execute(Kernel k, Scratch s, BlockKey key) => k.Run(s, key);
    /// Début, fin et réunion des fils ; Charge suit un échange. Sans effet sur une horloge réelle.
    public virtual void Enter(double start) { }
    public virtual void Leave() { }
    public virtual void Sync() { }
    public virtual void Charge() { }
}

/// Calculs déterministes vérifiés, sous plusieurs régimes : un cœur seul (fréquence et tension maximales), tous ensemble
/// (puissance maximale), échanges entre cœurs, transitions de charge, puis retour à un seul cœur.
public static class CpuTest
{
    public const string Engine = "cpu-2 (0.1.1)";
    /// Temps laissé au rejeu quand l'essai est conclu dès le premier écart.
    public const double ConfirmSeconds = 20;
    static readonly string[] Known = ["seconds", "mode", "inject", "standalone", "seed", "cores"], ReplayOnly = ["group", "logical", "kernel", "path", "block", "partner"];

    public static CpuSummary Run(WorkerContext ctx)
    {
        string mode = ctx.Arg("mode", "full");
        if (mode is not ("full" or "all" or "replay")) throw new ArgumentException($"Mode inconnu : {mode}");
        if (ctx.Keys.FirstOrDefault(k => !Known.Contains(k) && !(mode == "replay" && ReplayOnly.Contains(k))) is { } odd) throw new ArgumentException($"Argument inconnu : {odd}");
        var cores = Native.Cores();
        bool partial = false;
        if (ctx.Arg("cores", "") is { Length: > 0 } list)
        {
            var wanted = list.Split(',').Select(s => int.TryParse(s, out int i) ? i : -1).ToHashSet();
            if (wanted.Any(i => i < 0 || i >= cores.Count)) throw new ArgumentException($"Cœur inconnu dans « {list} » : ce processeur a {cores.Count} cœurs, numérotés à partir de 0");
            cores = cores.Where(c => wanted.Contains(c.Index)).ToList();
            partial = true;
        }
        ulong seed = ctx.Integer("seed", (ulong)Random.Shared.Next());
        Native.TimerPeriod(1); // réveils à la milliseconde, pour ce processus seulement : les à-coups courts en dépendent
        var plan = CpuPlan.Build(ctx.Seconds, mode == "all", cores.Count, cores.Any(c => c.Targets().Count > 1), partial);
        var engine = new CpuEngine(ctx, new CpuEnv(ctx), cores, plan, seed, Native.Memory().AvailPhys);
        return mode == "replay" ? engine.Replay(ReplayRequest.Parse(ctx, cores)) : engine.Run();
    }
}

/// Rejeu ciblé : un calcul, ses données et sa cible. Rien n'est remplacé en silence.
public sealed record ReplayRequest(Kernel Kernel, CpuTarget Target, CpuTarget? Partner, long Block)
{
    public static ReplayRequest Parse(WorkerContext ctx, List<CoreInfo> cores)
    {
        foreach (var k in new[] { "group", "logical", "kernel", "seed", "block" }) if (ctx.Arg(k, "") == "") throw new ArgumentException($"Le rejeu demande l'argument {k}=");
        CpuTarget Find(string id) => cores.SelectMany(c => c.Targets()).FirstOrDefault(t => t.Id == id) ?? throw new ArgumentException($"Processeur logique {id} (groupe:numéro) absent de ce PC");
        string name = ctx.Arg("kernel", ""), path = ctx.Arg("path", ""), partner = ctx.Arg("partner", "");
        var kernel = CpuKernels.All.FirstOrDefault(k => k.Id == name) ?? throw new ArgumentException($"Calcul inconnu : {name}");
        if (path != "" && path != kernel.Path) throw new ArgumentException($"{name} utilise le chemin {kernel.Path}, pas {path}");
        if (!kernel.Supported()) throw new ArgumentException($"Ce processeur ne propose pas le jeu d'instructions demandé ({kernel.Path})");
        if (kernel.Family == Family.Exchange != (partner != "")) throw new ArgumentException(partner == "" ? "Un échange demande l'autre cœur : partner=groupe:numéro" : $"{name} ne fait intervenir qu'un cœur");
        var target = Find($"{ctx.Integer("group", 0)}:{ctx.Integer("logical", 0)}");
        var other = partner == "" ? null : Find(partner);
        if (other?.Core.Index == target.Core.Index) throw new ArgumentException("Les deux participants d'un échange doivent être sur deux cœurs différents");
        ulong block = ctx.Integer("block", 0);
        if (block > long.MaxValue) throw new ArgumentException("Numéro de bloc trop grand");
        return new(kernel, target, other, (long)block);
    }
}

public sealed class CpuEngine
{
    sealed class Tally
    {
        public long Blocks, Integer, Float, Faults, Cycles;
        public readonly Dictionary<Kernel, long> Kernels = [];
        public void Add(Kernel k)
        {
            Blocks++;
            if (k.Family == Family.Integer) Integer++;
            if (k.Family == Family.Float) Float++;
            System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(Kernels, k, out _)++;
        }
        public void Add(Tally t)
        {
            Blocks += t.Blocks; Integer += t.Integer; Float += t.Float; Faults += t.Faults; Cycles += t.Cycles;
            foreach (var (k, n) in t.Kernels) Kernels[k] = Kernels.GetValueOrDefault(k) + n;
        }
    }

    /// Un fil de calcul dédié à une cible. Compteurs privés, réunis après l'arrêt du fil.
    sealed class Job(CpuTarget target, int order, Scratch scratch)
    {
        public CpuTarget Target => target;
        public int Order { get; set; } = order;
        public Scratch Scratch => scratch;
        public readonly Tally Tally = new();
        public Exception? Error;
        public bool Placed, Sure, Inject;
        public Channel? Link;
        public Job? Partner;
        public bool Leader;
    }

    /// Choix du calcul et du bloc pour le énième tour d'un fil.
    delegate (Kernel Kernel, long Block) Choice(Job j, long n, double since, Act act);

    readonly WorkerContext _ctx;
    readonly CpuEnv _env;
    readonly CpuPlan _plan;
    readonly List<CoreInfo> _cores;
    readonly List<CpuTarget> _targets;
    readonly ulong _seed, _memory;
    readonly string _session = Guid.NewGuid().ToString("N")[..8];
    readonly object _gate = new();
    Scratch[] _scratch = [];
    List<Kernel> _kernels = [];
    readonly Dictionary<Kernel, double> _cost = [];
    readonly Dictionary<(Phase, string), Tally> _cover = [];
    readonly List<(Phase Phase, double Planned, double Actual, long Blocks, long Faults)> _phases = [];
    readonly Dictionary<int, long> _coreFaults = [];
    readonly HashSet<string> _refused = [];
    readonly List<CpuFault> _faults = [];
    readonly List<string> _missing = [], _limits = [];
    long _buffers, _lost;
    int _fired;
    /// Cœurs mêlés à un écart sans qu'on puisse les désigner : ni rouges, ni verts.
    readonly HashSet<int> _doubt = [];
    bool _quiet, _late;
    volatile bool _abort;

    public CpuEngine(WorkerContext ctx, CpuEnv env, List<CoreInfo> cores, CpuPlan plan, ulong seed, ulong memory)
    {
        (_ctx, _env, _cores, _plan, _seed, _memory) = (ctx, env, cores, plan, seed, memory);
        _targets = cores.SelectMany(c => c.Targets()).ToList();
    }

    public IReadOnlyList<CpuFault> Faults => _faults;
    /// Rejeu demandé avant la fin : les phases s'arrêtent, le rejeu non.
    bool Halt => _ctx.Stop || _abort || _ctx.Conclude && !_quiet;

    // ---- Déroulement.

    public CpuSummary Run()
    {
        string mode = _plan.Sustained ? "all" : "full";
        try
        {
            _ctx.Step("Préparation et contrôles connus");
            double began = _env.Now;
            Prepare(_targets.Count);
            if (!Halt) Baseline();
            if (!Halt && !_plan.Sustained) PackedVote();
            _phases.Add((Phase.Prepare, _plan.Preparation, _env.Now - began, 0, _ctx.Errors));
            _plan.Schedule(_env.Now);
            foreach (var w in _plan.Windows)
            {
                if (Halt) break;
                double from = _env.Now;
                long faults = _ctx.Errors;
                var done = _cover.Where(x => x.Key.Item1 == w.Phase).Sum(x => x.Value.Blocks);
                RunWindow(w);
                _phases.Add((w.Phase, w.End - w.Start, _env.Now - from, _cover.Where(x => x.Key.Item1 == w.Phase).Sum(x => x.Value.Blocks) - done, _ctx.Errors - faults));
            }
            bool early = _ctx.Conclude;
            if (!_ctx.Stop && !_abort && _faults.Count > 0 && !_plan.Sustained) Confirm(early ? Math.Min(_plan.Seconds, _env.Now + CpuTest.ConfirmSeconds) : _plan.Seconds);
            if (early) _missing.Add("Test conclu dès le premier écart vérifié, comme demandé : la suite du plan n'a pas été exécutée");
        }
        catch (InconclusiveException e) { _missing.Add(e.Message); }
        catch (OutOfMemoryException) { _missing.Add("Mémoire insuffisante pour les tampons du test"); }
        if (!_ctx.Stop) CheckCoverage();
        return Summary(mode);
    }

    /// Rejoue un seul bloc, sur sa cible, jusqu'à l'échéance.
    public CpuSummary Replay(ReplayRequest r)
    {
        try
        {
            Prepare(2, r.Kernel.Needs);
            if (!r.Kernel.Fits(_scratch[0])) throw new InconclusiveException("Mémoire insuffisante pour rejouer ce calcul");
            _ctx.Step($"Rejeu de {r.Kernel.Id}, bloc {r.Block}, sur {r.Target.Label}");
            var w = new Period(Phase.Replay, Load.Sweep, 0, "Rejeu") { End = _plan.Seconds };
            double from = _env.Now;
            Attempt(w, r.Target, r.Partner, r.Kernel, r.Block, _plan.Seconds);
            long n = _cover.Values.Sum(t => t.Blocks);
            _phases.Add((Phase.Replay, _plan.Seconds, _env.Now - from, n, _ctx.Errors));
            if (n == 0 && _ctx.Errors == 0 && !_ctx.Stop) _missing.Add(_refused.Count > 0 ? "La cible demandée n'a pas pu être utilisée" : "Aucun bloc terminé dans le temps demandé");
        }
        catch (InconclusiveException e) { _missing.Add(e.Message); }
        _limits.Add("Un rejeu reproduit les données et la cible. Il ne garantit ni la fréquence, ni la température, ni l'état électrique d'origine.");
        return Summary("replay");
    }

    // ---- Préparation.

    void Prepare(int threads, int needs = 0)
    {
        var size = Sizing.For(_memory, threads, _plan.Sustained) ?? throw new InconclusiveException($"Mémoire disponible insuffisante pour {threads} fils de calcul");
        if (needs > 1 && size.Heavy > 0 && size.Words < needs) throw new InconclusiveException("Mémoire disponible insuffisante pour la taille de données demandée");
        _scratch = Enumerable.Range(0, threads).Select(i => new Scratch(i < size.Heavy, size.Words)).ToArray();
        _buffers = size.Bytes;
        var supported = CpuKernels.All.Where(k => k.Supported()).ToList();
        _kernels = supported.Where(k => k.Family != Family.Exchange && k.Fits(_scratch[0])).ToList();
        foreach (var g in CpuKernels.All.Except(supported).GroupBy(k => k.Path)) _limits.Add($"Jeu d'instructions {g.Key} {CpuSummary.NotSupported} : {string.Join(", ", g.Select(k => k.Id))}");
        foreach (var k in supported.Where(k => k.Family != Family.Exchange && !k.Fits(_scratch[0]))) _limits.Add($"{k.Name} non exécuté, mémoire disponible insuffisante ({k.Id})");
        if (size.Heavy > 0 && size.Heavy < threads) _limits.Add($"Compression, tri et parcours mémoire limités à {size.Heavy} fils sur {threads}, faute de mémoire disponible");
    }

    /// Vérifie chaque calcul une première fois et mesure sa durée. Un écart est confronté à un second passage ailleurs :
    /// deux fois le même résultat inattendu accusent la référence ou le logiciel, pas un cœur.
    void Baseline()
    {
        var w = new Period(Phase.Prepare, Load.Sweep, 0, "Préparation");
        var results = new Dictionary<Kernel, Mismatch>();
        Job? Probe(CpuTarget t, IEnumerable<Kernel> list, Dictionary<Kernel, Mismatch> wrong)
        {
            var j = new Job(t, 0, _scratch[0]);
            Team(w, [j], double.MaxValue, (job, _) =>
            {
                foreach (var k in list)
                    for (int pass = 0; pass < 2 && !Halt; pass++) // le second passage, déjà compilé, donne la durée
                    {
                        double t0 = _env.Now;
                        if (Compute(k, job.Scratch, new(_seed, 0)) is { } m) wrong.TryAdd(k, m);
                        _cost[k] = Math.Max(1e-5, _env.Now - t0);
                    }
            });
            return j.Placed && j.Sure ? j : null;
        }
        Job? first = null;
        int at = 0;
        for (; at < _cores.Count && first == null && !Halt; at++) { results.Clear(); first = Probe(_cores[at].Targets()[0], _kernels, results); }
        if (Halt) return;
        if (first == null) throw new InconclusiveException("Aucun cœur n'a accepté le placement demandé");
        if (results.Count == 0) return;

        var again = new Dictionary<Kernel, Mismatch>();
        var other = _cores.FirstOrDefault(c => c.Index != first.Target.Core.Index) ?? _cores[0];
        Probe(other.Targets()[0], results.Keys.ToList(), again);
        foreach (var (k, m) in results)
        {
            if (again.TryGetValue(k, out var same) && same.Obtained == m.Obtained)
            {
                _kernels.Remove(k);
                _missing.Add($"Référence indécidable pour {k.Id} : deux passages donnent le même résultat inattendu ({m.Obtained} au lieu de {m.Expected}). Un défaut de l'application est plus probable qu'une panne");
            }
            else Report(w, first, k, 0, m, 1);
        }
    }

    /// Le flux compressé n'a pas de valeur connue (il dépend de la version de zlib) : il est comparé entre cœurs, en complément.
    void PackedVote()
    {
        var zlib = _kernels.FirstOrDefault(k => k.Id == "zlib-v1");
        if (zlib == null || _cores.Count < 2) return;
        int count = Math.Min(5, _cores.Count);
        var picks = Enumerable.Range(0, count).Select(i => _cores[i * _cores.Count / count].Targets()[0]).ToList();
        var w = new Period(Phase.Prepare, Load.Sweep, 0, "Vote entre cœurs");
        for (int round = 0; round < 2 && !Halt; round++)
        {
            var jobs = new List<Job>();
            var ballots = new List<Ballot>();
            foreach (var t in picks)
            {
                if (Halt) return;
                ulong? value = null;
                string failure = "";
                var j = new Job(t, 0, _scratch[0]);
                Team(w, [j], double.MaxValue, (job, _) =>
                {
                    try { value = CpuKernels.PackedSignature(job.Scratch); }
                    catch (Exception e) when (e is not OutOfMemoryException) { failure = e.GetType().Name; }
                });
                ballots.Add(new(t.Core.Index, j.Placed && j.Sure, value, failure));
                jobs.Add(j);
            }
            var v = Vote.Count(ballots);
            if (v.Value is not { } agreed) continue; // pas de majorité : un second tour, puis on s'en tient là
            foreach (var d in v.Dissent)
                Report(w, jobs.First(j => j.Target.Core.Index == d.Core), zlib, 0, new("flux compressé, vote entre cœurs", $"{agreed:X16}", $"{d.Value:X16}", $"{v.Votes} cœurs sur {v.Selected} d'accord", $"{agreed ^ d.Value:X16}"), 1);
            return;
        }
        if (!Halt) _limits.Add("Vote entre cœurs sur le flux compressé non concluant : aucune majorité stricte. La restitution des données reste vérifiée séparément");
    }

    // ---- Fenêtres de charge.

    void RunWindow(Period w)
    {
        if (w.Load == Load.Sweep) { Sweep(w); return; }
        _ctx.Step(w.Title);
        var firsts = _cores.Select(c => c.Targets()).Select(t => t[w.Rank % t.Count]).ToList();
        var widest = new[] { Family.Float, Family.Matrix, Family.Simd }.SelectMany(f => _kernels.Where(k => k.Family == f && k.Vector && k.Id is not "arrondi-fma-v1").Take(f == Family.Float ? 2 : 1)).ToList();
        Choice vector = (j, n, since, _) => (widest[(int)((long)(since / 0.5) % widest.Count)], w.FirstBlock + n); // même calcul partout au même moment
        Choice varied = (j, n, _, _) => Flat(j, n, w.FirstBlock, j.Order * 3);
        Choice From(List<Kernel> list) // liste réduite aux petits tampons pour les fils qui n'ont pas les autres
        {
            var light = list.Where(k => k.Needs == 0).DefaultIfEmpty(_kernels[0]).ToList();
            return (j, n, _, _) => { var l = j.Scratch.Heavy ? list : light; return (l[(int)((n + j.Order) % l.Count)], w.FirstBlock + n); };
        }
        switch (w.Load)
        {
            case Load.Vector when w.Phase == Phase.Physical: Team(w, Jobs(firsts), w.End, vector); break;
            case Load.Vector: Team(w, Jobs(_targets), w.End, vector); break;
            case Load.Varied when w.Phase == Phase.Physical: Team(w, Jobs(firsts), w.End, varied); break;
            case Load.Varied: Team(w, Jobs(_targets), w.End, varied); break;
            // Un tour de calcul vectoriel pour un tour de calcul varié : puissance élevée, sans pause.
            case Load.Sustained: Team(w, Jobs(_targets), w.End, (j, n, since, act) => (n & 7) != 0 ? (widest[(int)((n / 8 + j.Order) % widest.Count)], w.FirstBlock + n) : Flat(j, n / 8, w.FirstBlock, j.Order * 3)); break;
            case Load.Caches: Team(w, Jobs(firsts), w.End, From(_kernels.Where(k => k.Family is Family.Cache or Family.Sort or Family.Zlib).DefaultIfEmpty(_kernels[0]).ToList())); break;
            case Load.Pairs: Pairs(w, firsts); break;
            case Load.Duos: Rotate(w, firsts, 2, varied); break;
            case Load.Quads: Rotate(w, firsts, 4, varied); break;
            case Load.Pulses:
                // Calculs assez courts pour tenir dans un créneau de travail.
                var brief = _kernels.Where(k => _cost[k] <= w.Cadence!.Work / 4).ToList();
                if (brief.Count == 0) brief = [_kernels.MinBy(k => _cost[k])!];
                Choice any = From(brief), scalar = From(brief.Where(k => !k.Vector).DefaultIfEmpty(brief[0]).ToList()), simd = From(brief.Where(k => k.Vector).DefaultIfEmpty(brief[0]).ToList());
                Team(w, Jobs(firsts), w.End, (j, n, since, act) => (act == Act.Scalar ? scalar : act == Act.Vector ? simd : any)(j, n, since, act));
                break;
        }
    }

    List<Job> Jobs(List<CpuTarget> targets) => targets.Select((t, i) => new Job(t, i, _scratch[i])).ToList();

    readonly Dictionary<(bool, int), Kernel[]> _flat = [];
    /// Suite fixe : un calcul entier, un calcul flottant, puis toutes les familles à partir d'un point propre à chaque cœur.
    /// Les calculs très courts sont répétés pour peser autant que les longs. Même rang, même bloc, mêmes données.
    (Kernel, long) Flat(Job j, long n, long first, int offset)
    {
        Kernel[]? l;
        lock (_flat)
            if (!_flat.TryGetValue((j.Scratch.Heavy, offset), out l))
            {
                var all = _kernels.Where(k => k.Fits(j.Scratch)).ToList();
                var order = new List<Kernel> { all[0], all.FirstOrDefault(k => k.Family == Family.Float) ?? all[0] };
                for (int i = 0; i < all.Count; i++)
                {
                    var k = all[(i + offset) % all.Count];
                    order.AddRange(Enumerable.Repeat(k, (int)Math.Clamp(0.004 / _cost.GetValueOrDefault(k, 0.004), 1, 16)));
                }
                _flat[(j.Scratch.Heavy, offset)] = l = order.ToArray();
            }
        return (l[n % l.Length], first + n);
    }

    /// Un seul fil de calcul à la fois, cœur après cœur. Un retard se répartit sur les cœurs suivants au lieu de priver les derniers.
    void Sweep(Period w)
    {
        var order = CpuPlan.Visit(w.Order, _cores.Count);
        bool named = (w.End - w.Start) / order.Length >= 0.5; // chaque étape est écrite sur le disque : pas pour un passage éclair
        if (!named) _ctx.Step(w.Title);
        for (int i = 0; i < order.Length && !Halt; i++)
        {
            var core = _cores[order[i]];
            var brothers = core.Targets();
            var t = brothers[w.Rank % brothers.Count];
            // Après une anomalie, le retour en solo garde un peu de temps pour la rejouer.
            double end = w.Phase == Phase.Return && _faults.Count > 0 ? w.End - Math.Min(10, 0.15 * (w.End - w.Start)) : w.End, now = _env.Now;
            if (now >= end) break;
            if (named) _ctx.Step($"{w.Title} : {t.Label}");
            Team(w, [new Job(t, 0, _scratch[0])], now + (end - now) / (order.Length - i), (j, n, _, _) => Flat(j, n, w.FirstBlock, core.Index * 3));
        }
    }

    /// Fait tourner un petit nombre de cœurs actifs sur tout le processeur.
    void Rotate(Period w, List<CpuTarget> targets, int size, Choice choice)
    {
        int turns = (targets.Count + size - 1) / size;
        for (int i = 0; i < turns && !Halt && _env.Now < w.End; i++)
        {
            // Cœurs éloignés dans la liste : les groupes changent de voisins.
            var set = Enumerable.Range(0, size).Select(k => targets[(i + k * turns) % targets.Count]).Distinct().ToList();
            Team(w, Jobs(set), _env.Now + (w.End - _env.Now) / (turns - i), choice);
        }
    }

    void Pairs(Period w, List<CpuTarget> targets)
    {
        int n = targets.Count, half = n / 2, turns = Math.Min(_plan.Tier == 0 ? 2 : 6, Math.Max(1, n - 1));
        for (int i = 0; i < turns && !Halt && _env.Now < w.End; i++)
        {
            // Tournoi : le premier reste en place, les autres tournent. Un cœur impair se repose, jamais le même.
            var ring = targets.Skip(n % 2 == 0 ? 1 : 0).ToList();
            var turned = ring.Skip(i % ring.Count).Concat(ring.Take(i % ring.Count)).ToList();
            if (n % 2 == 0) turned.Insert(0, targets[0]);
            var jobs = new List<Job>();
            for (int p = 0; p < half; p++) jobs.AddRange(Pair(turned[p], turned[n - 1 - p], jobs.Count));
            Team(w, jobs, _env.Now + (w.End - _env.Now) / (turns - i), (j, t, _, _) => (Exchange, w.FirstBlock + t));
        }
    }

    static readonly Kernel Exchange = CpuKernels.All.First(k => k.Family == Family.Exchange);
    Job[] Pair(CpuTarget a, CpuTarget b, int at)
    {
        var link = new Channel();
        Job x = new(a, at, _scratch[at]) { Link = link, Leader = true }, y = new(b, at + 1, _scratch[at + 1]) { Link = link };
        (x.Partner, y.Partner) = (y, x);
        return [x, y];
    }

    // ---- Équipe de fils.

    void Team(Period w, List<Job> jobs, double end, Choice choice)
    {
        Team(w, jobs, end, (j, go) =>
        {
            if (j.Link != null) ExchangeLoop(w, j, end, go.Active, choice);
            else Loop(w, j, go.Origin, end, go.Active, choice);
        });
    }

    sealed class Start { public double Origin; public int Active; }

    /// Place un fil par cible, les fait partir ensemble, les attend avec une échéance, puis réunit leurs compteurs.
    void Team(Period w, List<Job> jobs, double end, Action<Job, Start> body)
    {
        using var ready = new CountdownEvent(jobs.Count);
        var go = new ManualResetEvent(false);
        var start = new Start();
        double now = _env.Now;
        bool silent = _quiet || w.Phase is Phase.Prepare or Phase.Replay;
        if (!silent) foreach (int c in jobs.Select(j => j.Target.Core.Index).Distinct()) _ctx.Core(c, "run");

        var threads = jobs.Select(j => new Thread(() =>
        {
            _env.Enter(now);
            try
            {
                try { j.Placed = Place(j.Target); } finally { ready.Signal(); }
                if (!j.Placed || Halt) return;
                go.WaitOne();
                if (Halt) return;
                body(j, start);
                // Contrôle en fin de phase : un fil déplacé entre-temps ne peut être crédité à personne.
                j.Sure = _env.Observed() == (j.Target.Core.Group, j.Target.Logical);
            }
            catch (Exception e) { j.Error = e; _abort = true; }
            finally { if (j.Link != null) j.Link.Broken = true; _env.Leave(); }
        }) { IsBackground = true }).ToList();

        try
        {
            foreach (var t in threads) t.Start();
            var sw = Stopwatch.StartNew();
            while (!ready.Wait(20))
                if (sw.Elapsed.TotalSeconds > 20) { _abort = true; throw new InconclusiveException("Les fils de calcul n'ont pas démarré dans le temps prévu"); }
            var placed = jobs.Where(j => j.Placed).ToList();
            for (int i = 0; i < placed.Count; i++) if (placed[i].Link == null) placed[i].Order = jobs.Count == 1 ? placed[i].Order : i;
            start.Active = placed.Count;
            if (_ctx.Inject && _fired == 0 && w.Phase != Phase.Prepare && placed.Count > 0) (placed.FirstOrDefault(j => j.Link == null) ?? placed.First(j => !j.Leader || placed.Count == 1)).Inject = true;
            start.Origin = _env.Now;
            go.Set();
            // Dernier recours contre un fil figé ; le parent garde aussi son propre garde-fou.
            double patience = end == double.MaxValue ? 60 : Math.Max(0, end - start.Origin) + 30, stopped = -1;
            sw.Restart();
            foreach (var t in threads)
                while (!t.Join(100))
                {
                    if (Halt && stopped < 0) stopped = sw.Elapsed.TotalSeconds;
                    if (sw.Elapsed.TotalSeconds <= patience && (stopped < 0 || sw.Elapsed.TotalSeconds < stopped + 15)) continue;
                    _abort = true;
                    throw new InconclusiveException($"Un fil de calcul ne répond plus pendant « {w.Title} » : {string.Join(", ", jobs.Where((_, i) => threads[i].IsAlive).Select(j => j.Target.Label).Take(3))}");
                }
        }
        finally { go.Set(); }
        _env.Sync();

        if (jobs.FirstOrDefault(j => j.Error != null) is { Error: { } error } failed)
            throw error is InconclusiveException or OutOfMemoryException ? error : new InconclusiveException($"Défaut logiciel du test sur {failed.Target.Label} ({error.GetType().Name} : {error.Message})");
        foreach (var j in jobs.Where(j => j.Placed))
        {
            if (j.Link is { Late: true }) _late = true;
            if (!j.Sure) { _lost += j.Tally.Blocks; if (j.Tally.Blocks > 0 && _refused.Add(j.Target.Id)) _ctx.Note($"{j.Target.Label} : Windows a déplacé le calcul, ses résultats ne sont crédités à aucun cœur"); continue; }
            if (_quiet || w.Phase == Phase.Prepare) continue;
            if (!_cover.TryGetValue((w.Phase, j.Target.Id), out var sum)) _cover[(w.Phase, j.Target.Id)] = sum = new();
            sum.Add(j.Tally);
        }
        if (!silent) foreach (int c in jobs.Select(j => j.Target.Core.Index).Distinct()) _ctx.Core(c, State(c));
    }

    /// Vert seulement si le cœur a des blocs vérifiés, aucun écart et aucune cible refusée.
    string State(int core) => _coreFaults.ContainsKey(core) ? "error"
        : _doubt.Contains(core) || _targets.Any(t => t.Core.Index == core && _refused.Contains(t.Id)) || !_cover.Any(x => x.Value.Blocks > 0 && _targets.First(t => t.Id == x.Key.Item2).Core.Index == core) ? "none" : "ok";

    /// Placement confirmé, avec une seule nouvelle tentative.
    bool Place(CpuTarget t)
    {
        int error = 0;
        for (int attempt = 0; attempt < 2 && !Halt; attempt++)
        {
            error = _env.Pin(t);
            if (error != 0) continue;
            if (_env.Observed() == (t.Core.Group, t.Logical)) return true;
            Thread.Sleep(1);
            if (_env.Observed() == (t.Core.Group, t.Logical)) return true;
            error = -1;
        }
        if (Halt) return false;
        bool first;
        lock (_gate) first = _refused.Add(t.Id);
        if (first) _ctx.Note($"{t.Label} : placement impossible ({(error < 0 ? "Windows exécute le fil ailleurs" : $"erreur Windows {error}")}), cible non testée");
        return false;
    }

    void Loop(Period w, Job j, double origin, double end, int active, Choice choice)
    {
        long worked = -2, rested = -2;
        for (long n = 0; !Halt;)
        {
            double now = _env.Now;
            if (now >= end) return;
            Slot slot = default;
            if (w.Cadence is { } c)
            {
                slot = c.At(now - origin, j.Order, active);
                if (slot.Act == Act.Rest)
                {
                    double until = origin + slot.Until;
                    _env.Wait(Math.Min(end, until));
                    // Un cycle ne compte que si du travail y a été vérifié et si son repos est allé au bout.
                    if (!Halt && worked == slot.Cycle && rested != slot.Cycle && until <= end && _env.Now >= until) { j.Tally.Cycles++; rested = slot.Cycle; }
                    continue; // l'heure est relue : un réveil tardif ne lance rien hors créneau
                }
            }
            var (k, block) = choice(j, n++, now - origin, slot.Act);
            if (Block(w, j, k, block, active)) worked = slot.Cycle;
        }
    }

    void ExchangeLoop(Period w, Job j, double end, int active, Choice choice)
    {
        Func<bool> cancel = () => Halt || _env.Now >= end + 1;
        var link = j.Link!;
        for (long turn = 0; ;)
        {
            if (j.Leader)
            {
                if (Halt || _env.Now >= end) { link.Announce(-1); return; }
                link.Announce(++turn);
            }
            else if ((turn = link.Next(turn, cancel)) < 0) return;
            long block = choice(j, turn, 0, Act.Any).Block;
            bool producer = j.Leader == (turn % 2 == 1);
            bool altered = false;
            if (!producer) Arm(j, () => altered = true);
            bool done = link.Run(producer, turn, j.Scratch, new(_seed, block), cancel, out var m);
            j.Scratch.Alter = null;
            _env.Charge();
            if (m != null) { j.Tally.Faults++; if (!_quiet) Report(w, j, Exchange, block, m, active, altered); }
            if (!done) return;
            _ctx.Tick();
            if (!producer && m == null) j.Tally.Add(Exchange); // seul le consommateur vérifie
        }
    }

    bool Block(Period w, Job j, Kernel k, long block, int active)
    {
        bool altered = false;
        Arm(j, () => altered = true);
        var m = Compute(k, j.Scratch, new(_seed, block));
        _ctx.Tick(); // travail terminé, visible du parcours carte mère
        j.Scratch.Alter = null;
        if (m == null) { j.Tally.Add(k); return true; }
        j.Tally.Faults++;
        if (!_quiet) Report(w, j, k, block, m, active, altered);
        return false;
    }

    /// Simulation : altère une seule fois le premier résultat admissible de la première cible placée, avant le vrai comparateur.
    void Arm(Job j, Action fired)
    {
        if (!j.Inject) return;
        j.Inject = false;
        j.Scratch.Alter = r => { if (r.Length > 0 && Interlocked.Exchange(ref _fired, 1) == 0) { r[Math.Min(2, r.Length - 1)] ^= 2; fired(); } };
    }

    Mismatch? Compute(Kernel k, Scratch s, BlockKey key)
    {
        Mismatch? m;
        try { m = _env.Execute(k, s, key); }
        // Ces calculs ne lèvent jamais d'exception sur un processeur sain (par exemple un flux zlib illisible).
        catch (Exception e) when (e is not (OutOfMemoryException or InconclusiveException)) { m = new("exception pendant le calcul", "aucune", e.GetType().Name); }
        return m is { Software: true } ? throw new InconclusiveException($"Défaut logiciel du test : {m.Kind} ({k.Id})") : m;
    }

    // ---- Preuves.

    void Report(Period w, Job j, Kernel k, long block, Mismatch m, int active, bool altered = false)
    {
        var (group, logical) = _env.Observed();
        // En préparation, le fil est déjà terminé : c'est son contrôle de fin de phase qui fait foi.
        if (w.Phase == Phase.Prepare) (group, logical) = (j.Target.Core.Group, j.Target.Logical);
        var t = j.Target;
        bool located = j.Partner == null && group == t.Core.Group && logical == t.Logical;
        string place = located ? t.Label : j.Partner != null ? $"Échange entre {t.Label} et {j.Partner.Target.Label}" : "Cœur non identifié";
        string text = (altered ? "Simulation, " : "") + $"{place} : {k.Name}, {m.Kind}" + (m.Place == "" ? "" : $", {m.Place}") + $" : {m.Obtained} au lieu de {m.Expected}";
        lock (_gate)
        {
            int count = _ctx.Errors + 1;
            if (located) _coreFaults[t.Core.Index] = _coreFaults.GetValueOrDefault(t.Core.Index) + 1;
            else { _doubt.Add(t.Core.Index); if (j.Partner != null) _doubt.Add(j.Partner.Target.Core.Index); }
            CpuFault? f = _faults.Count >= 20 ? null : new CpuFault
            {
                Id = count, Origin = altered ? CpuFault.Injection : CpuFault.Divergence, Engine = CpuTest.Engine, Profile = _plan.Name, Session = _session, Seed = _seed,
                Phase = CpuPlan.PhaseName(w.Phase), At = Math.Round(_env.Now, 3), Located = located, Core = located ? t.Core.Index : -1, Where = place,
                Group = t.Core.Group, Logical = t.Logical, SeenGroup = group, SeenLogical = logical, Rank = t.Rank, Threads = active, Partner = j.Partner?.Target.Id ?? "",
                Kernel = k.Id, Name = k.Name, Path = k.Path, Work = k.Work, Block = block,
                Kind = m.Kind, Expected = m.Expected, Obtained = m.Obtained, Place = m.Place, Xor = m.Xor,
            };
            if (f != null) _faults.Add(f);
            _ctx.Error("cpu", text, located ? t.Core.Index : -1, f); // la preuve part avant toute confirmation
        }
        if (located) _ctx.Core(t.Core.Index, "error");
    }

    /// Rejoue les premiers écarts sur la même cible, puis ailleurs. Une réussite ici n'efface jamais l'écart.
    void Confirm(double end)
    {
        var list = _faults.Where(f => f.Located || f.Partner != "").DistinctBy(f => (f.Kernel, f.Block, f.Core)).Take(3).ToList();
        if (list.Count == 0 || _env.Now >= end) return;
        _ctx.Step("Rejeu des calculs en écart");
        _quiet = true;
        try
        {
            for (int i = 0; i < list.Count && !Halt; i++)
            {
                var f = list[i];
                var k = CpuKernels.All.First(x => x.Id == f.Kernel);
                var target = _targets.First(t => t.Core.Group == f.Group && t.Logical == f.Logical);
                var partner = _targets.FirstOrDefault(t => t.Id == f.Partner);
                double share = (end - _env.Now) / (list.Count - i);
                var w = new Period(Phase.Replay, Load.Sweep, 0, "Rejeu");
                string Try(CpuTarget t, CpuTarget? p, double until)
                {
                    var (ok, wrong) = Attempt(w, t, p, k, f.Block, until);
                    return ok + wrong == 0 ? CpuFault.NotTried : wrong > 0 ? $"échec reproduit {wrong} fois sur {ok + wrong}" : $"réussi {ok} fois";
                }
                f.Same = Try(target, partner, _env.Now + share / 2);
                var others = _cores.Where(c => c.Index != target.Core.Index && c.Index != partner?.Core.Index).ToList();
                if (!Halt && partner == null && others.Count > 0)
                {
                    var witness = (others.FirstOrDefault(c => c.Efficiency == target.Core.Efficiency) ?? others[0]).Targets()[0];
                    f.Witness = Try(witness, null, _env.Now + share / 2);
                    if (f.Witness != CpuFault.NotTried) f.WitnessWhere = witness.Label;
                }
                _ctx.Send(new Msg { T = "replay", Core = f.Core, Component = "cpu", Text = $"{f.Where} : même calcul rejoué, {f.Same}" + (f.WitnessWhere == "" ? "" : $" ; sur {f.WitnessWhere}, {f.Witness}"), Fault = f });
            }
        }
        finally { _quiet = false; }
    }

    (long Ok, long Wrong) Attempt(Period w, CpuTarget t, CpuTarget? partner, Kernel k, long block, double until)
    {
        List<Job> jobs = partner == null ? [new Job(t, 0, _scratch[0])] : [.. Pair(t, partner, 0)];
        Team(w, jobs, until, (_, _, _, _) => (k, block));
        return (jobs.Where(j => j.Sure).Sum(j => j.Tally.Blocks), jobs.Sum(j => j.Tally.Faults));
    }

    // ---- Couverture et résumé.

    Tally Covered(Phase p, CpuTarget t) => _cover.GetValueOrDefault((p, t.Id)) ?? new();
    long Of(Phase p, CoreInfo c, Func<Tally, long> what) => c.Targets().Sum(t => what(Covered(p, t)));

    /// Obligations d'un profil. Toute case manquante exclut une validation complète.
    void CheckCoverage()
    {
        void Need<T>(IEnumerable<T> items, Func<T, bool> ok, Func<T, string> name, string what)
        {
            var l = items.Where(i => !ok(i)).Select(name).ToList();
            if (l.Count > 0) _missing.Add($"{what} : {CpuSummary.NotRun} sur {string.Join(", ", l.Take(8))}{(l.Count > 8 ? $" et {l.Count - 8} autres" : "")}");
        }
        string Cpu(CpuTarget t) => t.Label;
        string Core(CoreInfo c) => c.Label;
        if (_ctx.Inject && _fired == 0) _missing.Add("Simulation demandée, mais aucun résultat n'a pu être altéré");
        if (_late) _limits.Add("Un échange entre deux cœurs a dépassé deux secondes : retard, sans corruption constatée");
        if (_lost > 0) _limits.Add($"{_lost} blocs exécutés hors de la cible demandée, non comptés");

        if (_plan.Sustained) { Need(_targets, t => Covered(Phase.Sustained, t).Blocks > 0, Cpu, "Charge soutenue"); return; }
        Need(_targets, t => Covered(Phase.Logical, t).Blocks > 0, Cpu, "Bloc vérifié avec tous les fils ensemble");
        if (_plan.Technical)
        {
            Need(_cores, c => Enum.GetValues<Phase>().Sum(p => Of(p, c, x => x.Blocks)) > 0, Core, "Bloc vérifié");
            return;
        }
        Need(_cores, c => Of(Phase.Solo, c, x => x.Integer) > 0 && Of(Phase.Solo, c, x => x.Float) > 0, Core, "Calcul entier et calcul flottant, un cœur à la fois");
        Need(_cores, c => Of(Phase.Physical, c, x => x.Blocks) > 0, Core, "Bloc vérifié avec un fil par cœur");
        if (_cover.Values.Sum(t => t.Cycles) == 0) _missing.Add($"Cycle complet de charge et de repos : {CpuSummary.NotRun}");
        if (_plan.Tier == 0) { if (!_cores.Any(c => Of(Phase.Return, c, x => x.Blocks) > 0)) _missing.Add($"Retour à un seul cœur : {CpuSummary.NotRun}"); }
        else Need(_cores, c => Of(Phase.Return, c, x => x.Blocks) > 0, Core, "Retour à un seul cœur");
        var ran = _cover.Values.SelectMany(t => t.Kernels.Keys).ToHashSet();
        Need(Enum.GetValues<Family>().Where(f => f != Family.Exchange || _cores.Count > 1), f => ran.Any(k => k.Family == f), CpuKernels.FamilyName, "Famille de calculs");
        if (_plan.Tier > 0) Need(_kernels.Where(k => k.Vector), ran.Contains, k => k.Id, "Chemin vectoriel disponible");
    }

    CpuSummary Summary(string mode)
    {
        bool stopped = _ctx.Stop, simulated = _ctx.Inject, technical = _plan.Technical || mode == "replay";
        long errors = _ctx.Errors;
        bool complete = !stopped && _missing.Count == 0;
        var total = new Tally();
        foreach (var t in _cover.Values) total.Add(t);
        if (technical && mode != "replay") _limits.Add("Essai technique, sans valeur pour l'état de santé du processeur");
        if (_plan.Sustained) _limits.Add("Charge soutenue seulement : ni cœur isolé, ni transitions. Elle compte pour l'alimentation, pas pour le processeur");
        if (_coreFaults.Count == 0 && errors > 0) _limits.Add("Les écarts relevés ne peuvent pas être attribués à un cœur précis");
        static string Grade(long blocks, long faults) => faults > 0 ? CpuSummary.Wrong : blocks > 0 ? CpuSummary.Clean : CpuSummary.NotRun;

        var s = new CpuSummary
        {
            Engine = CpuTest.Engine, Profile = mode == "replay" ? "Rejeu ciblé" : _plan.Name, Mode = mode, Session = _session, Seed = _seed, Planned = _plan.Seconds, Elapsed = Math.Round(_env.Now, 2),
            Complete = complete, Technical = technical, Simulated = simulated, Blocks = total.Blocks, Faults = errors, Omitted = _ctx.Omitted, Cycles = total.Cycles, BufferBytes = _buffers,
            Credit = complete && errors == 0 && !technical && !simulated && mode == "full" ? _plan.Seconds : 0,
            End = errors > 0 ? "écart de calcul relevé" : stopped ? "arrêté avant la fin" : complete ? "plan terminé" : "couverture incomplète",
            Missing = _missing, Limits = _limits,
        };
        using (var p = Process.GetCurrentProcess()) s.PeakBytes = p.PeakWorkingSet64;
        // Après un arrêt, les fenêtres jamais commencées restent dans la durée prévue de leur phase.
        double Left(Phase p, int begun) => mode == "replay" ? 0 : _plan.Windows.Where(w => w.Phase == p).Skip(begun).Sum(w => w.Weight);
        foreach (var g in _phases.GroupBy(p => p.Phase))
            s.Phases.Add(new(CpuPlan.PhaseName(g.Key), Math.Round(g.Sum(p => p.Planned) + Left(g.Key, g.Count()), 1), Math.Round(g.Sum(p => p.Actual), 1), g.Sum(p => p.Blocks), g.Sum(p => p.Faults),
                g.Key == Phase.Prepare && g.Sum(p => p.Faults) == 0 ? CpuSummary.Clean : Grade(g.Sum(p => p.Blocks), g.Sum(p => p.Faults))));
        foreach (var w in _plan.Windows.Select(w => w.Phase).Distinct().Where(p => mode != "replay" && _phases.All(x => x.Phase != p)))
            s.Phases.Add(new(CpuPlan.PhaseName(w), Math.Round(Left(w, 0), 1), 0, 0, 0, CpuSummary.NotRun));
        if (mode != "replay")
        {
            foreach (var f in Enum.GetValues<Family>())
            {
                var ran = total.Kernels.Where(k => k.Key.Family == f).ToList();
                long blocks = ran.Sum(k => k.Value), faults = _faults.Count(x => CpuKernels.All.First(k => k.Id == x.Kernel).Family == f);
                s.Families.Add(new(CpuKernels.FamilyName(f), blocks, string.Join(", ", ran.Select(k => k.Key.Path).Distinct()),
                    f == Family.Exchange && (_cores.Count < 2 || _plan.Sustained) ? CpuSummary.NotApplicable : Grade(blocks, faults)));
            }
            foreach (var c in _cores)
            {
                long solo = Of(Phase.Solo, c, t => t.Blocks), back = Of(Phase.Return, c, t => t.Blocks);
                long together = new[] { Phase.Physical, Phase.Logical, Phase.Mixed, Phase.Transitions, Phase.Sustained }.Sum(p => Of(p, c, t => t.Blocks)), faults = _coreFaults.GetValueOrDefault(c.Index);
                s.Cores.Add(new(c.Index, c.Label, solo, together, back, faults, faults > 0 ? CpuSummary.Wrong : State(c.Index) == "ok" ? CpuSummary.Clean : CpuSummary.NotRun));
            }
        }
        return s;
    }
}
