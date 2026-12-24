// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using Saumon.Core;

namespace Saumon;

/// Recette du regroupement des incidents : données synthétiques, horloge fixe, aucun accès au journal réel.
public static class IncidentSelfTest
{
    static readonly DateTime T0 = new(2026, 11, 3, 14, 0, 0, DateTimeKind.Local);

    public static void Run(Action<string, bool> check)
    {
        void Check(string name, bool ok) => check("Incidents : " + name, ok);
        List<DiskInfo> disks = [new(0, "A", "", 0, "C", @"C:\", 2, 0, null, "SA"), new(1, "B", "", 0, "D", @"D:\", 3, 0, null, "SB")];
        List<DiskInfo> shared = [new(0, "A", "", 0, "C", @"C:\", 3, 0, null, "SA"), new(1, "B", "", 0, "D", @"D:\", 3, 0, null, "SB")];
        long rec = 1000;
        RawEvent Ev(DateTime t, string p, int id, int level, params string[] v) => new(t, p, id, level, v, [], ++rec);
        RawEvent Kp(DateTime t, string code = "0") => new(t, "Microsoft-Windows-Kernel-Power", 41, 1, [], new() { ["BugcheckCode"] = code, ["PowerButtonTimestamp"] = "0", ["SleepInProgress"] = "0" }, ++rec);
        RawEvent Bsod(DateTime t, string code, string a1 = "0x0000000000000000", string a2 = "0x0000000000000000") =>
            Ev(t, "Microsoft-Windows-WER-SystemErrorReporting", 1001, 2, $"{code} ({a1}, {a2}, 0x0000000000000000, 0x0000000000000000)");
        Diagnosis D(IEnumerable<RawEvent> e, List<TestResult>? r = null, List<DiskInfo>? d = null) =>
            Diagnosis.Build(new SystemInfo { Disks = d ?? disks }, EventHistory.Classify(e, d ?? disks), r ?? [], null, T0.AddHours(1));
        Verdict V(Diagnosis d, string key) => d.Components.FirstOrDefault(c => c.Key == key)?.Verdict ?? Verdict.Untested;

        // Écran bleu 0x124 : le paramètre 1 désigne la source. 0x4 : PCI Express ; sinon matériel non localisé. Jamais le processeur d'office.
        var pcie = D([Bsod(T0, "0x00000124", "0x0000000000000004")]);
        Check("0x124 source PCI Express : processeur épargné", V(pcie, "cpu") == Verdict.Untested);
        var mce = D([Bsod(T0, "0x00000124", "0x0000000000000000")]);
        Check("0x124 machine check : processeur pas désigné d'office", V(mce, "cpu") == Verdict.Untested);
        Check("Kernel-Power 41 isolé : alimentation pas suspecte", V(D([Kp(T0)]), "power") < Verdict.Suspect);
        Check("WHEA 17 : alimentation pas mise en cause", V(D([Ev(T0, "Microsoft-Windows-WHEA-Logger", 17, 3)]), "power") == Verdict.Untested);
        var port = D([Ev(T0, "stornvme", 129, 3, @"\Device\RaidPort3")], null, shared);
        Check("Port de stockage partagé : le premier disque n'est pas accusé", V(port, "disk:SA") == Verdict.Untested && V(port, "disk:SB") == Verdict.Untested);

        // Un disque figé plus de 3 s n'est ni une donnée fausse, ni une erreur d'entrée-sortie.
        var stall = new TestResult { Id = "disk:SA", Key = "disk:SA", Title = "Disque", Status = TestStatus.Errors, Start = T0, Seconds = 180, Errors = [new("disk:SA", @"C:\ : le disque s'est figé 4.2 s pendant l'écriture")] };
        Check("Disque figé : ralentissement, pas une corruption", V(D([], [stall]), "disk:SA") is not Verdict.Faulty);

        // RAM : 5 erreurs consécutives lues par le même cœur, au même endroit, ne suffisent pas à accuser le processeur.
        var ram = new TestResult
        {
            Id = "ram", Key = "ram", Title = "Mémoire vive", Status = TestStatus.Errors, Start = T0, Seconds = 720,
            Errors = [.. Enumerable.Range(0, 5).Select(i => new TestError("ram", $"Motif aléatoire, position 1.250 Go : bits 0000000000000200, valeur enregistrée fausse (lue par cœur P3)", 3))],
        };
        Check("RAM, un seul lecteur sans diversité : processeur pas accusé", D([], [ram]).Components.First(c => c.Key == "cpu").Evidence.Count == 0);

        // Charge combinée et arrêt brutal : instabilité sous charge combinée, le nom du test n'est pas une cause.
        var combined = new TestResult { Id = "power", Key = "power", Title = "Alimentation et carte mère", Status = TestStatus.PcCrash, Start = T0, Seconds = 300, LastStep = "Charge combinée", Credit = 0 };
        Check("Charge combinée interrompue : alimentation pas suspecte d'office", V(D([], [combined]), "power") < Verdict.Suspect);

        // Entrées en double et permutées : même verdict, même nombre de signes.
        RawEvent[] mix = [Ev(T0, "Microsoft-Windows-WHEA-Logger", 47, 3), Bsod(T0.AddMinutes(5), "0x0000003b"), Ev(T0.AddMinutes(9), "disk", 153, 3, @"\Device\Harddisk1\DR1")];
        string Sig(Diagnosis d) => string.Join("|", d.Components.OrderBy(c => c.Key).Select(c => $"{c.Key}:{c.Verdict}:{string.Join(";", c.Evidence.Select(e => e.Text).Order())}"));
        Check("Doublons et ordre : verdict identique", Sig(D(mix)) == Sig(D([.. mix.Reverse(), .. mix])));

        // Rapport d'écran bleu (1001) et module (1019) : rattachés quel que soit l'ordre d'arrivée.
        RawEvent mod = Ev(T0.AddSeconds(2), "Microsoft-Windows-WER-SystemErrorReporting", 1019, 2, "ntoskrnl.exe");
        var b1 = Bsod(T0.AddSeconds(2), "0x0000003b");
        Check("Module de l'écran bleu, 1001 puis 1019", EventHistory.Classify([b1, mod], disks).BugChecks.Single().Module == "ntoskrnl.exe");
        Check("Module de l'écran bleu, 1019 puis 1001", EventHistory.Classify([mod, b1], disks).BugChecks.Single().Module == "ntoskrnl.exe");

        // Copie d'un événement gardée avec un test, puis relue dans le journal : comptée une fois.
        var whea = Ev(T0.AddMinutes(1), "Microsoft-Windows-WHEA-Logger", 19, 3);
        var h = EventHistory.Classify([whea], disks);
        var withCopy = new TestResult { Id = "cpu", Key = "cpu", Title = "Processeur", Status = TestStatus.Ok, Start = T0, Seconds = 120, Credit = 0, Windows = [.. h.Events] };
        var once = Diagnosis.Build(new SystemInfo { Disks = disks }, h, [withCopy], null, T0.AddHours(1)).Components.First(c => c.Key == "cpu");
        Check("Copie d'un événement dans un résultat : comptée une fois", once.Evidence.Count == 1 && once.Evidence[0].Text.Contains("1 fois"));

        // Deux cartes : une preuve sur la carte 1 ne touche pas la carte 2.
        var sys2 = new SystemInfo { Disks = disks, GpuCards = [new() { Id = "aaaaa1", Name = "Carte A", Available = true }, new() { Id = "bbbbb2", Name = "Carte B", Available = true }] };
        string k1 = sys2.GpuCards[0].Key, k2 = sys2.GpuCards[1].Key;
        var proof = new TestResult { Id = k1, Key = k1, Title = "Carte A", Status = TestStatus.Errors, Start = T0, Seconds = 60, Errors = [new(k1, "écart") { Gpu = new GpuFault() }] };
        var two = Diagnosis.Build(sys2, new(), [proof], null, T0.AddHours(1));
        Check("Deux cartes : seule la bonne carte est mise en cause", V(two, k1) == Verdict.Faulty && V(two, k2) == Verdict.Untested);

        // Erreur du processeur et alerte critique NVMe indépendante : deux alertes, pas une.
        var cpuErr = new TestResult { Id = "cpu", Key = "cpu", Title = "Processeur", Status = TestStatus.Errors, Start = T0, Seconds = 720, Errors = [new("cpu", "écart", 2)] };
        List<DiskInfo> crit = [disks[0] with { Nvme = new Native.NvmeHealth(4, 40, 100, 10, 3, 1, 0, 100) }, disks[1]];
        var dual = D([], [cpuErr], crit);
        Check("Erreur processeur et alerte NVMe : deux alertes", V(dual, "cpu") == Verdict.Faulty && V(dual, "disk:SA") >= Verdict.Suspect && dual.Headline.StartsWith("Erreurs constatées", StringComparison.Ordinal));
        Grouping(Check, disks, shared);
    }

    static void Grouping(Action<string, bool> Check, List<DiskInfo> disks, List<DiskInfo> shared)
    {
        long rec = 9000;
        RawEvent Ev(DateTime t, string p, int id, int level, params string[] v) => new(t, p, id, level, v, [], ++rec);
        RawEvent EvN(DateTime t, string p, int id, Dictionary<string, string> named) => new(t, p, id, 2, [.. named.Values], named, ++rec);
        RawEvent Kp(DateTime t, string code = "0") => new(t, "Microsoft-Windows-Kernel-Power", 41, 1, [], new() { ["BugcheckCode"] = code, ["PowerButtonTimestamp"] = "0", ["SleepInProgress"] = "0" }, ++rec);
        RawEvent Bsod(DateTime t, string code, string a1 = "0x0000000000000000") =>
            Ev(t, "Microsoft-Windows-WER-SystemErrorReporting", 1001, 2, $"{code} ({a1}, 0x0000000000000000, 0x0000000000000000, 0x0000000000000000)");
        Diagnosis D(IEnumerable<RawEvent> e, List<TestResult>? r = null, List<DiskInfo>? d = null, SystemInfo? sys = null, bool readable = true)
        {
            var h = EventHistory.Classify(e, d ?? disks);
            h.Readable = readable;
            return Diagnosis.Build(sys ?? new SystemInfo { Disks = d ?? disks }, h, r ?? [], null, T0.AddHours(6));
        }
        Verdict V(Diagnosis d, string key) => d.Components.FirstOrDefault(c => c.Key == key)?.Verdict ?? Verdict.Untested;
        string Sig(Diagnosis d) => string.Join(" | ", d.Incidents.Select(i => string.Join(";", i.Members.Select(m => $"{m.Source}/{m.Kind}/{m.Text}")))) + " # " + d.Headline;

        // Arrêt pendant un test, redémarrage noté par Windows et écran bleu du même redémarrage : un seul incident.
        TestResult Crash(DateTime start, string id = "gpu") => new() { Id = id, Key = id, Title = id == "power" ? "Alimentation et carte mère" : "Carte graphique", Status = TestStatus.PcCrash, Start = start, Seconds = 300, LastStep = "Calcul vérifié soutenu", Credit = 0, Boot = start.AddMinutes(10) };
        var t1 = T0;
        RawEvent[] reboot1 = [Kp(t1.AddMinutes(10), "59"), Bsod(t1.AddMinutes(11), "0x0000003b")];
        var one = D(reboot1, [Crash(t1)]);
        Check("écran bleu, redémarrage et reprise après coupure du même redémarrage : un incident", one.Incidents.Count == 1 && one.Incidents[0].Members.Count == 3
            && one.Incidents[0].Why.Any(w => w.Contains("même redémarrage")));
        Check("… titre : un incident sous charge, cause à isoler, pas plusieurs pannes", one.Headline.StartsWith("1 incident sous charge · cause à isoler", StringComparison.Ordinal));
        Check("… conseils : une seule série, celle de l'incident", one.Components.Where(c => c.Advice.Count > 0).All(c => c.Advice.Count <= 2));
        var t2 = T0.AddHours(3);
        var two = D([.. reboot1, Kp(t2.AddMinutes(10), "59"), Bsod(t2.AddMinutes(11), "0x0000003b")], [Crash(t1), Crash(t2)]);
        Check("deux redémarrages : deux incidents", two.Incidents.Count == 2 && two.Incidents.All(i => i.Members.Count == 3) && two.IndependentSessions == 2);
        var legacy = Crash(t1); legacy.Boot = null;
        var unsure = D(reboot1, [legacy]);
        Check("reprise d'une version précédente, démarrage inconnu : lien seulement possible, signalé", unsure.Incidents.Count >= 2 && unsure.Incidents.Any(i => i.Possible.Any(p => p.Contains("démarrage suivant l'arrêt inconnu"))));

        // Entrées en double et permutées : mêmes incidents, même titre.
        RawEvent[] mixed = [.. reboot1, Ev(t1.AddMinutes(1), "Display", 4101, 3), Ev(t1.AddHours(1), "disk", 153, 3, @"\Device\Harddisk1\DR1")];
        Check("doublons et ordre : incidents identiques", Sig(D(mixed, [Crash(t1)])) == Sig(D([.. mixed.Reverse(), .. mixed], [Crash(t1), Crash(t1)])));

        // Module de l'écran bleu (1019) rattaché dans les deux ordres, et repris dans l'incident.
        RawEvent mod = Ev(t1.AddMinutes(11), "Microsoft-Windows-WER-SystemErrorReporting", 1019, 2, "nvlddmkm.sys");
        bool Module(Diagnosis d) => d.Incidents.SelectMany(i => i.Members).Any(m => m.Text.Contains("nvlddmkm.sys"));
        Check("module 1019 rattaché dans l'incident, quel que soit l'ordre", Module(D([.. reboot1, mod], [Crash(t1)])) && Module(D([mod, .. reboot1], [Crash(t1)])));

        // A–B–C : B proche de A, C proche de B mais pas de A. C n'est pas chaîné avec A.
        var abc = D([Ev(t1, "Display", 4101, 3), Ev(t1.AddSeconds(50), "Display", 4101, 3), Ev(t1.AddSeconds(100), "Display", 4101, 3)]);
        Check("A–B–C : pas de regroupement transitif, lien possible signalé", abc.Incidents.Count == 2 && abc.Incidents[0].Members.Count == 2 && abc.Incidents[1].Possible.Count > 0);

        // Réinitialisation du pilote graphique puis test interrompu : un incident graphique, pas de panne de carte sans calcul faux.
        var tdr = new TestResult { Id = "gpu", Key = "gpu", Title = "Carte graphique", Status = TestStatus.Crashed, Start = t1, Seconds = 200, LastStep = "Calcul vérifié soutenu", Credit = 0, Windows = [new HwEvent(t1.AddSeconds(150), "gpu", 2, "Le pilote graphique a cessé de répondre puis a redémarré (4101)", 77) { Provider = "Display", Code = 4101 }] };
        var g = D([], [tdr]);
        Check("réinitialisation graphique puis test interrompu : un incident, carte pas en faute", g.Incidents.Count == 1 && g.Incidents[0].Members.Count == 2 && V(g, "gpu") < Verdict.Faulty
            && g.Incidents[0].Attribution == Correlation.Lead && !g.Incidents[0].HasProof);
        // Écart réel vu avant l'arrêt : il reste visible et prime.
        var div = new TestResult { Id = "gpu", Key = "gpu", Title = "Carte graphique", Status = TestStatus.Crashed, Start = t1, Seconds = 200, Credit = 0, Errors = [new("gpu", "écart") { Gpu = new GpuFault { Kind = "calcul", Count = 3 } }], Windows = tdr.Windows };
        var dv = D([], [div]);
        // Révisé en 0.2.4 : trois comparaisons fausses d'un même essai, jamais refait, ne sont pas « reproduites » (était : Reproduced).
        Check("écart réel puis arrêt : la preuve reste visible, sans être dite reproduite", V(dv, "gpu") == Verdict.Faulty && dv.Incidents[0].HasProof && dv.Incidents[0].Attribution != Correlation.Reproduced && dv.FalseComparisons >= 3);

        // Référence du processeur indécidable pendant un test graphique : non concluant, aucun crédit, processeur et mémoire en pistes.
        var sys2 = new SystemInfo { Disks = disks, GpuCards = [new() { Id = "aaaaa1", Name = "Carte A", Available = true }] };
        string k1 = sys2.GpuCards[0].Key;
        GpuSummary Sum(string end, long disagree = 0, bool complete = false, double credit = 0) => new() { Target = sys2.GpuCards[0], Mode = "full", End = end, CpuDisagreements = disagree, Complete = complete, Credit = credit };
        var bad = new TestResult { Id = k1, Key = k1, Title = "Carte A", Status = TestStatus.Skipped, Start = t1, Seconds = 300, Credit = 0, Gpus = [Sum(GpuSummary.BadReference)] };
        var br = D([], [bad], null, sys2);
        Check("référence du processeur indécidable : carte sans crédit ni faute, processeur et mémoire en pistes", V(br, k1) == Verdict.Untested && V(br, "cpu") == Verdict.Suspect && V(br, "ram") == Verdict.Watch
            && br.Components.First(c => c.Key == "cpu").Evidence.Any(e => e.Solidity == Correlation.Lead));
        var resolved = new TestResult { Id = k1, Key = k1, Title = "Carte A", Status = TestStatus.Ok, Start = t1, Seconds = 480, Credit = 480, Gpus = [Sum(GpuSummary.Done, 2, true, 480)] };
        var rs = D([], [resolved], null, sys2);
        Check("désaccord du processeur résolu par le moteur : carte créditée, processeur signalé", V(rs, k1) == Verdict.Clean && rs.Components.First(c => c.Key == "cpu").Evidence.Any(e => e.Text.Contains("deux résultats différents")));
        var before = new TestResult { Id = k1, Key = k1, Title = "Carte A", Status = TestStatus.Errors, Start = t1, Seconds = 300, Credit = 0, Gpus = [Sum(GpuSummary.BadReference)], Errors = [new(k1, "écart") { Gpu = new GpuFault { Kind = "calcul" } }] };
        Check("écart de la carte avant la panne de référence : la première preuve reste", V(D([], [before], null, sys2), k1) == Verdict.Faulty);

        // Carte intégrée : un écart de sa mémoire n'invente pas une panne de mémoire vidéo dédiée ; la mémoire vive reste une piste.
        var igpu = new GpuDevice { Id = "iiiii1", Name = "Graphique intégré", Available = true, Shared = true, Kind = "intégrée" };
        var sysI = new SystemInfo { Disks = disks, GpuCards = [igpu] };
        var shm = new TestResult { Id = igpu.Key, Key = igpu.Key, Title = "Graphique intégré", Status = TestStatus.Errors, Start = t1, Seconds = 60, Credit = 0,
            Gpus = [new GpuSummary { Target = igpu, End = GpuSummary.Done }], Errors = [new(igpu.Key, "écart") { Gpu = new GpuFault { Kind = "mémoire", Pattern = "adresse" } }] };
        var ig = D([], [shm], null, sysI);
        Check("carte intégrée : mémoire vive en piste, pas de mémoire vidéo dédiée inventée", V(ig, "ram") == Verdict.Watch
            && ig.Components.First(c => c.Key == igpu.Key).Evidence.First().Text.Contains("pas d'une mémoire vidéo dédiée"));

        // Charge combinée et arrêt brutal : instabilité sous charge combinée, cause à isoler.
        var comb = D([Kp(t1.AddMinutes(10))], [Crash(t1, "power")]);
        Check("charge combinée et arrêt brutal : un incident, cause à isoler", comb.Incidents.Count == 1 && comb.Incidents[0].Attribution == Correlation.Undetermined
            && IncidentText.Checks(comb.Incidents[0]).Any(c => c.Contains("avant de soupçonner l'alimentation")) && V(comb, "power") == Verdict.Watch);

        // WHEA 17 de deux périphériques : deux signes séparés, sans racine commune ni alimentation.
        var w17 = D([EvN(t1, "Microsoft-Windows-WHEA-Logger", 17, new() { ["PrimaryDeviceName"] = @"PCI\VEN_10DE&DEV_2684&SUBSYS_1" }), EvN(t1.AddSeconds(20), "Microsoft-Windows-WHEA-Logger", 17, new() { ["PrimaryDeviceName"] = @"PCI\VEN_144D&DEV_A80A&SUBSYS_2" })]);
        var plat = w17.Components.First(c => c.Key == "platform");
        Check("WHEA 17 de deux périphériques : deux signes distincts, alimentation hors de cause", plat.Evidence.Count == 2 && plat.Evidence.Any(e => e.Text.Contains("10DE:2684")) && V(w17, "power") == Verdict.Untested
            && !plat.Evidence.Any(e => e.Text.Contains("SUBSYS")));

        // Contrôleur partagé réinitialisé, erreur du disque 1 et NTFS sur D: : regroupés par identifiants concordants, le premier disque n'est pas accusé.
        var storage = D([Ev(t1, "stornvme", 129, 3, @"\Device\RaidPort3"), Ev(t1.AddSeconds(20), "disk", 153, 3, @"\Device\Harddisk1\DR1"), Ev(t1.AddSeconds(40), "Ntfs", 140, 3, "D:")], null, shared);
        Check("contrôleur partagé, disque et NTFS : un incident, premier disque épargné", storage.Incidents.Count == 1 && storage.Incidents[0].Members.Count == 3 && V(storage, "disk:SA") == Verdict.Untested
            && storage.Incidents[0].Why.Any(w => w.Contains("identifiants concordants")) && storage.Incidents[0].Role(storage.Incidents[0].Members[2]) == Correlation.Secondary);
        var sb = storage.Components.First(c => c.Key == "disk:SB");
        Check("signes corrélés d'un même incident : score non additionné", sb.Evidence.Count == 2 && sb.Score == sb.Evidence.Max(e => e.Effective));

        // Plusieurs types d'écrans bleus ou module répété : pistes, pas des preuves de pilote.
        var mods = D([Bsod(t1, "0x0000003b"), Ev(t1, "Microsoft-Windows-WER-SystemErrorReporting", 1019, 2, "fltmgr.sys"), Bsod(t1.AddDays(-1), "0x0000000a"), Ev(t1.AddDays(-1), "Microsoft-Windows-WER-SystemErrorReporting", 1019, 2, "FLTMGR.SYS")]);
        Check("module cité deux fois : piste à vérifier, pas une preuve", mods.Components.First(c => c.Key == "software").Evidence.All(e => e.Solidity == Correlation.Lead) && V(mods, "software") == Verdict.Suspect);

        // Injection, simulation et rejeu : aucun incident, aucun crédit.
        var inj = new TestResult { Id = "cpu", Key = "cpu", Title = "Processeur", Status = TestStatus.Errors, Start = t1, Seconds = 60, Errors = [new("cpu", "x") { Fault = new CpuFault { Origin = CpuFault.Injection } }] };
        var sim = new TestResult { Id = "cpu", Key = "cpu", Title = "Processeur", Status = TestStatus.Ok, Start = t1, Seconds = 720, Credit = 720, Cpu = new CpuSummary { Simulated = true } };
        var injD = D([], [inj, sim]);
        Check("injection et simulation : aucun incident, aucun crédit", injD.Incidents.Count == 0 && V(injD, "cpu") == Verdict.Untested);

        // Journal illisible, données sans identité : couverture limitée annoncée, pas de rapprochement par le temps seul.
        var oldCopy = new TestResult { Id = "ram", Key = "ram", Title = "Mémoire vive", Status = TestStatus.Ok, Start = t1, Seconds = 60, Credit = 0, Windows = [new HwEvent(t1.AddSeconds(10), "ram", 3, "Erreur de mémoire signalée par le matériel (WHEA 47)")] };
        var lim = D([Ev(t1.AddMinutes(5), "Microsoft-Windows-WHEA-Logger", 47, 3)], [oldCopy], null, null, false);
        var limInc = lim.Incidents.First(i => i.Limited);
        Check("journal illisible et copie sans identité : couverture limitée, pas de lien au temps seul", limInc.Members.Count == 2 && lim.Incidents.Count == 2
            && IncidentText.Known(limInc, lim.Coverage).Any(k => k.Contains("couverture limitée")) && IncidentText.Known(limInc, lim.Coverage).Any(k => k.Contains("identité complète")));
        Check("libellé inconnu d'une autre source : jamais un verdict", D([Ev(t1, "Fournisseur-Inconnu", 19, 2, "Erreur matérielle du processeur")]).Components.All(c => c.Verdict == Verdict.Untested));

        // Fenêtre, rapport HTML et --report : même incident, texte échappé.
        var evil = D([.. reboot1, Ev(t1.AddMinutes(11), "Microsoft-Windows-WER-SystemErrorReporting", 1019, 2, "<b>pilote.sys</b>")], [Crash(t1)]);
        var composed = SelfTest.Compose(new SystemInfo { Disks = disks }, EventHistory.Classify([.. reboot1, Ev(t1.AddMinutes(11), "Microsoft-Windows-WER-SystemErrorReporting", 1019, 2, "<b>pilote.sys</b>")], disks), [Crash(t1)], [], Period.Empty, T0.AddHours(6));
        Check("fenêtre, HTML et --report : même incident, même titre", composed.D.Headline == evil.Headline && composed.Text.Contains(IncidentText.Title(evil.Incidents[0])) && composed.Html.Contains("Pourquoi ces événements sont-ils rapprochés"));
        Check("rapport HTML : texte des incidents échappé", composed.Html.Contains("&lt;b&gt;pilote.sys&lt;/b&gt;") && !composed.Html.Contains("<b>pilote.sys"));

        // Campagne : arrêt de sécurité après un incident grave, jamais après une simple référence indécidable ou un ralentissement.
        var next = TestDef.Plan(new SystemInfo { Disks = disks }, Depth.Quick).Where(t => t.Id == "power").ToList();
        Check("campagne : arrêt de sécurité après un plantage du test, avant la charge combinée", TestRunner.SafetyStop(tdr, next) is { } why && why.Contains("Alimentation") && why.Contains("pas une erreur de calcul"));
        Check("campagne : poursuivie après une référence indécidable (seule l'étape est non concluante)", TestRunner.SafetyStop(bad, next) == null);
        Check("campagne : poursuivie après un simple ralentissement du disque", TestRunner.SafetyStop(new TestResult { Status = TestStatus.Errors, Errors = [new("disk:SA", "figé") { Kind = "stall" }] }, next) == null);
        Check("campagne : poursuivie après une injection volontaire", TestRunner.SafetyStop(inj, next) == null);
    }
}
