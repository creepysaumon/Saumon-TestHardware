// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Globalization;
using System.Net;
using System.Text;

namespace Saumon.Core;

/// Met un résultat du test graphique en phrases : d'abord un résumé accessible, puis les preuves, identiques à l'écran et dans le rapport.
public static class GpuText
{
    static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
    public static string Number(long n) => n.ToString("N0", Fr);
    public static string Size(long b) => b >= 1L << 30 ? (b / (double)(1L << 30)).ToString("0.0", Fr) + " Gio" : b >= 1L << 20 ? $"{b >> 20} Mio" : $"{Number(b)} octets";
    public static string Exact(double s) => s < 90 ? s.ToString("0.0", Fr) + " s" : $"{(int)s / 60} min {(int)s % 60:D2} s";
    /// Texte venu du pilote : borné, sans caractère de contrôle.
    public static string Clean(string s, int max = 600) { var t = new string(s.Where(c => !char.IsControl(c) || c == ' ').ToArray()); return t.Length > max ? t[..max] + " […]" : t; }

    public static string Short(GpuSummary s) =>
        s.Faults > 0 ? $"{Number(s.Faults)} comparaison(s) fausse(s), {s.End}"
        : s.Mode == "replay" ? $"rejeu {s.End}, aucun écart"
        : s.Complete ? $"{s.Profile} terminé sans écart" + (s.Memory.DistinctBytes > 0 ? $", {Size(s.Memory.DistinctBytes)} de mémoire relus et comparés" : "")
        : $"non concluant ({s.End})" + (s.Missing.Count > 0 ? " : " + Clean(s.Missing[0], 200) : "");

    static string Where(GpuFault f) => f.Kind switch
    {
        "mémoire" => $"lors de la relecture du motif « {f.Pattern} »" + (f.Inverted ? " inversé" : ""),
        "transfert" => $"lors d'un {f.Direction}",
        "copie" => "lors d'une copie entre deux tampons de la carte",
        _ => $"dans un calcul ({f.Kernel})",
    };

    static string Lower(string s) => s.Length == 0 ? s : char.ToLower(s[0], Fr) + s[1..];

    public static string Title(TestResult r)
    {
        var s = r.Gpus?.FirstOrDefault();
        string card = s?.Target.Title ?? r.Title;
        string state = r.Status switch
        {
            TestStatus.Ok => "réussi", TestStatus.Errors => "écarts relevés", TestStatus.Stopped => "arrêté", TestStatus.Crashed => "interrompu anormalement",
            TestStatus.PcCrash => "interrompu par un arrêt du PC", TestStatus.AppCrash => "interrompu par un arrêt de l'application", _ => "non concluant",
        };
        return $"{card} · {s?.Profile ?? r.Profile ?? "profil inconnu"} {state} après {Exact(s?.Elapsed ?? r.Seconds)}";
    }

    /// Conclusion compréhensible sans connaissance technique.
    public static string Conclusion(TestResult r)
    {
        var s = r.Gpus?.FirstOrDefault();
        var faults = r.Errors.Where(e => e.Gpu != null).Select(e => e.Gpu!).OrderBy(f => f.At).ToList();
        if (faults.Count > 0)
        {
            var f = faults[0];
            long n = Math.Max(s?.Faults ?? 0, faults.Sum(x => x.Count));
            var b = new StringBuilder(f.Origin == CpuFault.Injection ? "Simulation : " : "");
            string diff = f.Bits == 1 ? "une différence de 1 bit" : $"une différence de {f.Bits} bits";
            b.Append(n > 1 ? $"{Number(n)} comparaisons fausses ont été relevées. La première : {diff} {Where(f)}. " : $"{(b.Length > 0 ? diff : char.ToUpper(diff[0], Fr) + diff[1..])} a été observée {Where(f)}. ");
            if (f.Kind == "mémoire" && s != null)
                b.Append($"Le contrôle a porté sur {Size(s.Memory.DistinctBytes)} de mémoire logique distincte" + (s.Target.GlobalBytes > 0 ? $". La carte expose {Size(s.Target.GlobalBytes)}" : "") + ". Le test ne permet pas de localiser une puce physique. " + (s.Target.Shared == true ? "Sur une carte intégrée, cette mémoire est la mémoire vive partagée avec le processeur : l'écart peut venir de la mémoire vive, de la carte ou du pilote, pas d'une mémoire vidéo dédiée. " : ""));
            else if (f.Kind is "transfert" or "copie")
                b.Append(s?.Target.Shared == true
                    ? "Sur une carte intégrée, ces échanges passent par la mémoire partagée avec le processeur : l'écart peut venir de la carte, de la mémoire vive ou du pilote. "
                    : "Un aller-retour ne dit pas dans quel sens l'altération s'est produite : cela seul ne prouve pas une panne du bus de la carte. ");
            else b.Append("Le calcul a été comparé à un résultat obtenu par le processeur. L'élément désigné est logique : il ne désigne pas une unité physique de la carte. ");
            if (r.Status is TestStatus.Crashed or TestStatus.PcCrash || s?.End is GpuSummary.Lost) b.Append("L'observation reste valable même si le test s'est arrêté ensuite. ");
            if (s?.End == GpuSummary.BadReference) b.Append("Ensuite, la référence calculée par le processeur a varié sans majorité : la suite du test n'a pas pu être jugée, le test est incomplet. ");
            b.Append("Aucun temps de validation n'a été ajouté.");
            return b.ToString();
        }
        if (s == null)
            return r.Status switch
            {
                TestStatus.Ok => "Test d'une version précédente : réussi, mais son périmètre exact n'est pas connu.",
                TestStatus.PcCrash => $"Le PC s'est arrêté pendant ce test, à l'étape « {r.LastStep} ».",
                TestStatus.AppCrash => $"L'application s'est arrêtée pendant ce test, à l'étape « {r.LastStep} ». Rien n'est compté.",
                TestStatus.Crashed => $"Le processus de test s'est arrêté anormalement pendant « {r.LastStep} », sans résultat faux observé.",
                TestStatus.Stopped => "Test arrêté avant la fin : rien n'est compté.",
                _ => "Test non concluant : aucun bilan de la carte n'a été reçu.",
            };
        bool graphics = r.Windows?.Any(w => w.Key == "gpu") == true;
        return r.Status switch
        {
            TestStatus.Ok => $"Aucun écart : tout ce que prévoyait le profil a été vérifié sur cette carte, sur {Size(s.Memory.DistinctBytes)} de mémoire logique distincte.",
            TestStatus.Stopped => $"Test arrêté pendant « {s.LastStep} » : rien n'est compté.",
            TestStatus.Crashed => $"Le processus de test s'est arrêté anormalement pendant « {r.LastStep} », sans résultat faux observé. Test non concluant.",
            TestStatus.PcCrash => $"Le PC s'est arrêté pendant ce test, à l'étape « {r.LastStep} ».",
            _ when s.End == GpuSummary.Lost || graphics => $"Aucun résultat faux n'a été observé, mais {(graphics ? "Windows signale un incident du système graphique pendant le test (réinitialisation du pilote ?)" : "la carte ou son pilote a cessé de répondre")}. Incident du système graphique : test non concluant.",
            _ when s.Mode == "burn" => "Charge de calcul pour le test d'alimentation : elle ne compte pas pour la carte.",
            _ when s.Mode == "link" => "Transferts et calcul pour le parcours carte mère : ils ne comptent pas pour la carte.",
            _ => "Test non concluant : " + (s.Missing.Count > 0 ? Lower(Clean(s.Missing[0], 300)) : "tout ce qui était prévu n'a pas été vérifié") + ".",
        };
    }

    public static string Times(TestResult r) => r.Gpus?.FirstOrDefault() is not { } s ? "" :
        $"Charge prévue {Diagnosis.Duration(s.Planned)}, réelle {Exact(s.Elapsed)}, comptée {(s.Mode == "full" && r.Key.StartsWith("gpu", StringComparison.Ordinal) ? Diagnosis.Duration(Diagnosis.Counted(r)) : "pour rien")}. " +
        $"À part : détection {Exact(s.Detect)}, compilation {Exact(s.Compile)}, fermeture {Exact(s.Close)}" + (s.StopLatency is { } l ? $", arrêt pris en compte en {Exact(l)}" : "") + ".";

    public static string Coverage(GpuSummary s)
    {
        var m = s.Memory;
        var b = new StringBuilder();
        if (m.TargetBytes > 0 || m.PeakBytes > 0)
            b.Append($"Mémoire : {Size(m.TargetBytes)} visés, pic obtenu {Size(m.PeakBytes)}, {Size(m.DistinctBytes)} de plage logique distincte relue et comparée, {Size(m.CheckedBytes)} comparés au total par la carte, {Size(m.CpuCheckedBytes)} relus par le processeur, {m.Passes} passe(s) complète(s), bit mobile sur {m.BitPositions} position(s) sur 64{(m.BitPositions >= 64 ? " (balayage complet)" : " (rotation partielle)")}. ");
        if (s.RoundTrips > 0) b.Append($"Transferts : {Number(s.RoundTrips)} allers-retours comparés, {Size(s.TransferBytes)} échangés. ");
        int run = s.Families.Count(f => f.Blocks > 0);
        b.Append($"Familles de contrôle exécutées : {run} sur {s.Families.Count}.");
        return b.ToString();
    }

    /// Conclusion, durées, couverture, manques et limites, dans cet ordre.
    public static IEnumerable<string> Lines(TestResult r)
    {
        yield return Conclusion(r);
        if (r.Gpus is not { Count: > 0 } all) yield break;
        var s = all[0];
        yield return Times(r);
        yield return Coverage(s);
        foreach (var m in s.Missing) yield return "Non vérifié : " + Clean(m);
        foreach (var l in s.Limits) yield return "Limite : " + Lower(Clean(l));
        if (s.Omitted > 0) yield return $"{Number(s.Omitted)} preuves supplémentaires comptées sans être détaillées.";
        if (r.Sensors is { } x) yield return Sensors(x);
    }

    public static string Sensors(GpuSensors x) => x.Samples == 0 ? $"Mesures de la carte : indisponibles ({x.Source})."
        : $"Mesures de la carte ({x.Source}, {x.Samples} relevés) : température max {(x.MaxTempC is { } t ? $"{t} °C" : "indisponible")}, puissance max {(x.MaxWatts is { } w ? $"{w:0} W" : "indisponible")}, " +
          $"fréquence {(x.MinMhz is { } a && x.MaxMhz is { } z ? $"{a} à {z} MHz" : "indisponible")}, charge max {(x.MaxLoad is { } c ? $"{c} %" : "indisponible")}. Une baisse de fréquence seule ne prouve pas une limitation thermique.";

    public static IEnumerable<string> Incident(GpuFault f)
    {
        string head = f.Kind switch
        {
            "mémoire" => $"Mémoire · motif « {f.Pattern} »{(f.Inverted ? " inversé" : "")} · passe {f.Pass + 1}",
            "transfert" or "copie" => $"{char.ToUpper(f.Direction[0], Fr)}{f.Direction[1..]} · passage {f.Pass + 1} · {Number(f.Size)} octets",
            _ => $"Calcul · {f.Kernel}",
        };
        yield return head + (f.Origin == CpuFault.Divergence ? "" : $" · {f.Origin}") + $" · {Number(f.Count)} comparaison(s) fausse(s) dans ce lot";
        string place = f.Kind == "mémoire"
            ? (f.Buffer >= 0 ? $"Tampon {f.Buffer} (numérotation à partir de zéro, blocs de {Size(f.ChunkBytes)}) · " : "Tampon témoin · ") + $"décalage logique 0x{f.Offset:X8}"
            : f.Kind is "transfert" or "copie" ? $"Premier octet divergent : {f.Offset}" : $"Élément logique {Number(f.Block)} sur {Number(f.Global)}" + (f.Local > 0 ? $", groupes de {f.Local}" : "");
        yield return $"{place} · attendu {f.Expected} · lu {f.Obtained} · XOR {f.Xor} ({f.Bits} bit{(f.Bits > 1 ? "s" : "")})";
        yield return $"{f.Phase}, après {Exact(f.At)} de charge. Noyau {f.Kernel}, options « {f.Options} », graine {f.Seed}, bloc {f.Block}.";
        yield return $"{f.TargetName} (repère {f.Target}), pilote {Clean(f.Driver, 80)}, session {f.Session}.";
        if (f.Kind == "mémoire") yield return "Un décalage OpenCL ne désigne ni une adresse physique stable, ni une puce mémoire particulière.";
    }

    public static void Html(StringBuilder b, TestResult r)
    {
        static string E(string s) => WebUtility.HtmlEncode(s);
        b.Append($"<section><h3>{E(Title(r))}, {r.Start:dd/MM/yyyy HH:mm}</h3>");
        foreach (var l in Lines(r)) b.Append($"<p>{E(l)}</p>");
        var faults = r.Errors.Where(e => e.Gpu != null).Select(e => e.Gpu!).ToList();
        foreach (var f in faults.Take(20))
        {
            b.Append("<div class=i>").Append(string.Join("<br>", Incident(f).Select(E)));
            b.Append(f.Command == "" ? "<br>Données insuffisantes : pas de commande de rejeu." : $"<br>Pour refaire ce {(f.Kind == "mémoire" ? "motif" : f.Kind is "transfert" or "copie" ? "transfert" : "calcul")} :<pre>{E(f.Command)}</pre>").Append("</div>");
        }
        if (faults.Count > 20) b.Append($"<p>Et {faults.Count - 20} autres preuves détaillées dans le fichier de résultats.</p>");
        if (faults.Count > 0) b.Append("<p class=m>Un rejeu reproduit les entrées logiques et la séquence utile dans une nouvelle allocation. Il ne garantit ni les mêmes cellules physiques, ni la même unité de calcul, ni la température ou l'état électrique d'origine. Un rejeu réussi n'efface rien.</p>");
        if (r.Gpus is { Count: > 0 } all)
            foreach (var s in all)
            {
                b.Append($"<details{(faults.Count > 0 ? " open" : "")}><summary>Détail par phase et par famille · {E(s.Target.Title)}</summary><h4>Phases</h4><table><tr><th>Phase</th><th>Prévu</th><th>Réel</th><th>Opérations vérifiées</th><th>Écarts</th><th>État</th></tr>");
                foreach (var p in s.Phases) b.Append($"<tr><td>{E(p.Name)}</td><td>{E(Exact(p.Planned))}</td><td>{E(Exact(p.Actual))}</td><td>{Number(p.Work)}</td><td>{Number(p.Faults)}</td><td>{E(p.State + (p.Detail == "" ? "" : $" ({p.Detail})"))}</td></tr>");
                b.Append("</table><h4>Familles</h4><table><tr><th>Famille</th><th>Lots vérifiés</th><th>État</th></tr>");
                foreach (var f in s.Families) b.Append($"<tr><td>{E(f.Name)}</td><td>{Number(f.Blocks)}</td><td>{E(f.State)}</td></tr>");
                var t = s.Target;
                b.Append($"</table><p class=m>Carte : {E(t.Title)}, {E(t.Kind)}, {E(Size(t.GlobalBytes))}, plateforme {E(Clean(t.Platform, 80))}, pilote {E(Clean(t.Driver, 80))}, OpenCL {E(Clean(t.OpenCl, 80))}, {E(t.IdentityNote)}. " +
                    $"Budget mémoire : {E(s.Memory.Budget)}. Moteur {E(s.Engine)}, session {E(s.Session)}, graine {s.Seed}, fin : {E(s.End)}.</p></details>");
            }
        b.Append("</section>");
    }
}
