// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using Saumon.Core;

namespace Saumon.Workers;

/// Test graphique par OpenCL (fourni avec les pilotes NVIDIA, AMD et Intel), une carte après l'autre :
/// transferts, mémoire vidéo, calculs vérifiés hors de la carte, alternances de charge, contrôle final.
public static class GpuTest
{
    public static string EngineName => $"{GpuSummary.Version} ({Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)}, {GpuVectors.Kernels})";

    static readonly HashSet<string> Common = ["seconds", "mode", "device", "inject", "standalone", "seed", "maxmb"];
    static readonly HashSet<string> ReplayKeys = ["replay", "pattern", "pass", "offset", "flip", "size", "kernel", "block", "driver"];

    /// Vérifie toute la demande avant de toucher à la carte : argument inconnu, répété (refusé plus tôt), invalide ou incompatible.
    public static (string Mode, string Device, HashSet<string> Inject, GpuReplay? Replay, long MaxBytes) Parse(WorkerContext ctx)
    {
        string mode = ctx.Arg("mode", "full");
        if (mode is not ("full" or "burn" or "link" or "list" or "replay")) throw new ArgumentException($"Mode inconnu : {mode} (full, burn, link, list ou replay)");
        string[] able = mode switch { "burn" => ["burn"], "link" => ["burn", "transfer"], _ => GpuEngine.InjectFamilies };
        foreach (var k in ctx.Keys)
            if (!Common.Contains(k) && !(mode == "replay" && ReplayKeys.Contains(k)))
                throw new ArgumentException(ReplayKeys.Contains(k) ? $"Argument réservé au rejeu : {k}" : $"Argument inconnu : {k}");
        string device = ctx.Arg("device", "all");
        if (device != "all" && !System.Text.RegularExpressions.Regex.IsMatch(device, "^([0-9]{1,2}|[unw][0-9a-f]{10})$")) throw new ArgumentException($"Carte demandée illisible : {device}");
        var inject = new HashSet<string>();
        if (ctx.Inject)
        {
            string v = ctx.Arg("inject", "");
            if (v == "") inject.UnionWith(mode is "burn" or "link" ? able : ["memory", "burn"]);
            else if (v == "all") inject.UnionWith(able);
            else foreach (var f in v.Split(',')) inject.Add(GpuEngine.InjectFamilies.Contains(f) ? f : throw new ArgumentException($"Injection inconnue : {f} ({string.Join(", ", GpuEngine.InjectFamilies)} ou all)"));
            if (mode == "burn" && inject.Any(f => f != "burn")) throw new ArgumentException("En mode burn, seule l'injection « burn » a un sens");
            if (mode == "link" && inject.Any(f => !able.Contains(f))) throw new ArgumentException("En mode link, seules les injections « burn » et « transfer » ont un sens");
        }
        long maxBytes = long.MaxValue;
        if (ctx.Keys.Contains("maxmb"))
        {
            ulong mb = ctx.Integer("maxmb", 0);
            if (mb is < 16 or > 1 << 20) throw new ArgumentException($"Plafond mémoire refusé : maxmb={mb} (entre 16 et 1 048 576)");
            maxBytes = (long)mb << 20;
        }
        GpuReplay? replay = null;
        if (mode == "replay")
        {
            if (device == "all") throw new ArgumentException("Le rejeu vise une seule carte : précisez device=");
            if (ctx.Seconds > 120) throw new ArgumentException("Un rejeu dure au plus 120 s");
            string kind = ctx.Arg("replay", "");
            ulong seed = ctx.Integer("seed", ulong.MaxValue);
            if (!ctx.Keys.Contains("seed")) throw new ArgumentException("Rejeu sans graine : seed= manque");
            string driver = ctx.Arg("driver", "");
            if (driver != "" && !System.Text.RegularExpressions.Regex.IsMatch(driver, "^[0-9a-f]{8}$")) throw new ArgumentException($"Repère de pilote illisible : {driver}");
            void Only(params string[] keys) { foreach (var k in ctx.Keys.Where(ReplayKeys.Contains)) if (k != "replay" && k != "driver" && !keys.Contains(k)) throw new ArgumentException($"Argument incompatible avec replay={kind} : {k}"); }
            long Range(string key, long lo, long hi) { ulong v = ctx.Integer(key, ulong.MaxValue); return ctx.Keys.Contains(key) && v >= (ulong)lo && v <= (ulong)hi ? (long)v : throw new ArgumentException($"{key} manque ou sort des bornes ({lo} à {hi})"); }
            switch (kind)
            {
                case "memory":
                    Only("pattern", "pass", "offset", "flip");
                    long off = Range("offset", 0, 1L << 42);
                    if (off % 8 != 0) throw new ArgumentException("offset doit désigner un mot de 8 octets");
                    replay = new("memory", (int)Range("pattern", 0, Pattern.Pass(0, 0).Length - 1), (int)Range("pass", 0, 1_000_000), seed, off, 0, Range("flip", 0, 1) == 1, "", 0, driver);
                    break;
                case "transfer":
                    Only("size", "offset");
                    replay = new("transfer", 0, 0, seed, Range("offset", 0, 64L << 20), Range("size", 1, 64L << 20), false, "", 0, driver);
                    break;
                case "compute":
                    Only("kernel", "block");
                    string kernel = ctx.Arg("kernel", "");
                    long block = kernel switch
                    {
                        "int-v1" => Range("block", 1, 100_000), "fp32-v1" => Range("block", 4, 4096), "matrix-v1" => Range("block", 1, 150), "work-v2" => Range("block", 1, 8192),
                        _ => throw new ArgumentException($"Noyau inconnu pour un rejeu : {kernel}"),
                    };
                    if (kernel == "fp32-v1" && block % 4 != 0) throw new ArgumentException("block doit être un multiple de 4 pour fp32-v1");
                    if (kernel != "matrix-v1" && seed > uint.MaxValue) throw new ArgumentException("Graine sur 32 bits attendue pour ce noyau");
                    replay = new("compute", 0, 0, seed, 0, 0, false, kernel, block, driver);
                    break;
                default: throw new ArgumentException($"Rejeu inconnu : replay={kind} (memory, transfer ou compute)");
            }
        }
        return (mode, device, inject, replay, maxBytes);
    }

    public static List<GpuSummary> Run(WorkerContext ctx, GpuHost? host = null)
    {
        host ??= new GpuHost();
        var (mode, device, inject, replay, maxBytes) = Parse(ctx);
        var clock = host.Clock(ctx);
        var detect = Stopwatch.StartNew();
        List<GpuInventory.Found> all;
        List<string> notes;
        try { all = host.Inventory(out notes); }
        catch (DllNotFoundException) { all = []; notes = ["OpenCL n'est pas installé (pilote graphique manquant ?)."]; }
        double detected = detect.Elapsed.TotalSeconds;
        if (mode == "list")
        {
            ctx.Send(new Msg { T = "inventory", Inventory = all.Select(f => f.Info).ToList(), Text = string.Join(" ", notes) });
            return [];
        }
        var targets = GpuInventory.Select(all, device);
        if (targets.Count == 0)
            throw new NotSupportedException(all.Count(f => f.Info.Available) == 0
                ? "Aucune carte graphique utilisable par OpenCL. " + string.Join(" ", notes.Concat(all.Where(f => !f.Info.Available).Select(f => $"{f.Info.Name} : {f.Info.Reason}")))
                : $"Carte demandée introuvable ({device}). Cartes présentes : {string.Join(", ", all.Where(f => f.Info.Available).Select(f => $"{f.Info.Index} = {f.Info.Name} ({f.Info.Id})"))}");

        ulong seed = ctx.Keys.Contains("seed") && mode != "replay" ? ctx.Integer("seed", 42) : (ulong)Random.Shared.NextInt64(1, long.MaxValue);
        string session = Convert.ToHexString(BitConverter.GetBytes(Random.Shared.Next()))[..8].ToLowerInvariant();
        var results = new List<GpuSummary>();
        for (int i = 0; i < targets.Count && !ctx.Stop; i++)
        {
            var t = targets[i];
            // Charge de l'alimentation : la durée globale est partagée entre les cartes, comme avant. Profil complet : chaque carte a le sien.
            double seconds = mode is "burn" or "link" ? Math.Max(1, (ctx.Seconds - clock.Now) / (targets.Count - i)) : ctx.Seconds;
            var plan = GpuPlan.Build(seconds, mode == "burn", mode == "link");
            var options = new GpuOptions
            {
                Inject = inject, Seed = replay?.Seed ?? seed, Session = session, MaxBytes = maxBytes, Engine = EngineName,
                AvailableRam = host.AvailableRam,
            };
            options = host.Tune(options);
            IGpuDevice? dev = null;
            double closed = 0;
            GpuSummary sum;
            try
            {
                ctx.Step($"{t.Info.Title} : ouverture et compilation");
                dev = host.Open(t);
                var engine = new GpuEngine(ctx, clock, dev, plan, options);
                sum = replay != null ? engine.Replay(replay) : engine.Run();
                sum.Compile = (dev as ClDevice)?.CompileSeconds ?? 0;
            }
            catch (NotSupportedException e) { sum = Failed(t.Info, plan, options, mode, GpuSummary.Build, e.Message); }
            catch (GpuApiException e) { sum = Failed(t.Info, plan, options, mode, e.Lost ? GpuSummary.Lost : GpuSummary.Api, $"Ouverture de la carte : {e.Message}"); }
            finally
            {
                var close = Stopwatch.StartNew();
                dev?.Dispose();
                closed = close.Elapsed.TotalSeconds;
            }
            sum.Detect = detected;
            sum.Close = closed;
            if (mode == "burn") sum.Limits.Add("Charge pour le test d'alimentation : sans valeur pour l'état de santé de la carte");
            if (mode == "link") sum.Limits.Add("Charge pour le parcours carte mère : sans valeur pour l'état de santé de la carte");
            if (notes.Count > 0 && i == 0) sum.Limits.AddRange(notes);
            results.Add(sum);
            ctx.Note($"{t.Info.Title} : {GpuText.Short(sum)}");
        }
        return results;
    }

    /// Ce qui touche au matériel et au temps, remplaçable par une simulation dans les autotests.
    public class GpuHost
    {
        public virtual List<GpuInventory.Found> Inventory(out List<string> notes) => GpuInventory.Read(out notes);
        public virtual IGpuDevice Open(GpuInventory.Found card) => new ClDevice(card.Handle, card.Info);
        public virtual GpuClock Clock(WorkerContext ctx) => new WorkerClock(ctx);
        public virtual long AvailableRam => (long)Native.Memory().AvailPhys;
        /// Réglages fins des tailles, pour une carte simulée ; la carte réelle garde ceux du plan.
        public virtual GpuOptions Tune(GpuOptions o) => o;
    }

    static GpuSummary Failed(GpuDevice d, GpuPlan plan, GpuOptions o, string mode, string end, string why) => new()
    {
        Engine = o.Engine, Mode = mode, Profile = plan.Name, Session = o.Session, Seed = o.Seed, Target = d, Planned = plan.Seconds, End = end,
        Technical = plan.Technical, Simulated = o.Inject.Count > 0, Missing = [why.Length > 4200 ? why[..4200] + " […]" : why],
        Phases = plan.Windows.Select(w => new GpuPhaseResult(GpuPlan.PhaseName(w.Phase), w.Seconds, 0, 0, 0, GpuSummary.NotRun)).ToList(),
    };
}
