// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Globalization;
using System.Net;
using System.Text;

namespace Saumon.Core;

/// Met un résultat du test processeur en phrases, pour l'écran comme pour le rapport.
public static class CpuText
{
    static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
    public static string Number(long n) => n.ToString("N0", Fr);

    static string During(string phase) => phase switch
    {
        "Un cœur à la fois" => "pendant le travail d'un seul cœur", "Un fil par cœur" or "Tous les fils" => "pendant la charge de tous les cœurs",
        "Caches, échanges et charges mixtes" => "pendant les échanges et les charges mixtes", "Transitions entre charge et repos" => "pendant une alternance de charge et de repos",
        "Retour à un seul cœur" => "pendant le retour en charge légère", "Charge soutenue" => "pendant la charge soutenue", "Rejeu" => "pendant un rejeu", _ => "pendant les contrôles de départ",
    };

    static string Lower(string s) => s.Length == 0 ? s : char.ToLower(s[0], Fr) + s[1..];

    /// La conclusion, compréhensible sans connaissance technique.
    public static string Conclusion(TestResult r)
    {
        var f = r.Errors.FirstOrDefault(e => e.Fault != null)?.Fault;
        if (f != null)
        {
            long n = Math.Max(r.Cpu?.Faults ?? 0, r.Errors.Count(e => e.Key == "cpu"));
            var b = new StringBuilder(f.Origin == CpuFault.Injection ? "Simulation : " : "");
            string where = f.Located ? $"sur le {Lower(f.Where)}" : f.Partner != "" ? $"dans un {Lower(f.Where)}" : "sur un cœur non identifié";
            b.Append(n > 1 ? $"{Number(n)} erreurs de calcul ont été observées, la première {where}, {During(f.Phase)}. " : $"{(b.Length > 0 ? "une" : "Une")} erreur de calcul a été observée {where}, {During(f.Phase)}. ");
            static char Seen(string s) => s.StartsWith("réussi", StringComparison.Ordinal) ? '+' : s.StartsWith("échec", StringComparison.Ordinal) ? '-' : '?';
            string here = f.Located ? " sur ce cœur" : "";
            b.Append((Seen(f.Same), Seen(f.Witness)) switch
            {
                ('+', '+') => "Refait ensuite, le même calcul a réussi sur ce cœur comme sur un autre : l'erreur est intermittente. ",
                ('+', '-') => "Refait ensuite, le même calcul a réussi sur ce cœur mais échoué sur un autre. ",
                ('+', _) => "Refait ensuite, le même calcul a réussi : l'erreur est intermittente. ",
                ('-', '+') => $"Le même calcul a de nouveau échoué{here}, et il réussit sur un autre cœur. ",
                ('-', '-') => $"Le même calcul a de nouveau échoué{here}, et il échoue aussi sur un autre cœur. ",
                ('-', _) => $"Le même calcul a de nouveau échoué{here}. ",
                _ => "Le calcul n'a pas pu être refait. ",
            });
            b.Append(f.Partner != "" ? "Rien n'indique lequel des deux cœurs est en cause, ni si c'est la mémoire." : "Ce résultat seul ne permet pas d'isoler la cause matérielle.");
            return b.ToString();
        }
        if (r.Cpu is not { } s) return "";
        return r.Status switch
        {
            TestStatus.Ok when s.Mode == "full" => $"Aucune erreur de calcul, et tout ce qui était prévu a été vérifié sur {Diagnosis.Plural(s.Cores.Count, "cœur")}.",
            TestStatus.Stopped => "Test arrêté avant la fin : il ne compte pas.",
            TestStatus.Skipped when r.Windows?.Any(e => Related(r, e)) == true => "Aucune erreur de calcul, mais Windows a relevé un incident matériel pendant le test.",
            TestStatus.Skipped => "Test non concluant : tout ce qui était prévu n'a pas pu être vérifié. Aucune erreur de calcul relevée.",
            _ => s.Faults == 0 ? "Aucune erreur de calcul du processeur." : "Des erreurs de calcul ont été relevées.",
        };
    }

    /// Incident qui concerne ce que le test sollicitait : lui seul empêche la validation.
    static bool Related(TestResult r, HwEvent e) => e.Key == r.Key || r.Cpu != null && e.Key == "cpu" || r.Gpus != null && e.Key.Split(':')[0] == "gpu";

    const string Unread = "Journal de Windows illisible";
    public const string NoTemperature = "Température CPU non mesurée.";

    /// Ce que le journal de Windows permet de dire de ce test. Un journal absent ou une ancienne version ne vaut jamais « aucun incident ».
    public static string Incidents(TestResult r)
    {
        int related = r.Windows?.Count(e => Related(r, e)) ?? 0, other = (r.Windows?.Count ?? 0) - related;
        var seen = new List<string>();
        if (related > 0) seen.Add(Diagnosis.Plural(related, "incident matériel relevé pendant ce test", "incidents matériels relevés pendant ce test"));
        if (other > 0) seen.Add(Diagnosis.Plural(other, "incident relevé sans lien avec ce test", "incidents relevés sans lien avec ce test"));
        string found = string.Join(", ", seen);
        // Les versions précédentes notaient seulement un journal illisible, en toutes lettres.
        bool? readable = r.WindowsReadable ?? (r.Notes.Any(n => n.StartsWith(Unread, StringComparison.Ordinal)) ? false : null);
        return "Incidents Windows : " + readable switch
        {
            true => found == "" ? "aucun relevé pendant ce test." : found + ".",
            false => (found == "" ? "" : found + " ; ") + "non vérifiables, le journal de Windows était illisible. Des incidents peuvent manquer.",
            null => (found == "" ? "" : found + " ; ") + "l'état du journal n'a pas été enregistré avec ce résultat. Des incidents peuvent manquer.",
        };
    }

    /// Notes du test, sans celle que la ligne « Incidents Windows » dit déjà.
    public static IEnumerable<string> Notes(TestResult r) => Observed(r) ? r.Notes.Where(n => !n.StartsWith(Unread, StringComparison.Ordinal)) : r.Notes;
    static bool Observed(TestResult r) => r.Cpu != null || r.Key == "cpu";

    public static string Times(TestResult r) => r.Cpu is not { } s ? "" :
        $"Durée prévue {Diagnosis.Duration(s.Planned)}, réelle {Exact(s.Elapsed)}, comptée {(r.Key == "cpu" ? Diagnosis.Duration(Diagnosis.Counted(r)) : "pour l'alimentation seulement")}.";
    static string Exact(double s) => s < 90 ? s.ToString("0.0", Fr) + " s" : $"{(int)s / 60} min {(int)s % 60:D2} s";

    public static string Coverage(CpuSummary s)
    {
        int n = s.Cores.Count, families = s.Families.Count(f => f.State != CpuSummary.NotApplicable);
        string solo = s.Mode == "full" ? $"{s.Cores.Count(c => c.Solo > 0)} cœurs sur {n} vérifiés seuls, {s.Cores.Count(c => c.Return > 0)} revus après la charge, " : "";
        return $"Couverture : {solo}{s.Cores.Count(c => c.Together > 0)} sur {n} en charge commune, {s.Families.Count(f => f.Blocks > 0)} familles de calculs sur {families}, {Number(s.Blocks)} blocs vérifiés, {Number(s.Cycles)} {(s.Cycles > 1 ? "cycles" : "cycle")} de charge et de repos.";
    }

    /// Calculs, incidents Windows et température, puis durée, couverture et limites, dans cet ordre.
    public static IEnumerable<string> Lines(TestResult r)
    {
        if (Conclusion(r) is { Length: > 0 } c) yield return c;
        if (Observed(r))
        {
            yield return Incidents(r);
            yield return NoTemperature;
        }
        if (r.Cpu is not { } s) yield break;
        yield return Times(r);
        yield return Coverage(s);
        foreach (var m in s.Missing) yield return "Non vérifié : " + m;
        foreach (var l in s.Limits) yield return "Limite : " + Lower(l);
        if (s.Omitted > 0) yield return $"{Number(s.Omitted)} erreurs supplémentaires comptées sans être détaillées.";
    }

    public static IEnumerable<string> Incident(CpuFault f)
    {
        yield return $"{f.Where} · {f.Name} · {f.Work}" + (f.Origin == CpuFault.Divergence ? "" : $" · {f.Origin}");
        yield return $"Attendu {f.Expected} · obtenu {f.Obtained}" + (f.Xor == "" ? "" : $" · écart XOR {f.Xor}") + $" ({f.Kind}{(f.Place == "" ? "" : ", " + f.Place)})";
        yield return $"{f.Phase}, après {Exact(f.At)}, {Diagnosis.Plural(f.Threads, "fil actif", "fils actifs")}. Groupe {f.Group}, processeur logique {f.Logical} demandé, {f.SeenGroup}:{f.SeenLogical} observé, rang SMT {f.Rank}" + (f.Partner == "" ? "." : $", partenaire {f.Partner}.");
        yield return $"Rejeu sur la même cible : {f.Same}. Témoin{(f.WitnessWhere == "" ? "" : $" ({f.WitnessWhere})")} : {f.Witness}.";
        yield return $"{f.Profile}, session {f.Session}, graine {f.Seed}, bloc {f.Block}, {f.Kernel}, chemin {f.Path}, moteur {f.Engine}.";
    }

    /// Détail d'un passage pour le rapport. Toute valeur est échappée.
    public static void Html(StringBuilder b, TestResult r)
    {
        static string E(string s) => WebUtility.HtmlEncode(s);
        b.Append($"<section><h3>{E(r.Name)}, {r.Start:dd/MM/yyyy HH:mm} : {E(Report.StatusText(r))}</h3>");
        foreach (var l in Lines(r)) b.Append($"<p>{E(l)}</p>");
        var faults = r.Errors.Where(e => e.Fault != null).Select(e => e.Fault!).ToList();
        foreach (var f in faults)
        {
            b.Append("<div class=i>").Append(string.Join("<br>", Incident(f).Select(E)));
            b.Append(f.Arguments.Length == 0 ? "<br>Cible incertaine : ce calcul ne peut pas être refait à l'identique." : $"<br>Pour refaire ce calcul : bouton « {E(Proofs.ReplayLabel(new TestError("cpu", "") { Fault = f }))} » dans l'onglet « Historique » de l'application. Données : noyau {E(f.Kernel)}, chemin {E(f.Path)}, graine {f.Seed}, bloc {f.Block}, processeur logique {f.Logical} du groupe {f.Group}.").Append("</div>");
        }
        if (faults.Count > 0) b.Append("<p class=m>Un rejeu refait le même calcul avec les mêmes données sur la même cible. Il ne garantit ni la fréquence, ni la température, ni l'état électrique d'origine.</p>");
        if (r.Cpu is { } s)
        {
            void Table(string title, string[] head, IEnumerable<string[]> rows)
            {
                b.Append($"<h4>{E(title)}</h4><table><tr>").Append(string.Concat(head.Select(h => $"<th>{E(h)}</th>"))).Append("</tr>");
                foreach (var row in rows) b.Append("<tr>").Append(string.Concat(row.Select(c => $"<td>{E(c)}</td>"))).Append("</tr>");
                b.Append("</table>");
            }
            b.Append($"<details{(faults.Count > 0 ? " open" : "")}><summary>Détail par phase, famille et cœur</summary>");
            Table("Phases", ["Phase", "Prévu", "Réel", "Blocs vérifiés", "Écarts", "État"], s.Phases.Select(p => new[] { p.Name, Exact(p.Planned), Exact(p.Actual), Number(p.Blocks), Number(p.Faults), p.State }));
            Table("Familles de calculs", ["Famille", "Blocs vérifiés", "Chemins exécutés", "État"], s.Families.Select(f => new[] { f.Name, Number(f.Blocks), f.Paths, f.State }));
            Table("Cœurs", ["Cœur", "Seul", "En charge commune", "Après la charge", "Écarts", "État"], s.Cores.Select(c => new[] { c.Label, Number(c.Solo), Number(c.Together), Number(c.Return), Number(c.Faults), c.State }));
            b.Append($"<p class=m>Moteur {E(s.Engine)}, session {E(s.Session)}, graine {s.Seed}, fin : {E(s.End)}. Tampons {s.BufferBytes >> 20} Mio, pic mémoire du processus {s.PeakBytes >> 20} Mio.</p></details>");
        }
        b.Append("</section>");
    }
}
