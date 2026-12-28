// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Diagnostics;
using System.Globalization;
using System.Text;
using Saumon.Core;
using Saumon.Workers;

namespace Saumon;

/// Recette du test graphique sans carte physique : horloge virtuelle, carte simulée, inventaires et incidents provoqués.
/// Chaque défaut simulé modifie réellement des données que le moteur relit : aucune fonction d'erreur n'est appelée directement.
static class GpuSelfTest
{
    sealed record Outcome(GpuSummary S, List<Msg> Msgs, int Errors, int Omitted, int LiveAfter, SimCard Card)
    {
        public List<GpuFault> Faults => Msgs.Where(m => m.T == "error" && m.Gpu != null).Select(m => m.Gpu!).ToList();
        public int Code => WorkerHost.Code(Errors, null, [S]);
    }

    const string UuidA = "00112233445566778899AABBCCDDEEFF", UuidB = "FFEEDDCCBBAA99887766554433221100";

    static GpuOptions Opt(HashSet<string>? inject = null, long maxBytes = long.MaxValue, long ram = 32L << 30, ulong seed = 7) => new()
    {
        TransferBytes = 1L << 20, WitnessBytes = 512L << 10, Inject = inject ?? [], MaxBytes = maxBytes, AvailableRam = ram, Seed = seed, Session = "sim00001", Engine = "simulation",
    };

    static (SimCard Card, SimClock Clock) Make(long gib = 8, bool? shared = false, bool budget = true, long maxAllocMib = 2048, string uuid = UuidA, bool denormals = true, string? name = null)
    {
        var clock = new SimClock();
        long global = gib << 30;
        var info = SimCard.Card(uuid, name ?? $"Carte simulée {gib} Gio", global, maxAllocMib << 20, shared, denormals);
        return (new SimCard(clock, info, global) { Budget = budget ? (global - (256L << 20), 300L << 20) : null }, clock);
    }

    static Outcome Go(SimCard card, SimClock clock, double seconds, bool burn = false, GpuOptions? o = null, GpuReference? r = null, GpuReplay? replay = null, double? stopAt = null,
        bool link = false, Action<GpuEngine>? inspect = null, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        var watch = Stopwatch.StartNew();
        var ms = new MemoryStream();
        GpuSummary s;
        int errors, omitted, live;
        using (var ctx = new WorkerContext([$"seconds={seconds.ToString(CultureInfo.InvariantCulture)}"], ms))
        {
            clock.Ctx = ctx;
            clock.StopAt = stopAt;
            var engine = new GpuEngine(ctx, clock, card, GpuPlan.Build(seconds, burn, link), o ?? Opt(), r);
            s = replay != null ? engine.Replay(replay) : engine.Run();
            errors = ctx.Errors; omitted = ctx.Omitted; live = card.Live;
            inspect?.Invoke(engine);
        }
        if (Environment.GetEnvironmentVariable("SAUMON_SIM_TIMES") != null) Console.Error.WriteLine($"ligne {line} : {watch.Elapsed.TotalSeconds:0.00} s réelles pour {seconds} s simulées");
        card.Dispose();
        return new(s, Lines(ms), errors, omitted, live, card);
    }

    static List<Msg> Lines(MemoryStream ms) =>
        Encoding.UTF8.GetString(ms.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(Msg.Parse).OfType<Msg>().ToList();

    /// Ce que l'application range après un test d'une carte : protocole recoupé, puis classement et durée acquise.
    static TestResult Result(Outcome o, string mode = "full", bool stopped = false, EventHistory? seen = null, DateTime? start = null)
    {
        var id = o.S.Target.Id;
        var test = new TestDef($"gpu:{id}", $"gpu:{id}", o.S.Target.Name, "", (int)Math.Round(o.S.Planned), [("gpu", $"device={id}" + (mode == "burn" ? " mode=burn" : ""))]) { Profile = o.S.Profile };
        var res = new TestResult { Id = test.Id, Key = test.Key, Title = test.Title, Start = start ?? DateTime.Now.AddHours(-1), Seconds = o.S.Elapsed, Profile = o.S.Profile, Planned = test.Seconds };
        foreach (var m in o.Msgs.Where(m => m.T == "error")) res.Errors.Add(new TestError(m.Component, m.Text) { Gpu = m.Gpu });
        res.Gpus = [o.S];
        var outcome = TestRunner.Assess("gpu", "gpu", o.Code, false, stopped, true, o.Errors, o.S.LastStep, res, 1, id, mode);
        TestRunner.Conclude(test, res, [outcome], stopped, seen ?? EventHistory.Classify([], []), res.Start.AddSeconds(o.S.Elapsed + 5));
        return res;
    }

    /// part : 0 tout, 1 les scénarios de bout en bout, 2 le reste. Les deux moitiés sont indépendantes et peuvent tourner ensemble.
    public static void Run(Action<string, bool> check, int part = 0)
    {
        var total = Stopwatch.StartNew();
        void Check(string name, bool ok) => check("GPU · " + name, ok);

        if (part != 2) Scenarios(Check);
        if (part == 1) return;
        Plans(Check);
        Vectors(Check);
        Inventory(Check);
        Cli(Check);
        Reference(Check);
        Protocol(Check);
        History(Check);
        Check($"Recette simulée en moins de 120 s ({total.Elapsed.TotalSeconds:0.0} s)", total.Elapsed.TotalSeconds < 120);
    }

    // ---------------------------------------------------------------- Profils et durées

    static void Plans(Action<string, bool> Check)
    {
        int[][] want = [[4, 8, 18, 14, 8, 5, 3], [12, 48, 150, 120, 84, 48, 18], [20, 150, 600, 450, 300, 210, 70], [30, 300, 1200, 900, 600, 420, 150]];
        string[] names = ["Rapide · 60 s", "Standard · 8 min", "Étendu · 30 min", "Approfondi · 60 min"];
        for (int t = 0; t < 4; t++)
        {
            var p = GpuPlan.Build(GpuPlan.Durations[t], false);
            Check($"Budgets exacts du profil {names[t]}", p.Windows.Select(w => w.Seconds).SequenceEqual(want[t].Select(x => (double)x)) && p.Windows.Sum(w => w.Seconds) == GpuPlan.Durations[t]
                && !p.Technical && !p.Burn && p.Tier == t && p.Name == names[t]);
        }
        var odd = GpuPlan.Build(12, false);
        Check("Durée hors profil : essai technique, sans valeur de santé", odd.Technical && odd.Name.StartsWith("Essai technique") && Math.Abs(odd.Windows.Sum(w => w.Seconds) - 12) < 1e-9);
        var burn = GpuPlan.Build(20, true);
        Check("Charge de l'alimentation : calibrage puis calcul seulement, aucune passe mémoire exigée",
            burn.Burn && burn.Windows.Select(w => w.Phase).SequenceEqual([GpuPhase.Calibrate, GpuPhase.Compute]) && burn.MemoryPasses == 0 && Math.Abs(burn.Windows.Sum(w => w.Seconds) - 20) < 1e-9);
        Check("Minima fixés par le profil (passes, parcours, contrôles, cycles)", GpuPlan.Build(3600, false) is { MemoryPasses: 3, Ladders: 2, Checkpoints: 3, Cycles: 3 } && GpuPlan.Build(60, false) is { MemoryPasses: 1, Ladders: 1, Cycles: 1 });
        Check("Profil rapide : adresse et graine au minimum ; étendu : bandes et parcours permuté en plus",
            Pattern.Required(0).SequenceEqual(["adresse et graine"]) && Pattern.Required(2).Contains("bandes") && Pattern.Required(2).Contains("parcours permuté") && Pattern.Required(1).Intersect(Pattern.Historic).Count() == 5);
        Check("Le bit mobile parcourt les 64 positions", Enumerable.Range(0, 64).Select(i => Pattern.Pass(i, 1)[5].A).Distinct().Count() == 64);

        // Durée graphique propre : rien d'autre ne bouge, 30 min proposées dans l'application et acceptées en ligne de commande.
        var cards = new List<GpuDevice> { SimCard.Card(UuidA, "Carte A", 8L << 30, 2L << 30), SimCard.Card(UuidB, "Carte B", 8L << 30, 2L << 30) };
        var sys = new SystemInfo { GpuCards = cards };
        foreach (var depth in new[] { Depth.Quick, Depth.Standard, Depth.Deep })
        {
            var a = TestDef.Plan(sys, depth);
            var b = TestDef.Plan(sys, depth, gpuSeconds: 1800);
            bool same = a.Where(t => !t.Key.StartsWith("gpu")).Select(t => (t.Id, t.Seconds, string.Join("|", t.Workers))).SequenceEqual(b.Where(t => !t.Key.StartsWith("gpu")).Select(t => (t.Id, t.Seconds, string.Join("|", t.Workers))));
            Check($"Changer la durée graphique ne change rien d'autre ({depth})", same && b.Count(t => t.Key.StartsWith("gpu:")) == 2 && b.Where(t => t.Key.StartsWith("gpu:")).All(t => t.Seconds == 1800 && t.Profile == "Étendu · 30 min"));
        }
        var def = TestDef.Plan(sys, Depth.Standard);
        Check("Correspondance globale 1/8/30 min conservée", TestDef.Plan(sys, Depth.Quick).First(t => t.Key.StartsWith("gpu:")).Seconds == 60 && def.First(t => t.Key.StartsWith("gpu:")).Seconds == 480 && TestDef.Plan(sys, Depth.Deep).First(t => t.Key.StartsWith("gpu:")).Seconds == 1800);
        Check("Profil 30 min proposé dans l'application", TestDef.GpuDurations.SequenceEqual([60, 480, 1800, 3600]));
        Check("Toutes les cartes : une par une, chacune sa carte et son profil", def.Where(t => t.Key.StartsWith("gpu:")).Select(t => TestRunner.Target(t)).SequenceEqual(cards.Select(c => c.Id)));
        Check("Une seule carte choisie : seule elle est testée", TestDef.Plan(sys, Depth.Quick, gpuCard: cards[1].Id).Where(t => t.Key.StartsWith("gpu:")).Select(t => t.Key).SequenceEqual([cards[1].Key]));
        // Révisé en 0.2.4 : la ou les cartes sont nommées (était : « mode=burn » seul, donc la première carte trouvée par le processus).
        Check("Alimentation : la carte graphique reste en mode burn, toutes les cartes ou la seule carte choisie", def.First(t => t.Id == "power").Workers.Contains(("gpu", "mode=burn device=all"))
            && TestDef.Plan(sys, Depth.Standard, gpuCard: cards[1].Id).First(t => t.Id == "power") is var one && one.Workers.Contains(("gpu", $"mode=burn device={cards[1].Id}")) && one.LoadGpus.SequenceEqual([cards[1].Id]));
    }

    // ---------------------------------------------------------------- Vecteurs fixes

    static void Vectors(Action<string, bool> Check)
    {
        var r = new GpuReference();
        Check("Référence du processeur : vecteurs fixes retrouvés", r.SelfCheck().Count == 0);
        var t = GpuVectors.Fp32[0];
        Check("FMA FP32 : fusionnée B2800000, produit puis somme 00000000", r.Fma(t.X, t.Y, t.Z) == 0xB2800000 && r.Add(r.Mul(t.X, t.Y), t.Z) == 0x00000000);

        // La carte simulée calcule les motifs d'après le source OpenCL : indices au-delà de 512 Mio et de 4 Gio, sans les allouer réellement.
        var (card, _) = Make(16, maxAllocMib: 8192);
        card.Capacity = 64L << 30;
        var big = card.Alloc((4L << 30) + (1L << 24), out _)!;
        var random = new Pattern("aléatoire", 1, 0xD6E8FEB86659FD93, Pattern.Golden);
        card.Fill(big, 0, big.Bytes / 8, 0, random, 0);
        ulong At(ulong i) { var b = new byte[8]; card.Read(big, (long)i * 8, b); return BitConverter.ToUInt64(b); }
        Check("Motif v1 de la carte simulée : indices 0, 1, 67 108 863 à 67 108 865", GpuVectors.Random.All(v => At(v.I) == v.Word));
        var seeded = new Pattern("adresse et graine", 2, GpuVectors.PatternSeed, 0);
        card.Fill(big, 0, big.Bytes / 8, 0, seeded, 0);
        Check("Motif adresse et graine de la carte simulée : jusqu'au-delà de 4 Gio", GpuVectors.Seeded.All(v => At(v.I) == v.Word));
        // Deux tampons de 512 Mio : le second reprend l'indice global, il ne repart pas de zéro.
        var c0 = card.Alloc(512L << 20, out _)!; var c1 = card.Alloc(512L << 20, out _)!;
        card.Fill(c0, 0, 1L << 26, 0, random, 0); card.Fill(c1, 0, 1L << 26, 1L << 26, random, 0);
        var w = new byte[8]; card.Read(c1, 0, w);
        Check("Second tampon : indice global 67 108 864, pas 0", BitConverter.ToUInt64(w) == GpuVectors.Random[3].Word);
        card.Dispose();
        Check("Référence qui repart de 0 au second tampon : refusée", new RestartRef().SelfCheck().Count > 0);
        Check("Référence de charge fausse : refusée", new WorkRef().SelfCheck().Count > 0);
    }

    sealed class RestartRef : GpuReference { public override ulong Word(Pattern p, ulong i) => base.Word(p, i % 67_108_864); }
    sealed class WorkRef : GpuReference { public override uint Work(uint lane, uint iters, uint seed) => base.Work(lane, iters, seed) ^ (lane == 511 ? 1u : 0u); }
    /// Processeur instable : la voie 7 sort fausse aux premiers appels (hors valeurs connues), puis juste. int.MaxValue : jamais deux fois la même valeur.
    sealed class FlakyRef(int wrongs) : GpuReference
    {
        readonly bool _forever = wrongs == int.MaxValue;
        int _left = wrongs, _n;
        public override uint Work(uint lane, uint iters, uint seed)
        {
            uint v = base.Work(lane, iters, seed);
            if (lane != 7 || seed is 0 or 0xC0FFEE || Volatile.Read(ref _left) <= 0) return v;
            if (!_forever) Interlocked.Decrement(ref _left);
            return v ^ (uint)Interlocked.Increment(ref _n);
        }
    }

    // ---------------------------------------------------------------- Inventaire

    static GpuInventory.DeviceProbe Probe(string name, string? uuid = null, ulong type = 4, ulong? global = 8L << 30, ulong? maxAlloc = 2L << 30, uint? unified = 0, ulong luid = 0, string? pci = null) =>
        new(1, type, name, "Vendeur", "1.0", "OpenCL 3.0", "cl_khr_fp64" + (uuid != null ? " cl_khr_device_uuid" : "") + (pci != null ? " cl_khr_pci_bus_info" : ""), 10, 1500, global, maxAlloc, unified, 1,
            uuid != null ? Convert.FromHexString(uuid) : null, luid != 0 ? 1u : 0u, luid != 0 ? BitConverter.GetBytes(luid) : null, pci != null ? Convert.FromHexString(pci) : null);

    static void Inventory(Action<string, bool> Check)
    {
        List<GpuInventory.Found> Inv(GpuInventory.Probe p, List<Dxgi.Adapter>? w, out List<string> notes) { notes = []; return GpuInventory.Build(p, w ?? [], notes); }

        var none = Inv(new(-1, []), null, out var n1);
        Check("OpenCL absent : aucune carte, raison donnée", none.Count == 0 && n1.Any(n => n.Contains("OpenCL n'est pas installé")));
        Inv(new(0, []), null, out var n2);
        Check("Aucune plateforme : raison donnée", n2.Any(n => n.Contains("Aucune plateforme OpenCL")));
        var empty = Inv(new(0, [new("Plateforme vide", -1, [])]), null, out var n3);
        Check("Plateforme sans carte graphique : aucune carte, sans erreur", empty.Count == 0 && n3.Count == 0);
        var cpu = Inv(new(0, [new("Plateforme mixte", 0, [Probe("Processeur OpenCL", type: 2), Probe("Accélérateur hybride", type: 6)])]), null, out _);
        Check("Jamais un périphérique processeur à la place d'une carte", cpu.Count == 0);
        var unread = Inv(new(0, [new("P", 0, [Probe("Carte muette", UuidA, global: null, maxAlloc: 0, unified: null)])]), null, out var n4);
        Check("Propriétés illisibles : inconnues, jamais inventées ; limite d'allocation nulle signalée",
            unread.Count == 1 && unread[0].Info is { GlobalBytes: 0, MaxAllocBytes: 0, Shared: null, Kind: "inconnue" } && n4.Any(n => n.Contains("mode prudent")));

        var ab = Inv(new(0, [new("P", 0, [Probe("Jumelle", UuidA), Probe("Jumelle", UuidB)])]), null, out _);
        var ba = Inv(new(0, [new("P", 0, [Probe("Jumelle", UuidB), Probe("Jumelle", UuidA)])]), null, out _);
        Check("Deux cartes identiques réordonnées : chacune garde son repère", ab.Count == 2 && ab[0].Info.Id == ba[1].Info.Id && ab[1].Info.Id == ba[0].Info.Id && ab[0].Info.Id != ab[1].Info.Id && ab[0].Info.Index == 0 && ba[0].Info.Index == 0);
        Check("Repère haché : aucun UUID brut exporté", ab.All(f => f.Info.Id.Length == 11 && !f.Info.Id.Contains(UuidA[..10], StringComparison.OrdinalIgnoreCase)) && !System.Text.Json.JsonSerializer.Serialize(ab.Select(f => f.Info)).Contains(UuidA, StringComparison.OrdinalIgnoreCase));
        var twins = Inv(new(0, [new("P", 0, [Probe("Sans UUID"), Probe("Sans UUID")])]), null, out _);
        Check("Jumelles sans UUID : identité ambiguë affichée, historiques séparés", twins.Count == 2 && twins[0].Info.Id != twins[1].Info.Id && twins.All(f => !f.Info.Reliable && f.Info.IdentityNote.Contains("ambiguë")));
        var pci = Inv(new(0, [new("P", 0, [Probe("Sans UUID", pci: "0000000001000000"), Probe("Sans UUID", pci: "0000000002000000")])]), null, out _);
        Check("Sans UUID mais bus PCI différent : deux repères, identité non garantie", pci.Count == 2 && pci[0].Info.Id != pci[1].Info.Id && pci.All(f => !f.Info.Reliable && f.Info.IdentityNote.Contains("non garantie")));

        List<Dxgi.Adapter> windows = [new("Carte native", 0x10DE, 11, 8L << 30, 16L << 30, false), new("Microsoft Basic Render Driver", 0x1414, 99, 0, 16L << 30, true), new("Carte sans OpenCL", 0x1002, 22, 4L << 30, 16L << 30, false)];
        var mixed = Inv(new(0, [new("NVIDIA CUDA", 0, [Probe("Carte native", UuidA, luid: 11)]), new("OpenCLOn12", 0, [Probe("Carte native", UuidA, luid: 11), Probe("Microsoft Basic Render Driver", UuidB, luid: 99)])]), windows, out _);
        Check("Couche OpenCLOn12 : doublon et rendu logiciel écartés", mixed.Count(f => f.Info.Available) == 1 && mixed[0].Info is { DxgiMatched: true, DedicatedBytes: 8L << 30 });
        var only = mixed.FirstOrDefault(f => f.Info.Name == "Carte sans OpenCL");
        Check("Carte vue par Windows mais pas par OpenCL : visible avec sa raison", only != null && !only.Info.Available && only.Info.Reason.Contains("absente d'OpenCL") && only.Info.Id.StartsWith('w'));
        Check("Choix d'une carte : par repère, par indice, ou toutes ; jamais une carte indisponible",
            GpuInventory.Select(mixed, "all").Count == 1 && GpuInventory.Select(mixed, "0").Count == 1 && GpuInventory.Select(mixed, only!.Info.Id).Count == 0);
        var igpu = Inv(new(0, [new("Intel", 0, [Probe("Graphique intégré", UuidB, unified: 1)])]), null, out _);
        Check("Carte intégrée reconnue par sa mémoire partagée", igpu[0].Info is { Shared: true, Kind: "intégrée" });

        // Journal de compilation énorme : borné et signalé.
        var log = Encoding.UTF8.GetBytes(new string('x', 1 << 20) + "\u0007<script>");
        string text = ClDevice.LogText(-11, log, (ulong)log.Length, (ulong)log.Length);
        Check("Journal de compilation volumineux : borné, taille d'origine annoncée", text.Length < 4300 && text.Contains("journal tronqué") && !text.Contains('\u0007'));
    }

    // ---------------------------------------------------------------- Ligne de commande

    static void Cli(Action<string, bool> Check)
    {
        bool Accepts(params string[] a) { try { using var c = new WorkerContext(a, Stream.Null); GpuTest.Parse(c); return true; } catch (ArgumentException) { return false; } }
        Check("Anciens usages acceptés : rien, mode=burn, inject, standalone, seconds=1800",
            Accepts() && Accepts("mode=burn") && Accepts("inject") && Accepts("standalone") && Accepts("seconds=1800") && Accepts("mode=burn", "inject"));
        Check("Nouveaux sélecteurs : carte, toutes, plafond mémoire, graine, liste", Accepts("device=0") && Accepts("device=all") && Accepts("device=u0123456789") && Accepts("maxmb=256") && Accepts("seed=5") && Accepts("mode=list"));
        Check("Argument inconnu refusé", !Accepts("vitesse=max"));
        Check("Argument répété refusé", !Accepts("seconds=60", "seconds=60"));
        Check("Valeurs invalides refusées (carte, plafond, injection, mode)", !Accepts("device=../x") && !Accepts("maxmb=8") && !Accepts("inject=tout") && !Accepts("mode=turbo") && !Accepts("mode=burn", "inject=memory"));
        Check("Arguments de rejeu refusés hors rejeu", !Accepts("offset=8"));
        Check("Rejeu complet accepté", Accepts("mode=replay", "device=0", "replay=memory", "pattern=0", "pass=0", "seed=7", "offset=8000", "flip=0", "seconds=20")
            && Accepts("mode=replay", "device=0", "replay=transfer", "seed=7", "size=4097", "offset=8") && Accepts("mode=replay", "device=0", "replay=compute", "kernel=fp32-v1", "seed=7", "block=64"));
        Check("Rejeu incohérent refusé (sans carte, sans graine, décalage non aligné, motif hors liste, trop long)",
            !Accepts("mode=replay", "replay=memory", "pattern=0", "pass=0", "seed=7", "offset=8") && !Accepts("mode=replay", "device=0", "replay=memory", "pattern=0", "pass=0", "offset=8")
            && !Accepts("mode=replay", "device=0", "replay=memory", "pattern=0", "pass=0", "seed=7", "offset=9") && !Accepts("mode=replay", "device=0", "replay=memory", "pattern=99", "pass=0", "seed=7", "offset=8")
            && !Accepts("mode=replay", "device=0", "replay=compute", "kernel=work-v2", "seed=7", "block=64", "seconds=600") && !Accepts("mode=replay", "device=0", "replay=compute", "kernel=fp32-v1", "seed=7", "block=63"));
    }

    // ---------------------------------------------------------------- Scénarios sur la carte simulée

    static void Scenarios(Action<string, bool> Check)
    {
        // Carte saine, profil rapide complet.
        var (card, clock) = Make(8);
        var ok = Go(card, clock, 60);
        var s = ok.S;
        Check("Carte saine, profil rapide : complet, sans écart, crédit de 60 s", s is { Complete: true, Faults: 0, Credit: 60, End: GpuSummary.Done, Technical: false, Simulated: false } && s.Phases.All(p => p.State == GpuSummary.Clean));
        Check("Bilan cohérent (aucun problème relevé)", s.Problems(s.Target.Id, 0).Count == 0 && s.Format == GpuSummary.Version);
        Check("Mémoire : visé, pic, distinct, contrôlé et passes distincts et plausibles",
            s.Memory is { TargetBytes: > 0, PeakBytes: > 0, DistinctBytes: > 0, Passes: >= 1, Prudent: false } && s.Memory.DistinctBytes <= s.Memory.PeakBytes && s.Memory.PeakBytes <= s.Memory.TargetBytes
            && s.Memory.CheckedBytes >= 2 * s.Memory.DistinctBytes && s.Memory.CpuCheckedBytes > 0);
        Check("Familles exécutées : adresse et graine avec son inverse, calculs vérifiés", s.Families.Any(f => f.Name == "Mémoire : adresse et graine" && f.State == GpuSummary.Clean && f.Blocks > 0)
            && s.Families.Where(f => !f.Name.StartsWith("Mémoire") && f.Name is not ("FP16" or "FP64 (fma, produit puis somme)")).All(f => f.State == GpuSummary.Clean));
        Check("Durée réelle au moins égale au plan, aucune réduction après coup", s.Elapsed >= s.Planned && s.Phases.All(p => p.Actual >= p.Planned - 0.5));
        Check("Toutes les ressources de la carte libérées après le test", ok.LiveAfter == SimCard.BaseObjects && ok.Card.Live == 0);
        Check("Code de sortie 0", ok.Code == 0);
        var res = Result(ok);
        Check("Application : test réussi, 60 s acquises", res.Status == TestStatus.Ok && res.Credit == 60);
        var okResult = res;

        // Carte intégrée : mémoire partagée bornée par la RAM, mode prudent, échanges hôte ↔ GPU.
        (card, clock) = Make(16, shared: true, budget: false);
        var ig = Go(card, clock, 60, o: Opt(ram: 6L << 30));
        Check("Carte intégrée : mode prudent, cible bornée par la mémoire vive", ig.S.Memory.Prudent && ig.S.Memory.TargetBytes <= (4L << 30) && ig.S.Memory.Budget.Contains("mémoire partagée") && ig.S.Complete);
        Check("Carte intégrée : limites annoncées", ig.S.Limits.Any(l => l.Contains("mémoire partagée")));
        (card, clock) = Make(16, shared: true, budget: false);
        bool once = false;
        card.ReadFault = (off, len, data) => { if (once || len <= 65537 || len > 65537 + 128) return false; once = true; data[len - 65] ^= 0x10; return true; };
        var igf = Go(card, clock, 12, o: Opt(ram: 6L << 30));
        var tf = igf.Faults.Where(f => f.Kind is "transfert" or "copie").ToList();
        Check($"Transfert faux sur carte intégrée : localisé (taille, décalage, XOR), sans copie accusée à tort [{string.Join(" ; ", tf.Select(f => $"{f.Kind} {f.Size} o, décalage {f.Offset}, {f.Bits} bit, {f.Xor}, {f.Direction}"))}]",
            tf.Count == 1 && tf[0] is { Kind: "transfert", Bits: 1 } && tf[0].Size > 65536 - 128 && tf[0].Offset == tf[0].Size - 1 && tf[0].Direction.Contains("échanges hôte ↔ GPU") && tf[0].Xor.Replace("0", "") == "x1" && tf[0].Replay.Contains("replay=transfer"));
        var igr = Result(igf);
        Check("Carte intégrée : jamais de conclusion « PCIe »", !GpuText.Conclusion(igr).Contains("PCIe") && !string.Join(" ", GpuText.Lines(igr)).Contains("PCIe"));

        // Petite carte, limite d'allocation illisible, sans budget Windows.
        (card, clock) = Make(2, budget: false, maxAllocMib: 0);
        var small = Go(card, clock, 12);
        Check("Petite carte sans budget ni limite d'allocation : mode prudent, blocs de 64 Mio, plan terminé",
            small.S is { End: GpuSummary.Done, Faults: 0, Technical: true, Credit: 0 } && small.S.Memory is { Prudent: true, ChunkBytes: 64L << 20 } && small.S.Memory.DistinctBytes >= 256L << 20);

        // Grande carte, cellules défectueuses au début, à la jonction de deux blocs, au-delà de 4 Gio et à la fin.
        (card, clock) = Make(24);
        long[] words = [0, (1L << 26) - 1, 1L << 26, (1L << 29) + 12345, 11 * (1L << 26) - 1];
        foreach (var wd in words) card.Stuck[wd] = (1UL << 5, 1UL << 5);
        var big = Go(card, clock, 12, o: Opt(maxBytes: 6L << 30));
        var mem = big.Faults.Where(f => f.Kind == "mémoire").ToList();
        Check("Cellules défectueuses localisées au mot près (début, jonction, au-delà de 4 Gio, fin)", words.All(wd => mem.Any(f => f.Offset == wd * 8 && f.Bits == 1 && f.Xor == "0x0000000000000020")));
        Check("Preuve mémoire complète : tampon, motif, passe, sens, attendu, lu, rejeu", mem.All(f => f.Buffer >= 0 && f.Pattern != "" && f.Expected.StartsWith("0x") && f.Obtained.StartsWith("0x") && f.Replay.Contains("replay=memory") && f.Driver != ""));
        Check("Relecture par le processeur avant le contrôle de la carte : bords vus aussi par le processeur", mem.Any(f => f.Kernel == "relecture processeur" && f.Offset == 0));
        Check("Écarts : aucun crédit, code de sortie 2, test classé en erreur", big.S is { Credit: 0, End: GpuSummary.Done } && big.Code == 2 && Result(big).Status == TestStatus.Errors);
        Check("Compteurs en 64 bits côté hôte : comparaisons et bits séparés", big.S.Faults >= mem.Count && big.S.FaultBits >= big.S.Faults);

        // Injections : chaque famille est réellement modifiée puis retrouvée.
        (card, clock) = Make(8);
        var inj = Go(card, clock, 60, o: Opt(inject: [.. GpuEngine.InjectFamilies]));
        var injected = inj.Faults.Where(f => f.Origin == CpuFault.Injection).ToList();
        Check("Injections : les six familles modifiées puis détectées", inj.S.Missing.Count == 0 && injected.Select(f => f.Kernel.Split(' ')[0]).Distinct().Count() >= 5
            && injected.Any(f => f.Kind == "mémoire") && injected.Any(f => f.Kind == "transfert") && injected.Any(f => f.Kernel.StartsWith("int-v1")) && injected.Any(f => f.Kernel.StartsWith("fp32-v1"))
            && injected.Any(f => f.Kernel == "work-v2 (gold)") && injected.Any(f => f.Kernel == "work-v2 (burn)"));
        Check("Injection : simulation, jamais de crédit, jamais une vraie panne", inj.S is { Simulated: true, Credit: 0 } && inj.Faults.All(f => f.Origin == CpuFault.Injection));
        var injRes = Result(inj);
        var injDiag = Diagnosis.Build(new SystemInfo { GpuCards = [inj.S.Target] }, EventHistory.Classify([], []), [injRes]);
        Check("Injection ignorée par le diagnostic", injDiag.Components.First(c => c.Key == inj.S.Target.Key).Verdict != Verdict.Faulty);

        (card, clock) = Make(8);
        var early = Go(card, clock, 12, o: Opt(inject: ["burn"]), stopAt: 1);
        Check("Injection prévue mais non exécutée : scénario non concluant", early.S.Missing.Any(m => m.Contains("prévue mais non exécutée")) && !early.S.Complete);
        (card, clock) = Make(8);
        card.DropSmallWrites = true;
        var lost = Go(card, clock, 12, o: Opt(inject: ["memory"]));
        Check("Injection perdue par la carte : détecteur déclaré en défaut, jamais une réussite", lost.S.Missing.Any(m => m.Contains("exécutée mais non détectée")) && !lost.S.Complete && lost.Code == 3);

        // Calcul faux : entiers (pendant le calibrage seulement) et FP32 (toujours).
        (card, clock) = Make(8);
        var c1 = clock;
        card.IntFault = (i, v) => c1.Now < 1 && i == 200 ? v ^ 1UL << 33 : v;
        card.FpFault = (k, i, v) => k == "ffma" && i == 40 ? v ^ 1u : v;
        var calc = Go(card, clock, 12);
        var ints = calc.Faults.Where(f => f.Kernel.StartsWith("int-v1")).ToList();
        var fps = calc.Faults.Where(f => f.Kernel == "fp32-v1 (ffma)").ToList();
        Check("Entier faux pendant le calibrage seul : vu et daté dans cette phase", ints.Count >= 1 && ints.All(f => f.Phase == GpuPlan.PhaseName(GpuPhase.Calibrate) && f.Block == 100 && f.Bits == 1)
            && calc.S.Phases[0].State == GpuSummary.Wrong && calc.S.Phases.Skip(1).All(p => p.State != GpuSummary.Partial));
        Check("FP32 faux : cas, noyau, options et graine conservés", fps.Count >= 2 && fps.All(f => f.Block == 40 && f.Options.Contains("FP_CONTRACT OFF") && f.Replay.Contains("kernel=fp32-v1")) && calc.S.Limits.All(l => !l.Contains("contrat numérique")));

        // Carte unanimement fausse, puis votes partagés : la référence du processeur tranche, la majorité de la carte ne prouve rien.
        (card, clock) = Make(8);
        card.BurnFault = (l, v) => l == 77 ? v ^ 0x4000u : v;
        var wrong = Go(card, clock, 12);
        var gold = wrong.Msgs.Where(m => m.T == "error" && m.Gpu?.Kernel == "work-v2 (gold)").ToList();
        Check("5 exécutions sur 5 d'accord sur une valeur fausse : échec face au processeur", gold.Count > 0 && gold.All(m => m.Text.Contains("les 5 exécutions concordent sur une valeur fausse") && m.Gpu!.Block == 77));
        Check("Charge comparée à la référence du processeur, pas à la carte", wrong.Faults.Any(f => f.Kernel == "work-v2 (burn)" && f.Count >= 64));
        Check("Plafond de détails : comptage complet, détails bornés à 200", wrong.Errors > 200 && wrong.Omitted == wrong.Errors - 200 && wrong.Msgs.Count(m => m.T == "error") == 200 && wrong.S.Omitted == wrong.Omitted && wrong.S.Faults >= wrong.Errors);
        (card, clock) = Make(8);
        card.GoldFault = (copy, l, v) => l == 10 ? (copy < 2 ? v ^ 1u : copy < 4 ? v ^ 2u : v) : l == 20 && copy < 2 ? v ^ 4u : v;
        var votes = Go(card, clock, 12);
        var vt = votes.Msgs.Where(m => m.T == "error" && m.Gpu?.Kernel == "work-v2 (gold)").ToList();
        Check("Votes 2/2/1 : aucune majorité, et l'écart est relevé", vt.Any(m => m.Gpu!.Block == 10 && m.Text.Contains("aucune majorité stricte (2/2/1)")));
        Check("Votes 3/5 justes : l'écart des deux autres est relevé quand même", vt.Any(m => m.Gpu!.Block == 20 && m.Text.Contains("3 exécutions sur 5 concordent sur la bonne valeur")));

        // Référence du processeur invalide : la carte n'est pas mise en cause.
        (card, clock) = Make(8);
        var badRef = Go(card, clock, 12, r: new RestartRef());
        Check("Référence du processeur invalide : non concluant, carte non mise en cause", badRef.S is { End: GpuSummary.BadReference, Faults: 0, Credit: 0 } && badRef.S.Missing[0].Contains("n'est pas mise en cause") && badRef.Code == 3);

        // Processeur qui se trompe pendant le test (vu sur le PC de développement) : la carte ne doit pas être accusée à sa place.
        (card, clock) = Make(8);
        var flaky = Go(card, clock, 12, r: new FlakyRef(1));
        Check("Processeur qui se trompe une fois sur la référence : majorité retrouvée, aucune erreur imputée à la carte",
            flaky.S is { Faults: 0, End: GpuSummary.Done } && flaky.S.CpuDisagreements >= 1 && flaky.S.Limits.Any(l => l.Contains("La référence CPU a varié") && l.Contains("4 fois en 5 calculs")) && flaky.Code == 0);
        var flakyDiag = Diagnosis.Build(new SystemInfo { GpuCards = [flaky.S.Target] }, EventHistory.Classify([], []), [Result(flaky)]);
        Check("… compté contre le processeur dans le diagnostic, pas contre la carte",
            flakyDiag.Components.First(c => c.Key == "cpu").Evidence.Any(e => e.Text.Contains("deux résultats différents")) && !flakyDiag.Components.First(c => c.Key == flaky.S.Target.Key).Evidence.Any(e => e.Weight >= 5));
        (card, clock) = Make(8);
        var chaos = Go(card, clock, 12, r: new FlakyRef(int.MaxValue));
        Check("Processeur qui ne redonne jamais le même résultat : non concluant, carte non mise en cause",
            chaos.S is { End: GpuSummary.BadReference, Faults: 0, Credit: 0 } && chaos.Code == 3 && chaos.S.Missing.Any(m => m.Contains("n'est pas mise en cause")));

        // Défaut d'indexation de la carte : la relecture du processeur le voit.
        (card, clock) = Make(8);
        card.IgnoreBase = true;
        var idx = Go(card, clock, 12);
        Check("Carte qui repart de l'indice 0 à chaque tampon : vue par la relecture du processeur", idx.Faults.Any(f => f.Kind == "mémoire" && f.Kernel == "relecture processeur" && f.Buffer > 0));

        // Contrat numérique : fma non fusionnée par le pilote, pas une panne.
        (card, clock) = Make(8);
        card.NoFuse = true;
        var nf = Go(card, clock, 12);
        Check("fma non fusionnée par le pilote : contrat signalé, aucune panne, charge comparée sans fusion", nf.S.Faults == 0 && nf.S.Limits.Any(l => l.Contains("contrat numérique")) && nf.S.Limits.Any(l => l.Contains("sans fusion"))
            && nf.S.Families.First(f => f.Name == "FP32 scalaire (fma)").State.Contains("contrat numérique"));
        (card, clock) = Make(8, denormals: false);
        var ftz = Go(card, clock, 12);
        Check("Carte sans dénormalisés : cas écartés, aucune fausse panne", ftz.S.Faults == 0 && ftz.S.Limits.Any(l => l.Contains("dénormalisés")));

        // Arrêt pendant chaque phase : pris en compte en moins d'une seconde, rien de validé.
        var plan = GpuPlan.Build(12, false);
        (card, clock) = Make(8);
        var actual = Go(card, clock, 12).S.Phases.Select(p => p.Actual).ToArray(); // simulation déterministe : mêmes durées réelles
        double at = 0;
        for (int i = 0; i < plan.Windows.Count; i++)
        {
            (card, clock) = Make(8);
            double stop = at + plan.Windows[i].Seconds / 2;
            var st = Go(card, clock, 12, stopAt: stop);
            var ph = st.S.Phases;
            Check($"Arrêt pendant « {GpuPlan.PhaseName(plan.Windows[i].Phase)} » : pris en compte en {st.S.StopLatency:0.000} s, rien de validé",
                st.S is { End: GpuSummary.Stopped, Complete: false, Credit: 0, StopLatency: < 1 } && ph.Count == plan.Windows.Count && ph[i].State == GpuSummary.Partial && ph[i].Detail.Contains("arrêt")
                && ph.Skip(i + 1).All(p => p.State == GpuSummary.NotRun) && st.LiveAfter == SimCard.BaseObjects && st.Code == 3);
            at += actual[i];
        }

        // Perte du périphérique : incident, pas un écart de calcul.
        (card, clock) = Make(8);
        var c2 = clock;
        card.Fail = what => c2.Now >= 5 && what == "Le calcul" ? -36 : 0;
        var gone = Go(card, clock, 12);
        var goneRes = Result(gone);
        Check("Perte du périphérique : incident, aucun écart inventé, phases suivantes non exécutées", gone.S is { End: GpuSummary.Lost, Faults: 0, Credit: 0, ApiErrors: 1 } && gone.S.Missing.Any(m => m.Contains("cessé de répondre"))
            && gone.S.Phases.Last().State == GpuSummary.NotRun && gone.Code == 3 && goneRes.Status == TestStatus.Skipped && goneRes.Errors.Count == 0);
        Check("Perte du périphérique : conclusion sans résultat faux", GpuText.Conclusion(goneRes) is var gc && !gc.Contains("comparaisons fausses") && !gc.Contains("différence de"));

        // Carte bloquée pendant que le temps passe : ce temps ne compte pas.
        (card, clock) = Make(8);
        card.HangAt = 3; card.HangFor = 20;
        var hung = Go(card, clock, 12);
        Check("Carte bloquée 20 s pendant que le minuteur avance : non concluant", !hung.S.Complete && hung.S.Credit == 0 && hung.S.Missing.Any(m => m.Contains("sans terminer aucune opération")));

        // Allocations : rien d'obtenu, engagement paresseux refusé plus tard, pression en cours de passe.
        (card, clock) = Make(8);
        card.Capacity = 8L << 20;
        var nomem = Go(card, clock, 12);
        Check("Aucune mémoire vidéo obtenue : 0 octet vérifié, non concluant", nomem.S.End == GpuSummary.Resource && nomem.S.Memory.DistinctBytes == 0 && nomem.S.Missing.Any(m => m.Contains("0 octet vérifié")) && nomem.Code == 3);
        (card, clock) = Make(8);
        card.Capacity = 4L << 30; card.LazyCommit = true;
        var lazy = Go(card, clock, 12);
        Check("Réservation acceptée puis refusée au premier usage : blocs réduits, jamais comptés sans écriture", lazy.S.Limits.Any(l => l.Contains("réduits")) && lazy.S.Memory.PeakBytes <= 4L << 30 && lazy.S.Faults == 0);
        (card, clock) = Make(8);
        var c3 = clock;
        bool hit = false;
        card.Fail = what => { if (!hit && what == "Le lancement d'un calcul" && c3.Now > 3.6) { hit = true; return -4; } return 0; };
        var press = Go(card, clock, 12);
        Check("Pression mémoire en cours de passe : moitié relâchée, la suite continue", press.S.Limits.Any(l => l.Contains("Pression mémoire")) && press.S.Faults == 0 && press.LiveAfter == SimCard.BaseObjects);

        // Cent cycles d'acquisition et de libération, chacun avec sa carte et son horloge simulées : quatre à la fois.
        int clean = 0;
        Parallel.For(0, 100, new ParallelOptions { MaxDegreeOfParallelism = 4 }, _ =>
        {
            var (own, time) = Make(1);
            var cyc = Go(own, time, 1);
            if (cyc.LiveAfter == SimCard.BaseObjects && cyc.Card.Live == 0) Interlocked.Increment(ref clean);
        });
        Check("100 cycles d'acquisition et de libération : aucune ressource oubliée", clean == 100);

        // Test de l'alimentation : charge seule, ni grande réservation, ni crédit de santé.
        (card, clock) = Make(8);
        var burn = Go(card, clock, 20, burn: true);
        Check("Mode burn : calibrage et calcul, sans réservation massive ni crédit", burn.S is { Mode: "burn", Credit: 0, TransferBytes: 0 } && burn.S.Memory.PeakBytes == 0 && burn.Card.PeakUsed < 16L << 20
            && burn.S.Phases.Select(p => p.Name).SequenceEqual([GpuPlan.PhaseName(GpuPhase.Calibrate), GpuPlan.PhaseName(GpuPhase.Compute)]) && burn.S.Complete);

        // Parcours carte mère : la carte échange vraiment des données avec l'ordinateur, puis calcule, sans crédit ni grande réservation.
        (card, clock) = Make(8);
        var link = Go(card, clock, 20, link: true);
        Check("Mode link : transferts vérifiés et calcul dans la même charge, sans crédit", link.S is { Mode: "link", Credit: 0, Complete: true, TransferBytes: > 0, RoundTrips: > 0, Faults: 0 } && link.S.Memory.PeakBytes == 0
            && link.S.Phases.Select(p => p.Name).SequenceEqual([GpuPlan.PhaseName(GpuPhase.Calibrate), GpuPlan.PhaseName(GpuPhase.Link)]));
        // Fin de phase du parcours : les deux charges, arrêtées en plein travail, tiennent le même contrat (bilan envoyé, code normal, mémoire rendue).
        foreach (bool viaLink in new[] { false, true })
            foreach (double cutAt in new[] { 0.5, 3, 7.3, 19.9 })
            {
                (card, clock) = Make(8);
                var cut = Go(card, clock, 50, burn: !viaLink, link: viaLink, stopAt: cutAt);
                Check($"Mode {(viaLink ? "link" : "burn")} arrêté après {cutAt} s : code normal, aucun écart inventé, aucune ressource oubliée", cut is { Code: 0 or 3, S.Faults: 0, Card.Live: 0 } && cut.LiveAfter == SimCard.BaseObjects);
            }
        (card, clock) = Make(8);
        var linkBad = Go(card, clock, 20, o: Opt(inject: ["transfer", "burn"]), link: true);
        Check("Mode link : erreurs volontaires de transfert et de calcul retrouvées", linkBad.S.Faults >= 2 && !linkBad.S.Missing.Any(m => m.Contains("non exécutée") || m.Contains("non détectée")));

        // Rejeux : refont le même calcul, ne garantissent pas les mêmes cellules, n'effacent rien.
        (card, clock) = Make(8);
        card.Stuck[1000] = (1UL << 9, 0);
        var rp = Go(card, clock, 5, replay: new GpuReplay("memory", 0, 0, 7, 8000, 0, false, "", 0, ""));
        Check("Rejeu mémoire : le défaut revient au même décalage logique quand la fenêtre retombe sur la cellule", rp.Faults.Any(f => f.Offset == 8000) && rp.S is { Mode: "replay", Complete: false, Credit: 0, End: GpuSummary.Done } && rp.Code == 2);
        (card, clock) = Make(8);
        var rc = Go(card, clock, 5, replay: new GpuReplay("memory", 3, 2, 7, 8L << 30, 0, true, "", 0, ""));
        Check("Rejeu mémoire sans écart : code 0, sans crédit", rc.S is { Faults: 0, Credit: 0, Complete: false, End: GpuSummary.Done } && rc.Code == 0);
        bool replays = true;
        foreach (var (kernel, block) in new[] { ("int-v1", 256L), ("fp32-v1", 64L), ("matrix-v1", 67L), ("work-v2", 128L) })
        {
            (card, clock) = Make(8);
            var rr = Go(card, clock, 3, replay: new GpuReplay("compute", 0, 0, 12345, 0, 0, false, kernel, block, ""));
            if (Environment.GetEnvironmentVariable("SAUMON_SIM_TIMES") != null) Console.Error.WriteLine($"  {kernel} : {rr.S.RoundTrips} répétitions");
            replays &= rr.S is { Faults: 0, End: GpuSummary.Done, Credit: 0 } && rr.S.Phases[0].Work > 0 && rr.Code == 0;
        }
        (card, clock) = Make(8);
        var rt = Go(card, clock, 3, replay: new GpuReplay("transfer", 0, 0, 99, 8, 4097, false, "", 0, ""));
        Check("Rejeux de calcul et de transfert : exécutés, sans écart sur une carte saine", replays && rt.S is { Faults: 0, End: GpuSummary.Done } && rt.S.TransferBytes > 0);
        var cmd = big.Faults.First(f => f.Kind == "mémoire").Replay;
        bool parses;
        try { using var ctx = new WorkerContext(cmd.Skip(2).ToArray(), Stream.Null); parses = GpuTest.Parse(ctx).Replay != null; } catch (ArgumentException) { parses = false; }
        Check("Commande de rejeu générée : acceptée telle quelle par la ligne de commande", cmd[0] == "--worker" && cmd[1] == "gpu" && parses);

        Cards(Check, okResult);
    }

    /// Deux cartes identiques, de bout en bout par la ligne de commande simulée : un succès sur A ne valide pas B, un arrêt sur B ne détruit pas A.
    static void Cards(Action<string, bool> Check, TestResult earlier)
    {
        var clock = new SimClock();
        var a = new SimCard(clock, SimCard.Card(UuidA, "Jumelle", 8L << 30, 2L << 30), 8L << 30) { Budget = ((8L << 30) - (256L << 20), 300L << 20) };
        var b = new SimCard(clock, SimCard.Card(UuidB, "Jumelle", 8L << 30, 2L << 30), 8L << 30) { Budget = ((8L << 30) - (256L << 20), 300L << 20) };
        b.Fail = what => clock.Now >= 5 && what == "Le calcul" ? -36 : 0;
        List<GpuInventory.Found> found = [new(b.Info, 0), new(a.Info, 0)]; // ordre d'énumération inversé
        for (int i = 0; i < found.Count; i++) found[i].Info.Index = i;
        var host = new SimHost(clock, found, f => f.Info.Id == a.Info.Id ? a : b);
        var ms = new MemoryStream();
        List<GpuSummary> sums;
        using (var ctx = new WorkerContext(["seconds=60", "seed=3"], ms))
        {
            sums = GpuTest.Run(ctx, host);
            Check("Toutes les cartes : une après l'autre, un bilan chacune, aucun double crédit",
                sums.Count == 2 && sums[0].Target.Id == b.Info.Id && sums[1].Target.Id == a.Info.Id && sums[0] is { End: GpuSummary.Lost, Credit: 0 } && sums[1] is { Complete: true, Credit: 60 } && WorkerHost.Code(ctx.Errors, null, sums) == 3);
        }
        var msgs = Lines(ms);
        Check("Ressources des deux cartes libérées", a.Live == 0 && b.Live == 0);
        Check("Notes par carte, sans identifiant brut", msgs.Count(m => m.T == "note") == 2 && !Encoding.UTF8.GetString(ms.ToArray()).Contains(UuidA, StringComparison.OrdinalIgnoreCase));

        var now = DateTime.Now;
        TestResult R(GpuSummary s, TestStatus st, double credit) => new() { Id = s.Target.Key, Key = s.Target.Key, Status = st, Seconds = s.Elapsed, Credit = credit, Gpus = [s], Start = now.AddMinutes(-10) };
        var results = new List<TestResult> { R(sums[1], TestStatus.Ok, 60), R(sums[0], TestStatus.Skipped, 0) };
        var sys = new SystemInfo { GpuCards = [b.Info, a.Info] };
        var tdr = EventHistory.Classify([new RawEvent(now.AddDays(-1), "Display", 4101, 2, [], [])], []); // signe global : ne désigne aucune carte
        var d = Diagnosis.Build(sys, tdr, results, null, now);
        var ca = d.Components.First(c => c.Key == a.Info.Key);
        var cb = d.Components.First(c => c.Key == b.Info.Key);
        Check("Succès sur la carte A : il ne valide pas la carte B", ca.Passed.Count > 0 && cb.Passed.All(p => !p.Contains("réussi")));
        Check("Arrêt de la carte B : il n'efface pas le succès de A", ca.Passed.Any(p => p.Contains("réussi")));
        Check("Global : jamais mieux que la carte la moins testée", d.Components.First(c => c.Key == "gpu").Verdict is Verdict.Suspect or Verdict.Watch);

        // Un passage sans durée n'influence pas le verdict ; un rejeu propre n'efface pas un écart.
        var faulty = new TestResult { Id = a.Info.Key, Key = a.Info.Key, Status = TestStatus.Errors, Start = now.AddHours(-2), Errors = [new(a.Info.Key, "écart") { Gpu = new GpuFault { Kind = "mémoire", Target = a.Info.Id } }], Gpus = [sums[1]] };
        var replay = new TestResult { Id = a.Info.Key, Key = a.Info.Key, Status = TestStatus.Ok, Start = now.AddHours(-1), Seconds = 20, Credit = 0, Gpus = [new GpuSummary { Mode = "replay", Target = a.Info, End = GpuSummary.Done }] };
        var d2 = Diagnosis.Build(sys, EventHistory.Classify([], []), [faulty, replay], null, now);
        Check("Rejeu sans écart : l'écart d'origine reste", d2.Components.First(c => c.Key == a.Info.Key).Verdict == Verdict.Faulty);
        _ = earlier;
    }

    // ---------------------------------------------------------------- Référence du processeur contestée

    /// Processeur scripté sur un seul calcul : l'élément Item des entiers (graine des vecteurs connus) et la voie Lane de la charge soutenue (première manche).
    /// Chaque appel à ce calcul renvoie la valeur suivante de la suite, donnée en XOR de la valeur juste (0 : la valeur juste, celle de la carte simulée).
    /// Au-delà de la suite, chaque appel renvoie une valeur fausse inédite : un arbitrage qui consommerait trop d'appels se verrait.
    sealed class ScriptRef((ulong A, ulong M)[]? ints = null, uint[]? works = null) : GpuReference
    {
        public const uint Item = 300, Lane = 7;
        readonly (ulong A, ulong M)[] _int = ints ?? [];
        readonly uint[] _work = works ?? [];
        readonly object _gate = new();
        int _intCalls, _workCalls;
        (uint Iters, uint Seed)? _key;
        public int IntCalls => Volatile.Read(ref _intCalls);
        public int WorkCalls => Volatile.Read(ref _workCalls);
        public (uint Iters, uint Seed)? WorkKey { get { lock (_gate) return _key; } }
        /// Appelé avec le numéro de l'appel (1 pour le premier).
        public Action<int>? OnInt { get; set; }
        public Action<int>? OnWork { get; set; }

        /// Suite de lettres : la lettre right est la valeur juste, chaque autre lettre une valeur fausse qui lui est propre.
        public static (ulong, ulong)[] Pairs(string seq, char right = 'A') => seq.Select(c => c == right ? (0UL, 0UL) : ((ulong)(c - 'A' + 1) << 40, (ulong)(c - 'A' + 1))).ToArray();
        public static uint[] Words(string seq, char right = 'A') => seq.Select(c => c == right ? 0u : (uint)(c - 'A' + 1) << 20).ToArray();

        public override (ulong Acc, ulong Mix) Int(uint seed, uint item, uint rounds)
        {
            var v = base.Int(seed, item, rounds);
            if (_int.Length == 0 || item != Item || seed != GpuVectors.IntSeed || rounds != GpuVectors.IntRounds) return v;
            int n = Interlocked.Increment(ref _intCalls);
            OnInt?.Invoke(n);
            var (a, m) = n <= _int.Length ? _int[n - 1] : (0xBAD0000UL + (ulong)n, 0xBAD0000UL + (ulong)n);
            return (v.Acc ^ a, v.Mix ^ m);
        }

        public override uint Work(uint lane, uint iters, uint seed)
        {
            uint v = base.Work(lane, iters, seed);
            if (_work.Length == 0 || lane != Lane || seed is 0 or 0xC0FFEE) return v;
            lock (_gate) { _key ??= (iters, seed); if (_key != (iters, seed)) return v; }
            int n = Interlocked.Increment(ref _workCalls);
            OnWork?.Invoke(n);
            return v ^ (n <= _work.Length ? _work[n - 1] : 0xBAD000u + (uint)n);
        }
    }

    /// Processeur qui se trompe une fois par manche : le premier calcul de la voie 7 est faux pour chaque nouvelle graine, les suivants sont justes.
    sealed class RoundRef : GpuReference
    {
        readonly HashSet<(uint, uint)> _seen = [];
        public override uint Work(uint lane, uint iters, uint seed)
        {
            uint v = base.Work(lane, iters, seed);
            if (lane != 7 || seed is 0 or 0xC0FFEE) return v;
            lock (_seen) return _seen.Add((iters, seed)) ? v ^ 0x40u : v;
        }
    }

    static string H64(ulong v) => $"0x{v:X16}";
    static bool Cached(GpuEngine e, string field, object key) =>
        typeof(GpuEngine).GetField(field, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(e) is System.Collections.IDictionary d && d.Contains(key);

    /// Référence du processeur qui se contredit : arbitrage à 4 voix sur 7, preuve tirée des valeurs comparées, verdict et rapport.
    static void Reference(Action<string, bool> Check)
    {
        var intKey = (GpuVectors.IntSeed, 4096, GpuVectors.IntRounds);
        string Seen(Outcome o, int calls) => $"vu : {calls} calcul(s), {o.S.CpuDisagreements} désaccord(s), fin « {o.S.End} », {o.S.Faults} écart(s), code {o.Code}";

        // Règle seule, sans carte : suites de la recette, puis toutes les suites de 7 valeurs prises dans {A, B, C} dont les deux premières diffèrent.
        static (CpuVote.Outcome<int> O, int Used) Vote(string seq)
        {
            int used = 2;
            var o = CpuVote.Decide(seq[0], seq[1], () => seq[used++], () => false);
            return (new(o.Decision, o.Value, o.Score, o.Evaluations), used);
        }
        foreach (var (seq, win, evals) in new (string, char?, int)[] { ("AA", 'A', 2), ("ABAAA", 'A', 5), ("ABCABBB", 'B', 7), ("ABABABA", 'A', 7), ("ABCABCC", null, 6), ("ABCDEFG", null, 5) })
        {
            var (o, used) = Vote(seq);
            Check($"Arbitrage seul, {string.Join(' ', seq.ToCharArray())} : {(win is { } w ? $"{w}" : "aucune majorité")}, {evals} calculs (vu : {o.Decision}, {(char)o.Value}, {o.Score} voix, {o.Evaluations} calculs, {used} valeurs lues)",
                o.Evaluations == evals && used == evals && (win is { } x ? o.Decided && o.Value == x && o.Decision == (seq == "AA" ? CpuVote.Decision.Agreed : CpuVote.Decision.Majority) : o.Decision == CpuVote.Decision.Impossible && !o.Decided));
        }
        int all = 0, same = 0;
        var abc = "ABC";
        for (int code = 0; code < 2187; code++)
        {
            var s = new char[7];
            for (int k = 0, c = code; k < 7; k++, c /= 3) s[k] = abc[c % 3];
            if (s[0] == s[1]) continue;
            all++;
            var seq = new string(s);
            var (o, used) = Vote(seq);
            char? simple = null; // décompte simple sur la suite complète
            foreach (char c in abc) if (seq.Count(x => x == c) >= 4) simple = c;
            int stop = 2; // calculs utiles : jusqu'à la 4e voix d'une valeur, ou jusqu'à ce qu'aucune ne puisse plus l'atteindre
            while (stop < 7 && !abc.Any(c => seq[..stop].Count(x => x == c) >= 4) && abc.Max(c => seq[..stop].Count(x => x == c)) + 7 - stop >= 4) stop++;
            if ((simple is { } v ? o.Decision == CpuVote.Decision.Majority && o.Value == v && o.Score == 4 : o.Decision == CpuVote.Decision.Impossible && o.Score < 4) && o.Evaluations == stop && used == stop) same++;
        }
        Check($"Arbitrage seul, suites de 7 valeurs dans {{A, B, C}} dont les deux premières diffèrent : décision identique au décompte simple, sans calcul inutile ({same} sur {all})", all == 1458 && same == all);
        {
            int used = 2;
            var stopped = CpuVote.Decide(1u, 2u, () => { used++; return 3u; }, () => used >= 3);
            Check($"Arbitrage seul : l'arrêt est vérifié avant chaque recalcul ({stopped.Decision}, {stopped.Evaluations} calculs)", stopped is { Decision: CpuVote.Decision.Stopped, Decided: false, Evaluations: 3 } && used == 3);
            Func<UInt128> again = () => throw new InvalidOperationException();
            Func<bool> halted = () => throw new InvalidOperationException();
            CpuVote.Decide(new UInt128(3, 4), new UInt128(3, 4), again, halted); // compilation à la volée hors de la mesure
            long before = GC.GetAllocatedBytesForCurrentThread();
            var agreed = CpuVote.Decide(new UInt128(1, 2), new UInt128(1, 2), again, halted);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Check($"Arbitrage seul : deux résultats d'accord, aucun recalcul, aucune allocation ({bytes} octets)", agreed is { Decision: CpuVote.Decision.Agreed, Evaluations: 2 } && bytes == 0);
        }

        // Suites de la recette, sur les deux chemins : paires de mots de 64 bits (entiers) et mots de 32 bits (charge soutenue).
        (string Seq, char? Winner, int Evals)[] table = [("AA", 'A', 2), ("ABAAA", 'A', 5), ("ABCABBB", 'B', 7), ("ABABABA", 'A', 7), ("ABCABCC", null, 6), ("ABCDEFG", null, 5)];
        foreach (var (seq, win, evals) in table)
            foreach (bool pairs in new[] { true, false })
            {
                var r = pairs ? new ScriptRef(ints: ScriptRef.Pairs(seq, win ?? 'A')) : new ScriptRef(works: ScriptRef.Words(seq, win ?? 'A'));
                var (card, clock) = Make(1);
                var o = Go(card, clock, 1, r: r);
                int calls = pairs ? r.IntCalls : r.WorkCalls;
                bool cpuNote = o.S.Limits.Concat(o.S.Missing).Any(l => l.Contains("processeur", StringComparison.OrdinalIgnoreCase) && l.Contains("référence", StringComparison.OrdinalIgnoreCase));
                bool ok = seq == "AA" ? o.S is { Faults: 0, CpuDisagreements: 0 } && o.S.End != GpuSummary.BadReference && !cpuNote
                    : win != null ? o.S is { Faults: 0, CpuDisagreements: 1 } && o.S.End != GpuSummary.BadReference && o.S.Limits.Any(l => l.Contains($"4 fois en {evals} calculs"))
                    : o.S is { Faults: 0, CpuDisagreements: 1, End: GpuSummary.BadReference, Credit: 0, Complete: false } && o.Code == 3 && o.S.Missing.Any(m => m.Contains("n'est pas mise en cause") && m.Contains($"en {evals} calculs"));
                Check($"Référence CPU {string.Join(' ', seq.ToCharArray())}, {(pairs ? "paire d'entiers UInt128" : "voie de charge uint")} : {(win is { } w ? $"{w} retenue" : "aucune majorité")} après {evals} calculs ({Seen(o, calls)})", ok && calls == evals);
            }

        // Paires : la paire juste n'est jamais produite. Un vote par moitié la reconstituerait (accumulateur d'accord deux fois, mot mixte quatre fois).
        {
            var r = new ScriptRef(ints: [(0, 2), (0, 3), (2UL << 40, 0), (3UL << 40, 0), (4UL << 40, 0), (5UL << 40, 0), (6UL << 40, 6)]);
            var (card, clock) = Make(1);
            var o = Go(card, clock, 1, r: r);
            Check($"Paires d'entiers : aucune paire reconstituée moitié par moitié, aucune majorité ({Seen(o, r.IntCalls)})",
                o.S is { Faults: 0, End: GpuSummary.BadReference, CpuDisagreements: 1 } && r.IntCalls == 5 && o.Code == 3);
        }

        // Arrêt demandé pendant les recalculs : un arrêt, pas une référence invalide, et rien en cache.
        foreach (bool pairs in new[] { true, false })
        {
            var r = pairs ? new ScriptRef(ints: ScriptRef.Pairs("ABCDEFG")) : new ScriptRef(works: ScriptRef.Words("ABCDEFG"));
            var (card, clock) = Make(1);
            if (pairs) r.OnInt = n => { if (n == 3) clock.Ctx!.Stop = true; }; else r.OnWork = n => { if (n == 3) clock.Ctx!.Stop = true; };
            bool cached = true;
            var o = Go(card, clock, 1, r: r, inspect: e => cached = pairs ? Cached(e, "_intCache", intKey) : r.WorkKey is { } k && Cached(e, "_workCache", k));
            int calls = pairs ? r.IntCalls : r.WorkCalls;
            Check($"Arrêt pendant les recalculs ({(pairs ? "entiers" : "charge")}) : arrêt respecté, aucun défaut, aucune référence partielle en cache ({Seen(o, calls)}, en cache : {cached})",
                o.S is { Faults: 0, End: GpuSummary.Stopped, Complete: false, Credit: 0, CpuDisagreements: 1 } && calls == 3 && !cached && o.Code == 3
                && !o.S.Missing.Any(m => m.Contains("n'est pas mise en cause")));
        }

        // Désaccord résolu, puis désaccord insoluble : les deux restent visibles.
        {
            var r = new ScriptRef(ints: ScriptRef.Pairs("ABAAA"), works: ScriptRef.Words("ABCDEFG"));
            var (card, clock) = Make(1);
            var o = Go(card, clock, 1, r: r);
            var lines = GpuText.Lines(Result(o)).ToList();
            Check($"Désaccord résolu puis insoluble : les deux dans le bilan et le rapport ({Seen(o, r.IntCalls + r.WorkCalls)})",
                o.S is { Faults: 0, End: GpuSummary.BadReference, CpuDisagreements: 2 } && o.Code == 3 && r.IntCalls == 5 && r.WorkCalls == 5
                && lines.Any(l => l.Contains("entiers") && l.Contains("4 fois en 5 calculs")) && lines.Any(l => l.Contains("charge soutenue, voie 7") && l.Contains("n'est pas mise en cause")));
        }

        // Preuve d'un écart sur les entiers : le processeur donne deux fois la bonne valeur, puis changerait au troisième appel (il renverrait ce que lit la carte).
        foreach (var (name, ma, mm) in new[] { ("premier mot seul", 1UL << 40, 0UL), ("second mot seul", 0UL, 1UL << 3), ("les deux mots", 1UL << 40, (1UL << 3) | (1UL << 17)) })
        {
            var r = new ScriptRef(ints: [(0, 0), (0, 0), (ma, mm), (ma, mm), (ma, mm)]);
            var (card, clock) = Make(1);
            card.IntFault = (i, v) => i == 2 * ScriptRef.Item ? v ^ ma : i == 2 * ScriptRef.Item + 1 ? v ^ mm : v;
            var o = Go(card, clock, 1, r: r);
            var (acc, mix) = new GpuReference().Int(GpuVectors.IntSeed, ScriptRef.Item, GpuVectors.IntRounds);
            ulong want = ma != 0 ? acc : mix, mask = ma != 0 ? ma : mm; // règle documentée : l'accumulateur s'il diffère, sinon le mot mixte
            var mine = o.Msgs.Where(m => m.Gpu is { Seed: GpuVectors.IntSeed } g && g.Kernel.StartsWith("int-v1")).ToList();
            Check($"Preuve entière, {name} : valeurs comparées, aucun 3e calcul du processeur ({r.IntCalls} calculs ; {string.Join(" ; ", mine.Select(m => $"élément {m.Gpu!.Block}, attendu {m.Gpu.Expected}, lu {m.Gpu.Obtained}, XOR {m.Gpu.Xor}, {m.Gpu.Bits} bit(s)"))})",
                r.IntCalls == 2 && mine.Count >= 1 && mine.All(m => m.Gpu is { Block: ScriptRef.Item, Count: 1 } g && g.Expected == H64(want) && g.Obtained == H64(want ^ mask) && g.Xor == H64(mask)
                    && g.Bits == System.Numerics.BitOperations.PopCount(mask) && g.Bits > 0 && g.Replay.Contains($"seed={GpuVectors.IntSeed}"))
                && (ma == 0 || mm == 0 ? mine.All(m => !m.Text.Contains("diffère aussi")) : mine.All(m => m.Text.Contains("diffère aussi"))));
        }

        // Référence arbitrée après désaccord : la preuve reprend la valeur retenue, telle quelle, et survit à la sauvegarde.
        {
            const ulong ma = 1UL << 40, mm = 3;
            var r = new ScriptRef(ints: [(0, 0), (7UL << 40, 7), (0, 0), (0, 0), (0, 0), (ma, 0), (ma, 0)]);
            var (card, clock) = Make(1);
            card.IntFault = (i, v) => i == 2 * ScriptRef.Item ? v ^ ma : i == 2 * (ScriptRef.Item + 2) + 1 ? v ^ mm : v;
            var o = Go(card, clock, 1, r: r);
            var first = o.Msgs.FirstOrDefault(m => m.Gpu is { Seed: GpuVectors.IntSeed } g && g.Kernel.StartsWith("int-v1"));
            var res = Result(o);
            var back = Store.Decode(Store.Encode([res]))[0];
            var saved = back.Errors.FirstOrDefault(e => e.Gpu is { Seed: GpuVectors.IntSeed } g && g.Kernel.StartsWith("int-v1"))?.Gpu;
            var acc = new GpuReference().Int(GpuVectors.IntSeed, ScriptRef.Item, GpuVectors.IntRounds).Acc;
            Check($"Référence arbitrée (A B A A A) reprise telle quelle par la preuve : XOR, bits, compteur du lot, sauvegarde ({r.IntCalls} calculs ; {first?.Text})",
                r.IntCalls == 5 && o.S.CpuDisagreements == 1 && first?.Gpu is { Block: ScriptRef.Item, Bits: 1, Count: 2 } g && g.Expected == H64(acc) && g.Obtained == H64(acc ^ ma) && g.Xor == H64(ma)
                && first.Text.Contains("2 résultat(s) entier(s) faux") && o.S.FaultBits >= 3
                && saved != null && System.Text.Json.JsonSerializer.Serialize(saved) == System.Text.Json.JsonSerializer.Serialize(g)
                && back.Gpus![0].Limits.SequenceEqual(o.S.Limits) && back.Gpus[0].Limits.Any(l => l.Contains("4 fois en 5 calculs")));
        }

        // Référence impossible à établir, sans autre écart : non concluant, carte non mise en cause, ni dans le diagnostic ni dans le rapport.
        {
            var r = new ScriptRef(works: ScriptRef.Words("ABCDEFG"));
            var (card, clock) = Make(1);
            var o = Go(card, clock, 1, r: r);
            var res = Result(o);
            var sys = new SystemInfo { GpuCards = [o.S.Target] };
            var d = Diagnosis.Build(sys, EventHistory.Classify([], []), [res]);
            var gpu = d.Components.First(c => c.Key == o.S.Target.Key);
            string html = Report.Html(sys, d, [res]);
            Check($"Référence impossible sans autre écart : code 3, aucun crédit, aucune preuve contre la carte ({Seen(o, r.WorkCalls)}, statut {res.Status})",
                o.S is { Faults: 0, Credit: 0, Complete: false, End: GpuSummary.BadReference } && o.Code == 3 && res.Status == TestStatus.Skipped && res.Credit == 0 && res.Errors.Count == 0);
            Check("… diagnostic : la carte n'est pas accusée, le processeur est signalé",
                gpu.Verdict != Verdict.Faulty && !gpu.Evidence.Any(e => e.Weight >= 5) && d.Components.First(c => c.Key == "cpu").Evidence.Any(e => e.Text.Contains("résultats différents")));
            Check("… rapport HTML : raison de l'abandon, aucune preuve d'erreur ni commande de rejeu", html.Contains("en 5 calculs") && html.Contains("n&#39;est pas mise en cause") && !html.Contains("Pour refaire ce") && !html.Contains("comparaisons fausses"));
        }

        // Écart vérifié avant l'échec de la référence : la preuve et le code 2 restent, la suite est signalée incomplète.
        {
            var r = new ScriptRef(works: ScriptRef.Words("ABCDEFG"));
            var (card, clock) = Make(1);
            card.IntFault = (i, v) => i == 400 ? v ^ 1UL << 33 : v;
            var o = Go(card, clock, 1, r: r);
            var res = Result(o);
            var sys = new SystemInfo { GpuCards = [o.S.Target] };
            var d = Diagnosis.Build(sys, EventHistory.Classify([], []), [res]);
            string html = Report.Html(sys, d, [res]);
            if (Environment.GetEnvironmentVariable("SAUMON_GPU_EXAMPLE") is { Length: > 0 } path) File.WriteAllText(path, html);
            Check($"Écart vérifié puis référence impossible : preuve gardée, code 2, aucun crédit ({Seen(o, r.WorkCalls)}, statut {res.Status})",
                o.S is { Faults: 1, Credit: 0, Complete: false, End: GpuSummary.BadReference } && o.Code == 2 && res.Status == TestStatus.Errors && res.Credit == 0
                && o.Faults.Single() is { Block: 200, Bits: 1 } && d.Components.First(c => c.Key == o.S.Target.Key).Verdict == Verdict.Faulty);
            Check("… conclusion et rapport : la suite du test est signalée incomplète", GpuText.Conclusion(res).Contains("incomplet") && html.Contains("Pour refaire ce cas : bouton") && html.Contains("n&#39;est pas mise en cause"));
        }

        // Profil complet de 60 s : un désaccord résolu ne retire pas le crédit.
        {
            var r = new ScriptRef(works: ScriptRef.Words("ABAAA"));
            var (card, clock) = Make(8);
            bool cached = false;
            var o = Go(card, clock, 60, r: r, inspect: e => cached = r.WorkKey is { } k && Cached(e, "_workCache", k));
            var res = Result(o);
            Check($"Profil rapide complet de 60 s avec un désaccord résolu : crédit de 60 s, avertissement gardé ({Seen(o, r.WorkCalls)}, crédit {res.Credit})",
                o.S is { Complete: true, Credit: 60, Faults: 0, CpuDisagreements: 1 } && o.Code == 0 && res.Status == TestStatus.Ok && res.Credit == 60 && r.WorkCalls == 5 && cached
                && o.S.Limits.Any(l => l.Contains("4 fois en 5 calculs") && l.Contains("Le test se poursuit avec cette valeur")));
        }

        // Désaccords résolus nombreux (2 à 3 par minute sur le PC de développement) : cinq détaillés, puis un total ; tous comptés.
        {
            var (card, clock) = Make(8);
            var o = Go(card, clock, 12, r: new RoundRef());
            int detailed = o.S.Limits.Count(l => l.StartsWith("La référence CPU a varié"));
            Check($"Désaccords résolus à chaque manche : 5 détaillés, les autres totalisés, aucun écart ({o.S.CpuDisagreements} désaccords, {detailed} détaillés)",
                o.S is { Faults: 0, CpuDisagreements: > 5 } && detailed == 5 && o.S.Limits.Any(l => l.StartsWith($"{o.S.CpuDisagreements - 5} autre(s) référence(s) CPU")) && o.Code != 2);
        }

        // Chemin rapide : deux résultats d'accord, aucune allocation par élément.
        {
            var (card, clock) = Make(1);
            using var ctx = new WorkerContext(["seconds=1"], Stream.Null);
            clock.Ctx = ctx;
            var engine = new GpuEngine(ctx, clock, card, GpuPlan.Build(1, false), Opt());
            var build = typeof(GpuEngine).GetMethod("IntRef", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            object[] warm = [1u, 4096, 64u], measured = [2u, 4096, 64u];
            build.Invoke(engine, warm);
            long before = GC.GetAllocatedBytesForCurrentThread();
            build.Invoke(engine, measured);
            long used = GC.GetAllocatedBytesForCurrentThread() - before;
            Check($"Chemin rapide : aucune allocation par élément ({GpuText.Number(used)} octets pour 4 096 éléments, dont {GpuText.Number(16 * 4096)} pour le tableau)", used < 16 * 4096 + 4096);
            card.Dispose();
        }
    }

    // ---------------------------------------------------------------- Protocole, capteurs, journal Windows

    static void Protocol(Action<string, bool> Check)
    {
        var (card, clock) = Make(4);
        var o = Go(card, clock, 12);
        var s = o.S;
        string Round(GpuSummary x) => Msg.Parse(new Msg { T = "done", Gpus = [x] }.ToJson())!.Gpus![0] is var y ? System.Text.Json.JsonSerializer.Serialize(y) : "";
        Check("Bilan : aller-retour JSON sans perte", Round(s) == System.Text.Json.JsonSerializer.Serialize(s));

        TestResult Fresh(params GpuSummary[] g) => new() { Gpus = g.Length == 0 ? null : [.. g] };
        string id = s.Target.Id;
        Check("Sortie 0 sans bilan : refusée", TestRunner.Assess("gpu", "gpu", 0, false, false, true, 0, "", Fresh(), 1, id) != TestRunner.Outcome.Finished);
        Check("Message final dupliqué : refusé", TestRunner.Assess("gpu", "gpu", 0, false, false, true, 0, "", Fresh(s), 2, id) != TestRunner.Outcome.Finished);
        var crashed = Fresh();
        var crashOutcome = TestRunner.Assess("gpu", "gpu", unchecked((int)0xC0000005), false, false, false, 0, "Calcul vérifié soutenu", crashed, 0, id, crashLog: "Fatal error. <script>" + new string('x', 9000));
        Check("Plantage du processus : signalé avec ses dernières lignes, bornées et nettoyées", crashOutcome == TestRunner.Outcome.Crashed && crashed.Errors.Any(e => e.Text.Contains("C0000005")) && crashed.Notes.Any(n => n.Contains("Fatal error") && n.Length < 2300) && crashed.Credit is null or 0);
        Check("Bilan d'une autre carte : refusé", TestRunner.Assess("gpu", "gpu", 0, false, false, true, 0, "", Fresh(s), 1, "u0000000000") != TestRunner.Outcome.Finished);
        var odd = Clone(s); odd.Memory.DistinctBytes = odd.Memory.PeakBytes + 8;
        Check("Compteurs impossibles : refusés", TestRunner.Assess("gpu", "gpu", 0, false, false, true, 0, "", Fresh(odd), 1, id) != TestRunner.Outcome.Finished);
        var early = Clone(s); early.Elapsed = early.Planned / 2;
        Check("Sortie prématurée annoncée complète : refusée", early.Problems(id, 0).Count > 0);
        var lying = Clone(s); lying.Faults = 3; lying.FaultBits = 3;
        Check("Réussite annoncée malgré des écarts : refusée", TestRunner.Assess("gpu", "gpu", 0, false, false, true, 0, "", Fresh(lying), 1, id) != TestRunner.Outcome.Finished);
        Check("Deux bilans pour une carte : refusés", TestRunner.Assess("gpu", "gpu", 0, false, false, true, 0, "", Fresh(s, s), 1, id) != TestRunner.Outcome.Finished);
        Check("Bilan d'un autre mode : refusé", TestRunner.Assess("gpu", "gpu", 0, false, false, true, 0, "", Fresh(s), 1, id, "burn") != TestRunner.Outcome.Finished);
        var frozen = Fresh(s);
        Check("Pilote muet pendant que le minuteur tourne : test arrêté, non validé", TestRunner.Assess("gpu", "gpu", -1, true, false, false, 0, "mémoire", frozen, 0, id, "full", true) == TestRunner.Outcome.Crashed
            && frozen.Errors[0].Text.Contains("ne répond plus"));
        Check("Bilan valide : accepté", TestRunner.Assess("gpu", "gpu", 0, false, false, true, 0, "", Fresh(s), 1, id) == TestRunner.Outcome.Finished);
        var tech = Result(o);
        Check("Essai technique terminé : aucun crédit de santé", tech.Status == TestStatus.Ok && tech.Credit == 0);

        // Capteurs : une valeur illisible n'est jamais 0.
        var g = GpuInfo.Parse("GPU-00112233-4455-6677-8899-AABBCCDDEEFF, Carte, 0, [N/A], abc, , 1000\n", null);
        Check("Capteurs illisibles : inconnus, jamais 0 °C", g is { TemperatureC: null, Watts: null, Mhz: null, LoadPct: null } && g.Id == GpuDevice.Digest("u", UuidA));
        Check("Capteur rapproché par le même repère que la carte OpenCL", GpuInfo.Parse("GPU-00112233-4455-6677-8899-aabbccddeeff, Carte, 61, 210.5, 2400, 99, 1000\n", SimCard.Card(UuidA, "x", 1, 1).Id) is { TemperatureC: 61 });
        string sensors = GpuText.Sensors(new GpuSensors(3, "nvidia-smi, même UUID", null, null, null, null, null)) + GpuText.Sensors(new GpuSensors(0, "aucune source fiable", null, null, null, null, null));
        Check("Capteurs absents affichés « indisponible »", sensors.Contains("indisponible") && !sensors.Contains("0 °C"));

        // Journal Windows : réinitialisation graphique, événement disque, journal inaccessible.
        DateTime t0 = DateTime.Now.AddHours(-1);
        EventHistory Ev(string provider, int eid) => EventHistory.Classify([new RawEvent(t0.AddSeconds(5), provider, eid, 2, [], [])], [new DiskInfo(0, "Disque", "1", 1L << 40, "C", "C:\\", 0, 0, null)]);
        var tdr = Result(o, seen: Ev("Display", 4101), start: t0);
        Check("Réinitialisation du pilote pendant le test : incident, non validé, sans écart inventé", tdr.Status == TestStatus.Skipped && tdr.Credit == 0 && tdr.Errors.Count == 0 && tdr.Notes.Any(n => n.Contains("incident du système graphique")));
        var disk = Result(o, seen: Ev("disk", 7), start: t0);
        Check("Événement disque pendant le test graphique : noté, la carte n'est pas mise en cause", disk.Status == TestStatus.Ok && disk.Errors.Count == 0);
        var blind = EventHistory.Classify([], []); blind.Readable = false;
        var unseen = Result(o, seen: blind, start: t0);
        Check("Journal Windows inaccessible : dit clairement qu'une réinitialisation n'aurait pas pu être vue", unseen.Notes.Any(n => n.Contains("réinitialisation du pilote n'aurait pas pu être vue")));

        // Rapport : texte du pilote échappé et borné.
        var hostile = Clone(s);
        hostile.Target.Name = "<script>alert(1)</script>";
        hostile.Limits.Add("<img src=x onerror=alert(1)>" + new string('y', 5000));
        var r = new TestResult { Id = "gpu:x", Key = "gpu:x", Gpus = [hostile], Status = TestStatus.Ok };
        var html = new StringBuilder();
        GpuText.Html(html, r);
        Check("Rapport : texte du pilote échappé et borné", !html.ToString().Contains("<script>") && !html.ToString().Contains("<img") && html.Length < 40_000);
    }

    static GpuSummary Clone(GpuSummary s) => System.Text.Json.JsonSerializer.Deserialize<GpuSummary>(System.Text.Json.JsonSerializer.Serialize(s))!;

    // ---------------------------------------------------------------- Historique de la 0.1.1

    static void History(Action<string, bool> Check)
    {
        // Résultat écrit par la 0.1.1 : pas de bilan, pas de durée acquise, clé globale.
        const string old = """[{"Id":"gpu","Title":"Carte graphique","Key":"gpu","Status":0,"Start":"2026-12-01T10:00:00","Seconds":1800.4,"LastStep":"Calcul","Errors":[],"Notes":[]}]""";
        var results = Store.Decode(old);
        Check("Historique 0.1.1 : relu", results.Count == 1 && results[0].Gpus == null && results[0].Credit == null);
        var again = Store.Decode(Store.Encode(results));
        Check("Historique 0.1.1 : réécrit sans perte ni invention", again.Count == 1 && again[0].Key == "gpu" && again[0].Seconds == 1800.4 && again[0].Gpus == null && again[0].Credit == null);
        var sys = new SystemInfo { GpuCards = [SimCard.Card(UuidA, "Carte A", 8L << 30, 2L << 30)] };
        var d = Diagnosis.Build(sys, EventHistory.Classify([], []), again, null, new DateTime(2026, 12, 2));
        var global = d.Components.FirstOrDefault(c => c.Key == "gpu");
        Check("Historique 0.1.1 : couverture inconnue annoncée", global != null && global.Passed.Any(p => p.Contains("couverture inconnue")));
        string html = Report.Html(sys, d, again);
        Check("Historique 0.1.1 : rapport produit", html.Contains("couverture inconnue") && html.Contains("</html>"));
    }
}
