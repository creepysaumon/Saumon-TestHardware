// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using Saumon.Core;

namespace Saumon.Workers;

/// Horloge monotone du moteur. Remplaçable par une horloge virtuelle : une heure de test simulée dure quelques secondes.
public abstract class GpuClock
{
    public abstract double Now { get; }
    /// Attente interruptible par l'arrêt.
    public abstract void Wait(double until);
    /// Instant de la demande d'arrêt, sur la même horloge.
    public abstract double? StopRequested { get; }
}

public sealed class WorkerClock(WorkerContext ctx) : GpuClock
{
    public override double Now => ctx.Elapsed;
    public override void Wait(double until) => ctx.Wait(until);
    public override double? StopRequested => ctx.StopRequested;
}

public sealed record GpuOptions
{
    public long TransferBytes { get; init; } = 64L << 20;
    public long WitnessBytes { get; init; } = 64L << 20;
    public long ChunkBytes { get; init; } = 512L << 20;
    /// Plafond demandé (maxmb=) : essai technique.
    public long MaxBytes { get; init; } = long.MaxValue;
    public HashSet<string> Inject { get; init; } = [];
    public ulong Seed { get; init; } = 42;
    public string Session { get; init; } = "";
    /// Mémoire vive disponible, pour borner une carte à mémoire partagée.
    public long AvailableRam { get; init; } = long.MaxValue;
    public string Engine { get; init; } = "";
}

/// Demande de rejeu, validée par GpuTest avant d'arriver ici.
public sealed record GpuReplay(string Kind, int Pattern, int Pass, ulong Seed, long Offset, long Size, bool Inverted, string Kernel, long Block, string Driver);

/// Déroule le plan d'une carte et rend un bilan unique. Toute comparaison se fait contre une valeur calculée hors de la carte.
public sealed class GpuEngine
{
    public static readonly string[] InjectFamilies = ["memory", "transfer", "int", "fp32", "gold", "burn"];

    readonly WorkerContext _ctx;
    readonly GpuClock _clock;
    readonly IGpuDevice _dev;
    readonly GpuPlan _plan;
    readonly GpuOptions _o;
    readonly GpuReference _ref;
    readonly GpuSummary _s = new();
    readonly List<IGpuBuffer> _session = [];
    readonly List<string> _missing = [], _limits = [];
    readonly Dictionary<string, long> _family = [];
    readonly HashSet<string> _wrongFamily = [], _contract = [];
    readonly HashSet<string> _executed = [], _detected = [];
    readonly Dictionary<string, int> _patternDone = [];
    readonly HashSet<int> _bitPositions = [];
    readonly Dictionary<(uint, uint), uint[]> _workCache = [];
    readonly Dictionary<(uint, int, uint), ulong[]> _intCache = []; // un rejeu reprend la même graine : la référence n'est calculée qu'une fois
    long _cpuDisagree; // références du processeur contestées : ses deux premiers calculs diffèrent (une seule fois par référence)

    long _faults, _bits, _phaseWork, _phaseFaults;
    int _ids;
    GpuPhase _phase;
    double _phaseStart, _loadStart, _lastTick, _maxGap;
    /// Au-delà, une opération a bloqué la carte : le temps écoulé ne correspond à aucun travail vérifié.
    public const double MaxGap = 5;
    bool _halted;
    string _end = "";
    ulong _rng;
    uint _iters = 64;
    long _items = 1 << 16, _slice = 1 << 20;
    uint _roundSeed;
    uint[]? _roundRef;
    long _shots, _rounds;
    int _ladders, _copies, _checkpoints, _cycles, _mixedBlocks, _rereads, _finalSets, _knownSets;
    bool _witnessFinal, _calibrated;
    IGpuBuffer? _witness, _mixDst, _gold, _goldRef;
    Pattern _wp;
    long _wWords;
    const long Guard = 512;

    public GpuEngine(WorkerContext ctx, GpuClock clock, IGpuDevice dev, GpuPlan plan, GpuOptions options, GpuReference? reference = null)
    {
        _ctx = ctx; _clock = clock; _dev = dev; _plan = plan; _o = options; _ref = reference ?? new GpuReference();
        _rng = options.Seed * 0x9E3779B97F4A7C15 | 1;
    }

    double Now => _clock.Now;
    bool Halted => _halted || _ctx.Stop;
    string Exchange => _dev.Info.Shared == true ? "échanges hôte ↔ GPU" : "aller-retour hôte → GPU → hôte";
    uint NextSeed() { _rng ^= _rng << 13; _rng ^= _rng >> 7; _rng ^= _rng << 17; return (uint)(_rng >> 16); }
    void Step(string t) { _s.LastStep = $"{GpuPlan.PhaseName(_phase)} : {t}"; _ctx.Step($"{_dev.Info.Title} · {_s.LastStep}"); }
    void Tick(long work = 1)
    {
        _phaseWork += work;
        _ctx.Tick();
        double gap = Now - _lastTick;
        if (gap > _maxGap) _maxGap = gap;
        _lastTick = Now;
    }
    void Count(string family, long n = 1) => _family[family] = _family.GetValueOrDefault(family) + n;
    bool Inject(string family) => _o.Inject.Contains(family) && !_executed.Contains(family);

    // ---------------------------------------------------------------- Déroulement

    public GpuSummary Run()
    {
        _loadStart = Now;
        var bad = _ref.SelfCheck();
        if (bad.Count > 0)
        {
            _end = GpuSummary.BadReference;
            _missing.Add($"La référence calculée par le processeur ne retrouve pas les valeurs connues ({string.Join(", ", bad.Take(3))}). La carte n'est pas mise en cause.");
            return Summarize();
        }
        var results = new List<GpuPhaseResult>();
        try
        {
            foreach (var w in _plan.Windows)
            {
                if (Halted) { results.Add(new(GpuPlan.PhaseName(w.Phase), w.Seconds, 0, 0, 0, GpuSummary.NotRun)); continue; }
                Begin(w.Phase);
                double until = Now + w.Seconds;
                string why = "";
                bool met;
                try
                {
                    met = w.Phase switch
                    {
                        GpuPhase.Calibrate => Calibrate(until), GpuPhase.Transfers => Transfers(until), GpuPhase.Memory => Memory(until),
                        GpuPhase.Compute => Compute(until), GpuPhase.Mixed => Mixed(until), GpuPhase.Pulses => Pulses(until), GpuPhase.Link => Link(until), _ => Final(until),
                    };
                }
                catch (GpuApiException e)
                {
                    _halted = true;
                    _s.ApiErrors++;
                    _end = e.Lost ? GpuSummary.Lost : e.Resource ? GpuSummary.Resource : GpuSummary.Api;
                    why = e.Message + (e.Lost ? " : la carte ou son pilote a cessé de répondre (réinitialisation possible). Ce n'est pas un écart de calcul" : "");
                    _missing.Add($"{GpuPlan.PhaseName(w.Phase)} : {why}");
                    met = false;
                }
                results.Add(End(w, met, why));
            }
        }
        finally { Release(); }
        _s.Phases = results;
        return Summarize();
    }

    void Begin(GpuPhase p) { _phase = p; _phaseStart = Now; _lastTick = Now; _phaseWork = 0; _phaseFaults = 0; }

    GpuPhaseResult End(GpuWindow w, bool met, string why)
    {
        double actual = Now - _phaseStart;
        bool stopped = _ctx.Stop;
        bool badRef = !met && why == "" && !stopped && _end == GpuSummary.BadReference; // la raison est déjà dans les manques
        if (badRef) why = "référence du processeur sans majorité, suite non jugée";
        bool longEnough = actual >= w.Seconds - Math.Max(0.5, w.Seconds * 0.02);
        string state = _phaseFaults > 0 ? GpuSummary.Wrong : met && longEnough && !stopped && why == "" ? GpuSummary.Clean : GpuSummary.Partial;
        string detail = why != "" ? why : stopped ? "arrêt demandé" : !met ? "exigences minimales non atteintes" : !longEnough ? "durée prévue non atteinte" : "";
        if (state == GpuSummary.Wrong && (!met || stopped)) detail = "écart relevé ; " + (stopped ? "arrêt demandé" : badRef ? why : "exigences minimales non atteintes");
        if (!met && !stopped && why == "") _missing.Add($"{GpuPlan.PhaseName(w.Phase)} : exigences minimales non atteintes ({Shortfall(w.Phase)})");
        return new(GpuPlan.PhaseName(w.Phase), w.Seconds, actual, _phaseWork, _phaseFaults, state, detail) { };
    }

    string Shortfall(GpuPhase p) => p switch
    {
        GpuPhase.Calibrate => $"{_knownSets} série(s) de contrôles connus, calibrage {(_calibrated ? "fait" : "non fait")}",
        GpuPhase.Transfers => $"{_ladders} parcours de tailles sur {_plan.Ladders}, {_copies} copie(s) entre tampons",
        GpuPhase.Memory => $"{_s.Memory.Passes} passe(s) complète(s) sur {_plan.MemoryPasses}, {Gio(_s.Memory.DistinctBytes)} relus et comparés",
        GpuPhase.Compute => $"{_checkpoints} point(s) de contrôle sur {_plan.Checkpoints}, {_rounds} référence(s), {_shots} lot(s)",
        GpuPhase.Mixed => $"{_mixedBlocks} bloc(s) mixte(s) vérifié(s), {_rereads} relecture(s) différée(s)",
        GpuPhase.Pulses => $"{_cycles} cycle(s) charge, repos et reprise sur {_plan.Cycles}",
        GpuPhase.Link => $"{_ladders} parcours de tailles, {_copies} copie(s) entre tampons, {_checkpoints} point(s) de contrôle du calcul",
        _ => $"{_finalSets} série(s) finale(s), témoin {(_witnessFinal ? "relu" : "non relu")}",
    };

    // ---------------------------------------------------------------- Preuves

    double Rel => Now - _loadStart;

    GpuFault Fault(string kind, string kernel, ulong seed) => new()
    {
        Id = ++_ids, Kind = kind, Target = _dev.Info.Id, TargetName = _dev.Info.Name, Driver = _dev.Info.Driver, Session = _o.Session,
        Phase = GpuPlan.PhaseName(_phase), At = Rel, Kernel = kernel, Options = _dev.Options + ", FP_CONTRACT OFF", Seed = seed,
    };

    void Report(GpuFault f, long batchBits, string text)
    {
        _faults += f.Count;
        _bits += batchBits;
        _phaseFaults += f.Count;
        if (f.Origin == CpuFault.Injection) text = "Simulation, " + char.ToLowerInvariant(text[0]) + text[1..];
        _ctx.Error(_dev.Info.Key, $"{_dev.Info.Title} : {text}", gpu: f);
    }

    static string H64(ulong v) => $"0x{v:X16}";
    static string H32(uint v) => $"0x{v:X8}";
    static string Gio(long b) => b >= 1L << 30 ? $"{b / (double)(1L << 30):0.0} Gio" : $"{b >> 20} Mio";
    string DriverTag => GpuDevice.Digest("", _dev.Info.Driver)[..8];
    string[] ReplayArgs(params string[] what) => ["--worker", "gpu", "mode=replay", $"device={_dev.Info.Id}", .. what, $"driver={DriverTag}", "seconds=20"];

    // ---------------------------------------------------------------- Tampons

    IGpuBuffer Need(long bytes, string what)
    {
        var b = _dev.Alloc(bytes, out int code) ?? throw new GpuApiException($"L'allocation de {what}", code);
        _session.Add(b);
        return b;
    }

    void Release()
    {
        foreach (var b in _session) b.Dispose();
        _session.Clear();
    }

    T[] Get<T>(IGpuBuffer b, long count, long offset = 0) where T : unmanaged
    {
        var a = new T[count];
        _dev.Read(b, offset, MemoryMarshal.AsBytes(a.AsSpan()));
        return a;
    }
    void Put<T>(IGpuBuffer b, T[] a, long offset = 0) where T : unmanaged => _dev.Write(b, offset, MemoryMarshal.AsBytes(a.AsSpan()));

    // ---------------------------------------------------------------- Contrôles connus

    IGpuBuffer[]? _k;

    /// Entiers, FP32 scalaire et vectoriel, matrices, FP64 si présent. Niveau 0 rapide, 1 normal, 2 avec les vecteurs fixes.
    bool Known(int level, uint seed)
    {
        _k ??= [Need(4096 * 16, "un tampon de contrôle"), Need(4096 * 4, "un tampon de contrôle"), Need(4096 * 4, "un tampon de contrôle"), Need(4096 * 4, "un tampon de contrôle"),
            Need(4096 * 4, "un tampon de contrôle"), Need(4096 * 4, "un tampon de contrôle"), Need(4096 * 8, "un tampon de contrôle"), Need(4096 * 8, "un tampon de contrôle"),
            Need(4096 * 8, "un tampon de contrôle"), Need(4096 * 8, "un tampon de contrôle"), Need(160 * 160 * 4, "un tampon de contrôle"), Need(160 * 160 * 4, "un tampon de contrôle"),
            Need(160 * 160 * 4, "un tampon de contrôle")];
        int items = level == 0 ? 1024 : 4096;
        uint intSeed = level == 2 ? GpuVectors.IntSeed : seed, rounds = level == 2 ? GpuVectors.IntRounds : level == 0 ? 64u : 256u;
        CheckInt(intSeed, items, rounds);
        if (Halted) return false;
        CheckFloat(seed, level == 0 ? 64 : 4096);
        if (Halted) return false;
        int[] sizes = [67, 100, 129, 45, 16, 150];
        int n = level == 2 ? GpuVectors.MatrixN : sizes[(int)(seed % (uint)sizes.Length)];
        CheckMatrix(n, level == 2 ? GpuVectors.MatrixSeed : seed);
        if (_dev.Fp64 && !Halted) CheckDouble(seed, level == 0 ? 64 : 2048);
        _knownSets++;
        return !Halted;
    }

    void CheckInt(uint seed, int items, uint rounds)
    {
        var o = _k![0];
        _dev.Int(o, seed, items, rounds);
        bool inject = Inject("int");
        if (inject)
        {
            var w = Get<ulong>(o, 1, 16 * 7);
            Put(o, [w[0] ^ 1UL << 40], 16 * 7);
            _executed.Add("int");
        }
        var got = Get<ulong>(o, 2L * items);
        Tick();
        long wrong = 0, bits = 0;
        int first = -1;
        var want = IntRef(seed, items, rounds);
        if (want == null || Halted) return; // arrêt, ou référence sans majorité : rien n'est comparé
        for (int i = 0; i < items; i++)
        {
            int b = BitOperations.PopCount(got[2 * i] ^ want[2 * i]) + BitOperations.PopCount(got[2 * i + 1] ^ want[2 * i + 1]);
            if (b == 0) continue;
            wrong++; bits += b;
            if (first < 0) first = i;
        }
        Count("Entiers (int-v1)");
        if (wrong == 0) return;
        _wrongFamily.Add("Entiers (int-v1)");
        // Preuve tirée de la paire comparée (référence want, lecture got), sans recalcul : un processeur instable pourrait rendre une troisième valeur
        // et faire paraître un XOR nul ou désigner le mauvais mot. Mot montré : l'accumulateur s'il diffère, sinon le mot mixte ; si les deux diffèrent,
        // l'accumulateur, et le texte le signale. Les compteurs (wrong, bits) portent sur tout le lot.
        ulong ea = want[2 * first], em = want[2 * first + 1], ga = got[2 * first], gm = got[2 * first + 1];
        bool accBad = ga != ea, mixBad = gm != em;
        ulong e = accBad ? ea : em, g = accBad ? ga : gm;
        var f = Fault("calcul", "int-v1 (intk)", seed);
        f.Block = first; f.Global = items; f.Expected = H64(e); f.Obtained = H64(g); f.Xor = H64(e ^ g); f.Bits = BitOperations.PopCount(e ^ g); f.Count = wrong;
        f.Replay = ReplayArgs("replay=compute", "kernel=int-v1", $"seed={seed}", $"block={rounds}");
        if (inject && first == 7 && wrong == 1) { f.Origin = CpuFault.Injection; _detected.Add("int"); }
        Report(f, bits, $"{wrong} résultat(s) entier(s) faux sur {items}, élément {first} ({(accBad ? "accumulateur 64 bits" + (mixBad ? " ; le mot mixte diffère aussi" : "") : "retenues et mot mixte")})");
    }

    /// Référence des entiers, calculée deux fois. Null : arrêt pendant un arbitrage, ou référence sans majorité ; rien n'est alors mis en cache.
    internal ulong[]? IntRef(uint seed, int items, uint rounds)
    {
        if (_intCache.TryGetValue((seed, items, rounds), out var r)) return r;
        r = new ulong[2 * items];
        for (int i = 0; i < items; i++) (r[2 * i], r[2 * i + 1]) = _ref.Int(seed, (uint)i, rounds);
        for (int i = items - 1; i >= 0; i--) // deuxième calcul, en ordre inverse
        {
            var (acc, mix) = _ref.Int(seed, (uint)i, rounds);
            if (acc == r[2 * i] && mix == r[2 * i + 1]) continue; // chemin rapide : les deux calculs concordent, rien de plus
            if (!SettleInt(r, i, new UInt128(acc, mix), seed, rounds)) return null;
        }
        if (_intCache.Count > 16) _intCache.Clear();
        return _intCache[(seed, items, rounds)] = r;
    }

    /// Les deux mots d'un élément forment une seule valeur de 128 bits : un vote séparé par moitié pourrait composer une paire jamais produite.
    bool SettleInt(ulong[] r, int i, UInt128 second, uint seed, uint rounds)
    {
        var v = new UInt128(r[2 * i], r[2 * i + 1]);
        if (!Settle(ref v, second, () => { var (a, m) = _ref.Int(seed, (uint)i, rounds); return new UInt128(a, m); }, $"entiers, élément {i}")) return false;
        (r[2 * i], r[2 * i + 1]) = ((ulong)(v >> 64), (ulong)v);
        return true;
    }

    const int CpuNotes = 5; // désaccords résolus détaillés un par un ; au-delà, un total
    int _cpuSettled;

    /// Deux calculs du processeur diffèrent : arbitrage commun (CpuVote), un seul désaccord compté pour cette référence.
    /// Majorité : la valeur est gardée et un avertissement le dit. Arrêt demandé : rien n'est conclu. Majorité impossible : la référence est inutilisable,
    /// les comparaisons qui en dépendent s'arrêtent et le test est non concluant, sans mettre la carte en cause.
    bool Settle<T>(ref T value, T second, Func<T> again, string what) where T : unmanaged, IEquatable<T>
    {
        var o = CpuVote.Decide(value, second, again, () => Halted);
        if (o.Decision == CpuVote.Decision.Agreed) return true;
        _cpuDisagree++;
        switch (o.Decision)
        {
            case CpuVote.Decision.Majority:
                value = o.Value;
                if (++_cpuSettled <= CpuNotes)
                    _limits.Add($"La référence CPU a varié ({what}). Une même valeur a été obtenue {o.Score} fois en {o.Evaluations} calculs. Le test se poursuit avec cette valeur. " +
                        "La carte n'est pas en cause pour ce calcul. Une instabilité du processeur ou de la mémoire vive est possible, sans être démontrée : le test du processeur peut la confirmer ou l'écarter");
                return true;
            case CpuVote.Decision.Stopped:
                _limits.Add($"La référence CPU a varié ({what}) : l'arrêt demandé a interrompu l'arbitrage après {o.Evaluations} calculs. Rien n'est conclu pour ce calcul");
                return false;
            default:
                _end = GpuSummary.BadReference;
                _halted = true;
                _missing.Add($"La référence CPU a varié sans majorité possible ({what}) : la même valeur a été obtenue {o.Score} fois au mieux en {o.Evaluations} calculs, il en faut {CpuVote.Needed} sur {CpuVote.Max}. " +
                    "Les comparaisons qui en dépendent sont arrêtées et la suite du test n'est pas jugée. La carte n'est pas mise en cause. Une instabilité du processeur ou de la mémoire vive est possible, sans être démontrée.");
                return false;
        }
    }

    uint[] FloatInputs(uint seed, int count, bool denormals)
    {
        var v = new uint[3 * count];
        int i = 0;
        void Add(uint x, uint y, uint z) { if (i < count) { v[i] = x; v[count + i] = y; v[2 * count + i] = z; i++; } }
        foreach (var t in GpuVectors.Fp32) Add(t.X, t.Y, t.Z);
        // Cas exacts : zéros signés, infinis, NaN, plus grand nombre fini.
        Add(0x80000000, 0x3F800000, 0x00000000); Add(0x00000000, 0x80000000, 0x80000000); Add(0x7F800000, 0x3F800000, 0xFF800000);
        Add(0x7FC00000, 0x3F800000, 0x3F800000); Add(0x7F800000, 0x00000000, 0x3F800000); Add(0x7F7FFFFF, 0x3F800001, 0x00000000);
        if (denormals) { Add(0x00000001, 0x3F800000, 0x00000000); Add(0x00800000, 0x3F000000, 0x00000000); }
        ulong x = seed * 0x9E3779B97F4A7C15UL | 1;
        uint R(int lo, int hi) { x ^= x << 13; x ^= x >> 7; x ^= x << 17; uint e = (uint)(127 + lo + (int)(x % (ulong)(hi - lo + 1))); return (uint)(x >> 32) & 0x807FFFFF | e << 23; }
        while (i < count) Add(R(-30, 30), R(-30, 30), R(-60, 60));
        return v;
    }

    static bool Subnormal(uint b) => (b & 0x7F800000) == 0 && (b & 0x007FFFFF) != 0;
    static bool SameFloat(uint a, uint b) => a == b || (a & 0x7FFFFFFF) > 0x7F800000 && (b & 0x7FFFFFFF) > 0x7F800000; // tout NaN vaut un NaN : la charge utile n'est pas normalisée

    void CheckFloat(uint seed, int count)
    {
        bool den = _dev.Info.Denormals;
        var v = FloatInputs(seed, count, den);
        IGpuBuffer x = _k![1], y = _k[2], z = _k[3], o = _k[4], p = _k[5];
        Put(x, v[..count]); Put(y, v[count..(2 * count)]); Put(z, v[(2 * count)..]);
        bool inject = Inject("fp32");
        (string Family, string Kernel, Func<int, uint> Want, Func<uint[]> Run)[] paths =
        [
            ("FP32 scalaire (fma)", "ffma", i => _ref.Fma(v[i], v[count + i], v[2 * count + i]), () =>
            {
                _dev.Fp("ffma", [x, y, z, o], count);
                if (inject) { var w = Get<uint>(o, 1, 12); Put(o, [w[0] ^ 1u], 12); _executed.Add("fp32"); }
                return Get<uint>(o, count);
            }),
            ("FP32 vectoriel (fma sur float4)", "ffma4", i => _ref.Fma(v[i], v[count + i], v[2 * count + i]), () => { _dev.Fp("ffma4", [x, y, z, o], count); return Get<uint>(o, count); }),
            ("FP32 produit puis somme, chemin séparé", "fmul+fadd", i => _ref.Add(_ref.Mul(v[i], v[count + i]), v[2 * count + i]), () =>
            {
                _dev.Fp("fmul", [x, y, p], count);
                _dev.Fp("fadd", [p, z, o], count);
                return Get<uint>(o, count);
            }),
        ];
        uint Fused(int i) => _ref.Fma(v[i], v[count + i], v[2 * count + i]);
        uint Separate(int i) => _ref.Add(_ref.Mul(v[i], v[count + i]), v[2 * count + i]);
        foreach (var (family, kernel, want, run) in paths)
        {
            var got = run();
            Tick();
            long wrong = 0, bits = 0;
            int first = -1;
            bool other = true; // chaque différence vaut le résultat de l'autre chemin (fusionné ou séparé)
            for (int i = 0; i < count; i++)
            {
                uint e = want(i);
                if (!den && (Subnormal(e) || Subnormal(v[i]) || Subnormal(v[count + i]) || Subnormal(v[2 * count + i]) || kernel != "ffma" && kernel != "ffma4" && Subnormal(_ref.Mul(v[i], v[count + i])))) continue;
                if (SameFloat(got[i], e)) continue;
                wrong++; bits += BitOperations.PopCount(got[i] ^ e);
                if (first < 0) first = i;
                other &= SameFloat(got[i], kernel == "fmul+fadd" ? Fused(i) : Separate(i));
            }
            Count(family);
            if (wrong == 0) continue;
            uint exp = want(first), obt = got[first];
            // Contrat numérique d'abord : si le cas témoin et toutes les autres différences valent le résultat de l'autre chemin,
            // le pilote a fusionné (ou séparé) les opérations malgré la consigne. Ce n'est pas attribué au matériel.
            if (first == 0 && other)
            {
                _contract.Add(family);
                if (kernel != "fmul+fadd" && !_ref.Unfused)
                {
                    // La charge work-v2 utilise aussi fma : sa référence suit le pilote, sinon chaque lot paraîtrait faux sans que la carte y soit pour rien.
                    _ref.Unfused = true;
                    _workCache.Clear();
                    _limits.Add("Charge soutenue : référence du processeur recalculée sans fusion, comme le pilote");
                }
                _limits.Add($"{family} : le pilote ne respecte pas le contrat numérique demandé ({(kernel == "fmul+fadd" ? "produit et somme fusionnés malgré FP_CONTRACT OFF" : "fma non fusionnée")}). Ce n'est pas attribué au matériel");
                continue;
            }
            _wrongFamily.Add(family);
            var f = Fault("calcul", $"fp32-v1 ({kernel})", seed);
            f.Block = first; f.Global = kernel == "ffma4" ? count / 4 : count; f.Expected = H32(exp); f.Obtained = H32(obt); f.Xor = H32(exp ^ obt); f.Bits = BitOperations.PopCount(exp ^ obt); f.Count = wrong;
            f.Replay = ReplayArgs("replay=compute", "kernel=fp32-v1", $"seed={seed}", $"block={count}");
            if (inject && kernel == "ffma" && first == 3 && wrong == 1) { f.Origin = CpuFault.Injection; _detected.Add("fp32"); }
            Report(f, bits, $"{wrong} résultat(s) FP32 faux sur {count} ({family}), cas {first} : x={H32(v[first])} y={H32(v[count + first])} z={H32(v[2 * count + first])}");
        }
    }

    void CheckMatrix(int n, ulong seed)
    {
        var a = new float[n * n];
        var b = new float[n * n];
        for (int i = 0; i < n * n; i++) { a[i] = GpuReference.Entry(seed, (ulong)i); b[i] = GpuReference.Entry(seed + 1, (ulong)i); }
        Put(_k![10], a); Put(_k[11], b);
        _dev.Matrix(_k[10], _k[11], _k[12], n);
        var c = Get<uint>(_k[12], (long)n * n);
        Tick();
        var want = _ref.Matrix(n, seed);
        long wrong = 0, bits = 0;
        int first = -1;
        for (int i = 0; i < n * n; i++)
        {
            uint e = GpuReference.Bits(want[i]);
            if (c[i] == e) continue;
            wrong++; bits += BitOperations.PopCount(c[i] ^ e);
            if (first < 0) first = i;
        }
        Count("Matrices tuilées (mémoire locale, barrières)");
        if (wrong == 0) return;
        _wrongFamily.Add("Matrices tuilées (mémoire locale, barrières)");
        uint ex = GpuReference.Bits(want[first]);
        var f = Fault("calcul", "matrix-v1 (matmul)", seed);
        f.Block = first; f.Global = (n + _dev.Tile - 1) / _dev.Tile * _dev.Tile; f.Local = _dev.Tile; f.Size = n;
        f.Expected = $"{want[first]} ({H32(ex)})"; f.Obtained = $"{GpuReference.F(c[first])} ({H32(c[first])})"; f.Xor = H32(ex ^ c[first]); f.Bits = BitOperations.PopCount(ex ^ c[first]); f.Count = wrong;
        f.Replay = ReplayArgs("replay=compute", "kernel=matrix-v1", $"seed={seed}", $"block={n}");
        Report(f, bits, $"{wrong} case(s) de matrice fausse(s) sur {n * n} (n = {n}), ligne {first / n}, colonne {first % n}");
    }

    void CheckDouble(uint seed, int count)
    {
        ulong x = seed * 0xD1B54A32D192ED03UL | 1;
        ulong R(int lo, int hi) { x ^= x << 13; x ^= x >> 7; x ^= x << 17; ulong e = (ulong)(1023 + lo + (int)(x % (ulong)(hi - lo + 1))); return x & 0x800FFFFFFFFFFFFF | e << 52; }
        var a = new ulong[count]; var b = new ulong[count]; var c = new ulong[count];
        for (int i = 0; i < count; i++) { a[i] = R(-60, 60); b[i] = R(-60, 60); c[i] = R(-120, 120); }
        IGpuBuffer pa = _k![6], pb = _k[7], pc = _k[8], po = _k[9];
        Put(pa, a); Put(pb, b); Put(pc, c);
        _dev.Fp("dfma", [pa, pb, pc, po], count);
        var fused = Get<ulong>(po, count);
        _dev.Fp("dmul", [pa, pb, po], count);
        _dev.Fp("dadd", [po, pc, pa], count);
        var sep = Get<ulong>(pa, count);
        Tick();
        long wrong = 0, bits = 0;
        int first = -1;
        for (int i = 0; i < count; i++)
        {
            ulong ef = _ref.Fma64(a[i], b[i], c[i]), es = _ref.Add64(_ref.Mul64(a[i], b[i]), c[i]);
            int d = BitOperations.PopCount(fused[i] ^ ef) + BitOperations.PopCount(sep[i] ^ es);
            if (d == 0) continue;
            wrong++; bits += d;
            if (first < 0) first = i;
        }
        Count("FP64 (fma, produit puis somme)");
        if (wrong == 0) return;
        _wrongFamily.Add("FP64 (fma, produit puis somme)");
        ulong want = _ref.Fma64(a[first], b[first], c[first]), got = fused[first];
        if (got == want) { want = _ref.Add64(_ref.Mul64(a[first], b[first]), c[first]); got = sep[first]; }
        var f = Fault("calcul", "fp64-v1 (dfma, dmul+dadd)", seed);
        f.Block = first; f.Global = count; f.Expected = H64(want); f.Obtained = H64(got); f.Xor = H64(want ^ got); f.Bits = BitOperations.PopCount(want ^ got); f.Count = wrong;
        Report(f, bits, $"{wrong} résultat(s) FP64 faux sur {count}, cas {first}");
    }

    // ---------------------------------------------------------------- Charge soutenue

    /// Référence de la charge soutenue, calculée deux fois avec une autre répartition des voies entre les fils. Un processeur instable peut se tromper :
    /// une seule valeur fausse ferait accuser la carte sur toute une manche. Désaccord sur une voie : arbitrage de cette voie, compté comme un signe contre le processeur.
    /// Null : arrêt pendant un arbitrage, ou voie sans majorité ; rien n'est alors mis en cache.
    internal uint[]? WorkRef(uint iters, uint seed)
    {
        if (_workCache.TryGetValue((iters, seed), out var r)) return r;
        r = new uint[1024];
        var again = new uint[1024];
        var po = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };
        Parallel.For(0, 1024, po, l => r[l] = _ref.Work((uint)l, iters, seed));
        Parallel.For(0, 1024, po, i => { int l = (i + 517) & 1023; again[l] = _ref.Work((uint)l, iters, seed); });
        for (int l = 0; l < 1024; l++)
            if (r[l] != again[l] && !SettleWork(r, l, again[l], iters, seed)) return null;
        if (_workCache.Count > 64) _workCache.Clear();
        _workCache[(iters, seed)] = r;
        return r;
    }

    bool SettleWork(uint[] r, int l, uint second, uint iters, uint seed) => Settle(ref r[l], second, () => _ref.Work((uint)l, iters, seed), $"charge soutenue, voie {l}");

    /// Nouvelle graine : cinq exécutions sur la carte, comparées une à une à la référence du processeur. La charge compare ensuite à cette référence.
    void Round(uint seed)
    {
        _gold ??= Need(5 * 1024 * 4, "la référence de calcul");
        _goldRef ??= Need(1024 * 4, "la référence de calcul");
        var cpu = WorkRef(_iters, seed);
        if (cpu == null || Halted) return; // arrêt, ou référence sans majorité : rien n'est comparé
        _dev.Gold(_gold, _iters, seed);
        bool inject = Inject("gold");
        if (inject)
        {
            for (int b = 0; b < 5; b++) Put(_gold, [cpu[9] ^ 0x100u], 4L * (b * 1024 + 9));
            _executed.Add("gold");
        }
        var g = Get<uint>(_gold, 5 * 1024);
        Tick();
        Count("Charge soutenue (work-v2, référence processeur)");
        for (int l = 0; l < 1024; l++)
        {
            int wrong = 0;
            for (int b = 0; b < 5; b++) if (g[b * 1024 + l] != cpu[l]) wrong++;
            if (wrong == 0) continue;
            var votes = Enumerable.Range(0, 5).Select(b => g[b * 1024 + l]).GroupBy(v => v).OrderByDescending(x => x.Count()).ToList();
            string agree = votes[0].Count() == 5 ? "les 5 exécutions concordent sur une valeur fausse"
                : votes[0].Count() >= 3 ? $"{votes[0].Count()} exécutions sur 5 concordent" + (votes[0].Key == cpu[l] ? " sur la bonne valeur" : " sur une valeur fausse")
                : $"aucune majorité stricte ({string.Join("/", votes.Select(v => v.Count()))})";
            uint shown = votes.First(v => v.Key != cpu[l]).Key;
            var f = Fault("calcul", "work-v2 (gold)", seed);
            f.Block = l; f.Global = 5 * 1024; f.Expected = H32(cpu[l]); f.Obtained = H32(shown); f.Xor = H32(cpu[l] ^ shown); f.Bits = BitOperations.PopCount(cpu[l] ^ shown); f.Count = wrong;
            f.Replay = ReplayArgs("replay=compute", "kernel=work-v2", $"seed={seed}", $"block={_iters}");
            if (inject && l == 9 && shown == (cpu[9] ^ 0x100u)) { f.Origin = CpuFault.Injection; _detected.Add("gold"); }
            long bits = Enumerable.Range(0, 5).Sum(b => (long)BitOperations.PopCount(g[b * 1024 + l] ^ cpu[l]));
            Report(f, bits, $"référence de calcul fausse sur la voie {l} : {agree}, alors que le processeur trouve {H32(cpu[l])}");
        }
        Put(_goldRef, cpu);
        _roundSeed = seed; _roundRef = cpu;
        _rounds++;
    }

    void Shot(uint bad = 0)
    {
        if (Halted || _roundRef == null) return; // arrêt, ou référence de la manche inutilisable : rien à comparer
        uint pick = (uint)(_shots % Math.Max(1, _items / 1024));
        bool inject = bad != 0;
        if (inject) _executed.Add("burn");
        var r = _dev.Burn(_goldRef!, _iters, _roundSeed, _items, pick, bad);
        _shots++;
        Tick();
        var cpu = _roundRef!;
        long sampleWrong = 0;
        for (int l = 0; l < 1024; l++) if (r.Sample[l] != cpu[l]) sampleWrong++;
        if (r.Count > 0)
        {
            var ex = r.Examples.OrderBy(e => e.Item).ToArray();
            long count = r.Count;
            if (inject && ex.Any(e => e.Item == 5000))
            {
                var j = ex.First(e => e.Item == 5000);
                var fi = Fault("calcul", "work-v2 (burn)", _roundSeed);
                fi.Origin = CpuFault.Injection; fi.Block = j.Item; fi.Global = _items; fi.Expected = H32(j.Want); fi.Obtained = H32(j.Got); fi.Xor = H32(j.Want ^ j.Got); fi.Bits = BitOperations.PopCount(j.Want ^ j.Got);
                _detected.Add("burn");
                Report(fi, fi.Bits, $"résultat de calcul faux, élément {j.Item}");
                count--;
                ex = ex.Where(e => e.Item != 5000).ToArray();
            }
            if (count > 0)
            {
                var f = Fault("calcul", "work-v2 (burn)", _roundSeed);
                f.Global = _items; f.Count = count;
                if (ex.Length > 0) { var e = ex[0]; f.Block = e.Item; f.Expected = H32(e.Want); f.Obtained = H32(e.Got); f.Xor = H32(e.Want ^ e.Got); f.Bits = BitOperations.PopCount(e.Want ^ e.Got); }
                f.Replay = ReplayArgs("replay=compute", "kernel=work-v2", $"seed={_roundSeed}", $"block={_iters}");
                Report(f, Math.Max(1, r.Bits - (inject ? 1 : 0)), $"{count} résultat(s) de calcul faux sur {_items:N0} pendant la charge" + (ex.Length > 0 ? $", premier exemple conservé : élément {ex[0].Item}" : ""));
            }
            _wrongFamily.Add("Charge soutenue (work-v2, référence processeur)");
        }
        else if (sampleWrong > 0)
        {
            // Le noyau n'a rien compté, mais la relecture d'échantillon diffère : le contrôle intégré lui-même est en défaut.
            int l = Enumerable.Range(0, 1024).First(i => r.Sample[i] != cpu[i]);
            var f = Fault("calcul", "work-v2 (échantillon relu)", _roundSeed);
            f.Block = (long)pick * 1024 + l; f.Global = _items; f.Count = sampleWrong; f.Expected = H32(cpu[l]); f.Obtained = H32(r.Sample[l]); f.Xor = H32(cpu[l] ^ r.Sample[l]); f.Bits = BitOperations.PopCount(cpu[l] ^ r.Sample[l]);
            _wrongFamily.Add("Charge soutenue (work-v2, référence processeur)");
            Report(f, Enumerable.Range(0, 1024).Sum(i => (long)BitOperations.PopCount(r.Sample[i] ^ cpu[i])), $"{sampleWrong} résultat(s) relus faux alors que le contrôle sur la carte n'a rien signalé");
        }
    }

    /// Des petites charges vers des lots de quelques dizaines de millisecondes : au-delà de 2 s, Windows réinitialiserait le pilote.
    void CalibrateBurn(double until)
    {
        Step("calibrage de la charge");
        _iters = 64; _items = 1 << 16;
        while (!Halted)
        {
            Round(NextSeed());
            double t = Now;
            Shot();
            double dt = Now - t;
            if (dt > 0.2 && _items > 1 << 16) { _items /= 2; continue; }
            if (dt >= 0.025 || Now >= until) break;
            if (_iters < 4096) _iters *= 2; else if (_items < 1 << 26) _items *= 2; else break;
        }
        _calibrated = !Halted;
    }

    // ---------------------------------------------------------------- Phases

    bool Calibrate(double until)
    {
        Step("contrôles connus");
        bool known = Known(2, GpuVectors.IntSeed);
        if (Halted) return false;
        if (_plan.Burn) { CalibrateBurn(until); while (!Halted && Now < until) Shot(); return known && _calibrated; }
        CalibrateBurn(until);
        Steady(until);
        return known && _calibrated;
    }

    /// Contrôles variés, séparés par une seconde de charge vérifiée : la carte reste occupée sans que les références du processeur dominent.
    void Steady(double until)
    {
        while (!Halted && Now < until)
        {
            Known(1, NextSeed());
            if (_roundRef == null) Round(NextSeed());
            double end = Math.Min(until, Now + 1);
            while (!Halted && Now < end) Shot();
        }
    }

    bool Compute(double until)
    {
        Step(_plan.Burn ? "charge de calcul vérifiée" : "calcul intensif vérifié");
        if (!_calibrated) CalibrateBurn(until);
        double every = Math.Max(2, (until - Now) / 10), next = Now, round = Now;
        int checks = 0;
        long first = _shots;
        bool injectBurn = Inject("burn");
        while (!Halted && Now < until)
        {
            if (Now >= next) { Known(1, NextSeed()); checks++; next = Now + every; }
            if (Now >= round) { Round(NextSeed()); round = Now + 1; }
            Shot(injectBurn && _shots - first == 3 ? 1u : 0u);
        }
        if (!Halted) { Known(1, NextSeed()); checks++; }
        _checkpoints += checks;
        return checks >= _plan.Checkpoints && _shots > first;
    }

    /// Parcours carte mère : tranches courtes de transferts vérifiés, puis de calcul vérifié, jusqu'à la fin.
    bool Link(double until)
    {
        const double slice = 2;
        while (!Halted && Now < until)
        {
            Transfers(Math.Min(until, Now + slice));
            if (!Halted && Now < until) Compute(Math.Min(until, Now + slice));
        }
        return _ladders >= 1 && _copies >= 1 && _checkpoints >= 1;
    }

    bool Pulses(double until)
    {
        int i = 0, cycles = 0;
        while (!Halted && Now < until)
        {
            var (load, rest) = GpuPlan.Beats[i++ % GpuPlan.Beats.Length];
            Step($"charge {load:0.##} s, repos {rest:0.##} s, reprise");
            double end = Now + load;
            Round(NextSeed());
            while (!Halted && Now < end) Shot();
            if (Halted) break;
            _clock.Wait(Now + rest);
            _lastTick = Now; // repos voulu, pas un blocage
            if (Halted) break;
            Known(0, NextSeed()); // reprise vérifiée, juste après le repos
            cycles++;
        }
        _cycles += cycles;
        return cycles >= _plan.Cycles;
    }

    // ---- Transferts

    static void Noise(Span<byte> dst, ulong seed)
    {
        ulong x = seed * 0x9E3779B97F4A7C15UL | 1;
        var words = MemoryMarshal.Cast<byte, ulong>(dst[..(dst.Length & ~7)]);
        for (int i = 0; i < words.Length; i++) { x ^= x << 13; x ^= x >> 7; x ^= x << 17; words[i] = x; }
        for (int i = dst.Length & ~7; i < dst.Length; i++) { x ^= x << 13; x ^= x >> 7; x ^= x << 17; dst[i] = (byte)x; }
    }
    static byte Sentinel(long i) => (byte)(0xC3 ^ i * 7);

    bool Transfers(double until)
    {
        long size = Math.Min(_o.TransferBytes, Math.Max(1L << 20, _o.MaxBytes / 4)) & ~4095L;
        IGpuBuffer? a = null, b = null;
        while (size >= 1L << 20)
        {
            a = _dev.Alloc(size + 8192, out _);
            b = a == null ? null : _dev.Alloc(size + 8192, out _);
            if (a != null && b != null) break;
            a?.Dispose(); b?.Dispose(); a = b = null;
            size /= 2;
        }
        if (a == null || b == null) { _missing.Add("Transferts : aucun tampon de transfert n'a pu être obtenu"); return false; }
        try
        {
            if (size < _o.TransferBytes && $"Transferts limités à {size >> 20} Mio par envoi (au lieu de {_o.TransferBytes >> 20} Mio)" is var limit && !_limits.Contains(limit)) _limits.Add(limit);
            long[] ladder = [1, 7, 64, 4095, 4096, 4097, 65535, 65536, 65537, 1048575, 1048589, 16L << 20, size];
            long[] offsets = [0, 1, 8, 4088, 4096, 65533];
            int pass = 0;
            var full = new byte[size];
            var back = new byte[size];
            Noise(full, _o.Seed ^ 0x7A11);
            var sizes = ladder.Where(l => l <= size).Distinct().ToArray();
            while (!Halted && Now < until)
            {
                if (_ladders < _plan.Ladders || pass % 4 == 0)
                {
                    Step($"parcours de tailles {pass + 1}");
                    int idx = 0;
                    foreach (long len in sizes)
                    {
                        if (Halted || Now >= until) break;
                        long off = Math.Min(offsets[(idx + pass) % offsets.Length], size + 4096 - len);
                        Case(a, b, pass, idx++, len, off);
                    }
                    if (idx == sizes.Length) _ladders++;
                }
                else
                {
                    Step($"allers-retours de {size >> 20} Mio");
                    ulong key = (ulong)pass * 0xA24BAED4963EE407UL;
                    var w = MemoryMarshal.Cast<byte, ulong>(full.AsSpan());
                    for (int i = 0; i < w.Length; i++) w[i] ^= key;
                    double sent = Now;
                    _dev.Write(a, 0, full);
                    _dev.Read(a, 0, back);
                    _ctx.SequentialRead(2 * size, Now - sent); // débit des seuls échanges, sans la préparation ni la comparaison
                    _s.TransferBytes += 2 * size; _s.RoundTrips++;
                    Tick();
                    if (!full.AsSpan().SequenceEqual(back)) Mismatch(full, back, 0, pass, -1, size, Exchange, 0, 0);
                }
                pass++;
            }
        }
        finally { a.Dispose(); b.Dispose(); }
        return _ladders >= _plan.Ladders && _copies >= 1;
    }

    void Case(IGpuBuffer a, IGpuBuffer b, int pass, int idx, long len, long off)
    {
        const int G = 64;
        long from = Math.Max(0, off - G), to = Math.Min(a.Bytes, off + len + G);
        var win = new byte[to - from];
        for (long i = 0; i < win.Length; i++) win[i] = Sentinel(from + i);
        var data = new byte[len];
        ulong seed = _o.Seed ^ (ulong)pass << 32 ^ (ulong)idx;
        Noise(data, seed);
        _dev.Write(a, from, win);
        _dev.Write(a, off, data);
        if (Inject("transfer") && len == 4097)
        {
            _dev.Write(a, off + 100, [(byte)(data[100] ^ 0x04)]);
            _executed.Add("transfer");
        }
        var back = new byte[win.Length];
        _dev.Read(a, from, back);
        _s.TransferBytes += len * 2; _s.RoundTrips++;
        Tick();
        var expect = (byte[])win.Clone();
        data.CopyTo(expect, off - from);
        if (!expect.AsSpan().SequenceEqual(back)) Mismatch(expect, back, from - off, pass, idx, len, Exchange, off, seed);

        // Copie entre deux tampons de la carte, avec sentinelles autour de la destination.
        long dof = Math.Min(off + 4096 + 24, b.Bytes - len), dfrom = Math.Max(0, dof - G), dto = Math.Min(b.Bytes, dof + len + G);
        var dwin = new byte[dto - dfrom];
        for (long i = 0; i < dwin.Length; i++) dwin[i] = Sentinel(dfrom + i + 17);
        _dev.Write(b, dfrom, dwin);
        _dev.Copy(a, off, b, dof, len);
        var dback = new byte[dwin.Length];
        _dev.Read(b, dfrom, dback);
        Tick();
        _copies++;
        // La source de la copie est inconnue si l'aller-retour a divergé : envoyée (data) ou relue (back). La copie n'est accusée
        // que si la destination ne correspond à aucune des deux, pour qu'une seule altération ne soit jamais comptée deux fois.
        var dexpect = (byte[])dwin.Clone();
        data.CopyTo(dexpect.AsSpan((int)(dof - dfrom)));
        var dread = (byte[])dwin.Clone();
        back.AsSpan((int)(off - from), (int)len).CopyTo(dread.AsSpan((int)(dof - dfrom)));
        if (!dexpect.AsSpan().SequenceEqual(dback) && !dread.AsSpan().SequenceEqual(dback)) Mismatch(dexpect, dback, dfrom - dof, pass, idx, len, "copie GPU → GPU", dof, seed);
    }

    /// Premier octet divergent, mot de 8 octets qui le contient, masque XOR et total des bits différents. shift : position de la donnée dans la fenêtre comparée.
    void Mismatch(byte[] want, byte[] got, long shift, int pass, int idx, long len, string direction, long off, ulong seed)
    {
        int first = 0;
        while (want[first] == got[first]) first++;
        long bits = 0, count = 0;
        for (int i = 0; i < want.Length; i++) if (want[i] != got[i]) { count++; bits += BitOperations.PopCount((uint)(want[i] ^ got[i])); }
        long rel = first + shift; // décalage dans la donnée envoyée, négatif ou au-delà de len : sentinelle
        int w0 = first & ~7;
        ulong W(byte[] a) { Span<byte> t = stackalloc byte[8]; t.Clear(); for (int i = 0; i < 8 && w0 + i < a.Length; i++) t[i] = a[w0 + i]; return BinaryPrimitives.ReadUInt64LittleEndian(t); }
        ulong e = W(want), g = W(got);
        bool outside = rel < 0 || rel >= len;
        var f = Fault(direction.StartsWith("copie") ? "copie" : "transfert", "transfert", seed);
        f.Direction = outside ? $"{direction}, écriture hors de la plage demandée (sentinelle)" : direction;
        f.Pass = pass; f.Size = len; f.Offset = rel; f.Block = idx;
        f.Expected = H64(e); f.Obtained = H64(g); f.Xor = H64(e ^ g); f.Bits = BitOperations.PopCount(e ^ g); f.Count = count;
        if (idx >= 0 && !outside) f.Replay = ReplayArgs("replay=transfer", $"seed={seed}", $"size={len}", $"offset={off}");
        if (_executed.Contains("transfer") && !_detected.Contains("transfer") && len == 4097 && rel == 100 && count == 1) { f.Origin = CpuFault.Injection; _detected.Add("transfer"); }
        Report(f, bits, $"données altérées ({f.Direction}), passage {pass + 1}, {len} octets, premier écart à l'octet {rel}, {count} octet(s) différent(s)");
    }

    // ---- Mémoire

    long Target(out string how, out bool prudent)
    {
        var info = _dev.Info;
        long global = info.GlobalBytes;
        prudent = false;
        long target;
        if (_dev.VideoBudget() is { } vb)
        {
            long margin = Math.Max(768L << 20, vb.Budget / 10);
            target = vb.Budget - vb.Usage - margin;
            how = $"budget Windows du processus {Gio(vb.Budget)}, déjà utilisé {Gio(vb.Usage)}, marge laissée {Gio(margin)}";
            if (global > 0) target = Math.Min(target, global - (256L << 20));
        }
        else
        {
            prudent = true;
            target = global > 0 ? global / 2 : 1L << 30;
            how = "mesure de la mémoire libre indisponible : mode prudent, plafond fixé à la moitié de la mémoire annoncée (ce n'est pas une mesure de mémoire libre), montée progressive";
        }
        if (info.Shared == true && _o.AvailableRam < long.MaxValue)
        {
            long ram = _o.AvailableRam - Math.Max(2L << 30, _o.AvailableRam / 4);
            if (ram < target) { target = ram; how += $" ; mémoire partagée : bornée par la RAM disponible ({Gio(_o.AvailableRam)}, marge {Gio(Math.Max(2L << 30, _o.AvailableRam / 4))})"; }
        }
        if (_o.MaxBytes < target) { target = _o.MaxBytes; how += $" ; plafond demandé {Gio(_o.MaxBytes)}"; }
        target -= 2 * (_o.WitnessBytes + Guard * 16);
        return Math.Max(0, target) & ~4095L;
    }

    sealed record Chunk(IGpuBuffer Buffer, long Base, int Index);

    bool Memory(double until)
    {
        var m = _s.Memory;
        Step("préparation du témoin");
        _wp = new Pattern("témoin", 2, _o.Seed ^ 0x77175E55, 0);
        _wWords = Math.Max(1 << 16, Math.Min(_o.WitnessBytes, Math.Max(1L << 20, _o.MaxBytes / 8)) / 8);
        _witness = _dev.Alloc(_wWords * 8, out _);
        if (_witness != null) { _session.Add(_witness); Fill(_witness, 0, _wWords, 0, _wp, 0); _dev.Finish(); }
        else _limits.Add("Témoin de relecture différée non obtenu");

        long target = Target(out string how, out bool prudent);
        m.Budget = how; m.Prudent = prudent; m.TargetBytes = target;
        long limit = _dev.Info.MaxAllocBytes;
        long chunk = Math.Min(limit > 0 ? limit : 64L << 20, _o.ChunkBytes) & ~4095L;
        if (prudent) chunk = Math.Min(chunk, 256L << 20);
        if (chunk < 1L << 20) { _end = GpuSummary.Resource; _missing.Add($"Mémoire : la limite par allocation annoncée ({limit} octets) ne permet aucun bloc utilisable"); return false; }
        if (target < 16L << 20) { _end = GpuSummary.Resource; _missing.Add($"Mémoire : pas assez de mémoire vidéo libre pour un test utile ({how}). 0 octet vérifié"); return false; }
        if (target < chunk) chunk = target & ~4095L;
        m.ChunkBytes = chunk;

        var chunks = new List<Chunk>();
        long got = 0;
        int attempts = 0, reductions = 0;
        try
        {
            Step("réservation de la mémoire vidéo");
            while (!Halted && Now < until && got + chunk <= target && attempts++ < 256)
            {
                var b = _dev.Alloc(chunk, out int code);
                if (b == null)
                {
                    if (code is not (-4 or -5 or -6 or -61)) throw new GpuApiException("L'allocation de mémoire vidéo", code);
                    if (chunk / 2 < 16L << 20 || ++reductions > 6) break;
                    chunk = chunk / 2 & ~4095L;
                    continue;
                }
                try
                {
                    // Un bloc n'est gardé qu'après une initialisation et une synchronisation réussies : OpenCL peut réserver paresseusement.
                    Fill(b, 0, chunk / 8, got / 8, new Pattern("0 / 1", 0, 0, 0), 0);
                    _dev.Finish();
                }
                catch (GpuApiException e) when (e.Resource && !e.Lost)
                {
                    b.Dispose();
                    if (chunk / 2 < 16L << 20 || ++reductions > 6) break;
                    chunk = chunk / 2 & ~4095L;
                    continue;
                }
                chunks.Add(new(b, got / 8, chunks.Count));
                got += chunk;
                Tick();
            }
            m.PeakBytes = Math.Max(m.PeakBytes, got);
            m.Buffers = chunks.Count;
            if (reductions > 0) _limits.Add($"Blocs de mémoire réduits {reductions} fois après des refus d'allocation");
            if (chunks.Count == 0) { _end = GpuSummary.Resource; _missing.Add($"Mémoire : aucune mémoire vidéo n'a pu être obtenue ({how}). 0 octet vérifié"); return false; }
            long minimum = Math.Min(target, Math.Max(256L << 20, target / 2));
            if (got < target) _limits.Add($"Plage obtenue {Gio(got)} sur {Gio(target)} visés");
            CalibrateSlice(chunks[0].Buffer);

            var required = Pattern.Required(_plan.Tier);
            bool Met() => _s.Memory.Passes >= _plan.MemoryPasses && required.All(r => _patternDone.GetValueOrDefault(r) >= _plan.MemoryPasses);
            for (int pass = 0; !Halted && Now < until; pass++)
            {
                var pats = Pattern.Pass(pass, _o.Seed);
                bool whole = true;
                for (int pi = 0; pi < pats.Length && whole; pi++)
                {
                    if (Halted || Now >= until) { whole = false; break; }
                    var p = pats[pi];
                    Step($"mémoire vidéo, passe {pass + 1}, motif {p.Name}");
                    try { whole = Sweep(chunks, p, pi, pass, until); }
                    catch (GpuApiException e) when (e.Resource && !e.Lost && chunks.Count > 1)
                    {
                        // Pression mémoire tardive : on relâche la moitié des blocs et on continue, sans présumer de nouvelles cellules couvertes.
                        int keep = chunks.Count / 2;
                        foreach (var c in chunks.Skip(keep)) c.Buffer.Dispose();
                        chunks.RemoveRange(keep, chunks.Count - keep);
                        long kept = chunks.Sum(c => c.Buffer.Bytes);
                        _limits.Add($"Pression mémoire pendant la passe {pass + 1} : {Gio(got - kept)} relâchés, la suite porte sur {Gio(kept)}");
                        got = kept;
                        whole = false;
                    }
                }
                if (whole) m.Passes++;
            }
            m.BitPositions = _bitPositions.Count;
            return Met() && m.DistinctBytes >= minimum;
        }
        finally
        {
            foreach (var c in chunks) c.Buffer.Dispose();
        }
    }

    void CalibrateSlice(IGpuBuffer b)
    {
        long words = b.Bytes / 8;
        _slice = Math.Min(words, 1 << 20);
        for (int i = 0; i < 6 && !Halted; i++)
        {
            double t = Now;
            Fill(b, 0, _slice, 0, new Pattern("0 / 1", 0, 0, 0), 0);
            _dev.Finish();
            double dt = Math.Max(1e-6, Now - t);
            if (dt > 0.06 && _slice > 1 << 16) _slice /= 2;
            else if (dt < 0.015 && _slice < Math.Min(words, 1 << 25)) _slice *= 2;
            else break;
        }
    }

    void Fill(IGpuBuffer b, long start, long words, long baseIndex, Pattern p, ulong flip)
    {
        long slice = Math.Max(1, _slice);
        int inFlight = 0;
        for (long s = start; s < start + words; s += slice)
        {
            _dev.Fill(b, s, Math.Min(slice, start + words - s), baseIndex, p, flip);
            if (++inFlight == 4) { _dev.Finish(); inFlight = 0; Tick(); }
        }
    }

    /// Un motif sur toute la plage : écriture, relecture indépendante par le processeur, contrôle sur la carte, puis contrôle du complément.
    bool Sweep(List<Chunk> chunks, Pattern p, int pi, int pass, double until)
    {
        foreach (var c in chunks)
        {
            long words = c.Buffer.Bytes / 8;
            if (p.Permuted)
            {
                ulong stride = Pattern.Stride(words);
                for (long s = 0; s < words; s += _slice) _dev.Scatter(c.Buffer, s, Math.Min(_slice, words - s), words, c.Base, p, stride);
            }
            else Fill(c.Buffer, 0, words, c.Base, p, 0);
            _dev.Finish();
            Tick();
            if (Halted) return false;
        }
        if (Inject("memory") && pass == 0 && pi == 0)
        {
            var w = Get<ulong>(chunks[0].Buffer, 1, 0x1000);
            Put(chunks[0].Buffer, [w[0] ^ 0x20], 0x1000);
            _executed.Add("memory");
        }
        Spot(chunks, p, pi, pass);
        foreach (ulong flip in (ulong[])[0, ulong.MaxValue])
            foreach (var c in chunks)
            {
                long words = c.Buffer.Bytes / 8;
                for (long s = 0; s < words; s += _slice)
                {
                    if (Halted) return false;
                    long n = Math.Min(_slice, words - s);
                    var r = _dev.Check(c.Buffer, s, n, c.Base, p, flip);
                    _s.Memory.CheckedBytes += n * 8;
                    Tick();
                    if (r.Count > 0) MemoryFault(c, p, pi, pass, flip != 0, r, "carte");
                }
            }
        // Plage entière relue et comparée, dans les deux sens, sans erreur d'API.
        _s.Memory.DistinctBytes = Math.Max(_s.Memory.DistinctBytes, chunks.Sum(c => c.Buffer.Bytes));
        _patternDone[p.Name] = _patternDone.GetValueOrDefault(p.Name) + 1;
        if (p.Name == "bit mobile") _bitPositions.Add(pass % 64);
        Count("Mémoire : " + p.Name);
        return true;
    }

    /// Relectures par le processeur, avant que le noyau de contrôle ne remplace les données par leur complément : bords, jonctions, positions pseudo-aléatoires.
    void Spot(List<Chunk> chunks, Pattern p, int pi, int pass)
    {
        const int W = 512;
        var spots = new List<(Chunk C, long At)>();
        foreach (var c in chunks) { long words = c.Buffer.Bytes / 8; spots.Add((c, 0)); spots.Add((c, Math.Max(0, words - W))); }
        ulong h = Pattern.Splitmix(_o.Seed ^ (ulong)pass << 20 ^ (ulong)pi);
        for (int j = 0; j < 8; j++)
        {
            h = Pattern.Splitmix(h);
            var c = chunks[(int)(h % (ulong)chunks.Count)];
            long words = c.Buffer.Bytes / 8;
            spots.Add((c, (long)(h >> 20) % Math.Max(1, words - W)));
        }
        foreach (var (c, at) in spots)
        {
            long n = Math.Min(W, c.Buffer.Bytes / 8 - at);
            var got = Get<ulong>(c.Buffer, n, at * 8);
            _s.Memory.CpuCheckedBytes += n * 8;
            var ex = new List<(long, ulong, ulong)>();
            uint count = 0, bits = 0;
            for (long k = 0; k < n; k++)
            {
                ulong want = _ref.Word(p, (ulong)(c.Base + at + k));
                if (got[k] == want) continue;
                count++; bits += (uint)BitOperations.PopCount(got[k] ^ want);
                if (ex.Count < 8) ex.Add((at + k, got[k], want));
            }
            if (count > 0) MemoryFault(c, p, pi, pass, false, new CheckResult(count, bits, [.. ex]), "processeur");
        }
        Tick();
    }

    void MemoryFault(Chunk c, Pattern p, int pi, int pass, bool inverted, CheckResult r, string method)
    {
        var ex = r.Examples.OrderBy(e => e.Index).ToList();
        long injected = 0x1000 / 8;
        bool inj = _executed.Contains("memory") && c.Index == 0 && pass == 0 && pi == 0 && !inverted && ex.Any(e => e.Index == injected);
        void One((long Index, ulong Got, ulong Want) e, long count, long bits, bool injection, string extra)
        {
            var f = Fault("mémoire", method == "carte" ? "check" : "relecture processeur", _o.Seed);
            f.Buffer = c.Index; f.ChunkBytes = c.Buffer.Bytes; f.Offset = (c.Base + e.Index) * 8; f.Pattern = p.Name; f.Pass = pass; f.Inverted = inverted;
            f.Expected = H64(e.Want); f.Obtained = H64(e.Got); f.Xor = H64(e.Want ^ e.Got); f.Bits = BitOperations.PopCount(e.Want ^ e.Got); f.Count = count;
            f.Global = Math.Min(_slice, c.Buffer.Bytes / 8); f.Block = e.Index / Math.Max(1, _slice);
            f.Replay = ReplayArgs("replay=memory", $"pattern={pi}", $"pass={pass}", $"seed={_o.Seed}", $"offset={f.Offset}", $"flip={(inverted ? 1 : 0)}");
            if (injection) { f.Origin = CpuFault.Injection; _detected.Add("memory"); }
            Report(f, bits, $"{count} mot(s) de mémoire vidéo faux, motif « {p.Name} »{(inverted ? " inversé" : "")}, passe {pass + 1}, tampon {c.Index}, décalage logique {H64((ulong)f.Offset)} (vu par le {method}){extra}");
        }
        if (inj)
        {
            var e = ex.First(x => x.Index == injected);
            One(e, 1, BitOperations.PopCount(e.Want ^ e.Got), true, "");
            ex.Remove(e);
            if (r.Count > 1 && ex.Count > 0) One(ex[0], r.Count - 1, Math.Max(1, r.Bits - BitOperations.PopCount(e.Want ^ e.Got)), false, "");
            return;
        }
        string more = ex.Count > 1 ? ", autres exemples : " + string.Join(", ", ex.Skip(1).Take(3).Select(x => H64((ulong)((c.Base + x.Index) * 8)))) : "";
        One(ex[0], r.Count, r.Bits, false, more);
    }

    // ---- Calcul et mémoire

    bool Mixed(double until)
    {
        if (_witness == null) { _missing.Add("Calcul et mémoire : témoin absent, phase impossible"); return false; }
        _mixDst ??= Need((_wWords + 2 * Guard) * 8, "le tampon de calcul mixte");
        var guard = new ulong[Guard];
        for (int i = 0; i < Guard; i++) guard[i] = 0xC0DEC0DE00000000UL | (uint)i;
        Put(_mixDst, guard, 0); Put(_mixDst, guard, (Guard + _wWords) * 8);
        long block = Math.Min(_wWords, Math.Max(1 << 16, _slice));
        long b = 0, blocks = 0;
        double nextReread = Now + 1;
        if (_roundRef == null) Round(NextSeed());
        while (!Halted && Now < until)
        {
            long start = b * block % _wWords;
            long n = Math.Min(block, _wWords - start);
            ulong seed = _o.Seed ^ (ulong)b * 0x9E3779B97F4A7C15UL;
            Step($"bloc mixte {b + 1}");
            _dev.Mixed(_witness, _mixDst, start, n, Guard, seed, 32);
            Shot(); // charge de calcul entre l'écriture et la relecture
            long win = Math.Min(n, 4096), at = start + (long)((ulong)b * 2654435761UL % (ulong)Math.Max(1, n - win + 1));
            var got = Get<ulong>(_mixDst, win, (Guard + at) * 8);
            long wrong = 0, bits = 0, first = -1;
            for (long k = 0; k < win; k++)
            {
                ulong want = _ref.Mixed(_ref.Word(_wp, (ulong)(at + k)), seed, (ulong)(at + k), 32);
                if (got[k] == want) continue;
                wrong++; bits += BitOperations.PopCount(got[k] ^ want);
                if (first < 0) first = k;
            }
            if (wrong > 0)
            {
                ulong want = _ref.Mixed(_ref.Word(_wp, (ulong)(at + first)), seed, (ulong)(at + first), 32);
                var f = Fault("calcul", "mixed-v1", seed);
                f.Block = b; f.Global = n; f.Offset = (at + first) * 8; f.Expected = H64(want); f.Obtained = H64(got[first]); f.Xor = H64(want ^ got[first]); f.Bits = BitOperations.PopCount(want ^ got[first]); f.Count = wrong;
                _wrongFamily.Add("Calcul et mémoire (mixed-v1)");
                Report(f, bits, $"{wrong} mot(s) faux dans un bloc mixte relu, décalage logique {H64((ulong)f.Offset)}");
            }
            var g0 = Get<ulong>(_mixDst, Guard, 0);
            var g1 = Get<ulong>(_mixDst, Guard, (Guard + _wWords) * 8);
            for (int i = 0; i < Guard; i++)
                if (g0[i] != guard[i] || g1[i] != guard[i])
                {
                    bool before = g0[i] != guard[i];
                    ulong o = before ? g0[i] : g1[i];
                    var f = Fault("calcul", "mixed-v1", seed);
                    f.Block = b; f.Direction = "écriture hors de la plage demandée (sentinelle)"; f.Offset = before ? -(Guard - i) * 8 : (_wWords + i) * 8;
                    f.Expected = H64(guard[i]); f.Obtained = H64(o); f.Xor = H64(guard[i] ^ o); f.Bits = BitOperations.PopCount(guard[i] ^ o);
                    _wrongFamily.Add("Calcul et mémoire (mixed-v1)");
                    Report(f, f.Bits, "sentinelle écrasée autour d'un bloc mixte");
                    Put(_mixDst, guard, before ? 0 : (Guard + _wWords) * 8);
                    break;
                }
            Count("Calcul et mémoire (mixed-v1)");
            Tick();
            blocks++; b++;
            if (Now >= nextReread) { Reread(); nextReread = Now + 2; }
        }
        if (!Halted && _rereads == 0) Reread();
        _mixedBlocks += (int)blocks;
        return blocks >= 1 && _rereads >= 1;
    }

    /// Relecture différée du témoin, écrit avant la charge de calcul : quatre fenêtres tournantes lues par le processeur.
    void Reread()
    {
        const long W = 8192;
        for (int j = 0; j < 4; j++)
        {
            long at = (long)((ulong)(_rereads * 4 + j) * 0x9E3779B97F4A7C15UL % (ulong)Math.Max(1, _wWords - W));
            long n = Math.Min(W, _wWords - at);
            var got = Get<ulong>(_witness!, n, at * 8);
            _s.Memory.CpuCheckedBytes += n * 8;
            for (long k = 0; k < n; k++)
            {
                ulong want = _ref.Word(_wp, (ulong)(at + k));
                if (got[k] == want) continue;
                long wrong = 0;
                for (long q = k; q < n; q++) if (got[q] != _ref.Word(_wp, (ulong)(at + q))) wrong++;
                var f = Fault("mémoire", "relecture différée", _o.Seed);
                f.Buffer = -1; f.Offset = (at + k) * 8; f.Pattern = "témoin (adresse et graine)"; f.Expected = H64(want); f.Obtained = H64(got[k]); f.Xor = H64(want ^ got[k]); f.Bits = BitOperations.PopCount(want ^ got[k]); f.Count = wrong;
                Report(f, f.Bits, $"témoin altéré après la charge de calcul, décalage logique {H64((ulong)f.Offset)}");
                break;
            }
        }
        _rereads++;
        Tick();
    }

    bool Final(double until)
    {
        Step("contrôles connus en fin de plan");
        Known(2, GpuVectors.IntSeed);
        if (Halted) return false;
        _finalSets++;
        if (_witness != null)
        {
            Step("relecture complète du témoin");
            Reread();
            for (long s = 0; s < _wWords && !Halted; s += _slice)
            {
                long n = Math.Min(_slice, _wWords - s);
                var r = _dev.Check(_witness, s, n, 0, _wp, 0);
                _s.Memory.CheckedBytes += n * 8;
                Tick();
                if (r.Count > 0)
                {
                    var e = r.Examples.OrderBy(x => x.Index).First();
                    var f = Fault("mémoire", "check (témoin)", _o.Seed);
                    f.Buffer = -1; f.Offset = e.Index * 8; f.Pattern = "témoin (adresse et graine)"; f.Expected = H64(e.Want); f.Obtained = H64(e.Got); f.Xor = H64(e.Want ^ e.Got); f.Bits = BitOperations.PopCount(e.Want ^ e.Got); f.Count = r.Count;
                    Report(f, r.Bits, $"{r.Count} mot(s) du témoin faux en fin de plan, décalage logique {H64((ulong)f.Offset)}");
                }
            }
            _witnessFinal = !Halted;
        }
        Steady(until);
        return _finalSets >= 1 && _witnessFinal;
    }

    // ---------------------------------------------------------------- Rejeu

    public GpuSummary Replay(GpuReplay r)
    {
        _loadStart = Now;
        var bad = _ref.SelfCheck();
        if (bad.Count > 0) { _end = GpuSummary.BadReference; _missing.Add("Référence du processeur invalide : rejeu impossible"); return Summarize(); }
        Begin(GpuPhase.Final);
        double until = Now + _plan.Seconds;
        long reps = 0;
        try
        {
            if (r.Driver != "" && r.Driver != DriverTag) _limits.Add("Le pilote graphique a changé depuis l'observation d'origine");
            switch (r.Kind)
            {
                case "memory":
                {
                    var pats = Pattern.Pass(r.Pass, r.Seed);
                    var p = pats[r.Pattern];
                    long words = Math.Min(8L << 20, Math.Max(1 << 16, _o.MaxBytes / 8));
                    long at = Math.Max(0, r.Offset / 8 - words / 2) & ~511L;
                    var b = Need(words * 8, "la fenêtre de rejeu");
                    _slice = Math.Min(words, 1 << 22);
                    var chunk = new Chunk(b, at, 0);
                    while (!Halted && Now < until)
                    {
                        Step($"rejeu du motif « {p.Name} », passe {r.Pass + 1}");
                        if (p.Permuted) { ulong stride = Pattern.Stride(words); _dev.Scatter(b, 0, words, words, at, p, stride); } else Fill(b, 0, words, at, p, 0);
                        _dev.Finish();
                        Spot([chunk], p, r.Pattern, r.Pass);
                        foreach (ulong flip in (ulong[])[0, ulong.MaxValue])
                            for (long s = 0; s < words; s += _slice)
                            {
                                var res = _dev.Check(b, s, Math.Min(_slice, words - s), at, p, flip);
                                _s.Memory.CheckedBytes += Math.Min(_slice, words - s) * 8;
                                if (res.Count > 0) MemoryFault(chunk, p, r.Pattern, r.Pass, flip != 0, res, "carte");
                            }
                        reps++; Tick();
                    }
                    _s.Memory.PeakBytes = _s.Memory.DistinctBytes = words * 8;
                    break;
                }
                case "transfer":
                {
                    long size = Math.Max(r.Size + r.Offset + 8192, 1L << 20) + 8192 & ~4095L;
                    var a = Need(size, "un tampon de transfert");
                    var bb = Need(size, "un tampon de transfert");
                    while (!Halted && Now < until) { Step("rejeu du transfert"); CaseReplay(a, bb, r); reps++; }
                    break;
                }
                default:
                {
                    _calibrated = true;
                    while (!Halted && Now < until)
                    {
                        Step($"rejeu du calcul {r.Kernel}");
                        switch (r.Kernel)
                        {
                            case "int-v1": Known0(); CheckInt((uint)r.Seed, 4096, (uint)r.Block); break;
                            case "fp32-v1": Known0(); CheckFloat((uint)r.Seed, (int)r.Block); break;
                            case "matrix-v1": Known0(); CheckMatrix((int)r.Block, r.Seed); break;
                            default: _iters = (uint)r.Block; Round((uint)r.Seed); for (int i = 0; i < 8 && !Halted; i++) Shot(); break;
                        }
                        reps++;
                    }
                    break;
                }
            }
        }
        catch (GpuApiException e) { _s.ApiErrors++; _end = e.Lost ? GpuSummary.Lost : GpuSummary.Api; _missing.Add(e.Message); }
        finally { Release(); }
        _s.Phases = [new("Rejeu", _plan.Seconds, Now - _phaseStart, reps, _phaseFaults, _phaseFaults > 0 ? GpuSummary.Wrong : _end == "" && !_ctx.Stop ? GpuSummary.Clean : GpuSummary.Partial)];
        _s.RoundTrips = reps;
        return Summarize("replay");
    }

    void Known0()
    {
        _k ??= [Need(4096 * 16, "un tampon de contrôle"), Need(4096 * 4, "un tampon de contrôle"), Need(4096 * 4, "un tampon de contrôle"), Need(4096 * 4, "un tampon de contrôle"),
            Need(4096 * 4, "un tampon de contrôle"), Need(4096 * 4, "un tampon de contrôle"), Need(8, "un tampon de contrôle"), Need(8, "un tampon de contrôle"),
            Need(8, "un tampon de contrôle"), Need(8, "un tampon de contrôle"), Need(160 * 160 * 4, "un tampon de contrôle"), Need(160 * 160 * 4, "un tampon de contrôle"),
            Need(160 * 160 * 4, "un tampon de contrôle")];
    }

    void CaseReplay(IGpuBuffer a, IGpuBuffer b, GpuReplay r)
    {
        var data = new byte[r.Size];
        Noise(data, r.Seed);
        _dev.Write(a, r.Offset, data);
        var back = new byte[r.Size];
        _dev.Read(a, r.Offset, back);
        _s.TransferBytes += 2 * r.Size;
        Tick();
        if (!data.AsSpan().SequenceEqual(back)) Mismatch(data, back, 0, 0, -1, r.Size, Exchange, r.Offset, r.Seed);
    }

    // ---------------------------------------------------------------- Bilan

    GpuSummary Summarize(string? mode = null)
    {
        var s = _s;
        s.Engine = _o.Engine;
        s.Mode = mode ?? (_plan.Link ? "link" : _plan.Burn ? "burn" : "full");
        s.Profile = mode == "replay" ? "Rejeu · " + _plan.Name : _plan.Name;
        s.Session = _o.Session;
        s.Seed = _o.Seed;
        s.Target = _dev.Info;
        s.Planned = _plan.Seconds;
        s.Elapsed = Now - _loadStart;
        s.Faults = _faults;
        s.FaultBits = _bits;
        s.Omitted = _ctx.Omitted;
        s.Technical = _plan.Technical || s.Mode == "replay" || _o.MaxBytes < long.MaxValue;
        s.Simulated = _o.Inject.Count > 0;
        s.CpuDisagreements = _cpuDisagree;
        if (_cpuSettled > CpuNotes) _limits.Add($"{_cpuSettled - CpuNotes} autre(s) référence(s) CPU ont varié puis ont été arbitrées de la même façon (4 fois la même valeur sur 7 calculs au plus)");
        if (_maxGap > MaxGap) _missing.Add($"La carte est restée {_maxGap:0} s sans terminer aucune opération : ce temps n'a rien vérifié (pilote bloqué ou carte saturée)");
        if (_ctx.Stop && _end == "") _end = GpuSummary.Stopped;
        foreach (var f in _o.Inject.Where(f => !_executed.Contains(f))) _missing.Add($"Injection « {f} » prévue mais non exécutée : le scénario n'est pas concluant");
        foreach (var f in _executed.Where(f => !_detected.Contains(f))) _missing.Add($"Injection « {f} » exécutée mais non détectée : le détecteur est en défaut");
        bool phasesOk = s.Phases.Count > 0 && s.Phases.All(p => p.State is GpuSummary.Clean || p.State == GpuSummary.Wrong && p.Detail == "");
        s.Complete = _end == "" && !_ctx.Stop && phasesOk && _missing.Count == 0 && s.Mode != "replay";
        if (_end == "") _end = s.Complete || s.Mode == "replay" && !_ctx.Stop ? GpuSummary.Done : GpuSummary.Incomplete;
        s.End = _end;
        s.Credit = s.Complete && _faults == 0 && !s.Technical && !s.Simulated && s.Mode == "full" ? _plan.Seconds : 0;
        if (_ctx.Stop && _clock.StopRequested is { } at) s.StopLatency = Math.Max(0, Now - at);
        var families = new List<GpuFamily>();
        string State(string f) => _wrongFamily.Contains(f) ? GpuSummary.Wrong : _contract.Contains(f) ? "contrat numérique non respecté par le pilote" : _family.GetValueOrDefault(f) > 0 ? GpuSummary.Clean : GpuSummary.NotRun;
        foreach (var f in (string[])["Entiers (int-v1)", "FP32 scalaire (fma)", "FP32 vectoriel (fma sur float4)", "FP32 produit puis somme, chemin séparé", "Matrices tuilées (mémoire locale, barrières)",
            "Charge soutenue (work-v2, référence processeur)", "Calcul et mémoire (mixed-v1)"])
            families.Add(new(f, _family.GetValueOrDefault(f), State(f)));
        families.Add(new("FP64 (fma, produit puis somme)", _family.GetValueOrDefault("FP64 (fma, produit puis somme)"), _dev.Info.Fp64 ? _dev.Fp64 ? State("FP64 (fma, produit puis somme)") : "annoncé, mais compilation refusée" : GpuSummary.NotSupported));
        families.Add(new("FP16", 0, _dev.Info.Fp16 ? "pris en charge, non testé par cette version" : GpuSummary.NotSupported));
        foreach (var kv in _family.Where(k => k.Key.StartsWith("Mémoire : ", StringComparison.Ordinal))) families.Add(new(kv.Key, kv.Value, State(kv.Key)));
        s.Families = families;
        s.Memory.BitPositions = _bitPositions.Count;
        s.Missing = [.. _missing];
        s.Limits = [.. _limits];
        if (_dev.Info.Shared == true) s.Limits.Add("Carte à mémoire partagée : les transferts sont des échanges hôte ↔ GPU par la mémoire partagée, sans bus séparé");
        if (!_dev.Info.Reliable) s.Limits.Add(_dev.Info.IdentityNote);
        if (!_dev.Info.Denormals) s.Limits.Add("La carte n'annonce pas les nombres FP32 dénormalisés : ces cas sont écartés des comparaisons");
        return s;
    }
}
