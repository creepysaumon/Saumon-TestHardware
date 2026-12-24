// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using Saumon.Core;

namespace Saumon;

/// Recette de la réinitialisation des alertes : horloge fixe, journaux synthétiques, fichiers dans un dossier temporaire (SAUMON_DATA).
/// Les vraies données, les réparations déclarées et le journal de Windows ne sont jamais lus ni écrits.
public static class PeriodSelfTest
{
    static readonly DateTime T0 = new(2026, 11, 3, 14, 0, 0, DateTimeKind.Local);
    static readonly DateTime R = T0;                       // réinitialisation
    static readonly DateTime Now = T0.AddDays(1);

    public static void Run(Action<string, bool> check)
    {
        void Check(string name, bool ok) => check("Réinitialisation : " + name, ok);
        string? saved = Environment.GetEnvironmentVariable("SAUMON_DATA");
        string dir = Path.Combine(Path.GetTempPath(), "saumon-recette-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        Environment.SetEnvironmentVariable("SAUMON_DATA", dir);
        try { Domain(Check); Files(Check, dir); Flow(Check); }
        finally
        {
            Environment.SetEnvironmentVariable("SAUMON_DATA", saved);
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    static string WebUtilityEncode(string s) => System.Net.WebUtility.HtmlEncode(s);
    static Native.NvmeHealth Nvme(ulong media, byte warning = 0, byte spare = 100) => new(warning, 40, spare, 10, 3, 1, media, 100);
    static ResetEntry Entry(DateTime at, params DiskBaseline[] disks) => new() { Id = Guid.NewGuid().ToString("N")[..8], At = Period.ToUtc(at), Disks = [.. disks] };
    static Period P(params ResetEntry[] e) => Period.Resolve(new PeriodFile { Resets = [.. e] }, PeriodState.Active, Period.ToUtc(Now));

    static void Domain(Action<string, bool> Check)
    {
        List<DiskInfo> disks = [new(0, "A", "", 0, "C", @"C:\", 2, 0, null, "SA"), new(1, "B", "", 0, "D", @"D:\", 3, 0, null, "SB")];
        long rec = 5000;
        RawEvent Ev(DateTime t, string p, int id, int level, params string[] v) => new(t, p, id, level, v, [], ++rec);
        RawEvent Whea(DateTime t, long? record = null) => new(t, "Microsoft-Windows-WHEA-Logger", 47, 3, [], [], record ?? ++rec);
        RawEvent Bsod(DateTime t, string code, string a1 = "0x0000000000000000", string a2 = "0x0000000000000000") =>
            Ev(t, "Microsoft-Windows-WER-SystemErrorReporting", 1001, 2, $"{code} ({a1}, {a2}, 0x0000000000000000, 0x0000000000000000)");
        Diagnosis D(IEnumerable<RawEvent> e, Period? p, List<TestResult>? r = null, Dictionary<string, DateTime>? rep = null, List<DiskInfo>? d = null) =>
            Diagnosis.Build(new SystemInfo { Disks = d ?? disks }, EventHistory.Classify(e, d ?? disks), r ?? [], rep, Now, p);
        ComponentReport C(Diagnosis d, string key) => d.Components.FirstOrDefault(c => c.Key == key) ?? new() { Key = key, Title = "" };
        string Sig(Diagnosis d) => d.Headline + "#" + string.Join("|", d.Components.OrderBy(c => c.Key).Select(c => $"{c.Key}:{c.Verdict}:{string.Join(";", c.Evidence.Select(e => $"{e.Effective}/{e.Text}"))}"));
        // Mémoire (0.2.4) : l'essai porte son bilan complet, sans lequel il ne vaut plus comme preuve approfondie.
        TestResult Pass(string key, double minutes, DateTime start) => key == "ram" && minutes == 90 ? RamSelfTest.Passed(90, start) : new() { Id = key, Key = key, Title = key, Status = TestStatus.Ok, Seconds = minutes * 60, Credit = minutes * 60, Start = start };

        // Historique fait seulement d'alertes de Windows, aucun test local.
        var winOnly = D([Whea(T0.AddDays(-2)), Ev(T0.AddDays(-1), "Display", 4101, 3)], P(Entry(R)));
        Check("alertes de Windows seules : archivées, rien de vert",
            C(winOnly, "ram").Verdict == Verdict.Untested && C(winOnly, "ram").VerdictText == "À tester depuis la réinitialisation"
            && winOnly.Headline.StartsWith("Depuis la réinitialisation du ", StringComparison.Ordinal) && !winOnly.Headline.Contains("sain") && winOnly.Archived == 2);
        Check("sans réinitialisation, mêmes alertes : toujours actives", C(D([Whea(T0.AddDays(-2))], null), "ram").Verdict == Verdict.Suspect);

        // Avant, à et après la limite ; même heure, enregistrements distincts.
        Check("une seconde avant la limite : archivé", C(D([Whea(R.AddSeconds(-1))], P(Entry(R))), "ram").Verdict == Verdict.Untested);
        Check("exactement à la limite : archivé", C(D([Whea(R)], P(Entry(R))), "ram").Verdict == Verdict.Untested);
        Check("une seconde après : actif", C(D([Whea(R.AddSeconds(1))], P(Entry(R))), "ram").Verdict == Verdict.Suspect);
        var twins = C(D([Whea(R.AddSeconds(5)), Whea(R.AddSeconds(5))], P(Entry(R))), "ram");
        Check("même heure, deux enregistrements : deux occurrences", twins.Evidence.Single().Text.Contains("2 fois"));
        Check("nouvel événement identique après la limite : visible aussitôt", C(D([Whea(R.AddDays(-1)), Whea(R.AddMinutes(1))], P(Entry(R))), "ram").Evidence.Single().Text.Contains("1 fois"));

        // Fuseau : une date UTC et sa forme locale ont le même sort.
        Check("date UTC et date locale : même sort", C(D([Whea(Period.ToUtc(R).AddSeconds(1))], P(Entry(R))), "ram").Verdict == Verdict.Suspect
            && C(D([Whea(Period.ToUtc(R))], P(Entry(R))), "ram").Verdict == Verdict.Untested);
        // Changements d'heure : toutes les heures de 2026, aller-retour local ↔ UTC exact, aussi à travers le fichier de résultats.
        bool dst = true, json = true;
        for (var u = new DateTime(2026, 1, 1, 0, 30, 0, DateTimeKind.Utc); u.Year == 2026; u = u.AddHours(1))
        {
            dst &= Period.ToUtc(u.ToLocalTime()) == u;
            if (TimeZoneInfo.Local.IsAmbiguousTime(u.ToLocalTime()) || TimeZoneInfo.Local.IsAmbiguousTime(u.AddHours(1).ToLocalTime()))
                json &= Period.ToUtc(Store.Decode(Store.Encode([new TestResult { Start = u.ToLocalTime() }]))[0].Start) == u;
        }
        Check("changements d'heure : conversion exacte toute l'année", dst);
        Check("heure ambiguë du passage à l'heure d'hiver : relue à l'identique depuis le fichier", json);
        Check("date sans fuseau d'un fichier ancien : lue comme heure locale", Period.ToUtc(DateTime.SpecifyKind(R, DateTimeKind.Unspecified)) == Period.ToUtc(R));

        // Écrans bleus : un ancien et un nouveau au même endroit ne forment pas une récidive.
        string a2 = "0xfffff80242c3273e";
        var cross = D([Bsod(R.AddDays(-3), "0x0000003b", "0x00000000c000001d", a2), Bsod(R.AddHours(2), "0x0000003b", "0x00000000c000001d", "0xfffff806734e273e")], P(Entry(R)));
        Check("ancien et nouvel écran bleu au même endroit : pas une récidive",
            !C(cross, "software").Evidence.Any(e => e.Text.Contains("même endroit")) && C(cross, "ram").Verdict == Verdict.Watch);

        // Réparations individuelles : la plus récente des deux limites s'applique, composant par composant.
        RawEvent mid = Whea(R.AddHours(-1)), after = Whea(R.AddHours(2));
        Check("réparation avant la réinitialisation : la réinitialisation l'emporte", C(D([mid], P(Entry(R)), null, new() { ["ram"] = R.AddHours(-2) }), "ram").Verdict == Verdict.Untested);
        var rep = D([after, Ev(R.AddHours(2), "Microsoft-Windows-WHEA-Logger", 19, 3)], P(Entry(R)), null, new() { ["ram"] = R.AddHours(3) });
        Check("réparation après : elle l'emporte pour ce seul composant", C(rep, "ram").Verdict == Verdict.Untested && C(rep, "cpu").Verdict == Verdict.Suspect);

        // Deux réinitialisations, annulation, nouvelle réparation.
        var first = Entry(R); var second = Entry(R.AddHours(4));
        var two = P(first, second);
        Check("deux réinitialisations : la dernière s'applique", C(D([Whea(R.AddHours(3))], two), "ram").Verdict == Verdict.Untested);
        var undone = Period.Resolve(two.WithUndo(Period.ToUtc(Now)), PeriodState.Active, Period.ToUtc(Now));
        Check("annuler la dernière : la précédente reprend", undone.StartUtc == Period.ToUtc(R) && C(D([Whea(R.AddHours(3))], undone), "ram").Verdict == Verdict.Suspect);
        Check("annuler ne perd pas les observations faites entre-temps", C(D([Whea(R.AddHours(5))], undone), "ram").Verdict == Verdict.Suspect);
        var none = Period.Resolve(undone.WithUndo(Period.ToUtc(Now)), PeriodState.Active, Period.ToUtc(Now));
        Check("annuler les deux : plus aucune limite, historique gardé", none.StartUtc == null && none.File.Resets.Count == 2 && C(D([Whea(R.AddDays(-1))], none), "ram").Verdict == Verdict.Suspect);
        Check("nouvelle réparation après annulation : prise en compte", C(D([Whea(R.AddHours(3))], undone, null, new() { ["ram"] = R.AddHours(3.5) }), "ram").Verdict == Verdict.Untested);

        // Anciens passages : consultables, mais les compteurs de la période repartent à zéro.
        var oldPass = D([Whea(R.AddHours(1))], P(Entry(R)), [Pass("ram", 90, R.AddDays(-1))]);
        Check("ancien test réussi : ne compte plus pour la nouvelle période", C(oldPass, "ram").Verdict == Verdict.Suspect && !C(oldPass, "ram").Passed.Any(p => p.StartsWith("Test du", StringComparison.Ordinal)));
        Check("test réussi après la réinitialisation : compte", C(D([], P(Entry(R)), [Pass("ram", 90, R.AddHours(1))]), "ram") is { Verdict: Verdict.Clean, Proven: true });

        // Copies d'événements gardées avec un test : la copie suit la date de l'événement, pas celle du test.
        var copy = new TestResult { Id = "ram", Key = "ram", Title = "Mémoire", Status = TestStatus.Ok, Start = R.AddMinutes(10), Seconds = 60, Credit = 0, Windows = [new HwEvent(R.AddMinutes(-5), "ram", 3, "Erreur de mémoire signalée par le matériel (WHEA 47)", 77)] };
        Check("copie antérieure gardée dans un test récent : ne ressurgit pas", C(D([], P(Entry(R)), [copy]), "ram").Verdict == Verdict.Untested);
        // Numéro d'enregistrement réutilisé (journal vidé entre-temps) : deux événements distincts.
        var reused = C(D([Whea(R.AddDays(-1), 42), Whea(R.AddHours(1), 42)], P(Entry(R))), "ram");
        Check("numéro d'enregistrement réutilisé : l'ancien reste archivé, le nouveau compte", reused.Evidence.Single().Text.Contains("1 fois"));
        Check("événement écrit après la limite : actif, même s'il peut décrire un incident antérieur", C(D([Ev(R.AddSeconds(30), "Microsoft-Windows-WHEA-Logger", 19, 3)], P(Entry(R))), "cpu").Verdict == Verdict.Suspect);

        // Alertes logicielles autonomes gardées ; l'hypothèse logicielle tirée d'anciens incidents matériels suit l'archive.
        Check("alerte logicielle autonome : conservée", C(D([Bsod(R.AddDays(-2), "0x0000009f")], P(Entry(R))), "software").Verdict == Verdict.Suspect);
        RawEvent[] varied = [Bsod(R.AddDays(-3), "0x0000003d"), Bsod(R.AddDays(-3), "0x00000050"), Bsod(R.AddDays(-3), "0x0000000a")];
        var derived = D(varied, P(Entry(R)), [Pass("ram", 90, R.AddHours(1)), Pass("cpu", 60, R.AddHours(3))]);
        Check("hypothèse logicielle dérivée d'anciens écrans bleus : archivée avec eux", C(derived, "software").Evidence.Count == 0);

        // État matériel actuel : jamais masqué.
        List<DiskInfo> worn = [disks[0] with { Health = 2 }, disks[1] with { Nvme = Nvme(0, 4, 5) }];
        var state = D([], P(Entry(R, new DiskBaseline("disk:SB", "SB", 0))), null, null, worn);
        Check("santé déclarée, alerte critique et réserve épuisée : toujours visibles", C(state, "disk:SA").Verdict == Verdict.Suspect
            && C(state, "disk:SB").Evidence.Count(e => e.Weight >= 5) == 2);

        // Compteur cumulatif d'erreurs d'intégrité : 12 → 12 → 13, disque remplacé, compteur plus bas, identité incertaine, illisible.
        Diagnosis Media(ulong? now, DiskBaseline? b, string serial = "SB")
        {
            List<DiskInfo> l = [disks[0], disks[1] with { Serial = serial, Nvme = now is { } n ? Nvme(n) : null }];
            return D([], P(b == null ? Entry(R) : Entry(R, b)), null, null, l);
        }
        var same = C(Media(12, new("disk:SB", "SB", 12)), "disk:SB");
        Check("12 → 12 : aucune nouvelle occurrence, valeur gardée en contexte", same.Verdict == Verdict.Untested && same.Evidence.Single() is { Weight: 0 } ctx && ctx.Text.StartsWith("12 erreur", StringComparison.Ordinal));
        var plus = C(Media(13, new("disk:SB", "SB", 12)), "disk:SB");
        Check("12 → 13 : 1 nouvelle erreur d'intégrité depuis la réinitialisation", plus.Verdict == Verdict.Suspect && plus.Evidence.Any(e => e.Text.StartsWith("1 nouvelle erreur d'intégrité depuis la réinitialisation", StringComparison.Ordinal)));
        var replaced = C(Media(12, new("disk:SB", "SB", 12), "SC"), "disk:SC");
        Check("disque remplacé (autre numéro de série) : évolution inconnue, jamais « sain »", replaced.Verdict == Verdict.Watch && replaced.Evidence.Single().Text.Contains("évolution inconnue"));
        var lower = C(Media(3, new("disk:SB", "SB", 12)), "disk:SB");
        Check("compteur plus bas : évolution inconnue, pas une réparation", lower.Verdict == Verdict.Watch && lower.Evidence.Single().Text.Contains("pas une réparation"));
        var noSerial = C(Media(12, new("disk:1", "", 12), ""), "disk:1");
        Check("identité incertaine (sans numéro de série) : évolution inconnue", noSerial.Verdict == Verdict.Watch && noSerial.Evidence.Single().Text.Contains("identité du disque non garantie"));
        var unreadable = C(Media(null, new("disk:SB", "SB", 12)), "disk:SB");
        Check("compteur illisible : rien de conclu", unreadable.Verdict == Verdict.Untested && unreadable.Evidence.All(e => e.Weight == 0 && e.Text.Contains("évolution inconnue")));
        var unreadBefore = C(Media(12, new("disk:SB", "SB", null)), "disk:SB");
        Check("compteur illisible lors de la réinitialisation : évolution inconnue", unreadBefore.Verdict == Verdict.Watch);
        Check("sans réinitialisation : comportement d'origine (12 erreurs, suspect)", C(D([], null, null, null, [disks[0], disks[1] with { Nvme = Nvme(12) }]), "disk:SB").Verdict == Verdict.Suspect);

        // Disque absent au moment de la réinitialisation puis rebranché : son passé ne revient pas.
        var back = D([Ev(R.AddDays(-1), "disk", 7, 3, @"\Device\Harddisk1\DR1")], P(Entry(R, new DiskBaseline("disk:SA", "SA", 0))), null, null, [disks[0], disks[1] with { Nvme = Nvme(4) }]);
        Check("disque absent puis rebranché : passé archivé, compteur d'évolution inconnue", C(back, "disk:SB") is { Verdict: Verdict.Watch } b2 && b2.Evidence.All(e => !e.Text.Contains("Bloc défectueux")));

        // Horloge reculée : une limite dans le futur ne masque jamais les incidents à venir.
        var future = Period.Resolve(new PeriodFile { Resets = [Entry(Now.AddHours(3))] }, PeriodState.Active, Period.ToUtc(Now));
        Check("horloge reculée : limite future ignorée et signalée", future.State == PeriodState.Future && future.StartUtc == null && future.Warning != ""
            && C(D([Whea(Now.AddHours(-1))], future), "ram").Verdict == Verdict.Suspect && D([], future).PeriodWarning != "");
        Check("léger décalage d'horloge (1 min) : toléré", Period.Resolve(new PeriodFile { Resets = [Entry(Now.AddMinutes(1))] }, PeriodState.Active, Period.ToUtc(Now)).State == PeriodState.Active);

        // Données de 0.1.0, 0.1.1 et 0.1.2 sans fichier de réinitialisation : résultat identique à l'appel d'origine.
        var v010 = new TestResult { Id = "ram", Key = "ram", Title = "Mémoire vive", Status = TestStatus.Errors, Start = T0.AddDays(-3), Seconds = 60, Errors = [new("ram", "Signalé par Windows pendant le test : Erreur de mémoire signalée par le matériel (WHEA 47), 1 fois")] };
        var v011 = new TestResult { Id = "cpu", Key = "cpu", Title = "Processeur", Status = TestStatus.Ok, Start = T0.AddDays(-2), Seconds = 720, Profile = "Standard · 12 min", Planned = 720, Credit = 720 };
        var v012 = new TestResult { Id = "gpu", Key = "gpu", Title = "Carte graphique", Status = TestStatus.PcCrash, Start = T0.AddDays(-1), Seconds = 100, Credit = 0, LastStep = "Calcul" };
        List<TestResult> legacy = [v010, v011, v012];
        Store.MigrateWindowsErrors(legacy);
        string original = Sig(Diagnosis.Build(new SystemInfo { Disks = disks }, EventHistory.Classify([Whea(T0.AddDays(-4))], disks), legacy, null, Now));
        Check("données 0.1.0, 0.1.1, 0.1.2 sans fichier : diagnostic inchangé", Sig(D([Whea(T0.AddDays(-4))], Period.Empty, legacy)) == original && Sig(D([Whea(T0.AddDays(-4))], Store.LoadPeriod(Period.ToUtc(Now)), legacy)) == original);

        // Rapport HTML et interface : même diagnostic, même période.
        var withReset = D([Whea(R.AddDays(-1))], P(Entry(R)), [Pass("cpu", 12, R.AddDays(-2))]);
        string html = Report.Html(new SystemInfo { Disks = disks }, withReset, [Pass("cpu", 12, R.AddDays(-2))]);
        Check("rapport : période active, éléments archivés et verdict « À tester depuis la réinitialisation »",
            html.Contains($"depuis le {R:dd/MM/yyyy à HH:mm}") && html.Contains("archivé") && html.Contains("À tester depuis la réinitialisation"));
    }

    static void Files(Action<string, bool> Check, string dir)
    {
        string file = Path.Combine(dir, "periode.json");
        var nowUtc = Period.ToUtc(Now);
        Check("fichier absent : aucune limite", Store.LoadPeriod(nowUtc).State == PeriodState.None);
        var p1 = Period.Empty.WithReset(Period.ToUtc(R), [new DiskInfo(0, "A", "", 0, "C", @"C:\", 2, 0, Nvme(12), "SA")], "r1");
        Check("écriture réussie : succès explicite", Store.SavePeriod(p1) == null && File.Exists(file));
        var back = Store.LoadPeriod(nowUtc);
        Check("après redémarrage : même limite, en UTC, relevé du disque gardé", back.State == PeriodState.Active && back.StartUtc == Period.ToUtc(R)
            && back.Applied!.At.Kind == DateTimeKind.Utc && back.Baseline("disk:SA")?.MediaErrors == 12);
        Check("fichier distinct des réparations", !File.Exists(Path.Combine(dir, "reparations.json")));
        // Export en ligne de commande après redémarrage : même période, même verdict que la fenêtre.
        List<DiskInfo> one = [new(0, "A", "", 0, "C", @"C:\", 2, 0, Nvme(12), "SA")];
        var h = EventHistory.Classify([new RawEvent(R.AddDays(-1), "Microsoft-Windows-WHEA-Logger", 47, 3, [], [], 9)], one);
        var cli = SelfTest.Compose(new SystemInfo { Disks = one }, h, [], [], back, Now);
        var ui = Diagnosis.Build(new SystemInfo { Disks = one }, h, [], [], Now, back);
        Check("export --report après redémarrage : même période et même verdict que la fenêtre", cli.Text.Contains($"Période active depuis le {R:dd/MM/yyyy à HH:mm}")
            && cli.Text.Contains("[À tester depuis la réinitialisation] Mémoire vive") && cli.D.Headline == ui.Headline && cli.Html.Contains(WebUtilityEncode(ui.Headline)));

        // Arrêt pendant l'enregistrement : le fichier temporaire à moitié écrit n'est jamais lu.
        File.WriteAllText(file + ".tmp", "{ \"Version\": 1, \"Resets\": [ {");
        Check("arrêt pendant l'enregistrement : dernier état valide gardé", Store.LoadPeriod(nowUtc).StartUtc == Period.ToUtc(R));
        File.Delete(file + ".tmp");

        // Écriture refusée : erreur explicite, ancien fichier intact.
        string before = File.ReadAllText(file);
        Directory.CreateDirectory(file + ".tmp");
        var p2 = back.WithReset(nowUtc, [], "r2");
        string? refused = Store.SavePeriod(p2);
        Check("écriture refusée : erreur explicite, état précédent intact", refused != null && File.ReadAllText(file) == before);
        Directory.Delete(file + ".tmp");

        // Fichier tronqué : gardé tel quel, signalé, rien d'archivé ; une nouvelle réinitialisation met d'abord la copie de côté.
        File.WriteAllText(file, before[..(before.Length / 2)]);
        string truncated = File.ReadAllText(file);
        var bad = Store.LoadPeriod(nowUtc);
        Check("fichier tronqué : signalé, comportement d'origine, fichier préservé", bad.State == PeriodState.Corrupt && bad.Warning != "" && bad.StartUtc == null && File.ReadAllText(file) == truncated);
        Check("fichier tronqué puis nouvelle réinitialisation : copie illisible gardée", Store.SavePeriod(p2) == null
            && Directory.GetFiles(dir, "periode.illisible-*.json").Any(f => File.ReadAllText(f) == truncated) && Store.LoadPeriod(nowUtc).State == PeriodState.Active);
        File.WriteAllText(file, "{\"Version\": 99, \"Resets\": []}");
        Check("fichier d'une version future : ignoré et signalé", Store.LoadPeriod(nowUtc).State == PeriodState.Unsupported);
        File.WriteAllText(file, "{\"Version\": 1, \"Resets\": [{\"Id\": \"x\", \"Disks\": []}]}");
        Check("réinitialisation sans date : refusée comme illisible", Store.LoadPeriod(nowUtc).State == PeriodState.Corrupt);
        File.Delete(file);
    }

    static void Flow(Action<string, bool> Check)
    {
        var g = new ResetGuard();
        Check("pendant la lecture de l'historique : bouton bloqué", !g.Idle && g.Why != "");
        g.Loading = false;
        int saves = 0;
        string? Save(PeriodFile f) { saves++; return null; }
        var cancel = ResetFlow.Run(g, () => false, () => new PeriodFile(), Save);
        Check("annuler dans la confirmation : rien n'est écrit", cancel.Outcome == ResetOutcome.Cancelled && saves == 0 && g.Idle);
        // Double clic : le second appel arrive pendant que le premier attend la confirmation.
        (ResetOutcome Outcome, string, PeriodFile?) inner = default;
        var outer = ResetFlow.Run(g, () => { inner = ResetFlow.Run(g, () => true, () => new PeriodFile(), Save); return true; }, () => new PeriodFile(), Save);
        Check("double clic : une seule réinitialisation", outer.Outcome == ResetOutcome.Done && inner.Outcome == ResetOutcome.Busy && saves == 1);
        g.Campaign = true;
        Check("campagne en cours : refus sans confirmation", ResetFlow.Run(g, () => throw new InvalidOperationException(), () => null, Save).Outcome == ResetOutcome.Busy);
        g.Campaign = false; g.Replay = true;
        Check("rejeu en cours : refus", ResetFlow.Run(g, () => true, () => new PeriodFile(), Save).Outcome == ResetOutcome.Busy);
        g.Replay = false;
        var failed = ResetFlow.Run(g, () => true, () => new PeriodFile(), _ => "accès refusé");
        Check("écriture refusée : échec rapporté, aucun état remis à l'appelant", failed is { Outcome: ResetOutcome.Failed, Saved: null } && failed.Detail == "accès refusé" && g.Idle);
        Check("pendant un enregistrement : lancement des tests refusé", ResetFlow.Run(g, () => !g.Idle, () => new PeriodFile(), Save).Outcome == ResetOutcome.Done);
        int a = g.NextGeneration(), b = g.NextGeneration();
        Check("analyse ancienne arrivée après une plus récente : écartée", !g.IsCurrent(a) && g.IsCurrent(b));
    }
}
