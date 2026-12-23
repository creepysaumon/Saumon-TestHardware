// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using Saumon.Core;

namespace Saumon;

/// Recette de l'onglet « Maintenant » : seul le présent compte, le passé reste entier dans l'historique.
static class SessionSelfTest
{
    public static void Run(Action<string, bool> check)
    {
        void C(string name, bool ok) => check("Maintenant : " + name, ok);
        var open = new DateTime(2026, 12, 23, 10, 0, 0, DateTimeKind.Local);
        var now = open.AddMinutes(30);
        List<DiskInfo> disks = [new(0, "SSD A", "", 1L << 40, "C", @"C:\", 17, 0, new(0, 40, 100, 10, 3, 5, 12, 100), "SA") { Bus = 17, Media = "SSD" }];
        var sys = new SystemInfo { Disks = disks, Cpu = "13th Gen Intel(R) Core(TM) i9-13900KF", CpuFamily = 6, CpuModel = 0xB7, Microcode = 0x12B };
        long rec = 100;
        RawEvent Ev(DateTime at, string p, int id, params string[] v) => new(at, p, id, 2, v, [], ++rec);
        var old = open.AddDays(-20);
        EventHistory Log(params RawEvent[] more) => EventHistory.Classify([Ev(old, "Microsoft-Windows-WHEA-Logger", 19), Ev(old, "stornvme", 129, @"\Device\RaidPort0"), Ev(old, "nvlddmkm", 153),
            Ev(old, "Microsoft-Windows-WER-SystemErrorReporting", 1001, "0x00000050 (0x0000000000000000, 0x0000000000000000, 0x0000000000000000, 0x0000000000000000)"), .. more], disks);
        TestResult T(DateTime at, TestStatus s, string key = "ram", double sec = 720) => new() { Id = key, Key = key, Title = "Mémoire vive", Start = at, Seconds = sec, Status = s, Credit = s == TestStatus.Ok ? sec : 0,
            Errors = s == TestStatus.Errors ? [new(key, "Motif damier, position 1.250 Go : bits 0000000000000200, valeur enregistrée fausse", 3)] : [] };
        var past = new List<TestResult> { T(old, TestStatus.Errors), T(open.AddDays(-1), TestStatus.PcCrash) };
        var session = Session.Open(open, disks);
        Diagnosis Now(EventHistory h, List<TestResult> r, Session? s = null) => Diagnosis.Now(sys, h, r, s ?? session, now);
        string All(Diagnosis d) => string.Join("\n", d.Components.SelectMany(c => c.Evidence.Select(e => e.Display).Concat(c.Passed).Append(c.VerdictText).Append(c.Next)).Append(d.Headline));

        var empty = Now(Log(), past);
        C("à l'ouverture, aucune vieille erreur : prêt à tester", empty.Headline == "Prêt à tester" && empty.Components.All(c => c.Verdict == Verdict.Untested) && empty.Incidents.Count == 0);
        C("aucun texte de réinitialisation ni de date passée", !All(empty).Contains("éinitialisation") && !All(empty).Contains(old.ToString("dd/MM")));
        C("compteur d'erreurs du disque antérieur à l'ouverture : contexte sans poids", empty.Components.Single(c => c.Key == "disk:SA").Evidence.All(e => e.Effective == 0));
        var full = Diagnosis.Build(sys, Log(), past, null, now);
        C("l'historique garde tout", full.Components.Any(c => c.Verdict == Verdict.Faulty) && full.Incidents.Count > 0);

        var good = Now(Log(), [.. past, T(open.AddMinutes(5), TestStatus.Ok)]);
        C("test réussi maintenant : dit en titre, malgré un ancien échec du même composant", good.Headline.StartsWith("Aucune erreur trouvée") && good.Components.Single(c => c.Key == "ram").Verdict == Verdict.Clean);
        C("un test réussi ne demande pas des heures de plus", good.Components.All(c => c.Next == ""));
        var fail = Now(Log(), [.. past, T(open.AddMinutes(5), TestStatus.Errors)]);
        C("erreur trouvée maintenant : en tête", fail.Headline.StartsWith("Erreurs constatées") && fail.Components[0] is { Key: "ram", Verdict: Verdict.Faulty });
        var stop = Now(Log(), [T(open.AddMinutes(5), TestStatus.Stopped)]);
        C("test arrêté avant la fin : rien n'est conclu", stop.Headline.Contains("non terminé"));
        var mixed = Now(Log(), [T(open.AddMinutes(5), TestStatus.Ok), T(open.AddMinutes(20), TestStatus.Skipped, "cpu")]);
        C("un test réussi et un autre non terminé : les deux sont dits", mixed.Headline.Contains("Aucune erreur trouvée") && mixed.Headline.Contains("1 test non terminé"));
        C("simple relevé d'état : pas présenté comme un test réussi", Now(Log(), [T(open.AddMinutes(5), TestStatus.Inventory, "disk:SA", 1)]).Headline.Contains("aucun composant testé"));

        var fresh = Now(Log(Ev(open.AddMinutes(10), "Microsoft-Windows-WHEA-Logger", 19)), []);
        C("alerte de Windows survenue maintenant : affichée", fresh.Components.Single(c => c.Key == "cpu").Verdict == Verdict.Suspect);
        var critical = new SystemInfo { Disks = [disks[0] with { Nvme = new(0x04, 45, 100, 10, 3, 5, 12, 100) }] };
        C("disque en alerte critique en ce moment : affiché même sans test", Diagnosis.Now(critical, Log(), [], session, now).Components.Single(c => c.Key == "disk:SA").Verdict >= Verdict.Suspect);
        var worse = new SystemInfo { Disks = [disks[0] with { Nvme = new(0, 40, 100, 10, 3, 5, 14, 100) }] };
        List<DiskInfo> anonymous = [disks[0] with { Serial = "" }];
        C("disque sans numéro de série : son vieux compteur reste du contexte", Diagnosis.Now(new SystemInfo { Disks = anonymous }, Log(), [], Session.Open(open, anonymous), now).Components.Single(c => c.Key == "disk:0").Verdict == Verdict.Untested);
        C("compteur d'erreurs du disque en hausse depuis l'ouverture : affiché", Diagnosis.Now(worse, Log(), [], session, now).Components.Single(c => c.Key == "disk:SA").Evidence.Any(e => e.Effective > 0 && e.Text.Contains("2 nouvelles erreurs")));

        // PC arrêté en plein test : la campagne interrompue est toujours « maintenant » à la réouverture.
        var campaign = open.AddMinutes(-40);
        var before = T(campaign.AddSeconds(2), TestStatus.Ok); before.Campaign = campaign;
        var run = new RunningTest { Id = "cpu", Key = "cpu", Title = "Processeur", Step = "Tous les fils", Campaign = campaign, Start = open.AddMinutes(-20), Updated = open.AddMinutes(-10) };
        var cut = Store.Recover(run, open.AddMinutes(-5))!;
        var again = Session.Open(open, disks, cut);
        var back = Now(Log(), [.. past, before, cut], again);
        C("PC arrêté en plein test : test coupé et début de la même campagne affichés, pas le reste du passé", again.Of([.. past, before, cut]).Count == 2 && back.Components.Single(c => c.Key == "cpu").Verdict == Verdict.Suspect && !All(back).Contains(old.ToString("dd/MM")));
        C("PC arrêté en plein test il y a trois jours : c'est du passé", Session.Open(open.AddDays(3), disks, cut).Of([before, cut]).Count == 0);
        C("nouvelle campagne le lendemain sans fermer l'application : écran vierge", session.ForCampaign(open.AddHours(20), [T(open.AddMinutes(5), TestStatus.Errors)], disks).StartUtc > session.StartUtc);
        C("deux tests à la suite : gardés ensemble", session.ForCampaign(open.AddMinutes(40), [T(open.AddMinutes(5), TestStatus.Errors)], disks) == session);

        string page = System.Net.WebUtility.HtmlDecode(Report.Html(sys, good, session.Of([.. past, T(open.AddMinutes(5), TestStatus.Ok)])));
        C("rapport du test en cours : dit que le passé n'est pas compté, aucune vieille date", page.Contains("Le passé n'est pas compté") && !page.Contains(old.ToString("dd/MM")));
    }
}
