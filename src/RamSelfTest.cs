// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Runtime.InteropServices;
using System.Text;
using Saumon.Core;
using Saumon.Workers;

namespace Saumon;

/// Recette du test mémoire : vraies boucles, mais petits tampons privés, mémoire disponible, cœurs et horloge simulés. Aucune charge sur le PC.
public static unsafe class RamSelfTest
{
    /// Mémoire, cœurs et temps simulés. Chaque segment rempli ou comparé fait avancer l'horloge de Cost secondes.
    sealed class Sim(WorkerContext ctx) : RamHost(ctx)
    {
        readonly Lock _gate = new();
        readonly ThreadLocal<int> _core = new(() => -1);
        double _now;
        public long Words = 4099, Free = 0;
        public double Cost = 0.05;
        public int Grants = int.MaxValue, Freed, Allocated;
        public bool Locks = true;
        public List<CoreInfo> Cpu = Many(4);
        public Func<CoreInfo, int> OnPin = _ => 0;
        /// Processeur observé pour le cœur demandé ; par défaut, le premier du cœur.
        public Func<CoreInfo, (int, int)>? Seen;
        public Func<long>? Live;
        public Action<RamStep, int, nint, long>? OnFilled;
        public Action<nint>? OnSuspect;
        public Action<Sim>? OnWork;
        public Func<RamPattern, ulong, ulong>? Wrong;

        public override long SegmentWords => Words;
        public override List<CoreInfo> Cores() => Cpu;
        public override (long, long) Memory() => (64L << 30, Live?.Invoke() ?? Free);
        public override long? Installed() => null;
        public override nint Allocate(long bytes) { if (Allocated >= Grants) return 0; Allocated++; var p = NativeMemory.AlignedAlloc((nuint)bytes, 64); NativeMemory.Clear(p, (nuint)bytes); return (nint)p; }
        public override void Release(nint p) { Freed++; NativeMemory.AlignedFree((void*)p); }
        public override bool Lock(nint p, long bytes) => Locks;
        public override bool WorkingSet(long min, long max) => Locks;
        public override int Pin(CoreInfo core) { int e = OnPin(core); if (e == 0) _core.Value = core.Index; return e; }
        public override (int, int) Where()
        {
            if (_core.Value < 0) return (0, 63);
            var c = Cpu[_core.Value];
            return Seen?.Invoke(c) ?? (c.Group, System.Numerics.BitOperations.TrailingZeroCount(c.Mask));
        }
        public override double Now { get { lock (_gate) return _now; } }
        public override void Wait(double until) { lock (_gate) _now = Math.Max(_now, until); OnWork?.Invoke(this); }
        public override void Worked() { base.Worked(); lock (_gate) _now += Cost; OnWork?.Invoke(this); }
        public override void Filled(RamStep step, int segment, nint p, long words) => OnFilled?.Invoke(step, segment, p, words);
        public override void Suspect(nint address) => OnSuspect?.Invoke(address);
        public override Func<RamPattern, ulong, ulong>? Oracle => Wrong;
    }

    static List<CoreInfo> Many(int n, int smt = 1) => [.. Enumerable.Range(0, n).Select(i => new CoreInfo(i, 0, (ushort)(i * smt / 64), ((1UL << smt) - 1) << i * smt % 64))];

    sealed record Got(RamSummary? Sum, int Code, List<Msg> Messages, Sim Host, WorkerContext Ctx)
    {
        public List<RamFault> Faults => [.. Messages.Where(m => m.T is "error" && m.RamFault != null).Select(m => m.RamFault!)];
    }

    /// segments : place accordée, en segments, une fois la marge déduite.
    static Got Go(string args, int segments, Action<Sim>? setup = null)
    {
        var ms = new MemoryStream();
        var ctx = new WorkerContext(args.Split(' '), ms);
        var host = new Sim(ctx);
        setup?.Invoke(host);
        if (host.Free == 0) host.Free = MemoryTest.Margin + (long)Math.Ceiling(segments * host.Words * 8 / 0.8) + 64;
        RamSummary? s = null;
        int code = 3;
        try { s = MemoryTest.Run(ctx, host); code = WorkerHost.Code(ctx.Errors, null, null, null, s); }
        catch (Exception e) when (e is NotSupportedException or ArgumentException or InvalidDataException) { ctx.Send(new Msg { T = "skip", Text = e.Message }); }
        // Bilan tel que l'application le recevrait, après le passage par le protocole.
        if (s != null) ctx.Send(new Msg { T = "done", Ram = s });
        var all = Encoding.UTF8.GetString(ms.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => Msg.Parse(l)!).ToList();
        return new(all.LastOrDefault(m => m.Ram != null)?.Ram, code, all, host, ctx);
    }

    /// Ce que l'application conclut d'un processus : mêmes fonctions que pour un vrai essai.
    static TestResult Judge(Got g, int seconds, string mode = "full", int? code = null, int dones = 1, DateTime? at = null, bool stopped = false)
    {
        var test = new TestDef("ram", "ram", "Mémoire vive", "", seconds, [("ram", "")]);
        var r = new TestResult { Id = "ram", Key = "ram", Title = "Mémoire vive", Start = at ?? DateTime.Now, Seconds = seconds, Planned = seconds, Ram = g.Sum };
        foreach (var m in g.Messages.Where(m => m.T == "error")) r.Errors.Add(new("ram", m.Text, m.Core) { Ram = m.RamFault });
        var o = TestRunner.Assess("ram", "ram", code ?? g.Code, false, stopped, true, r.Errors.Count, "", r, dones, ramMode: mode, seconds: seconds);
        TestRunner.Conclude(test, r, [o], stopped, new EventHistory(), DateTime.Now);
        return r;
    }

    /// Mémoire que le vrai moteur viserait avec cette place disponible. Windows simulé refuse toute réservation : rien n'est alloué.
    internal static long Target(long available, double seconds, string args) =>
        Go(FormattableString.Invariant($"seconds={seconds:0} {args}").Trim(), 0, s => { s.Words = (64L << 20) / 8; s.Free = available; s.Grants = 0; }).Sum?.Memory.Target ?? 0;

    /// Relectures obligatoires d'un plan, toutes faites, dans le sens que le plan leur donne.
    internal static List<RamSlot> Slots(RamPlan plan, int segments) => [.. plan.Mandatory.SelectMany(m => Enumerable.Range(0, m.Slots).Select(k =>
        new RamSlot(m.Name, m.Kind == RamStepKind.Permute ? RamSummary.Shuffled : (k == 0 ? m.Down1 : m.Down2) ? RamSummary.Descending : RamSummary.Up, k == 0 ? RamSummary.Straight : RamSummary.Opposite, true, segments, segments, 0)))];
    /// Huit lecteurs au placement vérifié, qui se partagent ces segments.
    internal static List<RamReader> Readers(long segments) => [.. Enumerable.Range(0, 8).Select(i => new RamReader(i, $"Cœur {i}", true, segments / 8, 0))];

    /// Essai complet et sans écart, comme il serait enregistré : sert aussi aux règles de diagnostic.
    public static TestResult Passed(double minutes, DateTime at)
    {
        double s = minutes * 60;
        var plan = RamPlan.Build("full", s, 1);
        const long seg = 64L << 20, zone = 64 * seg;
        bool deep = plan.Mandatory.Any(m => m.Kind == RamStepKind.Retain), walk = plan.Mandatory.Any(m => m.Kind == RamStepKind.Walk);
        var sum = new RamSummary
        {
            Engine = MemoryTest.EngineName, Mode = "full", Profile = plan.Name, Planned = s, Elapsed = s, SegmentBytes = seg, Committed = zone, Filled = zone * 24, Compared = zone * 16, Distinct = zone, Full = zone, Crossed = plan.Mandatory.Any(m => m.Cross) ? zone : 0, Complete = true, Credit = plan.Technical ? 0 : s, Technical = plan.Technical,
            End = RamSummary.Done, WalkPositions = walk ? 64 : 0, WalkBytes = walk ? 48L << 20 : 0, Retained = deep ? zone : 0, RetainedFor = deep ? 60 : 0, Cycles = 1,
            Memory = new() { Installed = 16L << 30, Usable = 16L << 30, Available = 9L << 30, Margin = MemoryTest.Margin, Floor = MemoryTest.Floor, Target = zone, Allocated = zone, Locked = zone },
            Slots = Slots(plan, 64), Readers = Readers(16 * 64),
        };
        return new() { Id = "ram", Key = "ram", Title = "Mémoire vive", Status = TestStatus.Ok, Start = at, Seconds = s, Planned = s, Credit = sum.Credit, Ram = sum, WindowsReadable = true };
    }

    public static void Run(Action<string, bool> check)
    {
        void C(string name, bool ok) => check("Mémoire vive : " + name, ok);
        bool Refused(string args) { var g = Go(args, 64); return g.Sum == null && g.Code == 3 && g.Host.Allocated == 0; }
        const long Seg = 4099 * 8;

        // Cas le plus sévère : presque rien n'est accordé, et l'échéance tombe avant la première comparaison.
        var worst = Go("seconds=5400", 4096, s => { s.Words = 1024; s.Grants = 4; s.Cost = 5400; });
        var worstR = Judge(worst, 5400, code: 0);
        C("cas sévère, réservé sans être vérifié : aucune comparaison, aucune zone, aucune durée", worst.Sum is { Compared: 0, Distinct: 0, Full: 0, Complete: false, Credit: 0 } && worst.Sum.Memory.Allocated == 4 * 1024 * 8 && worst.Code == 3);
        C("cas sévère : même un code de réussite falsifié ne donne rien", worstR is { Status: TestStatus.Skipped, Credit: 0 });
        C("cas sévère : dit réservé, aucune zone vérifiée, non concluant", RamText.Conclusion(worstR).Contains("réservés, aucune zone vérifiée, test non concluant"));
        var suspectAt = DateTime.Now.AddDays(-1);
        var whea = EventHistory.Classify([new RawEvent(suspectAt, "Microsoft-Windows-WHEA-Logger", 47, 3, [], [])], []);
        Verdict V(params TestResult[] r) => Diagnosis.Build(new SystemInfo(), whea, [.. r]).Components.First(c => c.Key == "ram").Verdict;
        C("cas sévère : aucun soupçon levé", V(worstR) == Verdict.Suspect);

        // R01, R10 : réservation.
        var few = Go("seconds=720", 64, s => s.Grants = 3);
        C("R01 : moins que le minimum accordé après un calcul admissible, essai incomplet et expliqué", few.Sum is { Complete: false, Credit: 0, End: RamSummary.Reserve } && few.Sum.Missing[0].Contains("accordé que") && few.Code == 3 && few.Host.Freed == 3);
        var half = Go("seconds=720", 64, s => s.Grants = 20);
        C("R01 : bien moins que prévu en profil Standard, incomplet même sans écart", half.Sum is { Complete: false, Credit: 0, Faults: 0 } && half.Sum.Missing.Any(m => m.Contains("réservés sur")));
        var none = Go("seconds=60", 3);
        C("R01 : pas assez de mémoire libre, rien n'est réservé et la raison est dite", none.Sum is { End: RamSummary.Reserve } && none.Host.Allocated == 0 && none.Sum.Missing[0].Contains("Pas assez de mémoire"));

        // Paramètres : refusés avant toute réservation.
        C("demande illisible ou absurde : refusée avant toute réservation", new[] { "share=NaN", "share=0", "share=-1", "share=1", "share=Infinity", "maxgb=-1", "maxgb=0", "maxgb=1e30", "maxgb=NaN", "mode=autre", "seed=-1", "seed=x", "inconnu=1" }.All(a => Refused("seconds=60 " + a)));

        // R02 : échéance à chaque instant d'un essai. Ce qui est rempli n'est jamais compté comme comparé.
        bool Honest(RamSummary s) => s.Problems("full", s.Planned, 0).Count == 0 && (!s.Complete && s.Credit == 0 || s.Slots.All(x => x.Complete)) && s.Compared >= s.Distinct && s.Full <= s.Distinct;
        var cuts = Enumerable.Range(1, 60).Select(k => Go("seconds=60 seed=7", 8, s => s.Cost = 60.0 / k)).ToList();
        C("R02 : échéance à 60 instants différents, bilan toujours cohérent, jamais une étape manquante validée", cuts.All(g => Honest(g.Sum!)));
        C("R02 : aucune comparaison terminée, aucun octet comparé, quel que soit le remplissage", cuts.Where(g => g.Sum!.Slots.All(x => x.Done == 0)).All(g => g.Sum!.Compared == 0 && g.Sum.Distinct == 0 && g.Sum.Credit == 0));
        C("R02 : première inversion seulement, la zone est comparée mais pas vérifiée en entier", cuts.Any(g => g.Sum is { Distinct: > 0, Full: 0, Complete: false }));

        // Profils complets.
        var quick = Go("seconds=60 seed=7", 16, s => s.Cost = 0.01);
        C("profil Rapide complet : zone entière, durée acquise, zéro écart", quick.Code == 0 && quick.Sum is { Complete: true, Credit: 60, Faults: 0, Depth: 1 } q && q.Full == q.Memory.Allocated && Judge(quick, 60) is { Status: TestStatus.Ok, Credit: 60 });
        var std = Go("seconds=720 seed=7", 16, s => s.Cost = 0.05);
        C("profil Standard complet : deux sens, lecteurs croisés, 64 positions de bits", std.Sum is { Complete: true, Depth: 2, WalkPositions: 64 } t && t.Slots.Any(x => x.Direction == RamSummary.Descending) && t.Crossed == t.Committed && t.WalkBytes == 3 * Seg);
        var deep = Go("seconds=5400 seed=7", 16, s => s.Cost = 0.1);
        C("profil Approfondi complet : ordre permuté, déplacements, repos sans réécriture", deep.Sum is { Complete: true, Depth: 3, Credit: 5400 } p0 && p0.Retained == p0.Committed && p0.RetainedFor > 59.9 && p0.Rest > 119.9 && p0.Slots.Any(x => x.Motif == "déplacements de blocs" && x.Complete));
        C("quantités distinctes : écrit, comparé, distinct et vérifié ne se confondent pas", deep.Sum!.Compared > deep.Sum.Distinct && deep.Sum.Filled != deep.Sum.Compared && deep.Sum.Distinct == deep.Sum.Full);
        var free = Go("seconds=300", 16, s => s.Cost = 0.05);
        C("durée libre : essai technique, aucune durée acquise", free.Sum is { Complete: true, Technical: true, Credit: 0 });
        var slow = Go("seconds=60 seed=7", 400, s => s.Cost = 0.05);
        C("machine lente ou grande mémoire : échantillon fixé et annoncé avant l'essai", slow.Sum is { } sl && sl.Committed < sl.Memory.Allocated && sl.Committed > 0 && sl.Limits.Any(l => l.StartsWith("Échantillon", StringComparison.Ordinal)) && (!sl.Complete || sl.Full == sl.Committed));

        // R03 : relire cent fois le même segment ne vaut pas deux segments.
        var loop = Go("seconds=60 mode=board seed=7", 4, s => s.Cost = 0.01);
        C("R03 : relectures répétées, le volume augmente mais pas la plage distincte", loop.Sum is { } lo && lo.Compared > 50 * lo.Distinct && lo.Distinct == 4 * Seg && lo.Credit == 0);

        // R04 : bits altérés à des endroits précis, retrouvés à l'identique.
        foreach (var (name, seg, word, bit) in ((string, int, long, int)[])[("premier mot", 0, 0, 0), ("dernier mot, hors des vecteurs", 15, 4098, 63), ("fin d'un segment", 6, 4098, 31), ("début du segment suivant", 7, 0, 32), ("bit 63 au milieu", 9, 2050, 63)])
        {
            var hit = Go("seconds=60 seed=7", 16, s => s.OnFilled = (step, i, p, n) => { if (step.Name == "aléatoire 1" && i == seg) ((ulong*)p)[word] ^= 1UL << bit; });
            var f = hit.Faults.FirstOrDefault();
            ulong want = f == null ? 0 : RamKernels.Reference(RamPlan.Build("full", 60, 7).Mandatory[1].Pattern, (ulong)seg * 4099 + (ulong)word);
            C($"R04 : {name}, valeur, différence, motif et position exacts", hit.Code == 2 && hit.Faults.Count == 1 && hit.Sum!.Faults == 1 && f!.Segment == seg && f.Word == seg * 4099L + word && f.Xor == (1UL << bit).ToString("X16") && f.Bits == 1 && f.Expected == want.ToString("X16") && f.Motif == "aléatoire 1" && f.ReferenceValid);
        }
        // Toute comparaison est faite avant la réécriture : la première valeur lue est gardée.
        var fleeting = Go("seconds=60 seed=7", 16, s =>
        {
            s.OnFilled = (step, i, p, n) => { if (step.Name == "aléatoire 1" && i == 5) ((ulong*)p)[100] ^= 4; };
            s.OnSuspect = p => *(ulong*)p ^= 4; // la mémoire « redevient » correcte juste après l'observation
        });
        C("R07 : écart passager, première observation gardée, relectures correctes, un premier niveau de preuve", fleeting.Faults is [{ Xor: "0000000000000004", Same: Reread.Correct, Witness: Reread.Correct }] && Proofs.State(new("ram", "") { Ram = fleeting.Faults[0] }) == Confirmation.Negative);
        var stuck = Go("seconds=60 seed=7", 16, s => s.OnFilled = (step, i, p, n) => { if (step.Name == "aléatoire 1" && i == 5) ((ulong*)p)[100] ^= 4; });
        C("R07 : écart persistant revu par un autre cœur, second niveau de preuve", stuck.Faults is [{ Same: Reread.SameWrong, Witness: Reread.SameWrong, WitnessWhere: not "" }] && Proofs.State(new("ram", "") { Ram = stuck.Faults[0] }) == Confirmation.Independent);
        C("R07 : le lecteur témoin n'est jamais le premier lecteur", stuck.Faults[0].WitnessWhere != stuck.Faults[0].Where);
        var stuckR = Judge(stuck, 60);
        string said = string.Join(" ", RamText.Lines(stuckR).Concat(RamText.Incident(stuck.Faults[0])));
        C("R07 : aucune barrette nommée, position logique seulement", stuckR.Status == TestStatus.Errors && said.Contains("sans désigner une barrette") && !System.Text.RegularExpressions.Regex.IsMatch(said, "DIMM|barrette [0-9]"));

        // R05 : reproduction, tailles impaires, référence fautive.
        C("R05 : même graine, mêmes données", Enumerable.Range(0, 2).Select(_ => Go("seconds=60 seed=99", 8, s => s.OnFilled = (step, i, p, n) => { if (step.Name == "aléatoire 1" && i == 3) ((ulong*)p)[7] ^= 1; }).Faults[0]).ToList() is [var a1, var a2] && a1.Expected == a2.Expected && a1.Word == a2.Word && a1.Obtained == a2.Obtained);
        C("R05 : tailles paires, impaires et minuscules, sans écart ni dépassement", new long[] { 1, 2, 3, 5, 7, 8, 9, 63, 64, 65, 127, 1023, 4096, 4097 }.All(Guarded));
        C("R05 : ordre permuté, chaque ligne une seule fois", new long[] { 1, 2, 3, 4, 5, 6, 7, 12, 97, 512, 1000 }.All(n => { long st = RamKernels.Stride(n), at = n / 3; var seen = new HashSet<long>(); for (long k = 0; k < n; k++) { seen.Add(at); at += st; if (at >= n) at -= n; } return seen.Count == n; }));
        var oracle = Go("seconds=60", 16, s => s.Wrong = (p, i) => RamKernels.Reference(p, i) ^ (i == 3 ? 1UL : 0));
        var oracleR = Judge(oracle, 60);
        C("R05 : référence contredite avant l'essai, verdict suspendu, rien contre la mémoire", oracle.Sum is { End: RamSummary.BadReference, Faults: 0, ReferenceFaults: 1, Complete: false } && oracleR is { Status: TestStatus.Skipped, Credit: 0 }
            && Diagnosis.Build(new SystemInfo(), new(), [oracleR]).Components.First(c => c.Key == "ram") is { Verdict: not (Verdict.Faulty or Verdict.Suspect) });
        C("R05 : la référence indépendante ne partage aucune formule avec les boucles", Enumerable.Range(0, 2000).All(i => { var p = new RamPattern("x", (ulong)i * 0x1234567890ABCDEF, RamPlan.Golden + (ulong)i, i % 2 == 0); ulong at = (ulong)i * 0x0F0F0F0F0F1; return RamKernels.Reference(p, at) == RamKernels.Value(p, at); }));

        // R06 : verrouillage, placement, nombreux cœurs.
        var loose = Go("seconds=60 seed=7", 16, s => s.Locks = false);
        C("R06 : verrouillage refusé, essai possible et limite visible", loose.Sum is { Complete: true } && loose.Sum.Memory.Locked == 0 && loose.Sum.Limits.Any(l => l.Contains("non verrouillés")));
        void Break(Sim s) => s.OnFilled = (step, i, p, n) => { if (step.Name != "mesure du débit" && step.Pattern.Name == "adresse") ((ulong*)p)[100] ^= 4; };
        var unpinned = Go("seconds=60 seed=7", 16, s => { Break(s); s.OnPin = _ => 87; });
        C("R06 : placement refusé, écarts gardés sans aucun cœur désigné", unpinned.Faults.Count >= 16 && unpinned.Faults.All(f => !f.Located && f.Core == -1 && f.PinResult == 87 && f.Witness == Reread.NotTried) && unpinned.Messages.Where(m => m.T == "error").All(m => m.Core == -1));
        var elsewhere = Go("seconds=60 seed=7", 16, s => { Break(s); s.Seen = _ => (0, 50); });
        C("R06 : Windows accepte mais exécute ailleurs, aucun cœur désigné", elsewhere.Faults.Count >= 16 && elsewhere.Faults.All(f => !f.Located && f.Core == -1 && f.PinResult == 0 && f.SeenLogical == 50));
        int calls = 0;
        var moved = Go("seconds=60 seed=7", 4, s => { Break(s); s.Cpu = Many(1); s.Seen = c => Volatile.Read(ref calls) > 0 ? (0, 9) : (c.Group, 0); s.OnSuspect = _ => Interlocked.Increment(ref calls); });
        C("R06 : déplacement pendant la lecture, l'attribution est retirée", moved.Sum!.Migrations > 0 && (moved.Messages.Any(m => m.T == "replay" && m.RamFault is { Located: false, Core: -1 }) || moved.Faults.All(f => !f.Located)));
        var big = Go("seconds=720 seed=7", 64, s => { s.Cpu = Many(24, 4); s.Cost = 0.01; });
        C("R06 : 24 cœurs sur deux groupes logiques, tous lisent à tour de rôle", big.Sum is { Complete: true } && big.Host.Cpu[^1].Group == 1 && big.Sum.Readers.Count == 24 && big.Sum.Readers.All(r => r.Verified));
        var smt = Go("seconds=720 seed=7", 16, s => { s.Cpu = Many(4, 2); s.Seen = c => (0, System.Numerics.BitOperations.TrailingZeroCount(c.Mask) + 1); });
        C("R06 : deuxième fil du même cœur, toujours le même cœur physique", smt.Sum!.Readers.All(r => r.Verified) && smt.Sum.Crossed == smt.Sum.Committed);
        var alone = Go("seconds=720 seed=7", 16, s => s.Cpu = Many(1));
        C("R06 : un seul cœur, lecture croisée impossible et dite", alone.Sum is { Complete: true, Crossed: 0 } && alone.Sum.Limits.Any(l => l.Contains("croisés non garantis")));

        // Un seul lecteur en cause : indice contre lui seulement si les autres ont eu la même occasion.
        TestResult Reader(int others, Reread witness)
        {
            var r = Judge(quick, 60);
            r.Status = TestStatus.Errors; r.Credit = 0;
            r.Ram = Passed(1, r.Start).Ram; r.Ram!.Faults = 6; r.Ram.Credit = 0;
            r.Ram.Readers = [new(2, "Cœur 2", true, 100, 6), .. Enumerable.Range(3, 5).Select(i => new RamReader(i, $"Cœur {i}", true, i < 3 + others ? 100 : 2, 0))];
            for (int k = 0; k < 6; k++) r.Errors.Add(new("ram", "x", 2) { Ram = new() { Id = k, Segment = k, Motif = k % 2 == 0 ? "a" : "b", Core = 2, Where = "Cœur 2", Located = true, Same = Reread.Correct, Witness = witness } });
            return r;
        }
        ComponentReport Cpu(TestResult r) => Diagnosis.Build(new SystemInfo(), new(), [r]).Components.First(c => c.Key == "cpu");
        C("lecteur unique, autres cœurs comparables sans écart : piste processeur", Cpu(Reader(4, Reread.Correct)).Verdict == Verdict.Suspect);
        C("lecteur unique, autres cœurs presque pas sollicités : aucune piste processeur", Cpu(Reader(1, Reread.Correct)).Evidence.Count == 0);
        C("lecteur unique, mais valeur fausse revue par un autre cœur : aucune piste processeur", Cpu(Reader(4, Reread.SameWrong)).Evidence.Count == 0);

        // R08 : bilans absents, falsifiés ou d'une autre version, avec un code de réussite.
        Got With(Action<RamSummary>? alter) { var c = Go("seconds=60 seed=7", 16, s => s.Cost = 0.01); alter?.Invoke(c.Sum!); return c; }
        bool Zero(Got g, int dones = 1) => Judge(g, 60, code: 0, dones: dones) is { Status: TestStatus.Skipped, Credit: 0 } r && r.Notes.Any(n => n.StartsWith("Anomalie de protocole", StringComparison.Ordinal));
        C("R08 : bilan absent", Zero(quick with { Sum = null }));
        C("R08 : bilan reçu deux fois", Zero(With(null), 2));
        foreach (var (name, alter) in ((string, Action<RamSummary>)[])[
            ("tronqué", s => s.Slots = []), ("sans listes", s => s.Slots = null!), ("mauvais mode", s => s.Mode = "load"), ("version future", s => s.Format = "ram-9"), ("autre durée", s => s.Planned = 720),
            ("compteur négatif", s => s.Compared = -1), ("plus vérifié que réservé", s => s.Distinct = s.Memory.Allocated * 2), ("vérifié sans comparaison", s => s.Compared = 0), ("couverture impossible", s => s.Full = s.Distinct + 1),
            ("étape retirée du bilan", s => s.Slots.RemoveAt(0)), ("étape remplacée par une autre", s => s.Slots[0] = s.Slots[2]), ("étape inachevée mais complet", s => s.Slots[0] = s.Slots[0] with { Done = 1 }), ("terminé avant l'heure", s => s.Elapsed = 20), ("durée gonflée", s => s.Credit = 5400), ("écarts sans détail", s => s.Faults = 3)])
            C($"R08 : bilan {name}, zéro durée et anomalie dite", Zero(With(alter)));
        // Écart reçu, puis bilan perdu ou plantage : la preuve reste.
        var crash = new TestResult { Id = "ram", Key = "ram", Start = DateTime.Now, Seconds = 30, Errors = [new("ram", "x", 1) { Ram = stuck.Faults[0] }] };
        TestRunner.Conclude(new("ram", "ram", "Mémoire vive", "", 60, [("ram", "")]), crash, [TestRunner.Assess("ram", "ram", unchecked((int)0xC0000005), false, false, false, 1, "", crash)], false, new EventHistory(), DateTime.Now);
        C("écart vérifié puis plantage : preuve conservée, composant en faute", crash.Status == TestStatus.Crashed && Diagnosis.Build(new SystemInfo(), new(), [crash]).Components.First(c => c.Key == "ram").Verdict == Verdict.Faulty);
        C("écart vérifié sans bilan : erreur gardée", Judge(stuck with { Sum = null }, 60, code: 2) is { Status: TestStatus.Errors, Credit: 0 });

        // R09 : anciens essais et suites d'essais courts.
        var at = DateTime.Now.AddHours(-2);
        TestResult Old(double min, DateTime t) => new() { Id = "ram", Key = "ram", Title = "Mémoire vive", Status = TestStatus.Ok, Seconds = min * 60, Start = t };
        C("R09 : ancien essai de 90 min au contenu inconnu, soupçon atténué mais pas levé", V(Old(90, at)) == Verdict.Watch);
        C("R09 : 90 essais courts identiques, soupçon intact", V([.. Enumerable.Range(0, 90).Select(i => Passed(1, at.AddMinutes(i)))]) == Verdict.Suspect);
        C("R09 : huit essais Standard ne font pas un essai Approfondi", V([.. Enumerable.Range(0, 8).Select(i => Passed(12, at.AddMinutes(12 * i)))]) == Verdict.Watch);
        C("R09 : un essai Approfondi complet lève le soupçon", V(Passed(90, at)) == Verdict.Clean);
        C("R09 : aucun essai approfondi inventé pour un ancien résultat", Diagnosis.Build(new SystemInfo(), new(), [Old(90, at)]).Components.First(c => c.Key == "ram") is { Verdict: Verdict.Clean, Proven: false });

        // R10 : fins en cours de route.
        using (var live = new WorkerContext(["seconds=5400", "seed=7"], new MemoryStream()))
        {
            var h = new Stopper(live);
            var s = MemoryTest.Run(live, h);
            C("R10 : arrêt demandé pendant le repos, pris en compte et mémoire rendue", s is { End: RamSummary.Stopped, Complete: false, Credit: 0, Retained: 0 } && h.Freed == h.Allocated && h.Allocated > 0);
        }
        int looks = 0;
        var squeeze = Go("seconds=720 seed=7", 32, s => { long start = MemoryTest.Margin + 40 * Seg * 2; s.Live = () => Interlocked.Increment(ref looks) > 200 ? 300L << 20 : start; });
        C("R10 : baisse soudaine de mémoire disponible, arrêt expliqué et mémoire rendue", squeeze.Sum is { End: RamSummary.Pressure, Complete: false, Credit: 0 } && squeeze.Sum.Missing[0].Contains("mémoire disponible") && squeeze.Host.Freed == squeeze.Host.Allocated && squeeze.Sum.Memory.Lowest == 300L << 20);

        // Injection : retrouvée, jamais comptée contre la mémoire.
        var inject = Go("seconds=60 seed=7 inject", 16);
        var injectR = Judge(inject, 60);
        C("erreur volontaire retrouvée, code 2, aucune conséquence sur la santé", inject.Code == 2 && inject.Sum is { Injected: 1, Faults: 0, Simulated: true, Credit: 0 } && Diagnosis.Build(new SystemInfo(), new(), [injectR]).Components.First(c => c.Key == "ram").Evidence.Count == 0 && TestRunner.SafetyStop(injectR, []) == null);
        C("vrai écart : la suite de la campagne n'est pas lancée", TestRunner.SafetyStop(stuckR, []) != null);

        // Modes partagés : leur travail ne compte que pour leur parcours.
        var load = Go("seconds=60 mode=load seed=7", 16, s => s.Cost = 0.01);
        C("charge combinée : bilan complet dans son mode, aucune durée pour la mémoire", load.Code == 0 && load.Sum is { Mode: "load", Complete: true, Credit: 0 } && Judge(load, 60, "load") is { Credit: 0 });
        var board = Go("seconds=60 mode=board seed=7", 16, s => { s.Cost = 0.01; s.OnWork = h => { if (h.Now > 5) h.Stop(); }; });
        C("C05 : arrêt normal par le parcours carte mère, bilan recevable, aucune durée pour la mémoire", board.Code == 0 && board.Sum is { Mode: "board", Credit: 0, Compared: > 0 } && Judge(board, 60) is { Credit: 0, Status: TestStatus.Skipped });

        // Déplacements : altération, bloc mal placé, sentinelle.
        C("déplacements de blocs : altération, mauvais emplacement, bloc non écrit et sentinelle distingués", Moves());
        // Propriétés, sur des plans et des tailles tirés au hasard à graine fixe.
        var rnd = new Random(20261224);
        C("propriété : l'engagement ne dépasse jamais l'obtenu et respecte la part minimale", Enumerable.Range(0, 3000).All(_ =>
        {
            var plan = RamPlan.Build("full", new double[] { 60, 720, 5400, 37 }[rnd.Next(4)], (ulong)rnd.NextInt64());
            int got = rnd.Next(4, 3000), n = plan.Commit(got, rnd.NextDouble() * plan.Seconds, rnd.NextDouble() * rnd.NextDouble());
            var z = RamPlan.Spread(got, n);
            return n >= Math.Min(4, got) && n <= got && n >= Math.Ceiling(got * plan.MinShare) && z.Length == n && z.Distinct().Count() == n && z[0] == 0 && z[^1] == got - 1;
        }));
        C("propriété : la moindre altération d'un bit est vue une fois, à sa place, dans les deux sens", Enumerable.Range(0, 400).All(_ => OneBit(rnd)));
    }

    /// Arrêt demandé au milieu du premier repos.
    sealed class Stopper(WorkerContext ctx) : RamHost(ctx)
    {
        readonly Lock _gate = new();
        double _now;
        int _waits;
        public int Freed, Allocated;
        public override long SegmentWords => 512;
        public override List<CoreInfo> Cores() => Many(2);
        public override (long, long) Memory() => (16L << 30, MemoryTest.Margin + 8 * 4096 * 2);
        public override nint Allocate(long bytes) { Allocated++; return (nint)NativeMemory.AlignedAlloc((nuint)bytes, 64); }
        public override void Release(nint p) { Freed++; NativeMemory.AlignedFree((void*)p); }
        public override bool Lock(nint p, long bytes) => true;
        public override bool WorkingSet(long min, long max) => true;
        public override double Now { get { lock (_gate) return _now; } }
        public override void Wait(double until) { lock (_gate) _now = Math.Max(_now, until); if (++_waits == 20) Stop(); }
        public override void Worked() { lock (_gate) _now += 0.1; }
    }

    /// Boucles sur un tampon entouré de gardes : rien ne doit être lu faux, ni écrit au-delà.
    static bool Guarded(long words)
    {
        var all = (ulong*)NativeMemory.AlignedAlloc((nuint)(words + 16) * 8, 64);
        try
        {
            const ulong guard = 0xDEADBEEFCAFEF00D;
            foreach (int shift in (int[])[8, 9]) // début aligné sur 32 octets, puis non aligné
            {
                for (long i = 0; i < words + 16; i++) all[i] = guard;
                var p = all + shift - (shift == 9 ? 2 : 0);
                long bad = 0;
                void Count(ulong* a, long w, ulong g, ulong e, bool v) => bad++;
                var pat = new RamPattern("x", 3, RamPlan.Golden, true);
                RamKernels.Fill(p, words, pat, 5);
                bad += RamKernels.Check(p, words, pat, 5, 0, true, true, Count) + RamKernels.Check(p, words, pat, 5, ulong.MaxValue, false, true, Count) + RamKernels.CheckPermuted(p, words, pat, 5, Count);
                for (int t = 0; t < 64; t += 21) bad += RamKernels.Walk(p, words, t, t % 2 == 0 ? 0 : ulong.MaxValue, null, Count);
                RamKernels.Move(p, words, pat, 5);
                bad += RamKernels.CheckMove(p, words, pat, 5, Count);
                for (ulong* q = all; q < p; q++) if (*q != guard) return false;
                for (ulong* q = p + words; q < all + words + 16; q++) if (*q != guard) return false;
                if (bad != 0) return false;
            }
            return true;
        }
        finally { NativeMemory.AlignedFree(all); }
    }

    static bool OneBit(Random rnd)
    {
        long n = rnd.Next(1, 700), w = rnd.NextInt64(n);
        int bit = rnd.Next(64);
        var p = (ulong*)NativeMemory.AlignedAlloc((nuint)n * 8, 64);
        try
        {
            var pat = new RamPattern("x", (ulong)rnd.NextInt64(), (ulong)rnd.NextInt64(), rnd.Next(2) == 0);
            ulong first = (ulong)rnd.NextInt64();
            RamKernels.Fill(p, n, pat, first);
            p[w] ^= 1UL << bit;
            foreach (bool down in (bool[])[false, true])
            {
                long at = -1; ulong x = 0;
                if (RamKernels.Check(p, n, pat, first, 0, down, false, (_, word, got, want, _) => { at = word; x = got ^ want; }) != 1 || at != w || x != 1UL << bit) return false;
            }
            return true;
        }
        finally { NativeMemory.AlignedFree(p); }
    }

    static bool Moves()
    {
        const long n = 9001;
        var p = (ulong*)NativeMemory.AlignedAlloc((nuint)n * 8, 64);
        try
        {
            var pat = new RamPattern("x", 11, RamPlan.Golden, true);
            string Nature(Action spoil)
            {
                RamKernels.Move(p, n, pat, 0);
                spoil();
                var seen = new List<string>();
                RamKernels.CheckMove(p, n, pat, 0, (_, w, got, _, _) => seen.Add(RamKernels.MoveNature(n, pat, 0, w, got)));
                return string.Join("+", seen.Distinct());
            }
            var (from, to, len) = RamKernels.Blocks(n).First(b => b.Length == 257);
            return Nature(() => { }) == "" && Nature(() => p[to + 5] ^= 8) == "donnée altérée" && Nature(() => { for (long i = 0; i < len; i++) p[to + i] = p[from + i + 1]; }) == "bloc mal placé"
                && Nature(() => { for (long i = 0; i < len; i++) p[to + i] = RamKernels.Sentinel(to + i); }) == "bloc non écrit" && Nature(() => p[to + len] = p[from + len]) == "sentinelle écrasée" && Nature(() => p[9] ^= 1) == "donnée altérée";
        }
        finally { NativeMemory.AlignedFree(p); }
    }
}
