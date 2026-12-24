// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Net;
using System.Text.RegularExpressions;
using Saumon.Core;
using Saumon.Workers;
using Period = Saumon.Core.Period;

namespace Saumon;

/// Recette des données de démonstration : ce qu'une machine fictive déclare et ce que ses essais racontent doivent pouvoir exister ensemble.
/// Les pannes voulues (données fausses, essai interrompu, carte partie tard…) restent permises ; seules les contradictions sont refusées.
/// Les règles viennent des moteurs et des bilans eux-mêmes : plan des étapes, cible de mémoire, contrôles « Problems ». Rien n'est réservé, aucun matériel n'est lu.
public static class DemoSelfTest
{
    /// Une situation fictive à contrôler. Gone : clé d'une pièce retirée, dont l'ancien résultat est montré exprès.
    sealed record Scene(string Name, SystemInfo Sys, RawEvent[] Raw, List<TestResult> Results, DateTime At, string Gone = "");

    static readonly DateTime At = new(2026, 11, 5, 20, 15, 0, DateTimeKind.Local);
    const long Gio = 1L << 30, Seg = 64L << 20;

    static List<Scene> Scenes()
    {
        var all = DemoReports.Cases(At).Select(c => new Scene(c.Name[..c.Name.IndexOf('-')], c.Sys, c.Raw, c.Results, c.At, c.Name.StartsWith("13-", StringComparison.Ordinal) ? "disk:DEMO-ANCIEN" : "")).ToList();
        var r = DemoReports.ReceptionData(At);
        all.Add(new("14", r.Sys, [], r.Results, At));
        var f = DemoReports.Reference(At);
        f.Sys.GpuCards = DemoReports.ReferenceCards;
        all.Add(new("référence", f.Sys, f.Raw, f.Results, At));
        return all;
    }

    /// Capacité annoncée par « n × m Go » ; null si le texte ne le dit pas.
    static long? Declared(string ram) => Regex.Match(ram, @"^(\d+) × (\d+) Go") is { Success: true } m ? long.Parse(m.Groups[1].Value) * long.Parse(m.Groups[2].Value) * Gio : null;

    static IEnumerable<string> Installed(Scene s)
    {
        if (Declared(s.Sys.Ram) is not { } total) { yield return $"barrettes illisibles : « {s.Sys.Ram} »"; yield break; }
        foreach (var m in s.Results.Where(r => r.Ram != null).Select(r => r.Ram!.Memory))
            if (m.Installed != total) yield return $"{s.Sys.Ram} déclarés, {m.Installed / Gio} Gio installés pendant l'essai";
    }

    static IEnumerable<string> Room(Scene s)
    {
        foreach (var r in s.Results.Where(r => r.Ram != null))
        {
            var m = r.Ram!.Memory;
            if (m.Usable > m.Installed || m.Available > m.Usable) yield return "plus de mémoire disponible ou utilisable qu'installée";
            if (m.Margin != MemoryTest.Margin || m.Floor != MemoryTest.Floor) yield return "marge ou plancher différents de ceux du moteur";
            // Le vrai moteur calcule sa cible ; Windows simulé refuse ensuite toute réservation.
            var plan = TestDef.Plan(s.Sys, Depth.Standard).First(t => t.Id == r.Id);
            long target = RamSelfTest.Target(m.Available, r.Planned ?? 0, plan.Workers.First(w => w.Kind == "ram").Args);
            if (m.Target != target) yield return $"cible de {m.Target / (double)Gio:0.##} Gio, le moteur en viserait {target / (double)Gio:0.##} avec {m.Available / Gio} Gio disponibles";
            if (m.Allocated > m.Target || m.Allocated % r.Ram.SegmentBytes != 0) yield return "réservation impossible pour cette cible";
        }
    }

    static IEnumerable<string> RamCover(Scene s)
    {
        foreach (var r in s.Results.Where(r => r.Ram != null))
        {
            var m = r.Ram!;
            foreach (var p in m.Problems(r.Id == "power" ? "load" : "full", r.Planned ?? 0, r.Errors.Count(e => e.Ram != null))) yield return p;
            var plan = RamPlan.Build(m.Mode, m.Planned, m.Seed).Mandatory;
            List<string> want = [.. plan.SelectMany(p => Enumerable.Range(0, p.Slots).Select(k => new RamSlot(p.Name, (k == 0 ? p.Down1 : p.Down2) ? RamSummary.Descending : RamSummary.Up, k == 0 ? RamSummary.Straight : RamSummary.Opposite, true, 0, 0, 0).Label))];
            if (!m.Slots.Select(x => x.Label).SequenceEqual(want)) yield return "étapes différentes de celles du plan";
            if (m.Slots.Any(x => x.Planned * m.SegmentBytes != m.Committed)) yield return "étapes prévues sur une autre zone que celle du bilan";
            if (m.Slots.Count > 0 && m.Slots.Min(x => x.Done) * m.SegmentBytes != m.Full) yield return $"{m.Full / Gio} Gio vérifiés à toutes les étapes, les étapes en disent {m.Slots.Min(x => x.Done) * m.SegmentBytes / Gio}";
            if (m.Slots.Count > 0 && m.Slots.Max(x => x.Done) * m.SegmentBytes != m.Distinct) yield return "plage distincte différente de celle des étapes";
            long steps = m.Slots.Sum(x => (long)x.Done) * m.SegmentBytes;
            bool whole = m.Slots.All(x => x.Complete);
            // Une relecture réécrit chaque mot : on ne compare jamais plus qu'on n'écrit. Des cycles en plus n'existent qu'après les étapes obligatoires.
            if (steps > m.Compared || !whole && steps != m.Compared) yield return $"{m.Compared / Gio} Gio comparés, les étapes en comptent {steps / Gio}";
            if (m.Filled < m.Compared) yield return $"{m.Compared / Gio} Gio comparés pour {m.Filled / Gio} Gio écrits";
            if (m.Readers.Sum(x => x.Segments) * m.SegmentBytes != m.Compared) yield return "segments des lecteurs différents du volume comparé";
            if (!whole && (m.WalkPositions > 0 || m.WalkBytes > 0 || m.Cycles > 0)) yield return "bits mobiles ou cycle complet annoncés alors qu'une étape précédente est inachevée";
            if (whole && m.Complete != (m.End == RamSummary.Done && m.Missing.Count == 0)) yield return "bilan incomplet alors que tout ce qui était prévu a été vérifié";
            bool cross = plan.Any(p => p.Cross);
            if (m.Crossed > m.Distinct || cross && whole && m.Crossed == 0 || !cross && m.Crossed > 0) yield return "relecture croisée différente du plan";
            if (m.Mode == "full" && !m.Complete && m.End == RamSummary.Deadline && m.Slots.Where(x => !x.Complete).Any(x => !m.Missing.Any(t => t.StartsWith(x.Label, StringComparison.Ordinal)))) yield return "étape inachevée non dite";
        }
    }

    static IEnumerable<string> RamFaults(Scene s)
    {
        foreach (var r in s.Results)
        {
            var found = r.Errors.Where(e => e.Ram != null).ToList();
            if (found.Count == 0) continue;
            var m = r.Ram!;
            var plan = RamPlan.Build(m.Mode, m.Planned, m.Seed).Mandatory;
            foreach (var (e, f) in found.Select(e => (e, e.Ram!)))
            {
                if (f.Session != m.Session || f.Seed != m.Seed || f.Engine != m.Engine || f.Profile != m.Profile) yield return "écart d'une autre session que son bilan";
                if (!plan.Any(p => p.Name == f.Phase && p.Pattern.Name == f.Motif)) yield return $"étape inconnue du plan : {f.Phase}, {f.Motif}";
                if (f.Word * 8 / m.SegmentBytes != f.Segment || f.Offset >= m.Memory.Allocated) yield return $"mot {f.Word} hors du segment {f.Segment}";
                if (!(f.At > 0 && f.At <= m.Elapsed)) yield return "écart daté en dehors de l'essai";
                ulong a = Convert.ToUInt64(f.Expected, 16), b = Convert.ToUInt64(f.Obtained, 16);
                if ((a ^ b) != Convert.ToUInt64(f.Xor, 16) || System.Numerics.BitOperations.PopCount(a ^ b) != f.Bits) yield return "bits différents mal comptés";
                var core = s.Sys.Cores.FirstOrDefault(c => c.Index == f.Core);
                if (f.Located && (core == null || core.Label != f.Where || f.Asked != f.Core || core.Group != f.SeenGroup || f.SeenLogical < 0 || (core.Mask >> f.SeenLogical & 1) == 0 || e.Core != f.Core)) yield return "lecteur annoncé sur un cœur que son placement ne confirme pas";
                if (f.Witness != Reread.NotTried && (f.WitnessWhere == f.Where || s.Sys.Cores.All(c => c.Label != f.WitnessWhere))) yield return "témoin absent du processeur, ou identique au lecteur";
                if (m.Readers.FirstOrDefault(x => x.Core == f.Core) is not { Faults: > 0 }) yield return "écart absent du compte de son lecteur";
            }
            if (m.Slots.Sum(x => x.Faults) != m.Faults || m.Readers.Sum(x => x.Faults) != m.Faults) yield return "écarts comptés différemment par étape, par lecteur et en tout";
        }
    }

    static IEnumerable<string> Cpu(Scene s)
    {
        if (!(Regex.Match(s.Sys.Cpu, @"(\d+) cœurs") is { Success: true } m && int.Parse(m.Groups[1].Value) == s.Sys.Cores.Count)) yield return $"« {s.Sys.Cpu} » pour {s.Sys.Cores.Count} cœurs dans l'inventaire";
        var logical = s.Sys.Cores.SelectMany(c => c.Targets().Select(t => (c.Group, t.Logical))).ToList();
        if (s.Sys.Cores.Any(c => c.Mask == 0) || logical.Distinct().Count() != logical.Count) yield return "processeur logique absent ou partagé par deux cœurs";
        if (!s.Sys.Cores.Select(c => c.Index).SequenceEqual(Enumerable.Range(0, s.Sys.Cores.Count))) yield return "rangs de cœurs discontinus";
        foreach (var e in s.Results.SelectMany(r => r.Errors).Where(e => e.Key == "cpu" && e.Core >= 0))
            if (s.Sys.Cores.FirstOrDefault(c => c.Index == e.Core) is not { } core || !e.Text.StartsWith(core.Label + " :", StringComparison.Ordinal)) yield return $"cœur inconnu de ce processeur : « {e.Text[..Math.Min(20, e.Text.Length)]} »";
        foreach (var c in s.Results.Where(r => r.Cpu is { Complete: true }).Select(r => r.Cpu!))
            if (c.Blocks == 0 || !c.Cores.Select(x => x.Label).SequenceEqual(s.Sys.Cores.Select(x => x.Label)) || c.Cores.Sum(x => x.Solo + x.Together + x.Return) != c.Blocks || c.Families.Sum(x => x.Blocks) != c.Blocks || Math.Abs(c.Phases.Sum(p => p.Actual) - c.Elapsed) > 2)
                yield return "processeur : travail annoncé différent de celui des cœurs, des familles ou des phases";
        foreach (var x in s.Results.Where(r => r.Ram != null).SelectMany(r => r.Ram!.Readers))
            if (s.Sys.Cores.All(c => c.Index != x.Core || c.Label != x.Label)) yield return $"lecteur mémoire sur un cœur absent : {x.Label}";
    }

    static IEnumerable<string> Cards(Scene s)
    {
        var cards = s.Sys.GpuCards ?? [];
        if (cards.Select(c => c.Id).Distinct().Count() != cards.Count) yield return "deux cartes de même repère";
        if (cards.Count > s.Sys.Devices.Count(d => d.Class == "Display")) yield return $"{cards.Count} carte(s) pour {s.Sys.Devices.Count(d => d.Class == "Display")} dans les liaisons";
        foreach (var c in cards)
        {
            if (c.MaxAllocBytes <= 0 || c.MaxAllocBytes > c.GlobalBytes) yield return $"{c.Name} : plus grande allocation que sa mémoire";
            if ((c.Kind == "intégrée") != (c.Shared == true) || Regex.IsMatch(c.Name, "UHD|Iris") && c.Shared != true) yield return $"{c.Name} : « {c.Kind} », mémoire partagée {c.Shared}";
        }
        foreach (var r in s.Results)
        {
            foreach (var id in (r.Load?.Expected ?? []).Concat(r.Load?.Seen ?? []).Concat(r.Gpus?.Select(g => g.Target.Id) ?? []).Concat(r.Key.StartsWith("gpu:", StringComparison.Ordinal) ? [r.Key[4..]] : []).Distinct())
                if (cards.All(c => c.Id != id)) yield return $"carte {id} essayée mais absente de l'inventaire";
            foreach (var g in r.Gpus ?? [])
            {
                foreach (var p in g.Problems(r.Key.StartsWith("gpu:", StringComparison.Ordinal) ? r.Key[4..] : null, r.Errors.Count(e => e.Gpu != null))) yield return $"{g.Target.Name} : {p}";
                var m = g.Memory;
                if (m.TargetBytes > g.Target.GlobalBytes || m.PeakBytes > m.TargetBytes || m.ChunkBytes > g.Target.MaxAllocBytes || m.ChunkBytes * m.Buffers < m.PeakBytes) yield return $"{g.Target.Name} : plus de mémoire essayée que la carte n'en a";
                var plan = GpuPlan.Build(g.Planned, g.Mode == "burn");
                if (g.Profile != plan.Name) yield return $"{g.Target.Name} : profil « {g.Profile} » au lieu de « {plan.Name} »";
                if (g.RoundTrips > 0 != g.TransferBytes > 0) yield return $"{g.Target.Name} : allers-retours sans octet échangé, ou l'inverse";
                if (!g.Complete) continue;
                if (!g.Phases.Select(p => p.Name).SequenceEqual(plan.Windows.Select(w => GpuPlan.PhaseName(w.Phase)))) yield return $"{g.Target.Name} : phases différentes du profil";
                if (Math.Abs(g.Phases.Sum(p => p.Actual) - g.Elapsed) > plan.Tolerance) yield return $"{g.Target.Name} : durées de phases différentes de la durée de l'essai";
                if (g.Mode != "full") continue;
                if (m.Passes < plan.MemoryPasses || m.DistinctBytes < Math.Min(m.TargetBytes, Math.Max(256L << 20, m.TargetBytes / 2))) yield return $"{g.Target.Name} : profil complet sans la mémoire exigée";
            }
        }
    }

    static IEnumerable<string> Disks(Scene s)
    {
        var disks = s.Sys.Disks;
        if (disks.Select(d => d.Number).Distinct().Count() != disks.Count || disks.Select(d => d.Key).Distinct().Count() != disks.Count || disks.SelectMany(d => d.Letters).GroupBy(l => l).Any(g => g.Count() > 1)) yield return "numéro, série ou lettre donnés à deux disques";
        foreach (var d in disks)
        {
            if (d.Size <= 0 || d.Letters.All(l => d.TestPath != $@"{l}:\")) yield return $"{d.Title} : capacité ou dossier d'essai impossible";
            if (!s.Sys.Devices.Any(n => n.Id == d.Pnp && n.Class == "DiskDrive" && n.Name == d.Model)) yield return $"{d.Title} : absent des liaisons, ou sous un autre nom";
            if (d.Nvme is not { } n) continue;
            if (n.SparePct < n.SpareThreshold != ((n.CriticalWarning & 1) != 0)) yield return $"{d.Title} : réserve {n.SparePct} % (seuil {n.SpareThreshold} %) contredite par l'alerte critique {n.CriticalWarning}";
            if (n.UsedPct > 0 && n.DataUnitsWritten == 0) yield return $"{d.Title} : {n.UsedPct} % d'usure sans aucune écriture";
        }
        foreach (var n in s.Sys.Devices.Where(n => n.Class == "DiskDrive" && disks.All(d => d.Pnp != n.Id))) yield return $"{n.Name} : dans les liaisons, pas dans les disques";
        // Disque annoncé neuf : son compteur d'heures ne peut pas précéder son installation.
        foreach (var d in disks.Where(d => d.Serial.EndsWith("-NEUF", StringComparison.Ordinal)))
            if (d.FirstSeen is not { } seen || d.Nvme is not { } n || (double)(n.PowerOnHours ?? 0) > (Period.ToUtc(s.At) - seen).TotalHours || n.UsedPct > 1 || n.MediaErrors > 0) yield return $"{d.Title} : neuf, mais déjà usé";
        foreach (var r in s.Results.Where(r => r.Disk != null))
        {
            var x = r.Disk!;
            var d = disks.FirstOrDefault(d => d.Key == r.Key);
            if (d == null && r.Key != s.Gone) { yield return $"{r.Title} : disque essayé absent de l'inventaire"; continue; }
            foreach (var p in x.Problems(d?.TestPath ?? x.Target, r.Errors.Count(e => e.Disk != null))) yield return $"{r.Title} : {p}";
            if (x.Before != null && x.After != null && (x.After.DataUnitsWritten < x.Before.DataUnitsWritten || x.After.PowerOnHours < x.Before.PowerOnHours || x.After.DataUnitsWritten - x.Before.DataUnitsWritten is { } more && more < (UInt128)(x.Written / 512_000)))
                yield return $"{r.Title} : compteurs du disque en recul, ou plus petits que ce que l'essai a écrit";
            if (x.Mode != "full" || x.End == DiskSummary.Refused)
            {
                if (x.Submitted + x.Written + x.ReadTotal != 0) yield return $"{r.Title} : octets écrits ou relus sans accord";
                continue;
            }
            var profile = DiskProfile.All.First(p => p.Name == x.Profile);
            if (r.Planned != profile.Seconds || x.Budget > profile.Cap || x.Planned > x.Budget || d != null && x.Planned > d.Size) yield return $"{r.Title} : fichier ou durée hors du profil {x.Profile}";
            if (x.WritesPlanned * (8L << 20) != x.Planned) yield return $"{r.Title} : écritures prévues différentes de la taille du fichier";
            if (x.ReadTotal > 0 && x.Written < x.Planned) yield return $"{r.Title} : relecture commencée avant la fin de l'écriture";
            if (x.ReadTotal < x.Verified || x.ReadTotal < x.Passes * x.Written) yield return $"{r.Title} : moins d'octets relus que de passes complètes";
            if (x.Latency.Count > 0 && x.Latency.Where(l => l.Op.StartsWith("lecture", StringComparison.Ordinal)).Sum(l => l.Bytes) != x.ReadTotal) yield return $"{r.Title} : total relu différent de la somme des lectures";
            if (x.Latency.Where(l => l.Op.StartsWith("écriture", StringComparison.Ordinal)).Sum(l => l.Bytes) is > 0 and var w && w != x.Submitted) yield return $"{r.Title} : total écrit différent de la somme des écritures";
            foreach (var l in x.Latency)
            {
                double mean = l.Seconds * 1000 / l.Count;
                if (l.Depth > profile.Depth) yield return $"{r.Title} : {l.Label}, jamais mesurée par le profil {profile.Name}";
                if (!(l.MedianMs <= l.P95Ms && l.P95Ms <= l.P99Ms && l.P99Ms <= l.MaxMs) || mean < l.MedianMs / 2 || mean > l.MaxMs) yield return $"{r.Title} : {l.Label}, moyenne de {mean:0.###} ms pour une médiane de {l.MedianMs} ms";
            }
            if (x.Latency.Sum(l => l.Span) > r.Seconds) yield return $"{r.Title} : accès plus longs que l'essai";
            if (!x.Complete && x.Passes == 0 && x.Verified < x.Written && !x.Missing.Any(t => t.StartsWith("première relecture complète non terminée", StringComparison.Ordinal))) yield return $"{r.Title} : relecture incomplète non dite";
            foreach (var f in r.Errors.Where(e => e.Disk != null).Select(e => e.Disk!))
                if (f.Target != x.Target || f.Seed != x.Seed || f.Block * f.Requested != f.Offset || f.ByteOffset < f.Offset || f.ByteOffset >= f.Offset + f.Requested || f.Offset + f.Requested > x.Written) yield return $"{r.Title} : écart en dehors du fichier d'essai";
        }
    }

    static IEnumerable<string> Loads(Scene s)
    {
        foreach (var r in s.Results.Where(r => r.Load != null))
        {
            var l = r.Load!;
            var def = TestDef.Plan(s.Sys, Depth.Standard).First(t => t.Id == "power");
            if (l.Planned != def.Seconds || r.Planned != def.Seconds || l.Required != LoadSummary.Needed(def.Seconds)) yield return "durée ou seuil différents de ceux du profil";
            if (!l.Paths.Select(p => p.Kind).Order().SequenceEqual(def.Workers.Select(w => w.Kind).Order())) yield return "participants différents de ceux prévus";
            if (!l.Expected.SequenceEqual(def.LoadGpus)) yield return "cartes attendues différentes de celles du plan";
            if (l.Paths.Any(p => p.First + p.Active > l.Elapsed + l.Tolerance) || l.Common > l.Paths.Min(p => p.Active) + 1e-6) yield return "temps de travail impossible";
            if (l.Paths.Any(p => p.Finished && (p.Kind switch { "cpu" => r.Cpu != null, "ram" => r.Ram != null, _ => l.Expected.All(id => r.Gpus?.Any(g => g.Target.Id == id) == true) }) is false)) yield return "participant terminé sans bilan";
            if (l.Complete && l.Common < l.Required || !l.Complete && (r.Status == TestStatus.Ok || r.Credit > 0)) yield return "conclusion contredite par le temps commun";
        }
    }

    static IEnumerable<string> History(Scene s)
    {
        var from = s.At.AddDays(-60);
        foreach (var e in s.Raw) if (e.Time > s.At || e.Time < from) yield return $"événement {e.Provider} {e.Id} hors de la période lue";
        var runs = s.Results.OrderBy(r => r.Start).ToList();
        foreach (var r in runs)
        {
            if (r.Start < from || r.Start.AddSeconds(r.Seconds) > s.At) yield return $"{r.Title} : essai fini après la lecture";
            if (r.Credit > 0 && (r.Status != TestStatus.Ok || r.Credit > r.Planned || r.Seconds < r.Planned * 0.97)) yield return $"{r.Title} : durée acquise sans essai complet";
            if (r.Status == TestStatus.Ok && r.Errors.Count > 0 || r.Status == TestStatus.Errors && r.Errors.Count == 0) yield return $"{r.Title} : état et écarts contradictoires";
            if (r.Boot is { } b && b < r.Start.AddSeconds(r.Seconds)) yield return $"{r.Title} : redémarrage avant la fin de l'essai";
        }
        foreach (var (a, b) in runs.Zip(runs.Skip(1))) if (a.Start.AddSeconds(a.Seconds) > b.Start) yield return $"{a.Title} et {b.Title} se chevauchent";
    }

    static IEnumerable<string> Inventory(Scene s)
    {
        HashSet<string> known = ["cpu", "ram", "power", "platform", .. s.Sys.Disks.Select(d => d.Key), .. s.Sys.GpuCards?.Select(c => c.Key) ?? ["gpu"]];
        foreach (var r in s.Results)
        {
            if (r.Key == s.Gone)
            {
                if (known.Contains(r.Key) || r.Machine?.Disks.Any(p => p.Tag == GpuDevice.Digest("d", r.Key)) != true) yield return $"{r.Title} : pièce retirée toujours présente, ou jamais vue sur l'ancienne machine";
                continue;
            }
            if (!known.Contains(r.Key)) yield return $"{r.Title} : pièce essayée absente de l'inventaire ({r.Key})";
            if (r.Machine != null && Identity.Of(r, r.Key, s.Sys) != Fit.Same) yield return $"{r.Title} : résultat d'une autre machine";
        }
        foreach (var r in s.Results.Where(r => r.Key.StartsWith("disk:", StringComparison.Ordinal) && r.Disk == null)) yield return $"{r.Title} : essai de disque sans bilan";
        foreach (var v in s.Raw.SelectMany(e => e.Values))
        {
            if (Regex.Match(v, @"Harddisk(\d+)") is { Success: true } h && s.Sys.Disks.All(d => d.Number != int.Parse(h.Groups[1].Value))) yield return $"événement sur un disque absent : {v}";
            if (Regex.Match(v, @"RaidPort(\d+)") is { Success: true } p && s.Sys.Disks.All(d => d.ScsiPort != int.Parse(p.Groups[1].Value))) yield return $"événement sur un port absent : {v}";
            if (Regex.Match(v, @"^([A-Z]):$") is { Success: true } l && s.Sys.Disks.All(d => !d.Letters.Contains(l.Groups[1].Value))) yield return $"événement sur un volume absent : {v}";
            if (Regex.Match(v, @"VEN_\w+&DEV_\w+") is { Success: true } i && s.Sys.Devices.All(d => !d.Id.Contains(i.Value))) yield return $"événement sur un appareil absent : {v}";
        }
    }

    /// Ce que la page écrit doit être ce que la machine déclare.
    static IEnumerable<string> Page(Scene s, string html)
    {
        string text = WebUtility.HtmlDecode(html);
        if (!text.Contains(s.Sys.Ram, StringComparison.Ordinal)) yield return $"mémoire absente de la page : {s.Sys.Ram}";
        foreach (Match m in Regex.Matches(text, @"\d+ × \d+ Go")) if (!s.Sys.Ram.StartsWith(m.Value, StringComparison.Ordinal)) yield return $"autre mémoire écrite dans la page : {m.Value}";
        foreach (Match m in Regex.Matches(text, @"(\d+) cœurs, microcode")) if (int.Parse(m.Groups[1].Value) != s.Sys.Cores.Count || s.Sys.Cores.Count == 0) yield return $"« {m.Value} » dans la page";
    }

    public static void Run(Action<string, bool> check, Action<string> note)
    {
        void C(string name, bool ok) => check("Démonstrations : " + name, ok);
        void Rule(string name, Func<Scene, IEnumerable<string>> rule)
        {
            var found = Scenes().SelectMany(s => rule(s).Distinct().Select(p => $"page {s.Name} : {p}")).ToList();
            C(name, found.Count == 0);
            foreach (var f in found) note(f);
        }
        Rule("les barrettes déclarées font la mémoire installée pendant l'essai", Installed);
        Rule("mémoire disponible, marge et cible : les mêmes que celles calculées par le moteur", Room);
        Rule("mémoire réservée, écrite, comparée et vérifiée : d'accord avec les étapes du plan", RamCover);
        Rule("écart de mémoire : étape, emplacement, bits et cœurs possibles", RamFaults);
        Rule("nombre de cœurs annoncé, cœurs de l'inventaire et cœurs cités", Cpu);
        Rule("cartes essayées présentes, mémoire et phases possibles, carte intégrée en mémoire partagée", Cards);
        Rule("disques : liaisons, état déclaré, budget, écritures, relectures et latences possibles", Disks);
        Rule("charge combinée : durée, seuil, participants et bilans prévus par le plan", Loads);
        Rule("dates : événements et essais dans la période lue, sans chevauchement", History);
        Rule("pièces essayées présentes dans l'inventaire, sauf l'ancien disque montré exprès", Inventory);

        // Vraie fenêtre : même machine que la page, avec les cartes que l'application verrait.
        Rule("machine donnée à la vraie fenêtre : cœurs, cartes et liaisons d'accord, même après deux lectures", s =>
        {
            var host = new DemoHost(new(s.Name, "", s.Sys, s.Raw, s.Results, Period.Empty, s.At), "");
            host.ReadSystem();
            var sys = host.ReadSystem();
            sys.GpuCards = host.CardsAsync().Result.Cards;
            return Cpu(s).Concat(Cards(s)).Concat(sys.Devices.Count(d => d.Class == "Display") == sys.GpuCards.Count ? [] : [$"{sys.GpuCards.Count} cartes, {sys.Devices.Count(d => d.Class == "Display")} liaisons"]);
        });

        // Exports : mêmes capacités dans la fiche affichée par l'application et dans la page.
        Rule("pages exportées : mémoire et cœurs de la machine fictive, aucune autre valeur", s => s.Name switch
        {
            "14" => Page(s, DemoReports.Reception(At).Html()),
            _ => Page(s, Report.Html(s.Sys, Diagnosis.Build(s.Sys, EventHistory.Classify(s.Raw, s.Sys.Disks), s.Results, [], s.At, Period.Empty), s.Results)),
        });
        var sheet = DemoReports.Reception(At);
        string page = WebUtility.HtmlDecode(sheet.Html());
        var ram = sheet.Rows.First(l => l.Element.StartsWith("Mémoire", StringComparison.Ordinal));
        C("fiche de réception : 40 Gio réservés, 32 vérifiés à toutes les étapes, les mêmes dans la fenêtre et dans la page", ram.Work.Contains("40 Gio") && ram.Work.Contains("32 Gio") && page.Contains(ram.Work));

        // Contrôles des contrôles : l'erreur d'origine et ses voisines, réintroduites exprès, sont vues.
        bool Sees(Func<Scene, IEnumerable<string>> rule, string name, Action<Scene> spoil)
        {
            var s = Scenes().First(x => x.Name == name);
            bool before = rule(s).Any();
            spoil(s);
            return !before && rule(s).Any();
        }
        RamSummary Ram(Scene s) => s.Results.First(r => r.Id == "ram").Ram!;
        foreach (var name in new[] { "10", "14" })
            C($"erreur d'origine remise dans la page {name} (2 × 16 Go pour 64 Gio essayés) : vue", Sees(Installed, name, s => s.Sys.Ram = "2 × 16 Go fictifs"));
        C("50 Gio disponibles pour 40 Gio visés : vu", Sees(Room, "14", s => Ram(s).Memory.Available = 50 * Gio));
        C("toutes les étapes dites complètes pour une zone vérifiée en partie : vu", Sees(RamCover, "14", s => Ram(s).Slots = [.. Ram(s).Slots.Select(x => x with { Done = x.Planned })]));
        C("inventaire sans cœur : vu", Sees(Cpu, "1a", s => s.Sys.Cores = []));
        C("carte essayée absente de l'inventaire : vue", Sees(Cards, "14", s => s.Sys.GpuCards = [DemoHost.Card("u9999ffff", "Autre carte")]));
        C("relecture commencée avant la fin de l'écriture : vue", Sees(Disks, "5b", s => s.Results[0].Disk!.Written = 4 * Gio));
        C("participant terminé sans bilan : vu", Sees(Loads, "12", s => s.Results[0].Ram = null));
        C("essai daté après la lecture : vu", Sees(History, "10", s => s.Results[0].Start = At));
        C("disque essayé puis retiré de l'inventaire : vu", Sees(Inventory, "5", s => s.Sys.Disks.RemoveAt(0)));
    }
}
