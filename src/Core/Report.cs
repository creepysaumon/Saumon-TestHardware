// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Net;
using System.Text;

namespace Saumon.Core;

public static class Report
{
    public static string StatusText(TestStatus s) => s switch
    {
        TestStatus.Ok => "Réussi",
        TestStatus.Errors => "Erreurs",
        TestStatus.Crashed => "Test planté",
        TestStatus.PcCrash => "Arrêt du PC",
        TestStatus.AppCrash => "Application arrêtée",
        TestStatus.Skipped => "Non concluant",
        TestStatus.Inventory => "État relevé, sans test",
        _ => "Interrompu",
    };

    /// Un test réussi sans journal lisible ne dit rien des incidents : les deux constats restent séparés dès le titre.
    public static string StatusText(TestResult r) => r is { Status: TestStatus.Ok, WindowsReadable: false }
        ? $"{(r.Disk == null && r.Board == null ? "Calculs réussis" : "Réussi")} · incidents Windows non vérifiables" : StatusText(r.Status);
    /// Même texte à l'intérieur d'une phrase.
    public static string StatusInline(TestResult r) => StatusText(r) is var t ? char.ToLowerInvariant(t[0]) + t[1..] : "";

    /// Comptes séparés : incidents, comparaisons fausses vérifiées, sessions de test indépendantes.
    public static string Counts(Diagnosis d) => $"{Diagnosis.Plural(d.Incidents.Count, "incident")} · {IncidentText.Verified(d.FalseComparisons, d.FalseData)} · {Diagnosis.Plural(d.IndependentSessions, "session de test concernée", "sessions de test concernées")}";

    /// demo : rapport de démonstration, sur données fictives, marqué comme tel en tête de page.
    public static string Html(SystemInfo sys, Diagnosis d, List<TestResult> results, string? demo = null, string missing = "")
    {
        var b = new StringBuilder();
        static string E(string s) => WebUtility.HtmlEncode(s);
        b.Append("""
            <!DOCTYPE html><html lang="fr"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Saumon-TestHardware, rapport</title><style>
            body{font:16px/1.5 "Segoe UI",sans-serif;max-width:860px;margin:40px auto;padding:0 20px;color:#22262b;background:#fff}
            h1{font-size:26px;margin:0}h2{font-size:20px;margin:36px 0 12px}h3{font-size:17px;margin:0}section{border-top:1px solid #d9dde2;padding:16px 0}
            .v{font-weight:600}.Faulty{color:#b3261e}.Suspect{color:#9a5b00}.Watch{color:#6b6200}.Clean{color:#1d6b3a}.Untested{color:#5b6570}
            table{border-collapse:collapse;width:100%}td,th{text-align:left;vertical-align:top;padding:6px 12px 6px 0;border-bottom:1px solid #e6e9ec}ul{margin:8px 0;padding-left:22px}h4{margin:16px 0 4px}p{margin:6px 0}
            .i{border-left:3px solid #b3261e;padding:4px 12px;margin:12px 0}.f{border-left:3px solid #9a5b00;padding:4px 12px;margin:12px 0}pre{white-space:pre-wrap;overflow-wrap:anywhere;background:#f3f5f7;padding:8px;margin:6px 0}summary{cursor:pointer;margin:8px 0}.m{color:#5b6570}
            </style></head><body>
            """);
        if (demo != null) b.Append($"<p class=i><b>Démonstration</b> · {E(demo)} Données fictives : aucun matériel réel n'est décrit.</p>");
        if (missing != "") b.Append($"<p class=f><b>Rapport incomplet.</b> {E(missing)}</p>");
        // Même tête de résultat que la fenêtre : fait, première précaution, limites. Puis le bilan et le détail.
        var top = Summary.Of(d, sys, results);
        b.Append($"<h1>{E(top.Fact)}</h1>");
        if (top.Detail != "") b.Append($"<p>{E(top.Detail)}</p>");
        if (top.First != "") b.Append($"<p class=f><b>{E(top.First)}</b></p>");
        if (top.Also.Count > 0) b.Append("<p>À garder à l'œil aussi :</p><ul>").Append(string.Concat(top.Also.Select(a => $"<li>{E(a)}</li>"))).Append("</ul>");
        b.Append($"<table><tr><th>Exécution</th><td>{E(top.Execution)}</td></tr><tr><th>Couverture</th><td>{E(top.Coverage)}</td></tr><tr><th>Preuve</th><td>{E(top.Proof)}</td></tr><tr><th>Portée</th><td>{E(top.Scope)}</td></tr></table>");
        b.Append($"<p class=m>{(top.Fact == d.Headline ? "" : E($"Bilan : {d.Headline}. "))}Saumon-TestHardware, rapport du {DateTime.Now:dd/MM/yyyy HH:mm}.</p>");
        if (d.ResetAt is { } reset) b.Append($"<p><b>Période active depuis le {reset:dd/MM/yyyy à HH:mm}</b> (réinitialisation des alertes matérielles). {Diagnosis.Plural(d.Archived, "élément antérieur archivé", "éléments antérieurs archivés")} : consultables, sans effet sur ce diagnostic. Les problèmes encore signalés par les composants restent affichés.</p>");
        if (d.PeriodWarning != "") b.Append($"<p class=i>{E(d.PeriodWarning)}</p>");
        // Incidents : observations rapprochées, mêmes textes que la fenêtre (IncidentText), tout échappé.
        var cascades = d.Cascades.ToList();
        if (cascades.Count > 0)
        {
            string Name(string key) => d.Components.FirstOrDefault(c => c.Key == key)?.Title ?? (key.StartsWith("disk:", StringComparison.Ordinal) ? "disque absent de cette machine" : key); // jamais de numéro de série brut
            b.Append("<h2>Incidents</h2>").Append($"<p class=m>{E(Counts(d))}</p>");
            foreach (var i in cascades)
            {
                b.Append($"<section><h3>{E(IncidentText.What(i))}</h3><p class=m>{E(IncidentText.Title(i))}, le {i.Start.ToLocalTime():dd/MM/yyyy à HH:mm}. Solidité de l'attribution : {E(i.Attribution)}</p><ul>");
                foreach (var l in IncidentText.Timeline(i)) b.Append($"<li>{E(l)}</li>");
                b.Append("</ul><h4>Ce qu'on sait</h4><ul>").Append(string.Concat(IncidentText.Known(i, d.Coverage, Name).Select(l => $"<li>{E(l)}</li>"))).Append("</ul>");
                b.Append($"<h4>Risque pour vos données</h4><p>{E(IncidentText.Risk(i))}</p>");
                b.Append("<h4>À vérifier en premier</h4><ol>").Append(string.Concat(IncidentText.Checks(i).Select(l => $"<li>{E(l)}</li>"))).Append("</ol>");
                b.Append("<h4>Pourquoi ces événements sont-ils rapprochés ?</h4><ul>").Append(string.Concat(IncidentText.Why(i).Select(l => $"<li>{E(l)}</li>"))).Append("</ul>");
                b.Append("<details><summary>Voir les preuves</summary><ul>").Append(string.Concat(IncidentText.Proofs(i).Select(l => $"<li>{E(l)}</li>"))).Append("</ul></details></section>");
            }
        }
        b.Append("<h2>Composants</h2>");
        foreach (var c in d.Components)
        {
            b.Append($"<section><h3>{E(c.Title)} : <span class='v {c.Verdict}'>{c.VerdictText}</span></h3><ul>");
            foreach (var e in c.Evidence) b.Append($"<li{(e.Effective == 0 ? " class=m" : "")}>{E(e.Display)}{(e.Relief == "" ? "" : $" <i>({E(e.Relief)})</i>")}</li>");
            if (c.Cpu is { } cover) b.Append($"<li>{E(cover.Headline)}</li>").Append(string.Concat(cover.Lines().Select(l => $"<li>{E(l)}</li>")));
            foreach (var p in c.Passed) b.Append($"<li class=m>{E(p)}</li>");
            b.Append("</ul>");
            if (c.Paths.Count > 0) b.Append("<p class=m>Par chemin :</p><ul>").Append(string.Concat(c.Paths.Select(p => $"<li>{E(p)}</li>"))).Append("</ul>");
            if (c.Advice.Count > 0) b.Append("<b>À faire</b><ul>").Append(string.Concat(c.Advice.Select(a => $"<li>{E(a.Text)}</li>"))).Append("</ul>");
            if (c.Next != "") b.Append($"<p>{E(c.Next)}</p>");
            b.Append("</section>");
        }
        b.Append("<h2>Tests effectués</h2>");
        if (results.Count == 0) b.Append("<p>Aucun test effectué pour l'instant.</p>");
        else
        {
            b.Append("<table><tr><th>Date</th><th>Test</th><th>Résultat</th><th>Durée</th><th>Détails</th></tr>");
            foreach (var r in Enumerable.Reverse(results))
                b.Append($"<tr{(d.ResetAt is { } rs && Period.ToUtc(r.Start) <= Period.ToUtc(rs) ? " class=m" : "")}><td>{r.Start:dd/MM HH:mm}</td><td>{E(r.Name)}</td><td>{E(StatusText(r))}{(d.ResetAt is { } ra && Period.ToUtc(r.Start) <= Period.ToUtc(ra) ? " (archivé)" : "")}</td><td>{Diagnosis.Duration(r.Seconds)}</td><td>")
                 .Append(string.Join("<br>", r.Errors.Where(e => e.Gpu == null).Take(20).Select(e => E(e.Text)).Concat(r.Errors.Count(e => e.Gpu != null) is var ng and > 0 ? [$"{ng} preuve(s) de carte graphique, détaillées plus bas"] : []).Concat(r.Errors.Count(e => e.Gpu == null) > 20 ? [$"Et {r.Errors.Count(e => e.Gpu == null) - 20} autres"] : []).Concat(CpuText.Notes(r).Select(E)))).Append("</td></tr>");
            b.Append("</table>");
        }
        var cpu = results.Where(r => r.Cpu != null || r.Errors.Any(e => e.Fault != null)).TakeLast(10).Reverse().ToList();
        if (cpu.Count > 0) b.Append("<h2>Détail des tests du processeur</h2>");
        foreach (var r in cpu) CpuText.Html(b, r);
        var gpu = results.Where(r => r.Gpus != null || r.Errors.Any(e => e.Gpu != null)).TakeLast(10).Reverse().ToList();
        if (gpu.Count > 0) b.Append("<h2>Détail des tests des cartes graphiques</h2>");
        foreach (var r in gpu) GpuText.Html(b, r);
        var ram = results.Where(r => r.Ram != null || r.Errors.Any(e => e.Ram != null)).TakeLast(10).Reverse().ToList();
        if (ram.Count > 0) b.Append("<h2>Détail des tests de la mémoire vive</h2>");
        foreach (var r in ram) RamText.Html(b, r);
        var load = results.Where(r => r.Load != null).TakeLast(10).Reverse().ToList();
        if (load.Count > 0) b.Append("<h2>Détail des charges combinées</h2>");
        foreach (var r in load) b.Append($"<h3>{E(r.Name)} · {r.Start:dd/MM HH:mm} · {E(StatusText(r))}</h3><ul>").Append(string.Concat(LoadText.Lines(r).Select(l => $"<li>{E(l)}</li>"))).Append("</ul>");
        var disk = results.Where(r => r.Disk != null || r.Errors.Any(e => e.Disk != null)).TakeLast(10).Reverse().ToList();
        if (disk.Count > 0) b.Append("<h2>Détail des supports de stockage</h2>");
        foreach (var r in disk)
        {
            b.Append($"<h3>{E(r.Name)} · {r.Start:dd/MM HH:mm} · {E(StatusText(r))}</h3><ul>");
            foreach (var l in DiskText.Lines(r)) b.Append($"<li>{E(l)}</li>");
            b.Append("</ul>");
        }
        var board = results.Where(r => r.Board != null).TakeLast(5).Reverse().ToList();
        if (board.Count > 0) b.Append("<h2>Carte mère et interconnexions</h2><p class=m>Aucune mesure de tension, d'étage d'alimentation ou de piste : seuls les chemins observables par le système sont décrits ou sollicités.</p>");
        foreach (var r in board)
        {
            b.Append($"<h3>{E(r.Name)} · {r.Start:dd/MM HH:mm} · {E(StatusText(r))}</h3><ul>");
            foreach (var l in BoardText.Lines(r.Board!)) b.Append($"<li>{E(l)}</li>");
            b.Append("</ul>");
        }
        b.Append("<h2>Configuration</h2><table>");
        foreach (var (k, v) in Config(sys)) b.Append($"<tr><td>{E(k)}</td><td>{E(v)}</td></tr>");
        b.Append("</table><p class=m>Un test réussi ne prouve pas qu'un composant est sain : certaines pannes n'apparaissent qu'après des heures ou dans des conditions précises.</p></body></html>");
        return Mask.Paths(b.ToString());
    }

    public static List<(string, string)> Config(SystemInfo s)
    {
        var l = new List<(string, string)>
        {
            ("Processeur", $"{s.Cpu}, {s.Cores.Count} cœurs, microcode 0x{s.Microcode:X}"),
            ("Mémoire", s.Ram == "" ? $"{s.RamBytes >> 30} Go" : s.Ram),
            ("Carte mère", $"{s.Board}, BIOS {s.Bios}"),
            ("Windows", s.Windows),
        };
        if (s.GpuCards is { Count: > 0 } cards)
            l.AddRange(cards.Select(c => ("Carte graphique", c.Available
                ? $"{c.Name} ({c.Kind}), pilote {GpuText.Clean(c.Driver, 80)}, {(c.GlobalBytes > 0 ? GpuText.Size(c.GlobalBytes) : "mémoire inconnue")}, {c.OpenCl}, repère {c.Id}" + (c.Reliable ? "" : $" ; {c.IdentityNote}")
                : $"{c.Name} : non testable. {c.Reason}")));
        else l.AddRange(s.Gpus.Select(g => ("Carte graphique", g)));
        if (s.GpuNote != "") l.Add(("Détection des cartes graphiques", GpuText.Clean(s.GpuNote)));
        // Valeur absente : « inconnue », jamais 0. Aucun numéro de série.
        static string U<T>(T? v, string unit = "") where T : struct => v is { } x ? $"{x}{unit}" : "inconnue";
        l.AddRange(s.Disks.Select(d => ("Disque " + d.Number, $"{d.Title}, {d.Size / 1e9:F0} Go, micrologiciel {(d.Firmware == "" ? "inconnu" : d.Firmware)}, bus {d.BusName}, type {(d.Media == "inconnu" ? "non déclaré" : d.Media)}" +
            (d.Nvme is { } n ? $", température {U(n.TemperatureC, " °C")}, usure {U(n.UsedPct, " %")}, erreurs d'intégrité {U(n.MediaErrors)}, coupures brutales {U(n.UnsafeShutdowns)}" : "")
            + (d.Mapping != "" ? $" ; {d.Mapping}" : "") + (d.HealthNote != "" ? $" ; informations absentes : {d.HealthNote}" : ""))));
        l.AddRange(Topology.Describe(s.Devices, s.Disks).Select(t => ("Liaisons (lecture passive)", t)));
        return l;
    }
}
