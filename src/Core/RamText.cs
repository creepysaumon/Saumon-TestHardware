// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Globalization;
using System.Net;
using System.Text;

namespace Saumon.Core;

/// Met un résultat du test mémoire en phrases, pour l'écran comme pour le rapport. Réservé, écrit et vérifié ne se confondent jamais.
public static class RamText
{
    static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
    static string N(long n) => n.ToString("N0", Fr);
    static string Size(long b) => DiskSummary.Size(b);
    static string Lower(string s) => s.Length == 0 ? s : char.ToLower(s[0], Fr) + s[1..];
    static string Cap(string s) => s.Length == 0 ? s : char.ToUpper(s[0], Fr) + s[1..];

    /// Une ligne, juste après l'essai.
    public static string Short(RamSummary s) => s.Distinct == 0 ? $"{Size(s.Memory.Allocated)} réservés, aucune zone vérifiée, test non concluant" + (s.Missing.Count > 0 && s.End is not (RamSummary.Deadline or RamSummary.Stopped) ? $" : {s.Missing[0]}" : "")
        : $"{Size(s.Memory.Allocated)} réservés, {Size(s.Distinct)} distincts comparés, {Size(s.Full)} vérifiés pour toutes les étapes prévues, {Size(s.Compared)} de comparaisons cumulées"
            + (s.Faults > 0 ? $", {N(s.Faults)} écart(s)" : "") + (s.Mode == "full" && !s.Complete ? $". Test non concluant : {s.End}" : "");

    /// Message envoyé dès la première observation, complété ensuite par les relectures.
    public static string Fault(RamFault f)
    {
        string head = f.Origin == CpuFault.Injection ? "Simulation, erreur volontaire retrouvée. " : f.Origin == DiskFault.Reference ? "Écart non attribué à la mémoire, la valeur de référence s'est contredite. " : "";
        string what = f.Vanished ? "la comparaison par blocs a vu un écart, déjà disparu à la lecture mot par mot"
            : $"attendu {f.Expected}, lu {f.Obtained}, {(f.Bits > 1 ? $"{f.Bits} bits différents" : "1 bit différent")}";
        return $"{head}Motif « {f.Motif} »{(f.Inverted ? " inversé" : "")}, position {(f.Offset / (double)(1L << 30)).ToString("0.000", Fr)} Gio de la zone testée : {what}{(f.Nature == "" ? "" : $" ({f.Nature})")}. {Again(f)}";
    }

    /// Ce que les relectures disent, sans désigner de pièce.
    public static string Again(RamFault f) => (f.Same, f.Witness) switch
    {
        (_, Reread.SameWrong) => $"Relue par {(f.WitnessWhere == "" ? "un autre cœur" : f.WitnessWhere)}, la même valeur fausse est revenue : elle est bien enregistrée ainsi.",
        (Reread.SameWrong, Reread.Correct) => "Le même cœur relit la même valeur fausse, un autre cœur relit la bonne : piste du côté de ce cœur.",
        (Reread.SameWrong, _) => "Relue aussitôt, la même valeur fausse est revenue.",
        (Reread.Correct, Reread.Correct) => "Relue ensuite par deux cœurs, la valeur était correcte : écart passager.",
        (Reread.Correct, _) => "Relue aussitôt, la valeur était correcte : écart passager.",
        (Reread.OtherWrong, _) or (_, Reread.OtherWrong) => "Relue ensuite, une autre valeur fausse est apparue.",
        _ => "Aucune relecture n'a pu être faite.",
    };

    /// La conclusion, compréhensible sans connaissance technique.
    public static string Conclusion(TestResult r)
    {
        var real = r.Errors.Where(e => e.Ram != null && Proofs.Real(e)).Select(e => e.Ram!).ToList();
        // Essai coupé ou bilan perdu : les écarts reçus avant restent, la zone vérifiée reste inconnue.
        if (r.Ram is not { } s) return real.Count > 0 ? $"{Diagnosis.Plural(real.Count, "écart de mémoire relevé", "écarts de mémoire relevés")} avant la fin du test. {Again(real[0])} Cela vise la mémoire vive, son emplacement, ses réglages ou le processeur qui la pilote, sans désigner une barrette. Le test n'est pas allé au bout : la zone vérifiée n'est pas connue."
            : r.Errors.Any(e => e.Key == "ram") ? "" : r.Status == TestStatus.Ok ? "Test d'une version précédente : réussi, mais la zone vraiment vérifiée n'est pas connue." : "";
        if (s.Faults > 0 || real.Count > 0)
            return $"{Diagnosis.Plural((int)Math.Min(Math.Max(s.Faults, real.Count), int.MaxValue), "écart de mémoire relevé", "écarts de mémoire relevés")}. {(real.Count > 0 ? Again(real[0]) + " " : "")}Cela vise la mémoire vive, son emplacement, ses réglages ou le processeur qui la pilote, sans désigner une barrette."
                + (s.Complete ? "" : " Le test n'est pas allé au bout : le reste de la zone n'est pas vérifié.");
        if (s.ReferenceFaults > 0) return "Verdict suspendu : les calculs de contrôle se sont contredits. Rien n'est attribué à la mémoire vive.";
        if (s.Injected > 0) return "Simulation : l'erreur volontaire a été retrouvée. Ce passage ne dit rien de votre mémoire.";
        if (s.Mode != "full") return $"Mémoire sollicitée pour {(s.Mode == "load" ? "la charge combinée" : "le parcours carte mère")} : {Size(s.Distinct)} comparés sans écart. Cela ne compte pas comme un test de la mémoire.";
        if (s.Distinct == 0) return $"{Size(s.Memory.Allocated)} réservés, aucune zone vérifiée, test non concluant.";
        if (!s.Complete || r.Status != TestStatus.Ok) return $"Aucun écart relevé, mais test non concluant : {Size(s.Full)} sur {Size(s.Committed)} ont passé toutes les étapes prévues.";
        return $"Aucun écart sur {Size(s.Full)} de mémoire, vérifiés pour toutes les étapes du profil {s.Profile}. Le reste de la mémoire, utilisé par Windows et vos programmes, n'a pas été testé.";
    }

    /// Conclusion, couverture, manques et limites, dans cet ordre.
    public static IEnumerable<string> Lines(TestResult r)
    {
        if (Conclusion(r) is { Length: > 0 } c) yield return c;
        if (r.Ram is not { } s) yield break;
        var m = s.Memory;
        yield return $"Mémoire : {(m.Installed is { } i ? $"{Size(i)} installés, " : "")}{Size(m.Usable)} utilisables par Windows, {Size(m.Available)} disponibles au départ, {Size(m.Margin)} laissés libres. {Size(m.Allocated)} réservés sur {Size(m.Target)} visés, dont {Size(m.Locked)} gardés en mémoire vive.";
        yield return $"Vérifié : {Size(s.Distinct)} distincts comparés au moins une fois, {Size(s.Full)} pour toutes les étapes prévues. Volumes cumulés : {Size(s.Filled)} écrits, {Size(s.Compared)} comparés.";
        if (s.WalkBytes > 0) yield return $"Bits mobiles : {s.WalkPositions} positions sur 64, dans les deux sens, sur {Size(s.WalkBytes)} au début, au milieu et à la fin de la zone.";
        if (s.Crossed > 0) yield return $"Relus par un autre cœur que celui qui avait écrit : {Size(s.Crossed)}.";
        if (s.Retained > 0) yield return $"Relus après {s.RetainedFor:0} s de repos : {Size(s.Retained)}.";
        if (s.Readers.Count > 0) yield return $"{Diagnosis.Plural(s.Readers.Count, "cœur lecteur", "cœurs lecteurs")}, dont {s.Readers.Count(x => x.Verified)} au placement vérifié.";
        if (s.Omitted > 0) yield return $"{N(s.Omitted)} écarts supplémentaires comptés sans être détaillés.";
        foreach (var x in s.Missing) yield return $"Non vérifié : {Lower(x)}.";
        foreach (var x in s.Limits) yield return $"Limite : {Lower(x)}.";
        if (s.Mode == "full") yield return "Cet essai tourne dans Windows : il ne voit pas la mémoire déjà occupée. Pour la couvrir aussi, le diagnostic de mémoire de Windows ou MemTest86 se lancent au démarrage du PC.";
    }

    /// Détail technique d'un écart, pour qui veut le comprendre ou le comparer.
    public static IEnumerable<string> Incident(RamFault f)
    {
        yield return $"{f.Phase} · {(f.Down ? RamSummary.Descending : RamSummary.Up)}{(f.Inverted ? " · inverse" : "")}" + (f.Origin == CpuFault.Divergence ? "" : $" · {f.Origin}") + (f.Nature == "" ? "" : $" · {f.Nature}");
        yield return f.Vanished ? $"Attendu {f.Expected} · écart vu par blocs, disparu avant la lecture mot par mot"
            : $"Attendu {f.Expected} · obtenu {f.Obtained} · écart XOR {f.Xor} ({f.Bits} bit{(f.Bits > 1 ? "s" : "")})";
        yield return $"Mot {N(f.Word)} de la zone testée, segment {f.Segment}, après {f.At.ToString("0.0", Fr)} s. Ce n'est ni une adresse physique, ni une barrette.";
        yield return f.Located ? $"Lu par {f.Where}, placement vérifié ({f.SeenGroup}:{f.SeenLogical})."
            : $"Lecteur non certain : cœur {f.Asked} demandé, {(f.PinResult == 0 ? "accepté par Windows" : $"refusé par Windows (code {f.PinResult})")}, {(f.SeenLogical < 0 ? "processeur non observé" : $"processeur {f.SeenGroup}:{f.SeenLogical} observé")}. Aucun cœur n'est désigné.";
        yield return Cap($"relecture sur place : {State(f.Same)}. Autre cœur{(f.WitnessWhere == "" ? "" : $" ({f.WitnessWhere})")} : {State(f.Witness)}.");
        yield return $"{f.Profile}, session {f.Session}, graine {f.Seed}, passe {f.Pass + 1}, moteur {f.Engine}.";
    }

    static string State(Reread r) => r switch { Reread.SameWrong => "même valeur fausse", Reread.Correct => "valeur correcte", Reread.OtherWrong => "autre valeur fausse", _ => "non tentée" };

    /// Détail d'un passage pour le rapport. Toute valeur est échappée.
    public static void Html(StringBuilder b, TestResult r)
    {
        static string E(string s) => WebUtility.HtmlEncode(s);
        b.Append($"<section><h3>{E(r.Name)}, {r.Start:dd/MM/yyyy HH:mm} : {E(Report.StatusText(r))}</h3>");
        foreach (var l in Lines(r)) b.Append($"<p>{E(l)}</p>");
        var faults = r.Errors.Where(e => e.Ram != null).Select(e => e.Ram!).ToList();
        foreach (var f in faults.Take(10)) b.Append("<div class=i>").Append(string.Join("<br>", Incident(f).Select(E))).Append("</div>");
        if (faults.Count > 10) b.Append($"<p>{E(Report.More(faults.Count - 10, "autre écart", "autres écarts"))}</p>");
        if (r.Ram is { Slots.Count: > 0 } s)
        {
            b.Append($"<details{(faults.Count > 0 ? " open" : "")}><summary>Détail par étape et par cœur</summary><table><tr><th>Étape</th><th>Sens</th><th>Données</th><th>Vérifié</th><th>Écarts</th></tr>");
            foreach (var x in s.Slots) b.Append($"<tr><td>{E(x.Motif)}</td><td>{E(x.Direction)}</td><td>{E(x.Polarity)}</td><td>{E(Size(x.Done * s.SegmentBytes))} sur {E(Size(x.Planned * s.SegmentBytes))}</td><td>{N(x.Faults)}</td></tr>");
            b.Append("</table><table><tr><th>Cœur</th><th>Placement</th><th>Comparé</th><th>Écarts</th></tr>");
            foreach (var x in s.Readers) b.Append($"<tr><td>{E(x.Label)}</td><td>{(x.Verified ? "vérifié" : "non vérifié")}</td><td>{E(Size(x.Segments * s.SegmentBytes))}</td><td>{N(x.Faults)}</td></tr>");
            b.Append($"</table><p class=m>Moteur {E(s.Engine)}, session {E(s.Session)}, graine {s.Seed}, fin : {E(s.End)}.</p></details>");
        }
        b.Append("</section>");
    }
}
