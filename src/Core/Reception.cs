// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Net;
using System.Text;

namespace Saumon.Core;

/// Une ligne de la fiche : ce qui a été fait, ce qu'on peut en dire, et qui l'a constaté.
public sealed record ReceptionRow(string Element, string Work, string Conclusion, string By, string Mark = "");

/// Fiche de réception « Vérifier une machine d'occasion ». Bâtie sur les résultats existants : ni note, ni certificat, ni « PC sain ».
public sealed record ReceptionSheet(DateTime At, IReadOnlyList<string> Inventory, IReadOnlyList<string> Changes, IReadOnlyList<string> Alerts, IReadOnlyList<ReceptionRow> Rows, IReadOnlyList<ReceptionRow> Humans, IReadOnlyList<string> Limits)
{
    public const string ByApp = "l'application", ByYou = "vous", ByNobody = "personne";
    int Open => Rows.Concat(Humans).Count(r => r.Mark == "");
    int Bad => Rows.Concat(Humans).Count(r => r.Mark == "bad");
    public string Headline => (Alerts.Count > 0 ? "À traiter avant toute charge. " : "") + (Bad > 0 ? $"{Diagnosis.Plural(Bad, "point montre", "points montrent")} un problème ou une piste. " : "")
        + (Open > 0 ? $"{Diagnosis.Plural(Open, "point reste", "points restent")} à vérifier." : "Tous les points prévus ont été regardés. Cela ne garantit pas l'absence de défaut.");

    public static ReceptionSheet Of(SystemInfo sys, Diagnosis d, IReadOnlyList<TestResult> results, IReadOnlyList<NoteEntry> notes, DateTime? at = null, string missing = "")
    {
        var valid = results.Where(r => !Proofs.Simulated(r) && (d.ResetAt is not { } reset || Period.ToUtc(r.Start) > Period.ToUtc(reset))).OrderBy(r => Period.ToUtc(r.Start)).ToList();
        var top = Summary.Of(d, sys, results);
        var here = MachineContext.Of(sys);
        List<string> inventory = [$"Processeur : {Or(sys.Cpu)}", $"Mémoire vive : {Or(sys.Ram)}", $"Carte mère : {Or(sys.Board)}{(sys.Bios == "" ? "" : $", BIOS {sys.Bios}")}",
            .. here.Gpus.Select(g => $"Carte graphique : {g}"), .. sys.Disks.Select(x => $"Disque : {x.Title}{(x.Size > 0 ? $", {x.Size / 1e9:0} Go" : "")}, {x.BusName}")];
        var last = valid.Select(r => r.Machine).LastOrDefault(m => m != null);
        List<string> changes = last == null ? ["Aucune campagne précédente à comparer."] : Comparison.Parts(last, here).Changed is { Count: > 0 } c ? c : [$"Aucun changement relevé depuis l'essai du {last.At.ToLocalTime():dd/MM/yyyy}."];
        List<string> alerts = [.. new[] { top.First }.Where(s => s != ""), .. d.Components.Where(x => x.Verdict >= Verdict.Suspect).Select(x => $"{x.Title} : {x.VerdictText.ToLowerInvariant()}. {x.Evidence.Where(e => e.Effective > 0).OrderByDescending(e => e.Effective).FirstOrDefault()?.Display}")];

        var rows = new List<ReceptionRow>();
        foreach (var x in d.Components.Where(x => x.Key is not "software"))
        {
            // Essais et consultations suivent les mêmes règles de période, de réparation et d'identité. Un essai à deux participants compare : il ne remplace pas la charge complète.
            var mine = valid.Where(r => r.Key == x.Key && (r.Id == x.Key || x.Key == "platform") && (x.Since is not { } s || Period.ToUtc(r.Start) > Period.ToUtc(s))).ToList();
            var tests = mine.Where(r => r.Status != TestStatus.Inventory && Elsewhere(r, x.Key, sys) == "").ToList();
            var r = tests.LastOrDefault() ?? mine.LastOrDefault(r => r.Status == TestStatus.Inventory && Elsewhere(r, x.Key, sys) == "");
            bool bad = x.Verdict >= Verdict.Watch;
            string end = r != null ? End(r, x.Key) + Before(tests, x.Key)
                : mine.LastOrDefault() is { } old ? $"{(old.Status == TestStatus.Inventory ? "Une consultation" : "Un essai")} du {old.Start:dd/MM/yyyy} reste dans l'historique, sans valoir ici : {Lower(Elsewhere(old, x.Key, sys))}."
                : bad ? "" : "Rien n'est connu de sa stabilité.";
            if (bad) end = $"{x.VerdictText} : voir les preuves dans le rapport complet. {end}".TrimEnd();
            // La coche décrit l'essai affiché : un succès plus ancien reste cité, il ne la donne pas.
            rows.Add(new(x.Title, r == null ? mine.Count == 0 ? "Aucun test" : "Aucun test attribuable à ce matériel" : Work(r, x.Key), end, r == null ? ByNobody : ByApp, bad ? "bad" : x.Verdict == Verdict.Clean && r != null && Passed(r, x.Key) ? "ok" : ""));
        }
        var humans = HumanChecks.All.Select(h => HumanChecks.Last(notes, h.Name) switch
        {
            { Outcome: NoteEntry.Bad } n => new ReceptionRow(h.Name, $"Essayé le {n.At:dd/MM/yyyy}", "Problème constaté : à examiner.", ByYou, "bad"),
            { Outcome: NoteEntry.Good } n => new ReceptionRow(h.Name, $"Essayé le {n.At:dd/MM/yyyy}", "Aucun problème constaté pendant cet essai.", ByYou, "ok"),
            { Outcome: NoteEntry.Absent } => new ReceptionRow(h.Name, "Absent de cette machine", "Sans objet.", ByYou, "none"),
            _ => new ReceptionRow(h.Name, "Non essayé", "Reste à vérifier.", ByNobody),
        }).ToList();
        foreach (var n in notes.Where(n => n.Kind == NoteEntry.External)) humans.Add(new("Mémoire, test au démarrage", $"{n.Subject}, le {n.At:dd/MM/yyyy}", n.Outcome == NoteEntry.Bad ? "Erreurs signalées par cet outil." : "Aucune erreur signalée par cet outil. Aucune minute n'est comptée ici.", ByYou, n.Outcome == NoteEntry.Bad ? "bad" : "ok"));
        List<string> limits = ["Cette fiche décrit des essais faits à un moment donné. Un défaut rare, lié à la chaleur ou à l'usure peut ne pas s'être montré.",
            "Le calcul d'une carte graphique ne vérifie ni l'affichage 3D, ni la vidéo, ni les prises d'écran.", "La mémoire occupée par Windows n'est jamais testée.", "Un disque n'est vérifié que sur le fichier d'essai écrit, jamais en entier."];
        if (missing != "") limits.Insert(0, missing);
        if (d.Coverage != "") limits.Add(d.Coverage);
        foreach (var r in valid.Where(r => r.Disk?.End == DiskSummary.Refused).TakeLast(1)) limits.Add($"{r.Name} : écriture non faite, {r.Disk!.Missing.FirstOrDefault() ?? "refusée"}.");
        if (sys.IsAdmin == false) limits.Add("Santé des disques lue sans droits d'administrateur : certaines informations peuvent manquer.");
        return new(at ?? DateTime.Now, inventory, changes, [.. alerts.Distinct()], rows, humans, limits);
    }

    static string Or(string s) => s == "" ? "non relevé" : s;
    static string Scope(string key) => key.StartsWith("gpu", StringComparison.Ordinal) ? " Rendu 3D non exercé." : key.StartsWith("disk:", StringComparison.Ordinal) ? " Fichier d'essai seulement." : key == "power" ? " L'alimentation elle-même n'est pas mesurée." : "";

    static string Lower(string s) => s == "" ? s : char.ToLowerInvariant(s[0]) + s[1..];
    static bool Is(string key, string kind) => key.StartsWith(kind, StringComparison.Ordinal);

    /// Pourquoi ce résultat ne concerne pas la pièce d'aujourd'hui ; vide : rien ne s'y oppose.
    static string Elsewhere(TestResult r, string key, SystemInfo sys)
    {
        if (key == "power")
            return new[] { "cpu", "ram" }.Select(k => Elsewhere(r, k, sys)).FirstOrDefault(s => s != "")
                ?? (sys.GpuCards is { } cards && r.Load?.Expected.Any(id => cards.All(c => c.Id != id)) == true ? "Carte graphique différente de celle d'aujourd'hui" : "");
        if (key == "platform") return r.Machine is { Board: not "" } m && sys.Board != "" && m.Board != sys.Board ? "Carte mère différente de celle d'aujourd'hui" : "";
        if (Is(key, "gpu:")) return sys.GpuCards is { } g && g.All(c => c.Key != key) ? "Cette carte n'est pas détectée aujourd'hui" : "";
        return Identity.Of(r, key, sys) is var fit && fit == Fit.Same ? "" : fit == Fit.Adjusted ? "Réglages de la mémoire changés depuis" : Identity.Why(key, fit);
    }

    /// Ancien fichier sans relevé des pièces présentes. Un disque ou une carte graphique précise porte son propre repère.
    static bool Unlisted(TestResult r, string key) => r.Machine == null && !Is(key, "disk:") && !Is(key, "gpu:");

    /// Le bilan qui décrit cet essai, choisi d'après le test demandé : ceux des participants d'une charge combinée ne le remplacent jamais.
    static bool Reported(TestResult r, string key) => key switch
    {
        "power" => r.Load is { Format: LoadSummary.Version },
        "ram" => r.Ram is { Format: RamSummary.Version },
        "cpu" => r.Cpu != null,
        "platform" => r.Board != null,
        _ => Is(key, "disk:") ? r.Disk != null : r.Gpus is { Count: > 0 } g && g.All(x => x.Format == GpuSummary.Version),
    };

    static bool Passed(TestResult r, string key) => r.Status == TestStatus.Ok && Diagnosis.Earned(r) > 0 && Reported(r, key) && !Unlisted(r, key);

    static string Work(TestResult r, string key)
    {
        if (r.Status == TestStatus.Inventory) return key == "platform" ? "Inventaire de la carte mère et des interconnexions" : "État du disque consulté. Aucun fichier de test écrit";
        string time = PlanText.Length(r.Seconds);
        if (!Reported(r, key)) return key == "power" ? $"Essai de {time}, travail commun inconnu" : $"Essai de {time}, sans bilan reconnu : ce qui a été vérifié n'est pas connu";
        return key switch
        {
            "power" => LoadText.Shared(r.Load!),
            "ram" => $"{DiskSummary.Size(r.Ram!.Memory.Allocated)} alloués, {DiskSummary.Size(r.Ram.Full)} comparés à toutes les étapes prévues" + (r.Ram.Distinct > r.Ram.Full ? $", {DiskSummary.Size(r.Ram.Distinct - r.Ram.Full)} partiels" : ""),
            "cpu" => $"Calculs vérifiés, {time}",
            "platform" => r.Board!.Verdict,
            _ when Is(key, "disk:") => r.Disk!.Written == 0 ? $"Aucune donnée écrite ({r.Disk.Missing.FirstOrDefault() ?? r.Disk.End})" : $"Fichier d'essai : {r.Disk.Coverage}",
            _ => $"Calcul et mémoire de la carte, {time}",
        };
    }

    static string Ended(TestResult r) => r.Status switch
    {
        TestStatus.Errors => "Erreurs relevées pendant l'essai", TestStatus.Crashed => "Le test a planté", TestStatus.PcCrash => "Le PC s'est arrêté pendant l'essai", TestStatus.AppCrash => "L'application s'est arrêtée pendant l'essai",
        TestStatus.Stopped => "Essai interrompu", _ => "Essai non concluant",
    };

    static string End(TestResult r, string key)
    {
        string old = Unlisted(r, key) ? " Pièces présentes non relevées par cette ancienne version : rien ne dit que c'étaient celles d'aujourd'hui." : "";
        if (r.Status == TestStatus.Inventory)
            return key != "platform" ? "Intégrité sur fichier non testée." + old
                : "Aucun chemin sollicité sous charge." + (r.Board == null ? " Bilan non enregistré." : r.Board.Limits.Count > 0 ? $" Limite de lecture : {string.Join(" ; ", r.Board.Limits)}." : "") + old;
        if (key == "power") return Combined(r) + Scope(key) + old;
        if (r.Status != TestStatus.Ok) return $"{Ended(r)} : profil incomplet, aucune minute validée.{Scope(key)}{old}";
        return $"Aucun écart signalé{(Reported(r, key) ? " sur ce qui a été vérifié" : "")}{(Passed(r, key) ? $", {PlanText.Length(Diagnosis.Earned(r))} validées" : ", aucune durée validée ici")}.{Scope(key)}{old}";
    }

    /// Charge combinée : la durée du profil validé n'est jamais présentée comme du travail commun.
    static string Combined(TestResult r)
    {
        bool clean = r.Errors.Count == 0 && r.Windows is not { Count: > 0 } && r.Status is TestStatus.Ok or TestStatus.Skipped or TestStatus.Stopped;
        if (!Reported(r, "power"))
            return (r.Status == TestStatus.Ok ? "" : Ended(r) + ". ") + (r.Load == null ? "Le temps passé ensemble n'a pas été enregistré" : "Le bilan vient d'une version non reconnue") + " : rien n'est conclu sur la stabilité de l'ensemble.";
        var s = r.Load!;
        if (r.Status == TestStatus.Ok && s.Complete) return "Charge combinée menée au bout, aucun écart relevé.";
        return (s.Complete ? $"{Ended(r)}, charge non validée." : "Charge combinée incomplète." + (r.Status is TestStatus.Ok or TestStatus.Skipped ? "" : $" {Ended(r)}."))
            + (s.Halt != "" ? $" Tout a été arrêté : {s.Halt}." : "") + " La stabilité sur la durée prévue reste à vérifier." + (clean ? " Ce résultat ne désigne aucune pièce défectueuse." : "");
    }

    /// L'autre issue la plus proche, pour qu'un succès puis un arrêt, ou l'inverse, restent tous deux visibles.
    static string Before(List<TestResult> tests, string key)
    {
        if (tests.Count < 2) return "";
        var past = tests.Take(tests.Count - 1);
        if (!Passed(tests[^1], key)) return past.LastOrDefault(r => Passed(r, key)) is { } ok ? $" Un essai réussi du {ok.Start:dd/MM/yyyy à HH:mm} reste dans l'historique." : "";
        return tests[^2] is { Status: not TestStatus.Ok } cut ? $" Avant lui, le {cut.Start:dd/MM/yyyy à HH:mm} : {Lower(Ended(cut))}." : "";
    }

    /// Temps réel de chaque niveau sur ce PC : essais séparés d'abord, sans aucune écriture.
    public static List<(Depth Depth, string Name, string Text, List<TestDef> Tests)> Levels(SystemInfo sys, Timing? timing = null) =>
        [.. new[] { (Depth.Quick, "Premier tri"), (Depth.Standard, "Vérification standard"), (Depth.Deep, "Campagne approfondie") }.Select(x =>
        {
            var tests = TestDef.Plan(sys, x.Item1).Where(t => t.Id is not ("power" or "board")).ToList();
            var s = PlanSummary.Of(tests, sys.Disks, timing: timing);
            return (x.Item1, x.Item2, $"{x.Item2} · environ {s.Time}, {s.Counts}. {PlanText.Profile(x.Item1).Limit}", tests);
        })];

    /// Page autonome : aucune série, aucun nom de PC ou de compte, aucun chemin de dossier.
    public string Html(string? demo = null)
    {
        static string E(string s) => WebUtility.HtmlEncode(Mask.Paths(s));
        var b = new StringBuilder("""
            <!DOCTYPE html><html lang="fr"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Fiche de réception</title><style>
            body{font:16px/1.5 "Segoe UI",sans-serif;max-width:900px;margin:40px auto;padding:0 20px;color:#22262b;background:#fff}h1{font-size:26px;margin:0}h2{font-size:20px;margin:32px 0 8px}
            table{border-collapse:collapse;width:100%}td,th{text-align:left;vertical-align:top;padding:6px 12px 6px 0;border-bottom:1px solid #e6e9ec}.bad{color:#9a5b00;font-weight:600}.f{border-left:3px solid #9a5b00;padding:4px 12px}.m{color:#5b6570}ul{padding-left:22px}
            </style></head><body>
            """);
        if (demo != null) b.Append($"<p class=f><b>Démonstration</b> · {E(demo)} Données fictives : aucun matériel réel n'est décrit.</p>");
        b.Append($"<h1>Fiche de réception</h1><p><b>{E(Headline)}</b></p><p class=m>Établie le {At:dd/MM/yyyy à HH:mm} avec Saumon-TestHardware. Ce n'est ni une note, ni une garantie, ni un certificat de bon fonctionnement.</p>");
        void List(string title, IReadOnlyList<string> l, string cls = "") { if (l.Count > 0) b.Append($"<h2>{E(title)}</h2><ul{cls}>").Append(string.Concat(l.Select(x => $"<li>{E(x)}</li>"))).Append("</ul>"); }
        List("À traiter avant toute charge", Alerts, " class=f");
        void Table(string title, IReadOnlyList<ReceptionRow> rows)
        {
            b.Append($"<h2>{E(title)}</h2><table><tr><th>Élément</th><th>Travail observé</th><th>Conclusion</th><th>Constaté par</th></tr>");
            foreach (var r in rows) b.Append($"<tr><td>{E(r.Element)}</td><td>{E(r.Work)}</td><td{(r.Mark == "bad" ? " class=bad" : "")}>{E(r.Conclusion)}</td><td>{E(r.By)}</td></tr>");
            b.Append("</table>");
        }
        Table("Vérifié par les tests", Rows);
        Table("Vérifié par une personne", Humans);
        List("Matériel relevé", Inventory);
        List("Changements depuis la dernière campagne", Changes);
        List("Ce que cette fiche ne dit pas", Limits);
        return b.Append("</body></html>").ToString();
    }
}
