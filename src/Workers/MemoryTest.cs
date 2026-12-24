// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using Saumon.Core;

namespace Saumon.Workers;

/// Ce que le test mémoire demande au système. La recette le remplace : petits tampons privés, mémoire disponible, cœurs et horloge simulés, mêmes boucles.
public class RamHost(WorkerContext ctx)
{
    public virtual long SegmentWords => (64L << 20) / 8;
    public virtual List<CoreInfo> Cores() => Native.Cores();
    /// Mémoire utilisable par Windows, et disponible maintenant (vive et fichier d'échange compris, la plus petite des deux).
    public virtual (long Usable, long Available) Memory() { var m = Native.Memory(); return ((long)m.TotalPhys, (long)Math.Min(m.AvailPhys, m.AvailPageFile)); }
    public virtual long? Installed() => Native.InstalledMemory();
    public virtual unsafe nint Allocate(long bytes) => (nint)Native.VirtualAlloc(null, (nuint)bytes, 0x3000, 4);
    public virtual unsafe void Release(nint p) => Native.VirtualFree((void*)p, 0, 0x8000);
    public virtual unsafe bool Lock(nint p, long bytes) => Native.VirtualLock((void*)p, (nuint)bytes) != 0;
    public virtual bool WorkingSet(long min, long max) => Native.SetProcessWorkingSetSize(-1, (nint)min, (nint)max) != 0;
    /// 0 si Windows accepte de placer le fil courant sur ce cœur, sinon son code d'erreur.
    public virtual int Pin(CoreInfo core) => Native.TryPin(core.Group, core.Mask);
    /// Processeur logique qui exécute le fil courant à cet instant : un échantillon, pas une garantie de permanence.
    public virtual (int Group, int Logical) Where() { var (g, n) = Native.CurrentProcessor(); return (g, n); }
    public virtual double Now => ctx.Elapsed;
    public virtual void Wait(double until) => ctx.Wait(until);
    /// Un segment vient d'être rempli ou comparé.
    public virtual void Worked() => ctx.Tick();

    public void Stop() => ctx.Stop = true;

    // Points d'observation de la recette : sans effet sur un vrai essai.
    public virtual void Filled(RamStep step, int segment, nint p, long words) { }
    public virtual void Suspect(nint address) { }
    public virtual Func<RamPattern, ulong, ulong>? Oracle => null;
}

/// Réserve une partie de la mémoire libre, y écrit des motifs, puis les relit et les compare. Réserver, écrire et vérifier sont comptés à part.
public sealed unsafe class MemoryTest
{
    public static string EngineName => $"{RamSummary.Version} ({Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)})";
    /// Laissé à Windows et aux autres programmes, pour ne pas le pousser à écrire sur le disque ; puis plancher sous lequel l'essai s'arrête.
    public const long Margin = 4L << 30, Floor = 1L << 30;
    const int PerSegment = 20, WitnessPerSegment = 2, MaxWitnesses = 64, MaxDetails = 200;
    /// Bit de couverture des comparaisons facultatives : « comparé au moins une fois », jamais « tous les motifs obligatoires ».
    const ulong Extra = 1UL << 63;

    public static RamSummary Run(WorkerContext ctx) => Run(ctx, new RamHost(ctx));
    public static RamSummary Run(WorkerContext ctx, RamHost host)
    {
        var o = RamOptions.Parse(ctx);
        return new MemoryTest(ctx, host, o, RamPlan.Build(o.Mode, ctx.Seconds, o.Seed)).Go();
    }

    readonly WorkerContext _ctx;
    readonly RamHost _host;
    readonly RamPlan _plan;
    readonly RamOptions _opt;
    readonly RamSummary _s;
    readonly List<CoreInfo> _cores;
    readonly List<nint> _segs = [];
    readonly long _words, _bytes;
    readonly Lock _gate = new();
    /// Par segment : une position par relecture obligatoire terminée.
    ulong[] _done = [];
    bool[] _crossed = [], _retained = [];
    int[] _writer = [];
    readonly Dictionary<int, (string Label, bool Verified, long Segments, long Faults)> _readers = [];
    readonly List<Thread> _late = [];
    string? _halt;
    int _shift, _step, _witnesses, _details, _pass;
    (int Segment, long Word) _injected = (-1, -1);

    MemoryTest(WorkerContext ctx, RamHost host, RamOptions o, RamPlan plan)
    {
        (_ctx, _host, _opt, _plan) = (ctx, host, o, plan);
        _words = host.SegmentWords;
        _bytes = _words * 8;
        _cores = host.Cores();
        _s = new RamSummary { Engine = EngineName, Mode = o.Mode, Profile = plan.Name, Seed = o.Seed, Planned = plan.Seconds, SegmentBytes = _bytes, Technical = plan.Technical, Simulated = ctx.Inject, Session = Convert.ToHexString(BitConverter.GetBytes(Random.Shared.Next()))[..8].ToLowerInvariant() };
    }

    bool Over => _halt != null || _ctx.Stop || _host.Now >= _plan.Seconds;

    RamSummary Go()
    {
        try { Work(); }
        finally
        {
            // Un lecteur témoin en retard peut encore lire : la mémoire n'est rendue qu'après sa fin.
            foreach (var t in _late) t.Join();
            foreach (var p in _segs) _host.Release(p);
        }
        return Conclude();
    }

    void Work()
    {
        if (!Reserve() || !Control()) return;
        double unit = _plan.Mode == "full" ? Measure() : 0;
        if (Over) { _s.Slots = [.. Slots(0)]; return; }

        // L'engagement est pris ici, avant le premier travail compté, et ne bouge plus.
        int count = _plan.Mode == "full" ? _plan.Commit(_segs.Count, _plan.Seconds - _host.Now, unit) : _segs.Count;
        var zone = RamPlan.Spread(_segs.Count, count);
        _s.Committed = zone.Length * _bytes;
        _s.Slots = [.. Slots(zone.Length)];
        if (zone.Length < _segs.Count) _s.Limits.Add($"Échantillon fixé avant l'essai : {Size(_s.Committed)} répartis sur {Size(_s.Memory.Allocated)} réservés, pour que chaque étape prévue tienne dans la durée");
        _ctx.Note($"{Size(_s.Memory.Allocated)} réservés, {Size(_s.Committed)} à vérifier. Rien n'est encore vérifié");

        int slot = 0;
        bool all = true;
        foreach (var step in _plan.Mandatory)
        {
            if (Over) { all = false; break; }
            all &= Do(step, zone, slot);
            slot += step.Slots;
        }
        if (all) _s.Cycles = 1;

        // Le temps restant sert à des cycles facultatifs, sur toute la mémoire réservée : leur interruption n'enlève rien.
        var everywhere = RamPlan.Spread(_segs.Count, _segs.Count);
        for (int cycle = 0; !Over; cycle++)
        {
            _pass++;
            bool whole = true;
            foreach (var step in _plan.Extra(_opt.Seed, cycle)) { if (Over) { whole = false; break; } whole &= Do(step, everywhere, -1); }
            if (whole) _s.ExtraCycles++;
        }
    }

    IEnumerable<RamSlot> Slots(int planned)
    {
        foreach (var s in _plan.Mandatory)
            for (int k = 0; k < s.Slots; k++)
                yield return new(s.Name, s.Kind is RamStepKind.Permute ? RamSummary.Shuffled : (k == 0 ? s.Down1 : s.Down2) ? RamSummary.Descending : RamSummary.Up, k == 0 ? RamSummary.Straight : RamSummary.Opposite, true, planned, 0, 0);
    }

    // ---- Réservation, contrôle connu, mesure du débit

    bool Reserve()
    {
        _ctx.Step("Réservation de la mémoire");
        var (usable, available) = _host.Memory();
        var m = _s.Memory = new RamMemory { Installed = _host.Installed(), Usable = usable, Available = available, Margin = Margin, Floor = Floor, Lowest = available };
        long target = (long)Math.Min(Math.Max(0, available - Margin) * _opt.Share, _opt.MaxBytes);
        int wanted = (int)Math.Min(target / _bytes, int.MaxValue / 2);
        m.Target = wanted * _bytes;
        if (wanted < RamPlan.MinSegments) { Halt(RamSummary.Reserve, "Pas assez de mémoire libre pour tester la mémoire vive. Fermez des applications puis recommencez"); return false; }
        bool sized = _host.WorkingSet(m.Target + (256L << 20), m.Target + (1024L << 20)), locked = true;
        for (int i = 0; i < wanted && !Over; i++)
        {
            nint p = _host.Allocate(_bytes);
            if (p == 0) break;
            _segs.Add(p);
            if (locked && _host.Lock(p, _bytes)) m.Locked += _bytes; else locked = false;
            if (Pressed()) return false;
        }
        m.Allocated = _segs.Count * _bytes;
        _done = new ulong[_segs.Count]; _crossed = new bool[_segs.Count]; _retained = new bool[_segs.Count]; _writer = [.. Enumerable.Repeat(-1, _segs.Count)];
        // Le minimum est revérifié sur ce qui a vraiment été obtenu, pas sur ce qui avait été calculé.
        if (_segs.Count < RamPlan.MinSegments) { Halt(RamSummary.Reserve, $"Windows n'a accordé que {Size(m.Allocated)} sur {Size(m.Target)} demandés"); return false; }
        if (_segs.Count * 2 < wanted && _plan.MinShare > 0) _s.Missing.Add($"seulement {Size(m.Allocated)} réservés sur {Size(m.Target)} visés");
        else if (_segs.Count < wanted) _s.Limits.Add($"{Size(m.Allocated)} réservés sur {Size(m.Target)} visés");
        if (m.Locked < m.Allocated) _s.Limits.Add($"{Size(m.Allocated - m.Locked)} non verrouillés{(sized ? "" : ", Windows a refusé d'agrandir l'espace de travail")} : Windows a pu en déplacer une partie, leur présence continue en mémoire vive n'est pas garantie");
        return !Over;
    }

    bool Control()
    {
        long words = Math.Min(4099, _words);
        _ctx.Step("Contrôle de l'outil sur des données connues");
        if (RamKernels.SelfCheck((ulong*)_segs[0], words, _host.Oracle) is { } why)
        {
            _s.ReferenceFaults++;
            Halt(RamSummary.BadReference, $"les calculs de contrôle se contredisent avant tout essai ({why}) : verdict suspendu, processeur ou mémoire à vérifier autrement");
            return false;
        }
        return true;
    }

    /// Temps pour remplir puis relire deux fois un segment, par toute l'équipe. Hors couverture ; un écart vu ici est tout de même gardé.
    double Measure()
    {
        _ctx.Step("Mesure du débit");
        var few = RamPlan.Spread(_segs.Count, Math.Min(_segs.Count, 2 * Math.Min(RamPlan.MaxWorkers, Math.Max(1, _cores.Count))));
        var step = new RamStep(RamStepKind.Invert, new("adresse", 0, 8, false), Label: "mesure du débit");
        double from = _host.Now;
        Fill(step, few);
        Compare(step, few, 0, false, true, -2);
        Compare(step, few, ulong.MaxValue, false, true, -2);
        return (_host.Now - from) / few.Length;
    }

    // ---- Étapes

    bool Do(RamStep step, int[] zone, int slot)
    {
        _s.LastStep = $"{step.Name} sur {Size(zone.Length * _bytes)}";
        _ctx.Step(_s.LastStep);
        _step++;
        int extra = slot < 0 ? -1 : slot;
        switch (step.Kind)
        {
            case RamStepKind.Walk: return Walk(step);
            case RamStepKind.Permute: return Fill(step, zone) && Each(step, zone, true, extra, false, (p, i, report) => RamKernels.CheckPermuted(p, _words, step.Pattern, Index(i), report));
            case RamStepKind.Move:
                return Each(step, zone, false, -3, false, (p, i, _) => { RamKernels.Move(p, _words, step.Pattern, Index(i)); _host.Filled(step, i, (nint)p, _words); return 0; })
                    && Each(step, zone, true, extra, false, (p, i, report) => RamKernels.CheckMove(p, _words, step.Pattern, Index(i), report));
            case RamStepKind.Retain:
                if (!Fill(step, zone) || !Rest(step.Rest) || !Compare(step, zone, 0, step.Down1, true, extra) || !Rest(step.Rest) || !Compare(step, zone, ulong.MaxValue, step.Down2, true, extra < 0 ? -1 : extra + 1)) return false;
                foreach (int i in zone) _retained[i] = true;
                return true;
            default:
                return Fill(step, zone) && Compare(step, zone, 0, step.Down1, true, extra) && Compare(step, zone, ulong.MaxValue, step.Down2, true, extra < 0 ? -1 : extra + 1);
        }
    }

    ulong Index(int segment) => (ulong)segment * (ulong)_words;

    bool Fill(RamStep step, int[] zone) => Each(step, zone, false, -3, false, (p, i, _) =>
    {
        RamKernels.Fill(p, _words, step.Pattern, Index(i));
        if (_ctx.Inject && _injected.Segment < 0 && step.Pattern.Mix && i == zone[^1]) { _injected = (i, Math.Min(12345, _words - 1)); p[_injected.Word] ^= 1UL << 9; }
        _host.Filled(step, i, (nint)p, _words);
        return 0;
    });

    bool Compare(RamStep step, int[] zone, ulong flip, bool down, bool write, int slot) =>
        Each(step, zone, true, slot, write, (p, i, report) => RamKernels.Check(p, _words, step.Pattern, Index(i), flip, down, write, report), flip, down);

    /// Repos sans rien réécrire. L'arrêt et le manque de mémoire l'interrompent.
    bool Rest(double seconds)
    {
        double from = _host.Now, until = from + seconds;
        _ctx.Step($"Repos de {seconds:0} s avant relecture");
        while (!Over && !Pressed() && _host.Now < until) _host.Wait(Math.Min(until, _host.Now + 1));
        double real = _host.Now - from;
        _s.Rest += real;
        if (real < seconds - 0.01) return false; // arrondi binaire seulement
        _s.RetainedFor = _s.RetainedFor == 0 ? real : Math.Min(_s.RetainedFor, real);
        return true;
    }

    /// Trois fenêtres, au début, au milieu et à la fin de la réservation. Chaque mot y porte tour à tour chacun des 64 bits, puis chaque complément.
    bool Walk(RamStep step)
    {
        long size = Math.Min(_words, (16L << 20) / 8);
        (int Segment, long At)[] windows = [(0, 0), (_segs.Count / 2, (_words - size) / 2 & ~3L), (_segs.Count - 1, (_words - size) & ~3L)];
        var turns = new int[windows.Length];
        Team(step, (reader, _, next) =>
        {
            for (int k; (k = next()) < windows.Length;)
            {
                var (segment, at) = windows[k];
                var p = (ulong*)_segs[segment] + at;
                for (int turn = 0; turn < 64 && !Over; turn++)
                    for (int side = 0; side < 2; side++)
                    {
                        ulong flip = side == 0 ? 0 : ulong.MaxValue;
                        int t = turn;
                        long bad = Watch(step, reader, segment, side == 1, false, at, w => { ulong v = 1UL << ((int)w + t & 63) ^ flip; return (v, v); }, report => RamKernels.Walk(p, size, t, flip, () => _host.Filled(step, segment, (nint)p, size), report));
                        Interlocked.Add(ref _filled, size * 8);
                        Interlocked.Add(ref _compared, size * 8);
                        if (side == 1) turns[k]++;
                        _host.Worked();
                    }
            }
        });
        _s.WalkPositions = turns.Min();
        _s.WalkBytes = turns.Any(t => t == 64) ? turns.Count(t => t == 64) * size * 8 : 0;
        return turns.All(t => t == 64);
    }

    long _filled, _compared, _faults, _bits, _reference, _injections, _migrations, _reported;

    // ---- Équipe de lecteurs

    sealed class Reader { public required CoreInfo Core; public int Pin; public (int Group, int Logical) Seen; public bool Verified; }

    bool On(Reader r, (int Group, int Logical) seen) => r.Pin == 0 && seen.Group == r.Core.Group && seen.Logical is >= 0 and < 64 && (r.Core.Mask >> seen.Logical & 1) != 0;

    /// Au plus 16 cœurs à la fois. Sur une plus grosse machine, l'équipe tourne à chaque étape : tous les cœurs lisent tour à tour.
    void Team(RamStep step, Action<Reader, int, Func<int>> work)
    {
        int n = Math.Min(RamPlan.MaxWorkers, _cores.Count), from = _cores.Count > n ? _step * n % _cores.Count : 0;
        // Chaque lecteur a d'abord un segment à lui, puis les suivants vont au premier libre : aucun cœur, même lent à démarrer, ne reste sans rien lire.
        int next = Math.Min(RamPlan.MaxWorkers, _cores.Count) - 1;
        var team = Enumerable.Range(0, n).Select(k => _cores[(from + k) % _cores.Count]).ToList();
        Exception? broken = null;
        var threads = team.Select((c, rank) => new Thread(() =>
        {
            try
            {
                var r = new Reader { Core = c, Pin = _host.Pin(c) };
                r.Seen = _host.Where();
                r.Verified = On(r, r.Seen);
                bool first = true;
                work(r, rank, () => { if (!first) return Interlocked.Increment(ref next); first = false; return rank; });
            }
            catch (Exception e) { broken ??= e; _halt ??= "erreur interne"; }
        }) { IsBackground = true }).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());
        if (broken != null) throw new InvalidDataException($"Erreur interne pendant « {step.Name} » : {broken.Message}");
    }

    delegate long SegmentWork(ulong* p, int segment, RamKernels.Mismatch report);

    /// Une passe sur la zone. slot : relecture obligatoire (0 et plus), facultative (-1), hors couverture (-2) ou écriture (-3). Vrai si chaque segment est terminé.
    bool Each(RamStep step, int[] zone, bool compares, int slot, bool writes, SegmentWork act, ulong flip = 0, bool down = false)
    {
        int finished = 0, team = Math.Min(RamPlan.MaxWorkers, _cores.Count), turn = _shift++;
        // Lecteurs croisés : chaque cœur reçoit d'avance ses segments, décalés d'un cran à chaque passe. Le lecteur n'est alors jamais celui qui vient d'écrire.
        bool cross = step.Cross && team > 1;
        long seen = 0;
        Team(step, (r, mine, next) =>
        {
            for (int k = 0; ; k++)
            {
                // Une fois le temps écoulé, plus aucun segment ne commence : un segment sauté n'est jamais compté.
                if (Over || Pressed()) return;
                int at = cross ? k * team + (mine + turn) % team : next();
                if (at >= zone.Length) { if (cross && k * team >= zone.Length) return; if (!cross) return; continue; }
                int i = zone[at];
                var p = (ulong*)_segs[i];
                if (!compares) { act(p, i, (_, _, _, _, _) => { }); _writer[i] = r.Verified ? r.Core.Index : -1; Interlocked.Add(ref _filled, _bytes); }
                else
                {
                    long bad = Watch(step, r, i, flip != 0, down, 0, w => Expect(step, i, w, flip), report => act(p, i, report));
                    Interlocked.Add(ref seen, bad);
                    Interlocked.Add(ref _compared, slot == -2 ? 0 : _bytes);
                    if (slot != -2) _done[i] |= slot < 0 ? Extra : 1UL << slot;
                    if (r.Verified && _writer[i] >= 0 && _writer[i] != r.Core.Index && slot != -2) _crossed[i] = true;
                    if (writes) { _writer[i] = r.Verified ? r.Core.Index : -1; Interlocked.Add(ref _filled, _bytes); }
                    lock (_readers) { var x = _readers.GetValueOrDefault(r.Core.Index, (r.Core.Label, true, 0, 0)); _readers[r.Core.Index] = (x.Item1, x.Item2 && r.Verified, x.Item3 + 1, x.Item4 + bad); }
                }
                Interlocked.Increment(ref finished);
                _host.Worked();
            }
        });
        if (slot >= 0) _s.Slots[slot] = _s.Slots[slot] with { Done = finished, Faults = _s.Slots[slot].Faults + seen };
        return finished == zone.Length;
    }

    (ulong, ulong) Expect(RamStep step, int segment, long word, ulong flip)
    {
        if (step.Kind == RamStepKind.Move && word >= _words / 2)
        {
            foreach (var (from, to, n) in RamKernels.Blocks(_words))
                if (word >= to && word < to + n) { ulong at = Index(segment) + (ulong)(from + word - to); return (RamKernels.Value(step.Pattern, at), RamKernels.Reference(step.Pattern, at)); }
            return (RamKernels.Sentinel(word), RamKernels.Sentinel(word));
        }
        ulong i = Index(segment) + (ulong)word;
        return (RamKernels.Value(step.Pattern, i) ^ flip, RamKernels.Reference(step.Pattern, i) ^ flip);
    }

    // ---- Écarts

    /// Compare un segment en gardant chaque première observation. Le segment n'appartient qu'à ce lecteur jusqu'à la fin : aucun autre fil n'y écrit.
    long Watch(RamStep step, Reader r, int segment, bool inverted, bool down, long window, Func<long, (ulong, ulong)> expect, Func<RamKernels.Mismatch, long> compare)
    {
        List<RamFault>? found = null;
        int seen = 0, asked = 0;
        long real = 0;
        long bad = compare((at, word, got, want, vanished) =>
        {
            bool injected = segment == _injected.Segment && window + word == _injected.Word;
            var (a, b) = expect(word);
            bool valid = a == want && b == want;
            if (injected) Interlocked.Increment(ref _injections);
            else if (!valid) { Interlocked.Increment(ref _reference); Halt(RamSummary.BadReference, "la valeur attendue, recalculée, a changé pendant l'essai : verdict suspendu, l'écart n'est pas attribué à la mémoire"); }
            else { real++; Interlocked.Increment(ref _faults); Interlocked.Add(ref _bits, vanished ? 0 : BitOperations.PopCount(got ^ want)); }
            if (++seen > PerSegment || Interlocked.Increment(ref _details) > MaxDetails) return;
            _host.Suspect((nint)at);
            var now = _host.Where();
            var f = new RamFault
            {
                Id = _details, Origin = injected ? CpuFault.Injection : valid ? CpuFault.Divergence : DiskFault.Reference, Engine = EngineName, Profile = _plan.Name, Session = _s.Session, Seed = _opt.Seed,
                Phase = step.Name, Motif = step.Pattern.Name, Pass = _pass, Down = down, Inverted = inverted, At = _host.Now, Segment = segment, Word = (long)Index(segment) + window + word,
                Expected = want.ToString("X16"), Obtained = vanished ? "" : got.ToString("X16"), Xor = vanished ? "" : (got ^ want).ToString("X16"), Bits = vanished ? 0 : BitOperations.PopCount(got ^ want), Vanished = vanished,
                Nature = step.Kind == RamStepKind.Move && !vanished ? RamKernels.MoveNature(_words, step.Pattern, Index(segment), word, got) : "", ReferenceValid = valid,
                Asked = r.Core.Index, PinResult = r.Pin, SeenGroup = now.Group, SeenLogical = now.Logical, Located = r.Verified && On(r, now),
                Same = State(RamKernels.Reread(at), got, want),
            };
            if (f.Located) (f.Core, f.Where) = (r.Core.Index, r.Core.Label);
            if (asked++ < WitnessPerSegment && r.Verified) Witness(f, r.Core, (nint)at, got, want);
            (found ??= []).Add(f);
            Interlocked.Increment(ref _reported);
            _ctx.Error("ram", RamText.Fault(f), f.Core, ram: f);
        });
        // Fin du segment : si le fil a changé de cœur entre-temps, plus personne n'est désigné.
        var end = _host.Where();
        if (r.Verified && !On(r, end))
        {
            Interlocked.Increment(ref _migrations);
            r.Verified = false;
            foreach (var f in found ?? []) if (f.Located) { (f.Located, f.Core, f.Where, f.SeenGroup, f.SeenLogical) = (false, -1, "", end.Group, end.Logical); _ctx.Send(new Msg { T = "replay", RamFault = f, Text = RamText.Fault(f) }); }
        }
        return real;
    }

    static Reread State(ulong value, ulong got, ulong want) => value == want ? Reread.Correct : value == got ? Reread.SameWrong : Reread.OtherWrong;

    /// Relecture de la même adresse par un autre cœur physique dont le placement est vérifié. Bornée en nombre et en temps.
    void Witness(RamFault f, CoreInfo reader, nint at, ulong got, ulong want)
    {
        if (Interlocked.Increment(ref _witnesses) > MaxWitnesses || _cores.Count < 2) return;
        var other = _cores[(_cores.FindIndex(c => c.Index == reader.Index) + 1 + f.Id % (_cores.Count - 1)) % _cores.Count];
        if (other.Index == reader.Index) other = _cores.First(c => c.Index != reader.Index);
        (bool Sure, ulong Value) seen = default;
        var t = new Thread(() =>
        {
            var r = new Reader { Core = other, Pin = _host.Pin(other) };
            bool before = On(r, _host.Where());
            ulong v = RamKernels.Reread((ulong*)at);
            seen = (before && On(r, _host.Where()), v);
        }) { IsBackground = true };
        t.Start();
        if (!t.Join(500)) { lock (_gate) _late.Add(t); return; }
        if (!seen.Sure) return; // placement incertain : ce ne serait pas un contrôle indépendant
        (f.Witness, f.WitnessWhere) = (State(seen.Value, got, want), other.Label);
    }

    // ---- Fin

    void Halt(string end, string why)
    {
        lock (_gate)
        {
            if (_halt != null) return;
            _halt = end;
            _s.Missing.Insert(0, why);
        }
    }

    /// Mémoire disponible sous le plancher : l'essai s'arrête plutôt que de pousser Windows à écrire sur le disque.
    bool Pressed()
    {
        long now = _host.Memory().Available;
        lock (_gate) if (now < _s.Memory.Lowest) _s.Memory.Lowest = now;
        if (now >= Floor) return false;
        Halt(RamSummary.Pressure, $"il ne restait que {Size(Math.Max(0, now))} de mémoire disponible : essai arrêté pour ne pas gêner Windows");
        return true;
    }

    RamSummary Conclude()
    {
        var s = _s;
        s.Elapsed = _host.Now;
        (s.Filled, s.Compared, s.Faults, s.FaultBits, s.Injected, s.Migrations) = (_filled, _compared, _faults, _bits, _injections, _migrations);
        s.ReferenceFaults += _reference;
        s.Omitted = Math.Max(0, _faults + _reference + _injections - _reported);
        int slots = s.Slots.Count;
        ulong full = slots == 0 ? 0 : (1UL << slots) - 1;
        s.Memory.Allocated = _segs.Count * _bytes;
        s.Distinct = _done.LongCount(d => d != 0) * _bytes;
        s.Full = full == 0 ? 0 : _done.LongCount(d => (d & full) == full) * _bytes;
        s.Crossed = _crossed.LongCount(x => x) * _bytes;
        s.Retained = _retained.LongCount(x => x) * _bytes;
        s.Readers = [.. _readers.OrderBy(r => r.Key).Select(r => new RamReader(r.Key, r.Value.Label, r.Value.Verified, r.Value.Segments, r.Value.Faults))];

        bool walk = _plan.Mandatory.Any(m => m.Kind == RamStepKind.Walk), cross = _plan.Mandatory.Any(m => m.Cross);
        var open = s.Slots.Where(x => !x.Complete).ToList();
        bool reached = open.Count == 0 && slots > 0 && (!walk || s.WalkPositions == 64);
        s.End = _halt ?? (_ctx.Stop && s.Elapsed < _plan.Seconds ? RamSummary.Stopped : reached ? RamSummary.Done : RamSummary.Deadline);
        if (_plan.Mode == "full")
        {
            if (_halt == null)
            {
                if (s.Distinct == 0) s.Missing.Add($"{Size(s.Memory.Allocated)} réservés, aucune zone vérifiée");
                else s.Missing.AddRange(open.Take(6).Select(x => $"{x.Label} : {Size(x.Done * _bytes)} sur {Size(x.Planned * _bytes)}"));
                if (s.Distinct > 0 && open.Count > 6) s.Missing.Add($"et {open.Count - 6} autres étapes");
                if (s.Distinct > 0 && walk && s.WalkPositions < 64) s.Missing.Add($"bits mobiles : {s.WalkPositions} positions sur 64");
            }
            if (_ctx.Inject && _injections == 0) s.Missing.Add("erreur volontaire prévue, mais non retrouvée");
        }
        if (cross && s.Crossed < s.Committed) s.Limits.Add(s.Readers.Count(r => r.Verified) < 2 ? "Lecteurs croisés non garantis : moins de deux cœurs au placement vérifié" : $"Lecteurs croisés : {Size(s.Crossed)} relus par un autre cœur vérifié");
        if (s.Readers.Any(r => !r.Verified)) s.Limits.Add($"Placement non vérifié pour {s.Readers.Count(r => !r.Verified)} lecteur(s) sur {s.Readers.Count} : leurs écarts ne désignent aucun cœur");
        s.Complete = _plan.Mode switch
        {
            "full" => s.End == RamSummary.Done && s.Missing.Count == 0,
            // Charge combinée : une passe entière au moins, jusqu'à l'échéance. Carte mère : phases courtes, arrêtées par le coordinateur.
            "load" => s.End == RamSummary.Done && s.Slots.All(x => x.Complete),
            _ => _halt == null && s.Compared > 0,
        };
        s.Credit = s.Complete && s.Mode == "full" && s.Faults + s.ReferenceFaults + s.Injected == 0 && !s.Technical && !s.Simulated ? s.Planned : 0;
        _ctx.Note(RamText.Short(s));
        return s;
    }

    static string Size(long b) => DiskSummary.Size(b);
}
