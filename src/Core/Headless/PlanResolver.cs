// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using Saumon.Core.Reports;

namespace Saumon.Core.Headless;

/// Raison de ne pas lancer. Code stable, chemin dans le fichier de campagne, phrase.
public sealed record Refusal(string Code, string Path, string Text);

/// Tests demandés, traduits dans les définitions de l'application : mêmes profils, mêmes processus que la fenêtre. Aucune charge et aucune écriture ici.
public sealed class ResolvedPlan
{
    public List<(ConfigTest Asked, TestDef Test, string Target)> Tests { get; } = [];
    public List<DeclaredWrite> Writes { get; } = [];
    public List<Refusal> Refused { get; } = [];
    public CampaignPlan? Campaign { get; private set; }
    public int Planned => Tests.Sum(t => t.Test.Seconds);

    /// Repères à écrire dans un fichier de campagne. Ils changent si la pièce change.
    public static string DiskTarget(DiskInfo d) => "disk-" + Identity.Tag(d)[1..];
    public static string GpuTarget(GpuDevice c) => "gpu-" + c.Id;

    public static ResolvedPlan Of(CampaignConfig config, SystemInfo sys, IReadOnlyList<TestResult> history, Func<string, DateTime?> since, RunnerHost host)
    {
        var p = new ResolvedPlan();
        void No(string code, string path, string text) => p.Refused.Add(new(code, path, text));
        foreach (var t in config.Tests)
        {
            void Add(TestDef d, string target = "") => p.Tests.Add((t, d, target));
            // Une carte : son repère exact, présent une seule fois et utilisable. Aucune autre ne la remplace.
            bool Card(string path, bool needed, out string? id)
            {
                id = null;
                var usable = (sys.GpuCards ?? []).Where(c => c.Available).ToList();
                if (t.Target == "all")
                {
                    if (needed && usable.Count == 0) { No("target-not-found", path, sys.GpuNote is { Length: > 0 } note ? $"aucune carte graphique utilisable : {note.TrimEnd('.')}" : "aucune carte graphique utilisable"); return false; }
                    return true;
                }
                var found = (sys.GpuCards ?? []).Where(c => GpuTarget(c) == t.Target).ToList();
                if (found.Count == 0) { No("target-not-found", path, "cette carte graphique n'est pas présente. --dry-run donne les repères des cartes présentes"); return false; }
                if (found.Count > 1) { No("target-ambiguous", path, "cette carte graphique ne peut pas être distinguée avec certitude"); return false; }
                if (!found[0].Available) { No("target-unavailable", path, $"cette carte graphique n'est pas utilisable : {found[0].Reason}"); return false; }
                id = found[0].Id;
                return true;
            }
            DiskInfo? Disk(string target, string path)
            {
                var found = sys.Disks.Where(d => DiskTarget(d) == target).ToList();
                if (found.Count == 1) return found[0];
                No(found.Count == 0 ? "target-not-found" : "target-ambiguous", path, found.Count == 0 ? "ce disque n'est pas présent. --dry-run donne les repères des disques présents" : "plusieurs disques portent ce repère");
                return null;
            }
            // Le disque et sa lettre doivent désigner le même support, sinon rien n'est lancé.
            DiskInfo? Writable()
            {
                var w = t.Write!;
                if (Disk(w.Target, t.Path + ".write.target") is not { } d) return null;
                if (!d.Letters.Contains(w.Volume[0]) || !d.TestPath.StartsWith(w.Volume, StringComparison.OrdinalIgnoreCase)) { No("target-mismatch", t.Path + ".write.volume", d.Letters.Contains(w.Volume[0]) ? $"les essais de ce disque se font sur {d.TestPath}, pas sur {w.Volume}" : $"{w.Volume} n'est pas un volume de ce disque"); return null; }
                if (!d.Testable) { No("target-unavailable", t.Path + ".write.target", $"ce disque ne peut pas recevoir de test : {d.Untestable}"); return null; }
                p.Writes.Add(new(d.Key, d.TestPath, w.MaxBytes, w.Folder));
                return d;
            }
            var depth = t.Profile switch { "quick" => Depth.Quick, "standard" => Depth.Standard, _ => Depth.Deep };
            string? card;
            switch (t.Kind)
            {
                case "cpu": Add(TestDef.Plan(sys, depth, cpuSeconds: t.Seconds).Single(x => x.Id == "cpu")); break;
                case "ram": Add(TestDef.Plan(sys, depth).Single(x => x.Id == "ram")); break;
                case "gpu":
                    if (Card(t.Path + ".target", true, out card)) foreach (var d in TestDef.Plan(sys, depth, gpuSeconds: t.Seconds, gpuCard: card).Where(x => x.Workers is [("gpu", _)])) Add(d, d.Key);
                    break;
                case "disk-state":
                    foreach (var d in t.Target == "all" ? sys.Disks : Disk(t.Target, t.Path + ".target") is { } one ? [one] : []) Add(TestDef.Plan(sys, depth).Single(x => x.Id == d.Key), d.Key);
                    if (t.Target == "all" && sys.Disks.Count == 0) No("target-not-found", t.Path + ".target", "aucun disque lu");
                    break;
                case "disk-write":
                    if (Writable() is { } to) Add(TestDef.Plan(sys, depth, diskLevels: new Dictionary<string, DiskLevel> { [to.Key] = DiskLevel.File }, diskSeconds: t.Seconds).Single(x => x.Id == to.Key) with { Folder = t.Write!.Folder }, to.Key);
                    break;
                case "board-inventory": Add(TestDef.Plan(sys, depth).Single(x => x.Id == "board"), "platform"); break;
                case "board":
                    if (!Card(t.Path + ".gpuTarget", false, out card)) break;
                    var disk = t.Write == null ? null : Writable();
                    if (t.Write != null && disk == null) break;
                    if (disk is { Media: "HDD" }) { No("target-unavailable", t.Path + ".write.target", "ce parcours n'utilise pas de disque à plateaux"); break; }
                    Add(TestDef.Plan(sys, depth, gpuCard: card, boardSeconds: t.Seconds, boardDiskKey: disk?.Key ?? TestDef.NoBoardDisk).Single(x => x.Id == "board") with { Folder = t.Write?.Folder ?? "" }, "platform");
                    break;
                case "combined-load":
                    if (Card(t.Path + ".gpuTarget", false, out card)) Add(TestDef.Plan(sys, depth, gpuCard: card).Single(x => x.Id == "power"), "power");
                    break;
            }
        }
        // Le schéma ne propose que des durées de l'application : un écart ici est un défaut du programme, pas une demande à arrondir.
        foreach (var (asked, test, _) in p.Tests) if (asked.Kind is not ("disk-state" or "board-inventory") && test.Seconds != asked.Seconds) No("plan-mismatch", asked.Path + ".profile", $"durée inattendue pour « {test.Title} » : {test.Seconds} s au lieu de {asked.Seconds} s");
        if (config.TimeoutSeconds is { } limit && limit < p.Planned) No("timeout-too-short", "$.execution.timeoutSeconds", $"{limit} s ne suffisent pas : le plan résolu dure {p.Planned} s");
        // Dernier contrôle sur le plan lui-même, quel que soit le chemin qui l'a construit.
        if (!config.DiskWrites && p.Tests.Any(t => WriteApproval.IsSsd(t.Test) || t.Test.BoardDisk != null && WriteApproval.IsActiveBoard(t.Test))) No("disk-writes-forbidden", "$.safety.allowDiskTestWrites", "le plan résolu écrirait sur un disque");
        if (!config.CombinedLoad && p.Tests.Any(t => t.Test.Key == "power" || t.Test.Workers.Length > 1 || WriteApproval.IsActiveBoard(t.Test))) No("combined-load-forbidden", "$.safety.allowCombinedLoad", "le plan résolu chargerait plusieurs composants à la fois");
        if (p.Refused.Count > 0) return p;
        var (campaign, refused) = WriteApproval.Declare([.. p.Tests.Select(t => t.Test)], sys.Disks, history, since, host, p.Writes);
        foreach (var (key, why) in refused) No("write-refused", (p.Tests.First(t => t.Test.Key == key || t.Test.BoardDisk == key).Asked.Path) + ".write", why);
        p.Campaign = campaign;
        return p;
    }

    public int Timeout(CampaignConfig c) => c.TimeoutSeconds ?? CampaignConfig.DefaultTimeout(Planned);
}
