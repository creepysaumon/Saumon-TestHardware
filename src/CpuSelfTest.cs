// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Saumon.Core;
using Saumon.Workers;

namespace Saumon;

/// Suites du test processeur : processeurs, horloge, affinité et sorties de processus simulés. Aucune charge longue.
static class CpuSelfTest
{
    // ---- Doubles de test.

    /// Horloge virtuelle par fil : chaque bloc coûte un temps fixe, une heure de test dure une seconde.
    sealed class SimEnv(WorkerContext ctx) : CpuEnv(ctx)
    {
        readonly WorkerContext _ctx = ctx;
        readonly ThreadLocal<double> _t = new();
        readonly ThreadLocal<CpuTarget?> _on = new();
        double _max;
        public double Cost = 0.03, ExchangeCost = 1, StopAt = double.MaxValue, Late;
        public Func<CpuTarget, int> Refuse = _ => 0;
        public Func<CpuTarget, bool> Elsewhere = _ => false;
        public Func<Kernel, BlockKey, CpuTarget, double, Mismatch?> Wrong = (_, _, _, _) => null;

        public override double Now { get { if (_t.Value >= StopAt) _ctx.Stop = true; return _t.Value; } }
        public override void Wait(double until) { if (until > _t.Value) _t.Value = until + Late; }
        public override int Pin(CpuTarget t) { int e = Refuse(t); if (e == 0) _on.Value = t; return e; }
        public override (ushort, int) Observed() => _on.Value is { } t && !Elsewhere(t) ? (t.Core.Group, t.Logical) : ((ushort)0, -1);
        public override Mismatch? Execute(Kernel k, Scratch s, BlockKey key)
        {
            double at = _t.Value;
            _t.Value += Cost;
            return s.Alter != null ? k.Run(s, key) : Wrong(k, key, _on.Value!, at); // une simulation passe par le vrai calcul et le vrai comparateur
        }
        public override void Enter(double start) => _t.Value = start;
        public override void Leave() { lock (_t) _max = Math.Max(_max, _t.Value); }
        public override void Sync() => _t.Value = Math.Max(_t.Value, _max);
        public override void Charge() => _t.Value += ExchangeCost;
    }

    sealed record Outcome(CpuSummary Sum, List<Msg> Messages, CpuEngine Engine)
    {
        public List<Msg> Errors => Messages.Where(m => m.T == "error").ToList();
        public bool Green(int core) => Messages.Any(m => m.T == "core" && m.Core == core && m.State == "ok");
    }

    static Outcome Simulate(List<CoreInfo> cores, double seconds, Action<SimEnv>? setup = null, bool all = false, bool inject = false, bool partial = false, ReplayRequest? replay = null)
    {
        using var flow = new MemoryStream();
        using var ctx = new WorkerContext([$"seconds={seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)}", .. inject ? ["inject"] : Array.Empty<string>()], flow);
        var env = new SimEnv(ctx);
        setup?.Invoke(env);
        var plan = CpuPlan.Build(seconds, all, cores.Count, cores.Any(c => c.Targets().Count > 1), partial);
        var engine = new CpuEngine(ctx, env, cores, plan, 42, 16UL << 30);
        var sum = replay == null ? engine.Run() : engine.Replay(replay);
        ctx.Progress();
        return new(sum, Encoding.UTF8.GetString(flow.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => Msg.Parse(l)!).ToList(), engine);
    }

    /// Bilan complet du vrai moteur, avec une horloge simulée : aucune charge réelle.
    internal static CpuSummary Sample(int seconds) => Simulate(Hybrid, seconds).Sum;

    static byte[] Native(params (byte Eff, ushort Group, ulong Mask)[] cores)
    {
        var b = new byte[48 * cores.Length];
        for (int i = 0; i < cores.Length; i++)
        {
            var r = b.AsSpan(48 * i);
            BinaryPrimitives.WriteInt32LittleEndian(r[4..], 48);
            r[9] = cores[i].Eff;
            BinaryPrimitives.WriteUInt16LittleEndian(r[30..], 1);
            BinaryPrimitives.WriteUInt64LittleEndian(r[32..], cores[i].Mask);
            BinaryPrimitives.WriteUInt16LittleEndian(r[40..], cores[i].Group);
        }
        return b;
    }
    static List<CoreInfo> Topology(bool hybrid, params (byte Eff, ushort Group, ulong Mask)[] cores) => Saumon.Native.ParseCores(Native(cores), hybrid);
    static (byte, ushort, ulong)[] Smt(int cores, byte eff = 0, ushort group = 0, int from = 0) => Enumerable.Range(0, cores).Select(i => (eff, group, 3UL << (from + 2 * i))).ToArray();
    static (byte, ushort, ulong)[] Plain(int cores, byte eff = 0, ushort group = 0, int from = 0) => Enumerable.Range(0, cores).Select(i => (eff, group, 1UL << (from + i))).ToArray();
    static List<CoreInfo> Hybrid => Topology(true, [.. Smt(8, 1), .. Plain(16, 0, 0, 16)]);

    static bool Throws<E>(Action a) where E : Exception { try { a(); return false; } catch (E) { return true; } }

    public static void Run(Action<string, bool> check)
    {
        References(check);
        Altered(check);
        Topologies(check);
        Planning(check);
        Selector(check);
        Concurrency(check);
        Protocol(check);
        History(check);
        ReplayAndArguments(check);
        Reports(check);
        Coverage(check);
    }

    // ---- Références.

    static void References(Action<string, bool> check)
    {
        ulong Xor(int k) => CpuVectors.Int64States[4 * k] ^ CpuVectors.Int64States[4 * k + 1] ^ CpuVectors.Int64States[4 * k + 2] ^ CpuVectors.Int64States[4 * k + 3];
        check("CPU, référence : signatures entières historiques", Xor(0) == 0x6C2A2EE2E08D4D1D && Xor(1) == 0x3298B4A24B120744 && Xor(2) == 0x78ECD9DADEEC2C46 && Xor(5) == 0x2CE354E216967B81);
        check("CPU, référence : empreinte de la source historique", BitConverter.ToUInt64(CpuVectors.ShaSource) == 0xE1D287EB9389E170 && Scratch.Source.Length == 262_144);
        var s = new Scratch(true, Scratch.Large);
        foreach (var k in CpuKernels.All.Where(k => k.Family != Family.Exchange))
        {
            if (!k.Supported()) { check($"CPU, calcul {k.Id} : non pris en charge ici", true); continue; }
            var m = Enumerable.Range(0, 4).Select(i => k.Run(s, new(42, i))).FirstOrDefault(x => x != null);
            check($"CPU, calcul {k.Id} ({k.Path}) : quatre blocs justes" + (m == null ? "" : $" [{m}]"), m == null);
        }
        double x = 1 + Math.ScaleB(1, -27), y = 1 - Math.ScaleB(1, -27), p = x * y;
        float fx = 1 + MathF.ScaleB(1, -13), fy = 1 - MathF.ScaleB(1, -13), fp = fx * fy;
        check("CPU, référence : un ou deux arrondis donnent bien deux résultats", p - 1 == 0 && Math.FusedMultiplyAdd(x, y, -1) == -Math.ScaleB(1, -54) && fp - 1 == 0 && MathF.FusedMultiplyAdd(fx, fy, -1) == -MathF.ScaleB(1, -26));

        static Vote.Outcome V(ulong? known, params ulong?[] votes) => Vote.Count(votes.Select((v, i) => new Ballot(i, true, v)).ToList(), known);
        check("CPU, vote 3 contre 2 : majorité", V(null, 1, 1, 1, 2, 2) is { Value: 1, Votes: 3, Dissent.Count: 2 });
        check("CPU, vote 2 contre 2 : rien", V(null, 1, 1, 2, 2).Value == null);
        check("CPU, vote 2, 2, 1 : rien, quel que soit l'ordre", V(null, 1, 1, 2, 2, 3).Value == null && V(null, 3, 2, 2, 1, 1).Value == null);
        check("CPU, vote : cinq exceptions ne font pas une valeur", V(null, null, null, null, null, null) is { Value: null, Abstained.Count: 5 });
        check("CPU, vote : la majorité se compte sur les cœurs choisis, pas sur les voix", V(null, 1, 1, null, null, null).Value == null && V(null, 1, 1, 1, null, null).Value == 1);
        check("CPU, vote : un cœur seul ne suffit pas", V(null, 1).Value == null && Vote.Count([new(0, true, 1), new(0, true, 1), new(0, true, 1)]).Value == null);
        check("CPU, vote : une cible non placée ne vote pas", Vote.Count([new(0, true, 1), new(1, false, 1), new(2, false, 1)]).Value == null);
        check("CPU, vote : 0xBAD est une valeur comme une autre", V(null, 0xBAD, 0xBAD, 1) is { Value: 0xBAD, Dissent.Count: 1 });
        check("CPU, vote : la majorité ne l'emporte jamais sur une valeur connue", V(7, 1, 1, 1, 1, 7) is { Value: 7, Votes: 1, Dissent.Count: 4 });

        var same = Simulate(Hybrid, 120, e => e.Wrong = (k, _, _, _) => k.Id == "fp32-v1" ? new("x", "A", "B") : null);
        check("CPU, référence contredite partout de la même façon : non concluant, aucun cœur accusé", same is { Sum: { Complete: false, Faults: 0, Credit: 0 } } && same.Sum.Missing.Any(m => m.Contains("Référence indécidable")));
        var alone = Simulate(Hybrid, 120, e => e.Wrong = (k, _, t, at) => k.Id == "fp32-v1" && t.Core.Index == 0 && at < 2 ? new("x", "A", "B") : null);
        check("CPU, contrôle connu raté par un seul cœur : écart sur ce cœur", alone.Sum.Faults >= 1 && alone.Errors.All(m => m.Core == 0) && alone.Sum.Credit == 0);
    }

    // ---- Données altérées : chaque cas traverse le vrai comparateur.

    static void Altered(Action<string, bool> check)
    {
        var s = new Scratch(true, Scratch.Large);
        Mismatch? Run(string id, Alter? alter, long block = 0)
        {
            var k = CpuKernels.All.First(k => k.Id == id);
            if (!k.Supported()) return null;
            s.Alter = alter;
            try { return k.Run(s, new(42, block)); } finally { s.Alter = null; }
        }
        void Seen(string name, string id, Alter alter, Func<Mismatch, bool> expect, long block = 0)
        {
            if (!CpuKernels.All.First(k => k.Id == id).Supported()) { check($"CPU, {name} : non pris en charge ici", true); return; }
            var m = Run(id, alter, block);
            check($"CPU, {name}" + (m == null ? " [non vu]" : ""), m != null && expect(m) && Run(id, null, block) == null);
        }
        static Alter Bit(int at, byte mask) => r => r[at] ^= mask;
        Seen("bit d'un entier", "int64-v1", Bit(23 * 8 + 3, 0x10), m => m.Place == "état w après 700000 tours" && m.Xor == "0000000010000000");
        Seen("retenue d'un entier 32 bits", "int32-v1", Bit((9 + 4) * 4, 1), m => m.Place == "retenues après 65 tours");
        Seen("opération 64 bits", "int64-ops-v1", Bit((8 * 130 + 1) * 8, 4), m => m.Place == "produit, moitié haute, couple 130");
        Seen("voie d'un vecteur AVX2", "simd-avx2-v1", Bit((17 * 8 + 5) * 4, 1), m => m.Place == "voie 5 du vecteur 17" && m.Xor == "00000001");
        Seen("voie d'un vecteur SSE2", "simd-sse2-v1", Bit((200 * 4 + 2) * 4, 1), m => m.Place == "voie 2 du vecteur 200");
        Seen("voie flottante 64 bits", "fp64-fma-v1", Bit(22 * 8, 1), m => m.Place.StartsWith("voie 2 du vecteur 5"));
        Seen("voie flottante 32 bits", "fp32-v1", Bit(79 * 4, 1), m => m.Place.StartsWith("voie 7 du vecteur 9"));
        Seen("infini inattendu", "fp64-v1", r => MemoryMarshal.Cast<byte, double>(r)[3] = double.PositiveInfinity, m => m.Kind.Contains("non finie"));
        Seen("dernier octet SHA", "sha256-v1", Bit(31, 0x80), m => m.Place == "octet 31 sur 32" && m.Expected.Length == 2);
        Seen("case d'une matrice", "matrice-sse2-v1", Bit((31 * 32 + 7) * 4 + 3, 0x80), m => m.Place == "ligne 31, colonne 7");
        Seen("octet décompressé", "zlib-v1", Bit(262_143, 1), m => m.Place == "octet 262143");
        for (int kind = 0; kind < 3; kind++) Seen($"octet décompressé, cas {kind}", "zlib-cas-v1", Bit(100_000, 1), m => m.Place == "octet 100000", kind);
        Seen("doublon du tri", "tri-cas-v1", r => { var k = MemoryMarshal.Cast<byte, ulong>(r); int i = 1; while (k[i] == k[i - 1]) i++; k[i] = k[i - 1]; }, m => m.Kind == "clé triée");
        for (int kind = 0; kind < 4; kind++) Seen($"tableau trié mais faux, cas {kind}", "tri-cas-v1", r => r.Clear(), m => m.Kind == "clé triée", kind);
        Seen("tri historique", "tri-v1", r => r.Clear(), m => m.Kind.StartsWith("signature"));
        Seen("parcours mémoire", "parcours-moyen-v1", Bit(16, 1), m => m.Kind.Contains("passager"));
        Seen("arrondi", "arrondi-v1", Bit(90 * 8, 1), m => m.Kind.StartsWith("FP32"));

        check("CPU, échange : 64 messages justes puis un mot altéré, vu par le consommateur", Exchange(null) == null && Exchange(Bit(300 * 8, 2)) is { Place: "message 0, mot 300", Xor: "0000000000000002" });
        static Mismatch? Exchange(Alter? alter)
        {
            var link = new Channel();
            Mismatch? seen = null;
            var t = new Thread(() =>
            {
                var b = new Scratch(false, 0) { Alter = alter == null ? null : new Once(alter).Apply };
                if (link.Next(0, () => false) == 1) link.Run(false, 1, b, new(42, 5), () => false, out seen);
            }) { IsBackground = true };
            t.Start();
            link.Announce(1);
            bool done = link.Run(true, 1, new Scratch(false, 0), new(42, 5), () => false, out _);
            t.Join();
            return done ? seen : new("échange inachevé", "", "");
        }
        var gone = new Channel { Broken = true };
        check("CPU, échange : partenaire parti, pas d'attente sans fin ni de corruption annoncée", !gone.Run(true, 1, s, new(42, 5), () => false, out var none) && none == null && !gone.Late);
    }
    sealed class Once(Alter alter) { bool _done; public void Apply(Span<byte> r) { if (!_done) { _done = true; alter(r); } } }

    // ---- Topologies.

    static void Topologies(Action<string, bool> check)
    {
        var one = Topology(false, Plain(1)); var smt = Topology(false, Smt(4)); var big = Topology(false, Smt(16));
        check("CPU, topologie 1 cœur, 1 fil", one is [{ Label: "Cœur 0", Short: "0" }] && one[0].Targets().Count == 1);
        check("CPU, topologie 4 cœurs, 8 fils", smt.Count == 4 && smt[3].Targets() is [{ Logical: 6, Rank: 0, Label: "Cœur 3, CPU 6" }, { Logical: 7, Rank: 1, Label: "Cœur 3, CPU 7" }]);
        check("CPU, topologie hybride 24 cœurs, 32 fils", Hybrid.Count == 24 && Hybrid.Sum(c => c.Targets().Count) == 32 && Hybrid[0].Label == "Cœur 0 (P)" && Hybrid[8] is { Short: "E8" } e && e.Targets()[0].Logical == 16);
        check("CPU, topologie homogène 16 cœurs, 32 fils : ni P ni E", big.Count == 16 && big.All(c => c.Class == ""));
        check("CPU, deux classes sans indication d'Intel : pas d'étiquette P ou E", Topology(false, [.. Plain(2, 1), .. Plain(2, 0, 0, 2)])[0].Label == "Cœur 0 (classe 1)");
        check("CPU, trois classes conservées", Topology(true, [.. Plain(1, 2), .. Plain(1, 1, 0, 1), .. Plain(1, 0, 0, 2)]).Select(c => c.Class).SequenceEqual(["classe 2", "classe 1", "classe 0"]));
        var two = Topology(false, [.. Smt(32), .. Smt(32, 0, 1)]);
        check("CPU, 128 processeurs logiques sur deux groupes", two.Sum(c => c.Targets().Count) == 128 && two[32].Targets()[1] is { Logical: 1, Id: "1:1", Label: "Cœur 32, CPU 1 du groupe 1" } && two.SelectMany(c => c.Targets()).Select(t => t.Id).Distinct().Count() == 128);
        var holes = Topology(false, (0, 0, 0b101), (0, 0, 0b1010), (0, 0, 1UL << 63));
        check("CPU, masques troués et bit 63", holes[0].Targets().Select(t => t.Logical).SequenceEqual([0, 2]) && holes[2].Targets()[0].Logical == 63);
        check("CPU, masque vide, cœur en double ou données tronquées : refus", Throws<InvalidDataException>(() => Topology(false, (0, 0, 0))) && Throws<InvalidDataException>(() => Topology(false, (0, 0, 1), (0, 0, 3)))
            && Throws<InvalidDataException>(() => Saumon.Native.ParseCores(Native((0, 0, 1)).AsSpan(0, 40), false)) && Throws<InvalidDataException>(() => Saumon.Native.ParseCores([], false)));
        foreach (var (name, cores) in new[] { ("1/1", one), ("4/8", smt), ("24/32", Hybrid), ("16/32", big), ("64/128", two), ("troué", holes) })
        {
            var r = Simulate(cores, 120);
            check($"CPU, passage complet simulé sur {name}" + string.Concat(r.Sum.Missing.Select(m => $" [{m}]")), r.Sum is { Complete: true, Credit: 120, Faults: 0 } && cores.All(c => r.Green(c.Index)));
        }
        check("CPU : chaque calcul terminé est signalé au parcours carte mère", Simulate(one, 120).Messages.Last(m => m.T == "progress").Beat > 0);
        check("CPU, un seul cœur : échanges sans objet", Simulate(one, 120).Sum.Families.Last() is { State: CpuSummary.NotApplicable, Blocks: 0 });

        int tries = 0;
        var refused = Simulate(Hybrid, 120, e => e.Refuse = t => t.Logical == 3 ? Interlocked.Increment(ref tries) is var _ ? 87 : 0 : 0);
        int told = refused.Messages.FindIndex(m => m.T == "note" && m.Text.Contains("Cœur 1 (P), CPU 3") && m.Text.Contains("87"));
        check("CPU, affinité refusée sur un des deux fils : deux essais à chaque fois, une seule mention, pas de crédit", tries > 0 && tries % 2 == 0 && refused.Sum is { Complete: false, Credit: 0, Faults: 0 } && told > 0 && refused.Messages.Count(m => m.T == "note" && m.Text.Contains("CPU 3 :")) == 1);
        check("CPU, affinité refusée : le cœur n'est plus vert après le refus, les autres le restent", !refused.Messages.Skip(told).Any(m => m is { T: "core", Core: 1, State: "ok" }) && refused.Sum.Cores[1].State != CpuSummary.Clean && refused.Green(2));
        var shut = Simulate(Hybrid, 120, e => e.Refuse = t => t.Core.Index == 1 ? 87 : 0);
        check("CPU, cœur entièrement refusé : jamais vert, aucun bloc compté", !shut.Green(1) && shut.Sum is { Complete: false, Credit: 0, Faults: 0 } && shut.Sum.Cores[1] is { Solo: 0, Together: 0, Return: 0, State: CpuSummary.NotRun });
        var moved = Simulate(Hybrid, 120, e => { bool late = false; e.Elsewhere = t => t.Logical == 20 && Volatile.Read(ref late); e.Wrong = (_, _, t, _) => { if (t.Logical == 20) Volatile.Write(ref late, true); return null; }; });
        check("CPU, fil déplacé par Windows : blocs non crédités", moved.Sum is { Complete: false, Credit: 0 } && moved.Sum.Limits.Any(l => l.Contains("hors de la cible")));
        var blur = Simulate(Hybrid, 120, e => { e.Elsewhere = t => t.Logical == 21 && e.Now > 60; e.Wrong = (_, _, t, at) => t.Logical == 21 && at > 60 ? new("x", "A", "B") : null; });
        check("CPU, écart sans placement certain : gardé, cœur non désigné, pas de rejeu inventé", blur.Sum.Faults > 0 && blur.Errors.All(m => m.Core == -1 && m.Text.StartsWith("Cœur non identifié")) && blur.Engine.Faults.All(f => !f.Located && f.Command == ""));
    }

    // ---- Planification, sur horloge simulée.

    static void Planning(Action<string, bool> check)
    {
        foreach (int s in CpuPlan.Durations)
        {
            var r = Simulate(Hybrid, s);
            var solo = r.Sum.Cores.Select(c => c.Solo).ToList();
            check($"CPU, {r.Sum.Profile} simulé : complet à l'échéance, durée acquise une seule fois" + string.Concat(r.Sum.Missing.Select(m => $" [{m}]")),
                r.Sum is { Complete: true, Faults: 0 } && r.Sum.Credit == s && Math.Abs(r.Sum.Elapsed - s) < 1 && r.Sum.Phases.All(p => Math.Abs(p.Actual - p.Planned) < 3 || p.Name.StartsWith("Préparation")));
            check($"CPU, {r.Sum.Profile} simulé : rotation équitable et chaque cœur revu", solo.Min() * 2 >= solo.Max() && r.Sum.Cores.All(c => c.Together > 0 && (s == 120 || c.Return > 0)));
        }
        var plan = CpuPlan.Build(1800, false, 24, true);
        double Sum(Phase p) => plan.Windows.Where(w => w.Phase == p).Sum(w => w.Weight);
        bool Near(double a, double b) => Math.Abs(a - b) < 1e-6;
        check("CPU, Étendu : 8 + 450 + 210 + 480 + 180 + 300 + 172 = 1 800 s", Near(plan.Preparation, 8) && Near(Sum(Phase.Solo), 450) && Near(Sum(Phase.Physical), 210) && Near(Sum(Phase.Logical), 480) && Near(Sum(Phase.Mixed), 180) && Near(Sum(Phase.Transitions), 300) && Near(Sum(Phase.Return), 172));
        check("CPU, Étendu : deux rotations de 225 s, la seconde sur le frère SMT et dans un autre ordre", plan.Windows.Where(w => w is { Phase: Phase.Solo, Rank: 0 }).Sum(w => w.Weight) is var first && Near(first, 225) && plan.Windows.Single(w => w is { Phase: Phase.Solo, Rank: 1 }) is { Order: 2 } second && Near(second.Weight, 225));
        check("CPU, Étendu : 240 s vectorielles, 240 s variées, trois cadences de 100 s", plan.Windows.Where(w => w.Phase == Phase.Logical).Select(w => w.Weight).All(w => Near(w, 240))
            && plan.Windows.Where(w => w.Phase == Phase.Transitions).GroupBy(w => (w.Cadence!.Work, w.Cadence.Rest)).Select(g => g.Sum(w => w.Weight)).ToList() is { Count: 3 } beats && beats.All(b => Near(b, 100)));
        check("CPU, retour en solo : mêmes blocs que la première passe", plan.Windows[^1].FirstBlock == plan.Windows[0].FirstBlock && plan.Windows.Skip(1).SkipLast(1).All(w => w.FirstBlock != 0));
        foreach (int s in CpuPlan.Durations) { var p = CpuPlan.Build(s, false, 24, true); check($"CPU, plan de {s} s : total exact", Near(p.Preparation + p.Windows.Sum(w => w.Weight), s)); }
        plan.Schedule(1);
        bool early = Near(plan.Windows[0].Start, 1) && plan.Windows[^1].End == 1800 && plan.Windows[0].End - plan.Windows[0].Start > plan.Windows[0].Weight;
        plan.Schedule(300);
        check("CPU, préparation courte ou débordante : temps réparti, aucune phase sacrifiée", early && plan.Windows[^1].End == 1800 && plan.Windows.All(w => Near((w.End - w.Start) / w.Weight, 1500 / 1792.0)));
        var slow = Simulate(Hybrid, 120, e => e.Cost = 0.4);
        check("CPU, préparation qui déborde de trois fois : les derniers cœurs restent testés", slow.Sum.Phases[0].Actual > 9 && slow.Sum.Cores.All(c => c.Solo > 0) && slow.Sum.Elapsed < 122);

        var c = new Cadence(0.2, 0.2);
        check("CPU, cadence : travail, repos, puis cycle suivant", c.At(0, 0, 1) is { Act: Act.Any, Cycle: 0 } && c.At(0.25, 0, 1) is { Act: Act.Rest, Until: > 0.39 and < 0.41 } && c.At(0.4, 0, 1) is { Act: Act.Any, Cycle: 1 });
        check("CPU, cadence : un réveil tardif saute les créneaux manqués", c.At(0.4 + 0.25, 0, 1).Act == Act.Rest && c.At(4.05, 0, 1) is { Act: Act.Any, Cycle: 10 });
        check("CPU, cadence décalée : un groupe travaille quand l'autre se repose", new Cadence(0.2, 0.2, Beat.Staggered) is var st && Enumerable.Range(1, 50).All(i => st.At(1 + i * 0.0399, 0, 2).Act == Act.Any != (st.At(1 + i * 0.0399, 1, 2).Act == Act.Any)));
        check("CPU, cadence en relais : scalaire, vectoriel, repos, puis un seul cœur", new Cadence(0.2, 0.2, Beat.Relay) is var re && re.At(0.1, 1, 4).Act == Act.Scalar && re.At(0.3, 1, 4).Act == Act.Vector && re.At(0.5, 1, 4).Act == Act.Rest && Enumerable.Range(0, 4).Count(o => re.At(0.8 * 5 + 0.7, o, 4).Act == Act.Any) == 1);
        var late = Simulate(Hybrid, 120, e => e.Late = 0.31);
        var exact = Simulate(Hybrid, 120);
        check("CPU, réveils tardifs : moins de cycles comptés, jamais plus", late.Sum.Cycles > 0 && late.Sum.Cycles < exact.Sum.Cycles);

        var stuck = Simulate(Hybrid, 120, e => e.Wrong = (_, _, _, at) => { if (at is > 40 and < 90) e.Enter(119); return null; });
        check("CPU, phase sans aucun bloc : non exécutée, pas de validation", stuck.Sum is { Complete: false, Credit: 0 } && stuck.Sum.Phases.Any(p => p.State == CpuSummary.NotRun));
        foreach (var (name, at) in new[] { ("la préparation", 0.5), ("un cœur seul", 20.0), ("le repos d'un à-coup", 100.3), ("le départ d'une équipe", 37.0) })
        {
            var r = Simulate(Hybrid, 120, e => e.StopAt = at);
            check($"CPU, arrêt pendant {name} : rien de validé", r.Sum is { Complete: false, Credit: 0, End: "arrêté avant la fin" } && r.Sum.Elapsed < at + 2);
        }
        var near = Simulate(Hybrid, 1800, e => e.StopAt = 1799);
        check("CPU, arrêt à 1 799 s sur 1 800 : zéro seconde acquise", near.Sum is { Complete: false, Credit: 0 });
        var cut = Simulate(Hybrid, 1800, e => e.StopAt = 100).Sum.Phases;
        check("CPU, arrêt pendant la première passe : durées prévues entières, phases suivantes non exécutées", cut[1] is { Planned: > 449 and < 453, Actual: < 101 } && cut.Skip(2).All(p => p is { Blocks: 0, State: CpuSummary.NotRun }) && Math.Abs(cut.Sum(p => p.Planned) - 1800) < 4);
        check("CPU, budget mémoire respecté", new[] { (256UL << 30, 32, false), (16UL << 30, 32, true), (1UL << 30, 32, false), (2UL << 30, 256, false) }.All(x => Sizing.For(x.Item1, x.Item2, x.Item3) is var z && (z == null || z.Value.Bytes <= (long)Math.Min(256UL << 20, x.Item1 / 20) / (x.Item3 ? 2 : 1))) && Sizing.For(50 << 20, 256, false) == null);
        using (var ctx = new WorkerContext(["seconds=120"], Stream.Null))
        {
            var poor = new CpuEngine(ctx, new SimEnv(ctx), Hybrid, CpuPlan.Build(120, false, 24, true), 42, 20 << 20).Run();
            check("CPU, mémoire insuffisante : expliqué, aucune panne annoncée", poor is { Complete: false, Faults: 0, Credit: 0 } && poor.Missing[0].Contains("Mémoire"));
        }
    }

    // ---- Choix de la durée.

    static void Selector(Action<string, bool> check)
    {
        var sys = new SystemInfo { Disks = [new(0, "A", "", 0, "C", @"C:\", 2, 0, null)] };
        foreach (var d in Enum.GetValues<Depth>())
        {
            var auto = TestDef.Plan(sys, d); var chosen = TestDef.Plan(sys, d, 1800);
            string Print(TestDef t) => $"{t.Id}|{t.Key}|{t.Title}|{t.Seconds}|{string.Join(",", t.Workers)}";
            check($"CPU, choix de 30 min en {d} : seule la ligne du processeur change", auto.Where(t => t.Id != "cpu").Select(Print).SequenceEqual(chosen.Where(t => t.Id != "cpu").Select(Print))
                && chosen.Single(t => t.Id == "cpu") is { Seconds: 1800, Key: "cpu", Profile: "Étendu · 30 min" } && chosen.Sum(t => t.Seconds) - auto.Sum(t => t.Seconds) == 1800 - auto[0].Seconds);
            check($"CPU, retour à « Selon le profil » en {d}", TestDef.Plan(sys, d, null).Select(Print).SequenceEqual(auto.Select(Print)) && auto[0].Seconds == d switch { Depth.Quick => 120, Depth.Standard => 720, _ => 3600 });
        }
        var cpu = TestDef.Plan(sys, Depth.Standard, 1800)[0];
        check("CPU, arguments transmis : ceux de la ligne de commande", TestRunner.Arguments(cpu, "cpu", cpu.Workers[0].Args).SequenceEqual(["--worker", "cpu", "seconds=1800"]));
        check("CPU, quatre durées proposées et nommées", CpuPlan.Durations.Select(s => CpuPlan.ProfileName(s)).SequenceEqual(["Rapide · 2 min", "Standard · 12 min", "Étendu · 30 min", "Approfondi · 60 min"]));
        var all = CpuPlan.Build(1800, true, 24, true);
        check("CPU, mode=all à 1 800 s : charge soutenue seulement", all.Windows is [{ Phase: Phase.Sustained, Cadence: null }] && all.Preparation <= 2);
        var sustained = Simulate(Hybrid, 1800, null, true);
        check("CPU, mode=all : tous les fils actifs, aucune minute de test processeur", sustained.Sum is { Complete: true, Credit: 0, Mode: "all" } && sustained.Sum.Cores.All(c => c.Together > 0 && c.Solo == 0));
        check("CPU, essai très court : technique, sans crédit", Simulate(Hybrid, 12).Sum is { Complete: true, Technical: true, Credit: 0 } && Simulate(Hybrid, 1800, null, false, false, true).Sum is { Technical: true, Credit: 0 });
    }

    // ---- Concurrence, injection et confirmation.

    static void Concurrency(Action<string, bool> check)
    {
        foreach (var (name, cores, all) in new[] { ("24 cœurs", Hybrid, false), ("un seul cœur", Topology(false, Plain(1)), false), ("mode=all", Hybrid, true), ("mode=all sur un cœur", Topology(false, Plain(1)), true) })
        {
            var r = Simulate(cores, 12, null, all, true);
            check($"CPU, injection, {name} : vue une seule fois, sur la première cible, annoncée comme simulation", r.Sum is { Faults: 1, Simulated: true, Credit: 0 } && r.Errors is [{ Core: 0, Fault: { Origin: CpuFault.Injection, Located: true, Kernel: "int64-v1" or "fp64-fma-v1" or "fp64-avx-v1" or "fp64-sse2-v1" } }] && r.Errors[0].Text.StartsWith("Simulation, "));
        }
        var bad = Simulate(Hybrid, 120, e => e.Wrong = (k, _, t, at) => t.Core.Index == 3 && k.Family == Family.Integer && at > 5 ? new("entier 64 bits", "0A", "0B", "x", "01") : null);
        check("CPU, cœur fautif : signalé, jamais reverdi, les autres restent verts", bad.Sum is { Credit: 0 } && bad.Errors.All(m => m.Core == 3) && !bad.Messages.SkipWhile(m => m.T != "error").Any(m => m is { T: "core", Core: 3, State: "ok" }) && bad.Green(4)
            && bad.Sum.Cores[3].State == CpuSummary.Wrong && bad.Sum.Cores[4].State == CpuSummary.Clean);
        var f = bad.Engine.Faults[0];
        check("CPU, preuve envoyée avant le rejeu, puis complétée", bad.Errors[0].Fault is { Same: CpuFault.NotTried, Witness: CpuFault.NotTried } && f.Same.StartsWith("échec reproduit") && f.Witness.StartsWith("réussi") && bad.Messages.Any(m => m is { T: "replay", Fault.Id: 1 }));
        var brief = Simulate(Hybrid, 120, e => e.Wrong = (_, _, t, at) => t.Core.Index == 5 && at is > 5 and < 45 ? new("x", "A", "B") : null);
        check("CPU, écart passager : le rejeu réussi n'efface rien", brief.Sum is { Faults: > 0, Credit: 0 } && brief.Engine.Faults[0].Same.StartsWith("réussi") && brief.Sum.End.StartsWith("écart"));
        var many = Simulate(Hybrid, 120, e => e.Wrong = (_, _, t, at) => at > 50 && at < 70 ? new("x", "A", "B") : null);
        check("CPU, erreurs simultanées : compte exact au-delà de 200 messages", many.Errors.Count == 200 && many.Sum.Faults > 200 && many.Sum.Omitted == many.Sum.Faults - 200 && many.Engine.Faults.Count == 20);
        var crash = Simulate(Hybrid, 120, e => e.Refuse = t => t.Logical == 9 && e.Now > 30 ? throw new InvalidOperationException("essai") : 0);
        check("CPU, exception dans un fil : remontée, arrêt propre, non concluant", crash.Sum is { Complete: false, Faults: 0, Credit: 0 } && crash.Sum.Missing.Any(m => m.Contains("Défaut logiciel")));
        var thrown = Simulate(Hybrid, 120, e => e.Wrong = (k, _, t, at) => t.Core.Index == 2 && k.Family == Family.Zlib && at > 5 ? throw new InvalidDataException() : null);
        check("CPU, exception pendant un calcul : écart, sans valeur inventée", thrown.Errors.Count > 0 && thrown.Errors[0].Fault is { Kind: "exception pendant le calcul", Obtained: "InvalidDataException", Xor: "" });
        var duo = Simulate(Hybrid, 120, e => e.Refuse = t => t.Logical == 17 && e.Now > 78 ? 5 : 0);
        check("CPU, participant absent au départ : les autres continuent, pas de validation", duo.Sum is { Complete: false, Faults: 0 } or { Complete: true } && duo.Sum.Elapsed > 119 && !duo.Messages.Any(m => m is { T: "core", Core: 9, State: "ok" } && duo.Messages.IndexOf(m) > duo.Messages.FindIndex(n => n.T == "note")));
    }

    // ---- Protocole entre le processus de test et l'application.

    static readonly CpuSummary Good = new() { Complete = true, Credit = 1800, Planned = 1800, Elapsed = 1800.4, Mode = "full", Profile = "Étendu · 30 min", Cores = [new(0, "Cœur 0", 5, 5, 5, 0, CpuSummary.Clean)] };

    static void Protocol(Action<string, bool> check)
    {
        TestRunner.Outcome A(TestResult r, int code, bool ended = true, int errors = 0, string kind = "cpu", bool killed = false) => TestRunner.Assess(kind, kind, code, killed, false, ended, errors, "étape", r);
        var ok = new TestResult { Cpu = Good };
        check("Protocole : code 0 et résumé complet", A(ok, 0) == TestRunner.Outcome.Finished && ok.Notes.Count == 0);
        var silent = new TestResult { Cpu = Good };
        check("Protocole : code 2 sans détail, ni réussite ni panne inventée", A(silent, 2) == TestRunner.Outcome.Skipped && silent.Errors.Count == 0 && silent.Notes[0].Contains("Anomalie de protocole"));
        check("Protocole : code 2 sans détail, autres tests aussi ; carte graphique et disque sans bilan refusés (disque, était : accepté)", A(new(), 2, true, 0, "gpu") == TestRunner.Outcome.Skipped && A(new(), 0, true, 0, "disk") == TestRunner.Outcome.Skipped && A(new(), 0, true, 0, "gpu") == TestRunner.Outcome.Skipped);
        check("Protocole : code 0 avec une erreur", A(new() { Cpu = Good }, 0, true, 1) == TestRunner.Outcome.Skipped);
        check("Protocole : résumé absent ou flux tronqué", A(new(), 0) == TestRunner.Outcome.Skipped && A(new() { Cpu = Good }, 0, false) == TestRunner.Outcome.Skipped);
        check("Protocole : code 3, non concluant", A(new(), 3) == TestRunner.Outcome.Skipped);
        check("Protocole : plantage et test figé", A(new(), unchecked((int)0xC0000005)) == TestRunner.Outcome.Crashed && A(new(), 0, true, 0, "cpu", true) == TestRunner.Outcome.Crashed);

        using var flow = new MemoryStream();
        using (var ctx = new WorkerContext(["seconds=1"], flow)) { Parallel.For(0, 250, i => ctx.Error("cpu", $"écart {i}")); check("Protocole : 250 erreurs, 200 messages, compte exact", ctx is { Errors: 250, Omitted: 50 }); }
        check("Protocole : une ligne JSON lisible par message", Encoding.UTF8.GetString(flow.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries) is { Length: 200 } lines && lines.All(l => Msg.Parse(l) is { T: "error" }));
        var json = new Msg { T = "done", Cpu = Good }.ToJson();
        check("Protocole : le résumé tient sur une ligne et se relit", !json.Contains('\n') && Msg.Parse(json)!.Cpu is { Complete: true, Credit: 1800, Cores.Count: 1 } && !new Msg { T = "step" }.ToJson().Contains("Cpu"));

        var def = TestDef.Plan(new SystemInfo(), Depth.Standard, 1800);
        var start = DateTime.Now.AddMinutes(-30);
        TestResult End(TestDef t, TestRunner.Outcome o, bool stopped, EventHistory h, Action<TestResult>? with = null)
        {
            var r = new TestResult { Id = t.Id, Key = t.Key, Title = t.Title, Profile = t.Profile, Start = start, Seconds = 1803, Cpu = Good };
            with?.Invoke(r);
            TestRunner.Conclude(t, r, [o], stopped, h, start.AddSeconds(1804));
            return r;
        }
        HwEvent W(string key, double minutes, long record = 7) => new(start.AddMinutes(minutes), key, key == "cpu" ? 3 : 2, "Incident", record);
        EventHistory H(params HwEvent[] e) { var h = new EventHistory(); h.Events.AddRange(e); return h; }
        check("Verdict : 30 min complètes, 1 800 s acquises malgré 1 803 s écoulées", End(def[0], TestRunner.Outcome.Finished, false, H()) is { Status: TestStatus.Ok, Credit: 1800 });
        check("Verdict : arrêt demandé, zéro seconde", End(def[0], TestRunner.Outcome.Finished, true, H()) is { Status: TestStatus.Stopped, Credit: 0 });
        check("Verdict : une erreur déjà vue passe avant l'arrêt", End(def[0], TestRunner.Outcome.Finished, true, H(), r => r.Errors.Add(new("cpu", "x"))) is { Status: TestStatus.Errors, Credit: 0 });
        var whea = End(def[0], TestRunner.Outcome.Finished, false, H(W("cpu", 5)));
        check("Verdict : WHEA du processeur pendant le test, pas de validation ni d'écart inventé", whea is { Status: TestStatus.Skipped, Credit: 0, Errors.Count: 0, Windows.Count: 1 });
        check("Verdict : WHEA hors de la fenêtre du test, sans effet", End(def[0], TestRunner.Outcome.Finished, false, H(W("cpu", -5), W("cpu", 45))).Status == TestStatus.Ok);
        check("Verdict : WHEA PCI Express pendant le test du processeur, noté sans l'accuser", End(def[0], TestRunner.Outcome.Finished, false, H(W("power", 5))) is { Status: TestStatus.Ok, Windows.Count: 1, Notes.Count: 1 });
        check("Verdict : journal illisible, mention visible", End(def[0], TestRunner.Outcome.Finished, false, new() { Readable = false }).Notes.Any(n => n.Contains("illisible")));
        // Calculs, incidents Windows et température : trois constats séparés, jamais déduits l'un de l'autre.
        string Says(TestResult r) => string.Join("\n", CpuText.Lines(r));
        var quiet = End(def[0], TestRunner.Outcome.Finished, false, H());
        check("Limites : journal lisible et vide, « aucun relevé »", quiet.WindowsReadable == true && Says(quiet).Contains("Incidents Windows : aucun relevé pendant ce test.") && Report.StatusText(quiet) == "Réussi");
        var blind = End(def[0], TestRunner.Outcome.Finished, false, new() { Readable = false });
        check("Limites : journal illisible, calculs réussis et incidents non vérifiables", blind is { Status: TestStatus.Ok, Credit: 1800, WindowsReadable: false } && Report.StatusText(blind) == "Calculs réussis · incidents Windows non vérifiables" && Says(blind).Contains("non vérifiables") && !Says(blind).Contains("aucun relevé"));
        check("Limites : l'état du journal est gardé avec le résultat", Store.Decode(Store.Encode([blind, quiet])) is [{ WindowsReadable: false }, { WindowsReadable: true }]);
        check("Limites : journal illisible et écart de calcul, l'erreur reste le titre", Report.StatusText(End(def[0], TestRunner.Outcome.Finished, false, new() { Readable = false }, r => r.Errors.Add(new("cpu", "x")))) == "Erreurs");
        check("Limites : incident pertinent, non concluant, crédit nul, dit à part", whea is { Status: TestStatus.Skipped, Credit: 0, WindowsReadable: true } && Says(whea).Contains("Aucune erreur de calcul, mais") && Says(whea).Contains("Incidents Windows : 1 incident matériel relevé pendant ce test."));
        var half = new EventHistory { Readable = false }; half.Events.Add(W("cpu", 5));
        check("Limites : journal en partie lisible, l'incident vu compte et le reste est dit incertain", End(def[0], TestRunner.Outcome.Finished, false, half) is { Status: TestStatus.Skipped, Credit: 0 } h5 && Says(h5).Contains("1 incident matériel relevé pendant ce test ; non vérifiables"));
        var apart = End(def[0], TestRunner.Outcome.Finished, false, H(W("power", 5)));
        check("Limites : incident sans lien, test validé et incident visible", apart is { Status: TestStatus.Ok, Credit: 1800 } && Says(apart).Contains("Incidents Windows : 1 incident relevé sans lien avec ce test.") && Says(apart).Contains("Aucune erreur de calcul, et tout"));
        var before = Store.Decode("""[{"Id":"cpu","Title":"Processeur","Key":"cpu","Status":0,"Start":"2026-12-14T04:00:49+01:00","Seconds":3600.1,"Errors":[],"Notes":["n"]},{"Id":"cpu","Title":"Processeur","Key":"cpu","Status":0,"Start":"2026-12-15T04:00:49+01:00","Seconds":3600.1,"Errors":[],"Notes":["Journal de Windows illisible : ses erreurs matérielles éventuelles pendant ce test n'ont pas pu être vérifiées"]}]""");
        check("Limites : ancien résultat, état du journal dit non enregistré, rien d'inventé", before[0].WindowsReadable == null && Report.StatusText(before[0]) == "Réussi" && Says(before[0]).Contains("n'a pas été enregistré") && !Says(before[0]).Contains("aucun relevé"));
        check("Limites : ancien résultat qui notait un journal illisible, l'information est reprise une seule fois", Says(before[1]).Contains("était illisible") && !CpuText.Notes(before[1]).Any());
        check("Limites : température du processeur toujours dite non mesurée", new[] { quiet, blind, whea, apart, before[0] }.All(r => CpuText.Lines(r).Count(l => l == "Température CPU non mesurée.") == 1));
        List<TestResult> told = [quiet, blind, whea, apart];
        string sheet = System.Net.WebUtility.HtmlDecode(Report.Html(new SystemInfo(), Diagnosis.Build(new SystemInfo(), new(), told), told));
        check("Limites : mêmes constats dans le rapport", told.All(r => sheet.Contains(CpuText.Incidents(r)) && sheet.Contains(Report.StatusText(r))) && sheet.Contains(CpuText.NoTemperature) && sheet.Contains("Incidents Windows non vérifiables pour 1 test réussi."));
        // Révisé en 0.2.4 : la seule fin des processus ne suffit plus, il faut un travail simultané mesuré (était : 360 s acquises sans aucune mesure).
        var power = def.First(t => t.Id == "power");
        check("Verdict : test combiné, crédit à l'alimentation seulement, et seulement avec un recouvrement mesuré", End(power, TestRunner.Outcome.Finished, false, H(), r => r.Load = new() { Planned = 360, Complete = true }) is { Key: "power", Status: TestStatus.Ok, Credit: 360 }
            && End(power, TestRunner.Outcome.Finished, false, H()) is { Status: TestStatus.Skipped, Credit: 0 });
    }

    // ---- Historique et état de santé.

    static void History(Action<string, bool> check)
    {
        var now = DateTime.Now.Date.AddHours(12);
        var sys = new SystemInfo();
        TestResult Pass(double minutes, double day, string key = "cpu") => new() { Id = key, Key = key, Title = key, Status = TestStatus.Ok, Start = now.AddDays(day), Seconds = minutes * 60 + 3, Credit = minutes * 60, Cpu = key == "cpu" ? Good : null };
        TestResult Fail(double day) => new() { Id = "cpu", Key = "cpu", Title = "Processeur", Status = TestStatus.Errors, Credit = 0, Start = now.AddDays(day), Errors = [new("cpu", "écart", 3)] };
        HwEvent Whea(double day, long record) => new(now.AddDays(day), "cpu", 3, "Erreur interne corrigée par le processeur (WHEA 19)", record);
        ComponentReport Cpu(List<TestResult> r, Dictionary<string, DateTime>? repairs = null, params HwEvent[] e) { var h = new EventHistory(); h.Events.AddRange(e); return Diagnosis.Build(sys, h, r, repairs, now.AddDays(9)).Components.First(c => c.Key == "cpu"); }

        check("Santé : 30 + 30 min après un signe, soupçon levé", Cpu([Pass(30, 1), Pass(30, 2)], null, Whea(0, 1)) is { Verdict: Verdict.Clean, Proven: true });
        check("Santé : 30 min seules, soupçon atténué", Cpu([Pass(30, 1)], null, Whea(0, 1)).Verdict == Verdict.Watch);
        check("Santé : 30 min, incident, 30 min, le compteur repart", Cpu([Pass(30, 1), Pass(30, 3)], null, Whea(2, 1)) is { Verdict: Verdict.Watch } w && w.Next.Contains("30 min"));
        check("Santé : 59 min 57 s ne font pas 60 min", Cpu([new() { Key = "cpu", Status = TestStatus.Ok, Start = now.AddDays(1), Seconds = 3600, Credit = 3597 }]) is { Verdict: Verdict.Clean, Proven: false });
        check("Santé : arrêt à 1 799 s, rien d'acquis", Cpu([new() { Key = "cpu", Status = TestStatus.Stopped, Start = now.AddDays(1), Seconds = 1799, Credit = 0 }]).Verdict == Verdict.Untested);
        check("Santé : erreur puis 60 min réussies, toujours à surveiller", Cpu([Fail(0), Pass(30, 1), Pass(30, 2)]).Verdict == Verdict.Watch);
        check("Santé : réparation déclarée, ardoise effacée", Cpu([Fail(0)], new() { ["cpu"] = now.AddDays(1) }).Verdict == Verdict.Untested);
        check("Santé : 30 min d'alimentation, aucune minute de processeur", Cpu([Pass(30, 1, "power")]).Verdict == Verdict.Untested);
        check("Santé : simulation, rejeu ou essai réduit sans influence", new[] { new CpuSummary { Simulated = true }, new CpuSummary { Mode = "replay" }, new CpuSummary { Technical = true } }.All(s => Cpu([new() { Key = "cpu", Status = TestStatus.Ok, Start = now, Seconds = 3600, Credit = 3600, Cpu = s }]).Verdict == Verdict.Untested)
            && Cpu([new() { Key = "cpu", Status = TestStatus.Errors, Start = now, Cpu = new() { Simulated = true, Faults = 1 }, Errors = [new("cpu", "x")] }]).Verdict == Verdict.Untested);

        var during = new TestResult { Key = "cpu", Status = TestStatus.Skipped, Credit = 0, Start = now, Seconds = 100, Windows = [Whea(0, 12)] };
        check("Santé : WHEA vu pendant le test et dans le journal, compté une fois, poids 3", Cpu([during], null, Whea(0, 12)) is { Verdict: Verdict.Suspect } one && one.Evidence.Count == 1 && one.Evidence[0] is { Weight: 3 } && one.Evidence[0].Text.Contains("1 fois"));
        check("Santé : WHEA gardé avec le test si le journal est effacé", Cpu([during]).Evidence is [{ Weight: 3 }]);
        check("Santé : deux WHEA distincts de même texte comptent pour deux", Cpu([during], null, Whea(0, 12), Whea(0, 13)).Evidence[0].Text.Contains("2 fois"));
        RawEvent Raw(long record) => new(now, "Microsoft-Windows-WHEA-Logger", 19, 3, [], [], record);
        check("Santé : même enregistrement lu deux fois, un seul signe", EventHistory.Classify([Raw(5), Raw(5), Raw(6)], []).Events.Count == 2);

        // Fichier de la version 0.1.0, tel quel.
        var old = Store.Decode("""[{"Id":"cpu","Title":"Processeur","Key":"cpu","Status":0,"Start":"2026-12-14T04:00:49+01:00","Seconds":3600.1,"LastStep":"x","Errors":[],"Notes":["n"]},{"Id":"cpu","Title":"Processeur","Key":"cpu","Status":1,"Start":"2026-12-13T04:00:49+01:00","Seconds":720.2,"LastStep":"x","Errors":[{"Key":"cpu","Text":"Signalé par Windows pendant le test : Erreur interne corrigée par le processeur (WHEA 19), 2 fois","Core":-1}],"Notes":[]}]""");
        check("Ancien fichier : lu, sans mesure inventée", old is [{ Status: TestStatus.Ok, Credit: null, Cpu: null, Profile: null, Name: "Processeur" }, _]);
        check("Ancien fichier : 60 min toujours valables", Cpu([old[0]]) is { Verdict: Verdict.Clean, Proven: true });
        Store.MigrateWindowsErrors(old);
        check("Ancien fichier : incident Windows ramené à sa gravité", old[1] is { Status: TestStatus.Skipped, Errors.Count: 0, Windows.Count: 1 } && old[1].Windows![0].Text.EndsWith("(WHEA 19)"));
        var kept = Store.Decode(Store.Encode([new() { Key = "cpu", Title = "Processeur", Profile = "Étendu · 30 min", Credit = 1800, Cpu = Good, Errors = [new("cpu", "x", 3) { Fault = new() { Kernel = "int64-v1", Located = true, Seed = 42 } }] }]));
        check("Nouveau fichier : profil, crédit, couverture et preuve relus", kept is [{ Credit: 1800, Name: "Processeur (Étendu · 30 min)", Cpu.Complete: true }] && kept[0].Errors[0].Fault is { Seed: 42, Command.Length: > 40 });

        var running = new RunningTest { Id = "cpu", Key = "cpu", Title = "Processeur", Profile = "Étendu · 30 min", Planned = 1800, Step = "Un cœur à la fois : Cœur 3", Start = now, Updated = now.AddMinutes(4) };
        // Le fil qui écoute les commandes peut recevoir l'arrêt juste après la fin du travail : une exception y ferait tomber tout le processus.
        // Vu dans la recette complète seulement : les vrais processus de test ne libèrent jamais ce contexte.
        bool calm = true;
        for (int i = 0; i < 200 && calm; i++)
        {
            var late = new Saumon.Workers.WorkerContext(["seconds=1"], new MemoryStream());
            if (i % 2 == 0) { late.Dispose(); calm = Record(() => late.Stop = true); }
            else { var t = Task.Run(() => Record(() => late.Stop = true)); late.Dispose(); calm = t.Result; }
        }
        static bool Record(Action a) { try { a(); return true; } catch (ObjectDisposedException) { return false; } }
        check("Arrêt demandé au moment où le travail se termine, ou après : sans effet", calm);
        check("Redémarrage simulé pendant un test : dernière étape gardée, rien d'acquis", Store.Recover(running, now.AddMinutes(5)) is { Status: TestStatus.PcCrash, Credit: 0, LastStep: "Un cœur à la fois : Cœur 3", Profile: "Étendu · 30 min" });
        // L'application s'est arrêtée seule : Windows n'a pas redémarré. Trace gardée, sans accuser une pièce ni le PC.
        var alone = Store.Recover(running, now.AddMinutes(-5));
        check("Application arrêtée seule pendant un test : trace gardée avec son étape, rien d'acquis, pas un arrêt du PC", alone is { Credit: 0, Boot: null, LastStep: "Un cœur à la fois : Cœur 3", Profile: "Étendu · 30 min" } && alone.Status.ToString() == "AppCrash");
        if (alone != null)
        {
            var again = Store.Decode(Store.Encode([alone]))[0];
            var seen = Diagnosis.Build(new SystemInfo(), new(), [again], null, now.AddMinutes(10));
            var own = seen.Components.Single(c => c.Key == "cpu");
            check("Application arrêtée seule : visible sur la fiche, aucun composant suspect", own.Evidence.Any(e => e.Weight == 0 && e.Text.Contains("L'application s'est arrêtée") && e.Text.Contains("Un cœur à la fois")) && seen.Components.All(c => c.Verdict == Verdict.Untested));
            check("Application arrêtée seule : observation gardée, sans charge contre une pièce", seen.Incidents.Any(i => i.Members.Any(m => m.Kind == "appli-plantee" && m.Weight == 0)));
            string page = System.Net.WebUtility.HtmlDecode(Report.Html(new SystemInfo(), seen, [again]));
            check("Application arrêtée seule : dite clairement dans le rapport", page.Contains("Application arrêtée") && !page.Contains("Le PC s'est arrêté"));
        }
    }

    // ---- Rejeu et arguments.

    static void ReplayAndArguments(Action<string, bool> check)
    {
        static byte[] Data(string id, ulong seed, long block)
        {
            var s = new Scratch(true, Scratch.Large);
            byte[] seen = [];
            s.Alter = r => { if (seen.Length == 0) seen = r.ToArray(); };
            CpuKernels.All.First(k => k.Id == id).Run(s, new(seed, block));
            return seen;
        }
        // Trois premières sorties publiques de SplitMix64 pour la graine 0 : si le générateur change, un ancien rejeu ne porte plus sur les mêmes données.
        check("Rejeu : générateur de données conforme à SplitMix64", CpuKernels.Mix(0) == 0xE220A8397B1DCDAF && CpuKernels.Mix(0x9E3779B97F4A7C15) == 0x6E789E6AA1B965F4 && CpuKernels.Mix(unchecked(2 * 0x9E3779B97F4A7C15)) == 0x06C45D188009454F);
        foreach (var id in new[] { "int64-ops-v1", "simd-sse2-v1", "matrice-sse2-v1", "tri-cas-v1", "zlib-cas-v1", "parcours-petit-v1" })
            check($"Rejeu, {id} : mêmes graine et bloc, mêmes données", Data(id, 42, 17).SequenceEqual(Data(id, 42, 17)) && !Data(id, 42, 17).SequenceEqual(Data(id, 42, 18)) && !Data(id, 42, 17).SequenceEqual(Data(id, 43, 17)));

        static ReplayRequest Parse(string args) { using var c = new WorkerContext(args.Split(' '), Stream.Null); return ReplayRequest.Parse(c, Hybrid); }
        const string right = "mode=replay group=0 logical=3 kernel=int64-v1 seed=42 block=17 seconds=12";
        var ask = Parse(right);
        check("Rejeu : cible et calcul retrouvés", ask is { Kernel.Id: "int64-v1", Target: { Logical: 3, Rank: 1, Core.Index: 1 }, Partner: null, Block: 17 });
        foreach (var (name, args) in new[]
        {
            ("groupe absent", right.Replace("group=0", "group=4")), ("processeur absent", right.Replace("logical=3", "logical=63")), ("calcul inconnu", right.Replace("int64-v1", "int64-v9")),
            ("autre chemin", right + " path=avx2"), ("échange sans partenaire", right.Replace("int64-v1", Channel.Id)), ("partenaire inutile", right + " partner=0:8"),
            ("partenaire sur le même cœur", right.Replace("int64-v1", Channel.Id) + " partner=0:2"), ("graine absente", right.Replace(" seed=42", "")), ("bloc négatif", right.Replace("block=17", "block=-1")),
        }) check($"Rejeu, {name} : refus expliqué", Throws<ArgumentException>(() => Parse(args)));
        check("Rejeu, jeu d'instructions absent : refus", CpuKernels.All.All(k => k.Supported()) || Throws<ArgumentException>(() => Parse(right.Replace("int64-v1", CpuKernels.All.First(k => !k.Supported()).Id))));

        var clean = Simulate(Hybrid, 12, null, false, false, false, ask); var altered = Simulate(Hybrid, 12, null, false, true, false, ask);
        check("Rejeu sans altération : réussi, sans crédit", clean.Sum is { Complete: true, Faults: 0, Credit: 0, Mode: "replay", Blocks: > 100 });
        check("Rejeu avec altération : vue", altered.Sum is { Faults: 1, Simulated: true } && altered.Errors[0] is { Core: 1, Fault: { Block: 17, Logical: 3 } });
        var pair = Simulate(Hybrid, 12, null, false, true, false, Parse(right.Replace("int64-v1", Channel.Id) + " partner=0:8"));
        check("Rejeu d'un échange : deux participants, aucun accusé seul", pair.Sum.Faults == 1 && pair.Errors[0] is { Core: -1, Fault: { Located: false, Partner.Length: 3 } } && pair.Errors[0].Fault!.Command.Contains(" partner=0:"));
        var lost = Simulate(Hybrid, 12, e => e.Refuse = _ => 87, false, false, false, ask);
        check("Rejeu, cible refusée par Windows : non concluant, aucune autre cible", lost.Sum is { Complete: false, Blocks: 0, Faults: 0 });
        var f = altered.Engine.Faults[0];
        check("Rejeu : la commande du rapport redonne la même demande", !f.Command.Contains("inject") && f.Command.EndsWith(" standalone") && Parse(string.Join(' ', f.Arguments[2..])) == ask);

        foreach (var bad in new[] { "seconds=-5", "seconds=0", "seconds=NaN", "seconds=Infinity", "seconds=1e12", "seconds=abc", "seconds=1 seconds=2", "inject inject" })
            check($"Arguments « {bad} » : refus", Throws<ArgumentException>(() => { using var c = new WorkerContext(bad.Split(' '), Stream.Null); }));
        foreach (var bad in new[] { "mode=turbo", "mode=all kernel=int64-v1", "durée=12", "cores=9999", "cores=a", "seed=-1", "mode=replay", "mode=replay group=999 logical=0 kernel=int64-v1 seed=1 block=1", "mode=replay group=0 logical=0 kernel=inconnu seed=1 block=1" })
        {
            using var flow = new MemoryStream();
            using var c = new WorkerContext(("seconds=1 " + bad).Split(' '), flow);
            check($"Arguments « {bad} » : refus sans lancer de charge", Throws<ArgumentException>(() => CpuTest.Run(c)) && flow.Length == 0);
        }
    }

    // ---- Cumul, plus longue session et couverture.

    static void Coverage(Action<string, bool> check)
    {
        var now = DateTime.Now.Date.AddHours(12);
        var sys = new SystemInfo();
        // De vrais bilans, produits par le moteur avec une horloge simulée : la couverture affichée est celle qu'il annonce.
        var sums = new[] { 120, 1800, 3600 }.ToDictionary(s => s, s => Simulate(Hybrid, s).Sum);
        TestResult Pass(int seconds, double hours, CpuSummary? sum = null) => new() { Id = "cpu", Key = "cpu", Title = "Processeur", Profile = CpuPlan.ProfileName(seconds), Status = TestStatus.Ok, Start = now.AddHours(hours), Seconds = seconds + 2, Credit = seconds, Cpu = sum ?? sums[seconds] };
        Diagnosis Of(List<TestResult> r, Dictionary<string, DateTime>? repairs = null, params HwEvent[] e) { var h = new EventHistory(); h.Events.AddRange(e); return Diagnosis.Build(sys, h, r, repairs, now.AddDays(20)); }
        ComponentReport Card(Diagnosis d) => d.Components.First(c => c.Key == "cpu");
        string State(List<(string Name, string State)> l, string name) => l.First(x => x.Name == name).State;
        HwEvent Whea(double hours) => new(now.AddHours(hours), "cpu", 3, "Erreur interne corrigée par le processeur (WHEA 19)", 9);

        List<TestResult> many = [.. Enumerable.Range(0, 30).Select(i => Pass(120, i))], two = [Pass(1800, 0), Pass(1800, 2)], one = [Pass(3600, 0)];
        var (a, b, c) = (Card(Of(many)), Card(Of(two)), Card(Of(one)));
        check("Couverture : 30 × 2 min, 2 × 30 min et 1 × 60 min, même cumul", new[] { a, b, c }.All(x => x.Cpu is { Total: 3600 } && x.Cpu.Headline.Contains("60 min validées au total")));
        check("Couverture : plus longues sessions de 2, 30 et 60 min", a.Cpu!.Longest == 120 && b.Cpu!.Longest == 1800 && c.Cpu!.Longest == 3600 && a.Cpu.Headline.Contains("complète 2 min") && b.Cpu.Headline.Contains("complète 30 min") && c.Cpu.Headline.Contains("complète 60 min"));
        check("Couverture : « Profil approfondi réussi » réservé au passage complet de 60 min", c.VerdictText == "Profil approfondi réussi" && c.Cpu!.Headline.Contains("Profil approfondi réussi")
            && new[] { a, b }.All(x => x is { Verdict: Verdict.Clean, Proven: true, VerdictText: "Aucune erreur trouvée" } && !x.Cpu!.Headline.Contains("approfondi") && x.Next.Contains("sans passage complet de 60 min")));
        check("Couverture : aucune promesse de santé pour le processeur", new[] { many, two, one }.All(l => !System.Net.WebUtility.HtmlDecode(Report.Html(sys, Of(l), l)).Contains("Processeur : <span class='v Clean'>Sain")) && !Card(Of([Pass(120, 0)])).Next.Contains("sain"));

        // Profil rapide : retour en solo sur une partie des cœurs seulement.
        check("Couverture : phases toutes vérifiées par un passage complet", c.Cpu!.Phases.Count == 6 && c.Cpu.Phases.All(p => p.State == CpuSummary.Clean));
        check("Couverture : 24 cœurs revus après la charge en 60 min", c.Cpu.Cores.Count == 24 && c.Cpu.Cores.All(x => x.Solo > 0 && x.Together > 0 && x.Return > 0) && c.Cpu.Lines().Any(l => l.Contains("24 sur 24 revus seuls après la charge")));
        var cut = sums[120];
        var fewer = new CpuSummary { Complete = true, Credit = 120, Mode = "full", Phases = [.. cut.Phases.Where(p => p.Name != CpuPlan.PhaseName(Phase.Transitions))], Limits = ["Jeu d'instructions avx-fma non pris en charge : fp64-fma-v1"],
            Families = [.. cut.Families.Select(f => f.Name == "Virgule flottante" ? f with { Paths = "scalaire, sse2" } : f)], Cores = [.. cut.Cores.Select(x => x.Index < 3 ? x with { Return = 7 } : x with { Return = 0 })] };
        var some = Card(Of([Pass(120, 0, fewer)])).Cpu!;
        check("Couverture : retour en solo limité à 3 cœurs, les autres dits non testés", some.Lines().Any(l => l.Contains("3 sur 24 revus seuls après la charge (non testé : ") && l.Contains("et 13 autres")));
        check("Couverture : phase absente, « non testé »", State(some.Phases, CpuPlan.PhaseName(Phase.Transitions)) == CpuCoverage.NotTested && State(some.Phases, CpuPlan.PhaseName(Phase.Solo)) == CpuSummary.Clean);
        check("Couverture : « non testé » et « non pris en charge » distingués", State(some.Calculations, "Virgule flottante (avx)") == CpuCoverage.NotTested && State(some.Calculations, "Virgule flottante (avx-fma)") == CpuSummary.NotSupported && State(some.Calculations, "Virgule flottante (sse2)") == CpuSummary.Clean);
        check("Couverture : les passages se complètent", State(Card(Of([Pass(120, 0, fewer), Pass(3600, 1)])).Cpu!.Phases, CpuPlan.PhaseName(Phase.Transitions)) == CpuSummary.Clean);
        var single = Simulate(Topology(false, Plain(1)), 120).Sum;
        check("Couverture : échanges sans objet sur un seul cœur", State(Card(Of([Pass(120, 0, single)])).Cpu!.Calculations, "Échanges entre cœurs") == CpuSummary.NotApplicable);

        // Ancien fichier : durée lue, couverture jamais inventée.
        TestResult Old(double hours) => new() { Id = "cpu", Key = "cpu", Title = "Processeur", Status = TestStatus.Ok, Start = now.AddHours(hours), Seconds = 3600.1 };
        var old = Card(Of([Old(0)]));
        check("Couverture : ancien résultat de 60 min, durée gardée et couverture inconnue", old is { Verdict: Verdict.Clean, Proven: true, VerdictText: "Aucune erreur trouvée", Cpu: { Total: 3600, Longest: 3600, Deep: null, Cores.Count: 0 } } && old.Cpu.Phases.Concat(old.Cpu.Calculations).All(x => x.State == CpuCoverage.Unknown)
            && old.Cpu.Lines().Any(l => l.StartsWith("Historique incomplet : 60 min")));
        var mixed = Card(Of([Old(0), Pass(120, 2, fewer)])).Cpu!;
        check("Couverture : ancien et nouveau résultats, l'absent reste « historique incomplet »", State(mixed.Phases, CpuPlan.PhaseName(Phase.Transitions)) == CpuCoverage.Unknown && State(mixed.Calculations, "Virgule flottante (avx-fma)") == CpuSummary.NotSupported && mixed.Legacy == 3600);
        check("Couverture : historique plein, les tests oubliés rendent l'absence incertaine", State(Card(Of([.. Enumerable.Range(0, Store.Kept).Select(i => Pass(120, i, fewer))])).Cpu!.Phases, CpuPlan.PhaseName(Phase.Transitions)) == CpuCoverage.Unknown);

        // Incident : tout repart, rien n'est effacé.
        List<TestResult> around = [Pass(3600, 0), Pass(1800, 5), Pass(120, 6)];
        var after = Card(Of(around, null, Whea(3)));
        check("Couverture : après un incident, seuls les tests suivants comptent", after.Cpu is { Total: 1920, Longest: 1800, Sessions: 2, Deep: null } && after.Cpu.Since == now.AddHours(3) && after.Cpu.Headline.StartsWith("Depuis le ") && after.Evidence.Count == 1);
        check("Couverture : après un incident, l'historique reste dans la fiche", after.Passed.Count(p => p.Contains("réussi")) == 3);
        var fail = new TestResult { Id = "cpu", Key = "cpu", Title = "Processeur", Status = TestStatus.Errors, Credit = 0, Start = now.AddHours(1), Errors = [new("cpu", "écart", 3)] };
        var marked = Card(Of([fail, Pass(3600, 2)]));
        check("Couverture : une erreur réelle reste affichée après 60 min réussies, jusqu'à la réparation", marked is { Verdict: Verdict.Watch, Cpu.Longest: 3600 } && marked.Evidence.Any(e => e.Weight == 10)
            && Card(Of([fail, Pass(3600, 2)], new() { ["cpu"] = now.AddHours(1.5) })) is { VerdictText: "Profil approfondi réussi", Evidence.Count: 0 });

        // Ce qui ne vaut aucune minute.
        CpuSummary With(Action<CpuSummary> change) { var s = Store.Decode(Store.Encode([Pass(3600, 0)]))[0].Cpu!; change(s); return s; }
        TestResult Not(TestStatus status, CpuSummary s, string key = "cpu") { var r = Pass(3600, 0, s); r.Status = status; r.Key = r.Id = key; return r; }
        foreach (var (name, r) in new (string, TestResult)[]
        {
            ("arrêt", Not(TestStatus.Stopped, sums[3600])), ("rejeu", Not(TestStatus.Ok, With(s => s.Mode = "replay"))), ("simulation", Not(TestStatus.Ok, With(s => s.Simulated = true))), ("essai partiel", Not(TestStatus.Ok, With(s => s.Technical = true))),
            ("protocole incomplet", Not(TestStatus.Ok, With(s => s.Complete = false))), ("charge soutenue", Not(TestStatus.Ok, With(s => s.Mode = "all"))), ("alimentation", Not(TestStatus.Ok, With(s => s.Mode = "all"), "power")),
        }) check($"Couverture : {name}, aucun crédit pour le processeur", Card(Of([r])) is { Verdict: Verdict.Untested, Cpu: null });

        // Même contenu à l'écran et dans le rapport : les deux lisent Headline et Lines.
        var d = Of(around, null, Whea(3));
        string page = System.Net.WebUtility.HtmlDecode(Report.Html(sys, d, around));
        check("Couverture : le rapport reprend le cumul, la plus longue session et chaque ligne de couverture", page.Contains(Card(d).Cpu!.Headline) && Card(d).Cpu!.Lines().All(page.Contains));
    }

    // ---- Rapport.

    static void Reports(Action<string, bool> check)
    {
        var bad = Simulate(Hybrid, 1800, e => e.Wrong = (k, b, t, at) => t.Core.Index == 3 && at > 1700 && k.Id == "int64-v1" ? new("entier 64 bits", "2CE354E216967B81", "2CE354E216947B81", "<etat> & fin", "0000000000020000") : null);
        var errors = bad.Errors.Select(m => new TestError("cpu", m.Text, m.Core) { Fault = bad.Engine.Faults.FirstOrDefault(f => f.Id == m.Fault?.Id) }).ToList();
        var wrong = new TestResult { Id = "cpu", Key = "cpu", Title = "Processeur <b>", Profile = "Étendu · 30 min", Status = TestStatus.Errors, Start = DateTime.Now.AddHours(-2), Seconds = 1801, Credit = 0, Cpu = bad.Sum, Errors = errors };
        var good = new TestResult { Id = "cpu", Key = "cpu", Title = "Processeur", Profile = "Étendu · 30 min", Status = TestStatus.Ok, Start = DateTime.Now.AddHours(-1), Seconds = 1801, Credit = 1800, Cpu = Simulate(Hybrid, 1800).Sum };
        var sys = new SystemInfo();
        List<TestResult> both = [wrong, good];
        var d = Diagnosis.Build(sys, new(), both);
        string raw = Report.Html(sys, d, both), html = System.Net.WebUtility.HtmlDecode(raw); // accents codés dans le fichier
        check("Rapport : profil, durée comptée et couverture", html.Contains("Étendu · 30 min") && html.Contains("comptée 30 min") && html.Contains("24 cœurs sur 24 vérifiés seuls"));
        check("Rapport : incident, valeurs et données pour refaire le calcul, sans ligne de commande", html.Contains("2CE354E216947B81") && html.Contains("0000000000020000") && html.Contains("noyau int64-v1, chemin scalaire, graine 42, bloc ") && html.Contains("processeur logique 6 du groupe 0") && html.Contains("dans l'onglet « Historique »") && !html.Contains("--worker"));
        check("Rapport : conclusion d'abord, détail ensuite", html.IndexOf("a été observée sur le cœur 3 (P)", StringComparison.Ordinal) is > 0 and var i && i < html.LastIndexOf("<details", StringComparison.Ordinal) || html.Contains("erreurs de calcul ont été observées, la première sur le cœur 3 (P)"));
        check("Rapport : valeurs échappées, aucun lien externe", !raw.Contains("<etat>") && !raw.Contains("Processeur <b>") && raw.Contains("&lt;etat&gt; &amp; fin") && !raw.Contains("http:") && !raw.Contains("https:"));
        check("Rapport : états en toutes lettres", html.Contains(CpuSummary.Wrong) && html.Contains(CpuSummary.Clean));
        check("Diagnostic : l'erreur reste affichée malgré le passage réussi ensuite", d.Components.First(c => c.Key == "cpu") is { Verdict: Verdict.Suspect or Verdict.Faulty or Verdict.Watch });
        Example = string.Join("\n", CpuText.Lines(wrong).Take(3).Concat(CpuText.Incident(errors[0].Fault!)).Append(errors[0].Fault!.Command));
    }

    /// Exemple de restitution issu des essais, affiché par --selftest.
    public static string Example { get; private set; } = "";
}
