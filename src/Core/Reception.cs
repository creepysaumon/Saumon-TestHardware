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

    public static ReceptionSheet Of(SystemInfo sys, Diagnosis d, IReadOnlyList<TestResult> results, IReadOnlyList<NoteEntry> notes, DateTime? at = null)
    {
        var valid = results.Where(r => !Proofs.Simulated(r) && (d.ResetAt is not { } reset || Period.ToUtc(r.Start) > Period.ToUtc(reset))).ToList();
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
            var r = valid.LastOrDefault(r => r.Key == x.Key && r.Status != TestStatus.Inventory && (r.Id == x.Key || x.Key == "platform") && Identity.Of(r, x.Key, sys) == Fit.Same);
            bool state = r == null && valid.Any(r => r.Key == x.Key && r.Status == TestStatus.Inventory);
            bool passed = x.Verdict == Verdict.Clean && r != null;
            bool bad = x.Verdict >= Verdict.Watch;
            string work = r == null ? state ? "État consulté, aucun fichier d'essai écrit" : "Aucun test" : Work(r);
            string end = bad ? $"{x.VerdictText} : voir les preuves dans le rapport complet."
                : r == null ? state ? "Intégrité sur fichier non testée." : "Rien n'est connu de sa stabilité."
                : r.Status == TestStatus.Ok ? $"Aucun écart sur ce qui a été vérifié{(r.Credit is > 0 and var ok ? $", {PlanText.Length(ok)} validées" : ", aucune durée validée")}.{Scope(x.Key)}"
                : $"Essai {Report.StatusInline(r)} : profil incomplet, aucune minute validée.{Scope(x.Key)}";
            rows.Add(new(x.Title, work, end, r == null && !state ? ByNobody : ByApp, bad ? "bad" : passed ? "ok" : ""));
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
        if (d.Coverage != "") limits.Add(d.Coverage);
        foreach (var r in valid.Where(r => r.Disk?.End == DiskSummary.Refused).TakeLast(1)) limits.Add($"{r.Name} : écriture non faite, {r.Disk!.Missing.FirstOrDefault() ?? "refusée"}.");
        if (sys.IsAdmin == false) limits.Add("Santé des disques lue sans droits d'administrateur : certaines informations peuvent manquer.");
        return new(at ?? DateTime.Now, inventory, changes, [.. alerts.Distinct()], rows, humans, limits);
    }

    static string Or(string s) => s == "" ? "non relevé" : s;
    static string Scope(string key) => key.StartsWith("gpu", StringComparison.Ordinal) ? " Rendu 3D non exercé." : key.StartsWith("disk:", StringComparison.Ordinal) ? " Fichier d'essai seulement." : key == "power" ? " Aucun composant désigné, l'alimentation n'est pas mesurée." : "";

    static string Work(TestResult r) => r switch
    {
        { Ram: { } m } => $"{DiskSummary.Size(m.Memory.Allocated)} alloués, {DiskSummary.Size(m.Full)} comparés à toutes les étapes prévues" + (m.Distinct > m.Full ? $", {DiskSummary.Size(m.Distinct - m.Full)} partiels" : ""),
        { Load: { } l } => $"Charge de {LoadText.Time(l.Elapsed)}, {LoadText.Time(l.Common)} vraiment en même temps",
        { Disk: { } k } => k.Written == 0 ? $"Aucune donnée écrite ({(k.Missing.FirstOrDefault() ?? k.End)})" : $"Fichier d'essai : {k.Coverage}",
        { Gpus: { Count: > 0 } } => $"Calcul et mémoire de la carte, {PlanText.Length(r.Seconds)}",
        { Board: { } b } => b.Verdict,
        _ => $"Calculs vérifiés, {PlanText.Length(r.Seconds)}",
    };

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
