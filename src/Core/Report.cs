// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Net;
using System.Text;
using Saumon.Core.Reports;

namespace Saumon.Core;

public static class Report
{
    public static string StatusText(TestStatus s) => s switch
    {
        TestStatus.Ok => "Réussi",
        TestStatus.Errors => "Erreurs",
        TestStatus.Crashed => "Test planté",
        TestStatus.PcCrash => "Coupé, puis Windows a redémarré",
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
    /// Durée affichée avec un essai : la dernière activité connue pour un essai coupé, jamais l'heure de l'arrêt.
    public static string Length(TestResult r) => RecoveredText.Cut(r) ? $"coupé, dernière activité connue à {RecoveredText.After(r.Seconds)}" : Diagnosis.Duration(r.Seconds);

    /// Comptes séparés : incidents, comparaisons fausses vérifiées, sessions de test indépendantes.
    public static string Counts(Diagnosis d) => $"{Diagnosis.Plural(d.Incidents.Count, "incident")} · {IncidentText.Verified(d.FalseComparisons, d.FalseData)} · {Diagnosis.Plural(d.IndependentSessions, "session de test concernée", "sessions de test concernées")}";

    /// Ce que la page abrège, et où le lire en entier.
    public static string More(int n, string one, string many) => $"Et {Diagnosis.Plural(n, one, many)}, en détail dans le rapport JSON qui porte le même identifiant.";

    /// demo : rapport de démonstration, sur données fictives, marqué comme tel en tête de page.
    public static string Html(SystemInfo sys, Diagnosis d, List<TestResult> results, string? demo = null, string missing = "") => Html(ReportSnapshot.Take(sys, d, results, d.Live == null, missing, demo));

    /// Page seule, lisible hors ligne et imprimable. Elle part de la même photo que le JSON : aucune lecture de Windows ici.
    public static string Html(ReportSnapshot s)
    {
        var (d, results, top, demo, missing) = (s.D, s.Results, s.Top, s.Demo, s.Missing);
        var b = new StringBuilder();
        static string E(string s) => WebUtility.HtmlEncode(s);
        b.Append("""
            <!DOCTYPE html><html lang="fr"><head><meta charset="utf-8"><meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Saumon-TestHardware, rapport</title><style>
            body{font:16px/1.5 "Segoe UI",sans-serif;max-width:860px;margin:40px auto;padding:0 20px;color:#22262b;background:#fff}
            h1{font-size:26px;margin:0}h2{font-size:20px;margin:36px 0 12px}h3{font-size:17px;margin:0}section{border-top:1px solid #d9dde2;padding:16px 0}
            .v{font-weight:600}.Faulty{color:#b3261e}.Suspect{color:#9a5b00}.Watch{color:#6b6200}.Clean{color:#1d6b3a}.Untested{color:#5b6570}
            table{border-collapse:collapse;width:100%}td,th{text-align:left;vertical-align:top;padding:6px 12px 6px 0;border-bottom:1px solid #e6e9ec}ul{margin:8px 0;padding-left:22px}h4{margin:16px 0 4px}p{margin:6px 0}
            .i{border-left:3px solid #b3261e;padding:4px 12px;margin:12px 0}.f{border-left:3px solid #9a5b00;padding:4px 12px;margin:12px 0}pre{white-space:pre-wrap;overflow-wrap:anywhere;background:#f3f5f7;padding:8px;margin:6px 0}summary{cursor:pointer;margin:8px 0}.m{color:#5b6570}td{overflow-wrap:anywhere}
            @media print{body{max-width:none;margin:0;padding:0;font-size:11pt}tr,.i,.f{break-inside:avoid}h2,h3,h4{break-after:avoid}details::details-content{content-visibility:visible!important;block-size:auto!important}}
            </style></head><body>
            """);
        if (demo != null) b.Append($"<p class=i><b>Démonstration</b> · {E(demo)} Données fictives : aucun matériel réel n'est décrit.</p>");
        if (missing != "") b.Append($"<p class=f><b>Rapport incomplet.</b> {E(missing)}</p>");
        if (s.TraceNote != "") b.Append($"<p class=f><b>{(s.Trace == TraceState.Active ? "Test en cours." : s.Trace == TraceState.Interrupted ? "Test interrompu." : "Test à l'état incertain.")}</b> {E(s.TraceNote)}</p>");
        // Même tête de résultat que la fenêtre : fait, première précaution, limites. Puis le bilan et le détail.
        b.Append($"<h1>{E(top.Fact)}</h1>");
        if (top.Detail != "") b.Append($"<p>{E(top.Detail)}</p>");
        if (top.First != "") b.Append($"<p class=f><b>{E(top.First)}</b></p>");
        if (top.Also.Count > 0) b.Append("<p>À garder à l'œil aussi :</p><ul>").Append(string.Concat(top.Also.Select(a => $"<li>{E(a)}</li>"))).Append("</ul>");
        b.Append($"<table><tr><th>Exécution</th><td>{E(top.Execution)}</td></tr><tr><th>Couverture</th><td>{E(top.Coverage)}</td></tr><tr><th>Preuve</th><td>{E(top.Proof)}</td></tr><tr><th>Portée</th><td>{E(top.Scope)}</td></tr></table>");
        b.Append($"<p class=m>{(top.Fact == d.Headline ? "" : E($"Bilan : {d.Headline}. "))}Saumon-TestHardware {E(s.App)}, rapport du {s.Utc.ToLocalTime():dd/MM/yyyy HH:mm}. Périmètre : {E(s.ScopeText)}{(s.FromUtc is { } from ? $", depuis le {from.ToLocalTime():dd/MM/yyyy HH:mm}" : "")}, {E(Diagnosis.Plural(results.Count, "test"))}. Identifiant du rapport : {E(s.Id)}, le même dans le rapport JSON du même export.</p>");
        if (s.Plan is { } plan) Applied(b, s, plan);
        // Test coupé : ce qui est sûr, ce qui est retrouvé et ce qui manque, avant tout le reste.
        var broken = s.Cut.ToList();
        foreach (var r in broken.Take(3))
        {
            var found = r.Errors.Where(Proofs.Verified).ToList();
            b.Append($"<section class=f><h2>Test interrompu : {E(r.Name)}, lancé le {r.Start:dd/MM/yyyy à HH:mm}</h2><p>{E(RecoveredText.Fact(r))}.</p><ul>").Append(string.Concat(RecoveredText.Lines(r).Select(l => $"<li>{E(l)}</li>"))).Append("</ul>");
            if (found.Count > 0) b.Append("<h4>Écarts retrouvés</h4><ul>").Append(string.Concat(found.Take(5).Select(e => $"<li>{E(e.Text)}</li>"))).Append(found.Count > 5 ? $"<li>{E(More(found.Count - 5, "autre écart", "autres écarts"))}</li>" : "").Append("</ul>");
            b.Append("<p><b>Ce que cela ne dit pas :</b> une coupure ne prouve aucune panne, et un écart conservé ne désigne pas à lui seul la pièce en cause. Aucun test n'est relancé tout seul.</p></section>");
        }
        if (broken.Count > 3) b.Append($"<p>{E(More(broken.Count - 3, "autre test interrompu", "autres tests interrompus"))}</p>");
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
                b.Append($"<tr{(d.ResetAt is { } rs && Period.ToUtc(r.Start) <= Period.ToUtc(rs) ? " class=m" : "")}><td>{r.Start:dd/MM HH:mm}</td><td>{E(r.Name)}</td><td>{E(StatusText(r))}{(d.ResetAt is { } ra && Period.ToUtc(r.Start) <= Period.ToUtc(ra) ? " (archivé)" : "")}</td><td>{E(Length(r))}</td><td>")
                 .Append(string.Join("<br>", RecoveredText.Lines(r).Select(E).Concat(r.Errors.Where(e => e.Gpu == null).Take(20).Select(e => E(e.Text)).Concat(r.Errors.Count(e => e.Gpu != null) is var ng and > 0 ? [$"{ng} preuve(s) de carte graphique, détaillées plus bas"] : []).Concat(r.Errors.Count(e => e.Gpu == null) > 20 ? [E(More(r.Errors.Count(e => e.Gpu == null) - 20, "autre erreur", "autres erreurs"))] : []).Concat(CpuText.Notes(r).Select(E))))).Append("</td></tr>");
            b.Append("</table>");
        }
        // Les derniers essais de chaque sorte ; le nombre de ceux qui restent est toujours dit.
        List<TestResult> Latest(Func<TestResult, bool> of, string title, int most = 10)
        {
            var all = results.Where(of).ToList();
            if (all.Count > 0) b.Append($"<h2>{E(title)}</h2>");
            if (all.Count > most) b.Append($"<p class=m>Les {most} derniers tests. {E(More(all.Count - most, "test plus ancien", "tests plus anciens"))}</p>");
            return [.. all.TakeLast(most).Reverse()];
        }
        var cpu = Latest(r => r.Cpu != null || r.Errors.Any(e => e.Fault != null), "Détail des tests du processeur");
        foreach (var r in cpu) CpuText.Html(b, r);
        var gpu = Latest(r => r.Gpus != null || r.Errors.Any(e => e.Gpu != null), "Détail des tests des cartes graphiques");
        foreach (var r in gpu) GpuText.Html(b, r);
        var ram = Latest(r => r.Ram != null || r.Errors.Any(e => e.Ram != null), "Détail des tests de la mémoire vive");
        foreach (var r in ram) RamText.Html(b, r);
        var load = Latest(r => r.Load != null, "Détail des charges combinées");
        foreach (var r in load) b.Append($"<h3>{E(r.Name)} · {r.Start:dd/MM HH:mm} · {E(StatusText(r))}</h3><ul>").Append(string.Concat(LoadText.Lines(r).Select(l => $"<li>{E(l)}</li>"))).Append("</ul>");
        var disk = Latest(r => r.Disk != null || r.Errors.Any(e => e.Disk != null), "Détail des supports de stockage");
        foreach (var r in disk)
        {
            b.Append($"<h3>{E(r.Name)} · {r.Start:dd/MM HH:mm} · {E(StatusText(r))}</h3><ul>");
            foreach (var l in DiskText.Lines(r)) b.Append($"<li>{E(l)}</li>");
            if (r.Errors.Count(e => e.Disk != null) is var nd and > 5) b.Append($"<li>{E(More(nd - 5, "autre écart", "autres écarts"))}</li>");
            b.Append("</ul>");
        }
        var board = Latest(r => r.Board != null, "Carte mère et interconnexions", 5);
        if (board.Count > 0) b.Append("<p class=m>Aucune mesure de tension, d'étage d'alimentation ou de piste : seuls les chemins observables par le système sont décrits ou sollicités.</p>");
        foreach (var r in board)
        {
            b.Append($"<h3>{E(r.Name)} · {r.Start:dd/MM HH:mm} · {E(StatusText(r))}</h3><ul>");
            foreach (var l in BoardText.Lines(r.Board!)) b.Append($"<li>{E(l)}</li>");
            b.Append("</ul>");
        }
        b.Append("<h2>Configuration</h2><table>");
        foreach (var (k, v) in s.Config) b.Append($"<tr><td>{E(k)}</td><td>{E(v)}</td></tr>");
        b.Append("</table><p class=m>Un test réussi ne prouve pas qu'un composant est sain : certaines pannes n'apparaissent qu'après des heures ou dans des conditions précises.</p></body></html>");
        return Mask.Paths(b.ToString());
    }

    /// Campagne lancée sans interface : plan réellement appliqué, et ce qui n'a pas été lancé.
    static void Applied(StringBuilder b, ReportSnapshot s, AppliedPlan plan)
    {
        static string E(string t) => WebUtility.HtmlEncode(t);
        b.Append($"<section><h2>Campagne demandée</h2><p>{E(plan.EndingText)}</p><table><tr><th>Test</th><th>Durée prévue</th><th>Résultat</th></tr>");
        foreach (var x in plan.Steps)
            b.Append($"<tr><td>{E(x.Title)}{((x.Label == "" ? x.Profile : x.Label) is { Length: > 0 } name ? $" ({E(name)})" : "")}</td><td>{E(Diagnosis.Duration(x.Seconds))}</td><td>{E(x.Run != null && s.Results.FirstOrDefault(r => r.Run == x.Run) is { } r ? $"{StatusText(r)}, {Length(r)}" : $"Non lancé{(x.Why == "" ? "" : $" : {x.Why}")}")}</td></tr>");
        b.Append($"</table><p class=m>Durée maximale de la campagne : {E(Diagnosis.Duration(plan.TimeoutSeconds))}. Écritures de test sur un disque : {(plan.DiskWrites ? "autorisées" : "interdites")}. Charge combinée : {(plan.CombinedLoad ? "autorisée" : "interdite")}. Arrêt au premier écart vérifié : {(plan.StopOnVerified ? "oui" : "non")}.</p></section>");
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
