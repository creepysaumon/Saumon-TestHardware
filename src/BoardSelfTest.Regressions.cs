// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using Saumon.Core;
using Saumon.Workers;

namespace Saumon;

/// Défauts constatés sur la base b70be64, écrits avant leur correction.
static partial class BoardSelfTest
{
    static TestResult Conclude(BoardSummary b, params HwEvent[] windows)
    {
        var res = new TestResult { Id = "board", Key = "platform", Title = "Carte mère", Start = DateTime.Now.AddMinutes(-3), Board = b };
        var h = new EventHistory();
        h.Events.AddRange(windows);
        TestRunner.BoardConclude(res, [], "disk:SA", h, DateTime.Now);
        return res;
    }

    static void Regressions(Action<string, bool> C)
    {
        var at = DateTime.Now.AddMinutes(-1);
        var seen = Conclude(Run(120).Sum, new HwEvent(at, "disk:SA", 3, "Le contrôleur de stockage a été réinitialisé"));
        C("régression : incident signalé par Windows pendant le parcours, jamais « aucune anomalie observée »",
            seen.Status != TestStatus.Ok && seen.Board!.Verdict != BoardSummary.Best && seen.Board.Verdict.Contains("Cause non localisée"));
        var corrected = Conclude(Run(120).Sum, new HwEvent(at, "platform", 1, "Erreur PCI Express corrigée"));
        C("régression : erreur PCI Express corrigée pendant le parcours, montrée et non passée sous silence",
            corrected.Board!.Verdict != BoardSummary.Best && corrected.Notes.Any(n => n.Contains("PCI Express corrigée")));

        // Le débit après la charge commune doit être comparé aux mêmes données relues seules au début.
        var sum = Run(480, k => k == "disk" ? new Script(Rate: 40, SlowWithGpu: 4) : new Script()).Sum;
        C("régression : contrôle final séparé des chemins sollicités, avec le débit du SSD après la charge",
            sum.Phases.Any(p => p.Key.StartsWith("final", StringComparison.Ordinal) && p.Paths.Contains("disk") && p.DiskRate > 0));
        C("régression : ralentissement réversible, retour au niveau initial dit clairement", sum.Hypotheses.Any(h => h.Contains("contention possible") && h.Contains("revenu")));
    }

    /// Rapport HTML et texte de « --report » : jamais de numéro de série brut, même dans les preuves repliées.
    static void Privacy(Action<string, bool> C)
    {
        List<DiskInfo> pair = [new(0, "SSD A", "", 1L << 40, "C", @"C:\", 0, 0, null, "SECRETSERIAL1") { Bus = 17, Media = "SSD" }, new(1, "SSD B", "", 1L << 40, "D", @"D:\", 0, 0, null, "SECRETSERIAL2") { Bus = 17, Media = "SSD" }];
        var t = DateTime.Now.AddHours(-2);
        List<TestResult> results = [.. new[] { "SECRETSERIAL1", "SECRETSERIAL3" }.Select((s, i) => new TestResult { Id = "disk:" + s, Key = "disk:" + s, Title = "Disque", Start = t.AddMinutes(20 + i * 20), Seconds = 60, Status = TestStatus.Errors,
            Disk = new DiskSummary { Mode = "full", Target = @"C:\", Path = "e1" }, Errors = [new("disk:" + s, "donnée fausse") { Kind = DiskFault.Data, Disk = new DiskFault { Kind = DiskFault.Data } }] })];
        RawEvent[] raw = [new(t, "stornvme", 129, 3, [@"\Device\RaidPort0"], [], 1), new(t.AddSeconds(20), "disk", 153, 3, [@"\Device\Harddisk1\DR1"], [], 2), new(t.AddSeconds(40), "Ntfs", 140, 3, ["C:"], [], 3)];
        var (d, html, text) = SelfTest.Compose(new SystemInfo { Disks = pair }, EventHistory.Classify(raw, pair), results, [], Saumon.Core.Period.Empty);
        C("rapport : aucun numéro de série brut, ni dans la page, ni dans le texte, ni dans les preuves", d.Incidents.Count > 0 && html.Contains("Voir les preuves") && !html.Contains("SECRETSERIAL") && !text.Contains("SECRETSERIAL"));
    }

    static void Orchestration(Action<string, bool> C)
    {
        // Préparation : à part, bornée, jamais comptée dans les phases.
        var slow = Run(120, k => k == "disk" ? new Script(Compile: 60) : new Script()).Sum;
        C("préparation de 60 s : dite à part, durée des phases inchangée", slow is { Complete: true, Preparation: "terminée" } && Math.Abs(slow.PreparationSeconds - 60) < 1 && slow.Actual < 135);
        var never = Run(120, k => k == "disk" ? new Script(Compile: 10_000) : new Script());
        C("préparation trop longue : arrêtée à 180 s, SSD non exercé avec sa raison, les autres chemins continuent", never.Sum is { Complete: false, Anomaly: false, Orphans: 0 } && never.Sum.PreparationSeconds is >= 180 and < 182
            && never.Sum.Phases.Single(p => p.Key == "ssd").State.Contains("non terminée en 180 s") && never.Sum.Phases.Single(p => p.Key == "gpu").State == "terminée" && never.Camp.Started.Count(w => w.Kind == "disk") == 1);
        var refused = Run(120, k => k == "disk" ? new Script(Compile: 10_000, ExitAt: 2, Refusal: "pas assez d'espace libre") : new Script()).Sum;
        C("fichier temporaire refusé : raison donnée, pas une anomalie", !refused.Anomaly && !refused.Complete && refused.Phases.Single(p => p.Key == "gpu+ssd").State.Contains("pas assez d'espace libre"));
        var bad = Run(120, k => k == "disk" ? new Script(Compile: 100, Errors: [(20, Err(new DiskFault { Kind = DiskFault.Data }))]) : new Script()).Sum;
        C("erreur grave pendant la préparation : aucune phase de charge lancée", bad.Halt.Contains("intégrité") && bad.Phases.All(p => p.State.StartsWith("non lancée", StringComparison.Ordinal)));
        var early = Run(120, stopAt: now => now >= 5, scripts: k => k == "disk" ? new Script(Compile: 60) : new Script());
        C("arrêt demandé pendant la préparation : rien d'autre n'est lancé", early.Sum is { Stopped: true, Orphans: 0 } && early.Camp.Started.Count == 1);
        // Processus du SSD perdu pendant qu'il se reposait.
        var gone = Run(120, k => k == "disk" ? new Script(ExitAt: 20) : new Script()).Sum;
        C("processus du SSD arrêté au repos : contrôles de stockage non exécutés, jamais recréés", !gone.Complete && gone.Phases.Single(p => p.Key == "ssd").State.StartsWith("contrôle de stockage non exécuté", StringComparison.Ordinal)
            && gone.Phases.Single(p => p.Key == "cpu").State == "terminée" && gone.Phases[^1].Detail.Contains("sans le SSD"));

        // Travail et heures par phase et par chemin.
        var sum = Run(480).Sum;
        var final = sum.Phases[^1];
        C("travail daté : chaque chemin de chaque phase a son début et ce qu'il a fait", sum.StartAt != null && sum.Phases.Where(p => p.Paths.Length > 0).All(p => p.Work.Count == p.Paths.Length && p.Work.All(w => w.Seconds > 0 && w.From >= p.From && w.Done != ""))
            && sum.Phases.Zip(sum.Phases.Skip(1)).All(x => x.Second.From >= x.First.From + x.First.Actual - 0.01));
        C("contrôle final : un seul chemin à la fois, dans l'ordre", final.Work.Select(w => w.Path).SequenceEqual(["SSD", "processeur", "carte graphique"]) && final.Work.Zip(final.Work.Skip(1)).All(x => x.First.From + x.First.Seconds <= x.Second.From + 0.01));
        C("échanges avec la carte graphique mesurés seuls, ensemble et à la fin", new[] { "gpu", "gpu+ssd", "final" }.All(k => sum.Phases.Single(p => p.Key == k).GpuRate > 0));
        var warm = Run(120, k => k == "gpu" ? new Script(Compile: 8) : new Script()).Sum;
        C("carte lente à démarrer : le contrôle final attend son premier vrai travail, sans dépasser 10 s", warm.Phases[^1] is { State: "terminée", Actual: > 10 and <= 20.5 });
        var frozen = Run(120, k => k == "gpu" ? new Script(FreezeAt: 8) : new Script()).Sum;
        C("chemin en défaut : absent du contrôle final, les autres y sont repris", frozen.Phases[^1] is { State: "terminée avec réserve" } last && last.Paths.SequenceEqual(["disk", "cpu"]) && last.Detail.Contains("carte graphique, en défaut"));
        C("la charge de la carte passe par de vrais transferts", BoardPlan.Workers("gpu", "0", "u0123456789").Single().Args.Contains("mode=link"));

        // Nouveau bilan enregistré puis relu ; ancien bilan (0.1.4 sans les champs ajoutés) toujours lisible.
        sum.Links.Add(new("Carte X", "a", "b", "c", "d", false));
        var back = Store.Decode(Store.Encode([new TestResult { Id = "board", Key = "platform", Board = sum }]))[0].Board!;
        var older = Store.Decode("""[{"Id":"board","Key":"platform","Status":0,"Board":{"Profile":"8 min","Planned":480,"Complete":true,"Verdict":"x","Phases":[{"Key":"final","Name":"Repos final et contrôle","Planned":30,"State":"terminée"}]}}]""")[0].Board!;
        C("bilan enregistré puis relu à l'identique ; bilan d'une version précédente toujours lisible", BoardText.Lines(back).SequenceEqual(BoardText.Lines(sum)) && BoardText.Lines(older).Any(l => l.Contains("Repos final")));

        // Bilan final du SSD.
        DiskSummary Ds() => new() { Target = @"T:\", Planned = 1 << 30, Budget = 1 << 30, Submitted = 1 << 30, Written = 1 << 30, Verified = 1 << 30, ReadTotal = 2L << 30, Passes = 2 };
        BoardSummary Checked(DiskSummary? d) { var b = Run(120).Sum; TestRunner.BoardDiskCheck(b, d, @"T:\"); return b; }
        var half = Ds(); half.Verified = 1 << 29; half.Passes = 0;
        C("bilan du SSD : complet accepté ; absent, d'un autre volume ou relu à moitié, couverture partielle", Checked(Ds()) is { Complete: true, Verdict: BoardSummary.Best }
            && new[] { null, new DiskSummary { Target = @"U:\" }, half }.All(d => Checked(d) is { Complete: false, Verdict: BoardSummary.Partial }));
    }

    static void Evidence(Action<string, bool> C, List<DiskInfo> disks)
    {
        // Liaisons sous charge et disparitions, sur un arbre fictif.
        List<DevNode> idle =
        [
            new(@"ACPI\PNP0A08\0", null, "System", "Racine"),
            new(@"PCI\VEN_8086&DEV_A70D\1", @"ACPI\PNP0A08\0", "System", "Port A", Speed: 1, Width: 16, MaxSpeed: 5, MaxWidth: 16),
            new(@"PCI\VEN_10DE&DEV_2684\2", @"PCI\VEN_8086&DEV_A70D\1", "Display", "Carte X", Speed: 1, Width: 16, MaxSpeed: 4, MaxWidth: 16),
            new(@"USB\VID_1111&PID_2222\3", @"ACPI\PNP0A08\0", "USB", "Clé audio"),
            new(@"PCI\VEN_8086&DEV_15F3\4", @"ACPI\PNP0A08\0", "Net", "Réseau Y"),
        ];
        List<DevNode> With(int speed, int width, bool usb = true, int problem = 0) => [.. idle.Where(n => usb || n.Class != "USB").Select(n => n.Class == "Display" ? n with { Speed = speed, Width = width } : n.Class == "Net" ? n with { Problem = problem } : n)];
        BoardWatch W(params (List<DevNode> Nodes, bool Load)[] seen) { var w = new BoardWatch(idle); foreach (var (n, l) in seen) w.See(n, l); return w; }
        var up = W((With(4, 16), true)).Links().Single();
        C("liaison : basse au repos, pleine sous charge, capacité des deux extrémités montrée", up is { Reduced: false, Before: "PCIe Gen1 x16", Load: "PCIe Gen4 x16", DeviceMax: "PCIe Gen4 x16", PortMax: "PCIe Gen5 x16" });
        C("liaison : encore réduite sous charge, à vérifier sans parler de panne prouvée", W((With(4, 8), true)).Links().Single() is { Reduced: true } low && low.Text.Contains("pas une panne prouvée"));
        C("liaison : jamais relevée sous charge, aucune conclusion", W((With(1, 16), false)).Links().Single() is { Reduced: false, Load: "non relevée" });
        C("périphérique USB disparu puis revenu, réseau passé en erreur : signalés", W((With(4, 16, usb: false), true), (With(4, 16, problem: 43), false)).Lost() is { Count: 2 } lost && lost[0].Contains("puis est revenu") && lost[1].Contains("code 43"));
        C("arbre des périphériques illisible : aucune disparition inventée", W(([], true)).Lost().Count == 0);
        C("périphérique déjà en erreur avant la charge : dans l'inventaire ; désactivé volontairement : non", Saumon.Core.Topology.Describe(With(4, 16, problem: 10), []).Any(l => l.Contains("Réseau Y") && l.Contains("code 10")) && !Saumon.Core.Topology.Describe(With(4, 16, problem: 22), []).Any(l => l.Contains("code 22")));
        C("carte mère et BIOS dans l'inventaire, sans juger leur âge", SystemInfo.BoardLine("Marque Modèle, révision 1.02", "F5") is var line && line.Contains("révision 1.02") && line.Contains("BIOS F5") && line.Contains("pas un défaut"));
        var away = Run(120).Sum;
        away.Lost.Add("Clé audio (périphérique USB) a disparu pendant le parcours");
        C("périphérique disparu pendant le parcours : plus de meilleur constat", Conclude(away) is { Status: TestStatus.Skipped } r0 && r0.Board!.Verdict.StartsWith("Signes à surveiller", StringComparison.Ordinal));

        // WHEA 17 répétée sous charge.
        const string pcie = "Erreur PCI Express corrigée (WHEA 17) : liaison";
        Diagnosis Whea(int n, bool load)
        {
            var b = Run(480).Sum;
            var t0 = DateTime.Now.AddMinutes(-20);
            b.StartAt = t0;
            double gpu = b.Phases.Single(p => p.Key == "gpu").From + 5;
            var events = Enumerable.Range(0, n).Select(i => new HwEvent(load ? t0.AddSeconds(gpu + i * 10) : t0.AddHours(-3).AddMinutes(i * 20), "platform", 1, pcie, 70 + i) { Provider = "Microsoft-Windows-WHEA-Logger", Code = 17 }).ToList();
            var h = new EventHistory(); h.Events.AddRange(events);
            var res = new TestResult { Id = "board", Key = "platform", Title = "Carte mère", Start = t0, Seconds = 480, Board = b };
            TestRunner.BoardConclude(res, [], null, h, t0.AddSeconds(480));
            return Diagnosis.Build(new SystemInfo { Disks = disks }, h, [res], null, DateTime.Now);
        }
        ComponentReport Pl(Diagnosis d) => d.Components.Single(c => c.Key == "platform");
        C("WHEA 17 répétée sous charge : piste renforcée, aucun composant désigné", Pl(Whea(3, true)) is { Verdict: Verdict.Suspect } p3 && p3.Evidence.Any(e => e.Text.Contains("3 fois pendant des tests") && e.Text.Contains("sans désigner")) && Whea(3, true).Components.Where(c => c.Key != "platform").All(c => c.Verdict == Verdict.Untested));
        C("WHEA 17 isolée sous charge, ou répétée au repos : seulement à surveiller", Pl(Whea(1, true)).Verdict == Verdict.Watch && Pl(Whea(3, false)).Verdict == Verdict.Watch);

        // Historique croisé des unités et des emplacements.
        List<DiskInfo> two = [disks[0], disks[0] with { Number = 1, Letters = "D", TestPath = @"D:\", Serial = "SB" }];
        var day = DateTime.Now.AddDays(-3);
        int k = 0;
        TestResult D(string key, string path, bool ok) => new() { Id = key, Key = key, Title = "Disque", Start = day.AddHours(k++), Seconds = 180, Credit = ok ? 180 : 0, Status = ok ? TestStatus.Ok : TestStatus.Errors,
            Disk = new DiskSummary { Mode = "full", Path = path }, Errors = ok ? [] : [new(key, "donnée fausse") { Kind = DiskFault.Data, Disk = new DiskFault { Kind = DiskFault.Data } }] };
        Diagnosis X(params TestResult[] r) => Diagnosis.Build(new SystemInfo { Disks = two }, new(), [.. r], null, DateTime.Now);
        C("même disque en erreur à deux emplacements : piste du disque renforcée", X(D("disk:SA", "e1", false), D("disk:SA", "e2", false)).Components.Single(c => c.Key == "disk:SA").Evidence.Any(e => e.Text.Contains("2 emplacements différents")));
        C("deux disques en erreur au même emplacement, l'un réussit ailleurs : piste de l'emplacement renforcée, sans preuve",
            X(D("disk:SA", "e1", false), D("disk:SB", "e1", false), D("disk:SA", "e2", true)).Components.Single(c => c.Key == "platform").Evidence.Any(e => e.Text.Contains("réussit ailleurs") && e.Text.Contains("sans la prouver") && e.Weight == 2));
        C("une seule erreur, ou emplacement inconnu : aucun rapprochement", X(D("disk:SA", "e1", false), D("disk:SB", "e2", false)).Components.All(c => c.Key != "platform") && X(D("disk:SA", "", false), D("disk:SB", "", false)).Components.All(c => c.Key != "platform"));
        C("emplacement du disque : repère haché, jamais le chemin brut ; pont USB, inconnu", Saumon.Core.Topology.PathTag([new(@"SCSI\DISK\A", @"PCI\X", "DiskDrive", "A"), new(@"PCI\X", null, "SCSIAdapter", "C", "PCIROOT(0)#PCI(0600)")], two[0] with { Pnp = @"SCSI\DISK\A" }) is { Length: > 4 } tag && !tag.Contains("PCI")
            && Saumon.Core.Topology.PathTag([new(@"SCSI\DISK\A", null, "DiskDrive", "A", "PCIROOT(0)")], two[0] with { Pnp = @"SCSI\DISK\A", Bus = 7 }) == "");

        // Risque pour les données, dit pour chaque incident.
        var t = DateTime.Now.AddHours(-1);
        string Risk(params RawEvent[] e) => string.Join("|", Diagnosis.Build(new SystemInfo { Disks = disks }, EventHistory.Classify(e, disks), [], null, DateTime.Now).Incidents.Select(IncidentText.Risk));
        C("risque pour les données : possible après un contrôleur réinitialisé, élevé après une écriture perdue, aucun signe pour le pilote graphique",
            Risk(new RawEvent(t, "stornvme", 129, 3, [@"\Device\RaidPort0"], [], 1)).StartsWith("Possible", StringComparison.Ordinal) && Risk(new RawEvent(t, "Ntfs", 140, 3, ["C:"], [], 2)).StartsWith("Élevé", StringComparison.Ordinal)
            && Risk(new RawEvent(t, "Display", 4101, 3, [], [], 3)).StartsWith("Aucun signe", StringComparison.Ordinal));
        C("risque pour les données : élevé après une donnée relue fausse", X(D("disk:SA", "e1", false)).Incidents.Select(IncidentText.Risk).Single().StartsWith("Élevé", StringComparison.Ordinal));

        // Reprise après un arrêt : dernière étape et étapes vraiment finies, sans rien relancer.
        var run = new RunningTest { Id = "board", Key = "platform", Title = "Carte mère", Step = "Relectures du SSD", Start = t, Updated = t.AddMinutes(4), Done = ["Repos initial (terminée)", "Processeur et mémoire (terminée)"] };
        C("arrêt pendant le parcours : dernière étape et étapes finies gardées, aucune écriture reprise", Store.Recover(run, t.AddMinutes(-60)) is { LastStep: "Relectures du SSD", Credit: 0 } cut && cut.Notes.Single() is var note && note.Contains("Processeur et mémoire (terminée)") && note.Contains("aucune écriture n'est relancée"));
        C("ancien fichier en-cours.json sans étapes finies : relu", System.Text.Json.JsonSerializer.Deserialize<RunningTest>("""{"Id":"cpu","Step":"x"}""") is { Done.Count: 0 });
    }
}
