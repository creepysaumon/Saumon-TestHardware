// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

namespace Saumon.Core;

/// Textes du diagnostic des supports, partagés par la fenêtre, le rapport HTML et --report. Aucun numéro de série brut.
public static class DiskText
{
    static string N(UInt128 v) => v.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("fr-FR"));
    public static string Tb(UInt128 bytes) => bytes >= 1_000_000_000_000 ? $"{(double)bytes / 1e12:0.##} To" : $"{(double)bytes / 1e9:0.#} Go";

    /// Identité et rapprochement : ce que Windows expose, et la fiabilité du lien volume ↔ disque.
    public static IEnumerable<string> Identity(DiskInfo d)
    {
        yield return $"{d.Model}, micrologiciel {(d.Firmware == "" ? "inconnu" : d.Firmware)}, {(d.Size > 0 ? $"{d.Size / 1e9:0} Go" : "capacité inconnue")}, "
            + $"bus {d.BusName}, type {(d.Media == "inconnu" ? "non déclaré" : d.Media)}, volumes : {(d.Letters == "" ? "aucun avec une lettre" : string.Join(" ", d.Letters.Select(l => l + ":")))}";
        if (d.Mapping != "") yield return $"Rapprochement limité : {d.Mapping}.";
        if (d.HealthNote != "") yield return $"Informations absentes : {d.HealthNote}. Absent veut dire inconnu, pas sain.";
    }

    /// État déclaré par le disque (journal NVMe) : chaque champ inconnu reste inconnu.
    public static IEnumerable<string> Health(Native.NvmeHealth n, bool hdd = false)
    {
        var w = n.Warnings.ToList();
        yield return w.Count == 0 ? "Aucun avertissement critique déclaré par le disque." : $"Avertissement critique déclaré par le disque : {string.Join(", ", w)}.";
        yield return n.TemperatureC is { } t ? $"Température composite : {t} °C{Limits(n)}." : "Température : inconnue (non fournie par le disque).";
        if (n.WarningTempMinutes is > 0 and var wm) yield return $"Temps passé au-dessus de la limite d'avertissement depuis la mise en service : {wm} min" + (n.CriticalTempMinutes is > 0 and var cm ? $", dont {cm} min au-dessus de la limite critique." : ".");
        if (n.SparePct is { } sp) yield return $"Réserve de secours : {sp} %" + (n.SpareThreshold is { } th ? $" (seuil d'alerte {th} %)." : ".");
        if (!hdd && n.UsedPct is { } u) yield return $"Endurance consommée : {u} %" + (u >= 100 ? " : durée prévue dépassée, attention particulière, ce n'est pas une preuve de panne immédiate." : ".");
        yield return n.MediaErrors is { } m ? $"Erreurs d'intégrité enregistrées depuis la mise en service : {N(m)}." : "Erreurs d'intégrité : compteur non reçu, inconnu.";
        if (n.UnsafeShutdowns is { } us) yield return $"Coupures sans arrêt propre : {N(us)}.";
        if (n.PowerOnHours is { } h) yield return $"Heures de fonctionnement : {N(h)}.";
        if (n.BytesWritten is { } bw) yield return $"Données écrites par l'ordinateur depuis la mise en service : environ {Tb(bw)} (unités de 512 000 octets, arrondies par le disque).";
        if (n.Returned < 512) yield return $"Réponse du disque incomplète ({n.Returned} octets sur 512) : les champs manquants sont inconnus.";
    }

    static string Limits(Native.NvmeHealth n) => n.WarnTempC == null && n.CritTempC == null ? " (limites non fournies par le disque)"
        : $" (limites annoncées par le disque : {(n.WarnTempC is { } w ? $"avertissement {w} °C" : "avertissement inconnu")}, {(n.CritTempC is { } c ? $"critique {c} °C" : "critique inconnue")})";

    /// Température jugée d'abord avec les limites annoncées par le disque ; à défaut seulement, repère prudent de 75 °C. Null : rien à signaler.
    public static (int Weight, string Text)? Heat(Native.NvmeHealth n) => n.TemperatureC is not { } t ? null
        : n.CritTempC is { } c && t >= c ? (3, $"Température de {t} °C, au-dessus de la limite critique annoncée par ce disque ({c} °C) : laissez-le refroidir, vérifiez l'aération et le radiateur")
        : n.WarnTempC is { } w ? (t >= w ? (2, $"Température de {t} °C, au-dessus de la limite d'avertissement annoncée par ce disque ({w} °C) : il ralentit pour se protéger, vérifiez l'aération") : null)
        : n.CritTempC == null && t >= 75 ? (2, $"Température élevée ({t} °C) ; ce disque n'annonce pas ses propres limites") : null;

    public static IEnumerable<string> State(DiskInfo d, Native.NvmeHealth? now)
    {
        foreach (var l in Identity(d)) yield return l;
        if (d.Media == "HDD") yield return "Disque à plateaux : un essai sur fichier ne couvre qu'une petite partie de sa surface.";
        else if (d.Bus == 7) yield return "Disque USB : un ralentissement ou une disparition peut venir du câble, de la prise ou du boîtier. La capacité réelle d'une clé n'est pas vérifiée.";
        else if (d.Bus is 14 or 15) yield return "Disque virtuel : ce résultat ne décrit pas directement une pièce.";
        if (d.Health is { } h) yield return $"État déclaré par Windows : {(h switch { 0 => "sain", 1 => "avertissement", _ => "mauvais" })}.";
        if (now != null) foreach (var l in Health(now, d.Media == "HDD")) yield return l;
        if (d.Counters is { } c)
        {
            if (c.TemperatureC is { } t && now?.TemperatureC == null) yield return $"Température (compteur de Windows) : {t} °C.";
            if (d.Media != "HDD" && c.WearPct is { } w) yield return $"Usure (compteur de Windows) : {w} %.";
            if (c.ReadErrors is { } re) yield return $"Erreurs de lecture non corrigées (compteur de Windows) : {re}.";
            if (c.WriteErrors is { } we) yield return $"Erreurs d'écriture non corrigées (compteur de Windows) : {we}.";
        }
    }

    /// Évolution d'un compteur entre deux relevés comparables (même support, même portée). Sinon : évolution inconnue, jamais un progrès.
    public static string? Delta(string what, UInt128? before, UInt128? after)
    {
        if (before is not { } b || after is not { } a) return $"{what} : évolution inconnue (un des relevés ne le contient pas)";
        if (a < b) return $"{what} : évolution inconnue (le compteur a baissé, {N(b)} → {N(a)} : remise à zéro ou autre support)";
        return a == b ? null : $"{what} : +{N(a - b)} pendant l'essai ({N(b)} → {N(a)})";
    }

    /// Compte rendu d'un test disque : couverture réelle, mesures, écarts et limites. Le temps écoulé seul n'est jamais présenté comme une couverture.
    public static IEnumerable<string> Summary(DiskSummary s)
    {
        if (s.Mode == "state") { yield return "Consultation de l'état seulement : aucune écriture, aucun test d'intégrité."; yield break; }
        yield return s.Written == 0 ? $"Aucune donnée écrite ({(s.Missing.FirstOrDefault() ?? s.End)})." : $"Couverture : {s.Coverage}" + (s.Complete ? "." : " : essai partiel, aucune durée acquise.");
        if (s.Written > 0) yield return $"Un fichier de {DiskSummary.Size(s.Written)} ne certifie pas tout le support : seules les zones écrites par ce fichier ont été vérifiées.";
        foreach (var l in s.Latency.Where(l => l.Count > 0))
            yield return $"{l.Label} : {l.Count} accès, {l.MBps:0} Mo/s utiles, {l.Iops:0} accès/s, latence médiane {l.MedianMs:0.##} ms, p95 {l.P95Ms:0.##} ms, p99 {l.P99Ms:0.##} ms, max {l.MaxMs:0.##} ms"
                + (l.Small ? " (échantillon trop petit pour les centiles)" : "");
        if (s.Latency.Count > 0) yield return "Les relectures peuvent être servies par le cache interne du SSD : ces débits ne sont pas une mesure brute de sa mémoire flash.";
        if (s.CpuSeconds > 0) yield return $"Calcul et comparaison par le processeur, mesurés à part : {s.CpuSeconds:0.#} s pour {DiskSummary.Size(s.CpuBytes)}. Ce temps n'entre pas dans les débits du disque.";
        if (s.Stalls > 0) yield return $"{s.Stalls} accès de plus de 3 s : retard notable, qui ne prouve aucune corruption.";
        if (s.ShortReads > 0) yield return $"{s.ShortReads} lecture(s) courte(s) : partie non vérifiée, signalée à part.";
        if (s.MaxTempC is { } t) yield return $"Température maximale relevée pendant l'essai : {t} °C{Limits(s.After ?? s.Before ?? new(0, t, null, null, null, null, null, null))}.";
        if (s.Before is { } b && s.After is { } a)
        {
            if (Delta("Erreurs d'intégrité du disque", b.MediaErrors, a.MediaErrors) is { } me) yield return me;
            if (b.DataUnitsWritten is { } bw && a.DataUnitsWritten is { } aw && aw >= bw)
                yield return $"Écritures vues par le contrôleur pendant l'essai : environ {Tb((aw - bw) * 512_000)} (application et activité de fond de Windows confondues, à l'unité de 512 000 octets près). "
                    + $"Envoyé par l'application : {DiskSummary.Size(s.Submitted)}. Les écritures internes du SSD restent inconnues.";
        }
        foreach (var m in s.Missing) yield return $"Non réalisé : {m}.";
        foreach (var l in s.Limits) yield return $"Limite : {l}.";
        if (s.IoMode != "") yield return $"Voie d'accès : {s.IoMode}.";
    }

    /// Détail d'un écart, sans jargon inutile : position dans le fichier, attendu, lu, relecture.
    public static string Fault(DiskFault f) => f.Kind switch
    {
        DiskFault.Data => $"Position {f.ByteOffset:N0} du fichier d'essai (bloc {f.Block}, lecture de {DiskSummary.Size(f.Requested)}, {DiskSummary.Size(f.Received)} reçus), motif {f.Pattern}, graine 0x{f.Seed:X16} : "
            + $"attendu 0x{f.Expected:X2}, lu 0x{f.Read:X2}, différence 0x{f.Xor:X2}, {f.BitsDiffering} bit(s) et {f.BytesDiffering} octet(s) différents"
            + (f.FoundBlock >= 0 ? $", données du bloc {f.FoundBlock} lues à la place" : "") + $". Relecture indépendante : {f.Reread}. Une position dans le fichier ne désigne ni un secteur fixe ni une cellule de mémoire.",
        DiskFault.Short => $"Lecture courte à {DiskSummary.Size(f.Offset)} : {f.Received} octets reçus sur {f.Requested}.",
        DiskFault.Stall => $"Accès de {f.Ms / 1000:0.0} s.",
        _ => $"{f.Note} (à {DiskSummary.Size(f.Offset)}).",
    };

    /// Lignes d'un résultat de test disque, pour la fenêtre, le rapport HTML et --report : écarts d'abord, puis couverture et limites.
    public static IEnumerable<string> Lines(TestResult r)
    {
        foreach (var e in r.Errors.Where(e => e.Disk != null).Take(5))
            yield return (e.Disk!.Origin == CpuFault.Injection ? "Erreur injectée volontairement, retrouvée : " : e.Disk.Origin == DiskFault.Reference ? "Écart non attribué au disque (référence de l'hôte douteuse) : " : "") + Fault(e.Disk);
        if (r.Disk is { } s) foreach (var l in Summary(s)) yield return l;
    }

    /// Marche à suivre en présence d'un risque pour les données.
    public const string DataFirst = "Sauvegardez vos fichiers importants avant toute nouvelle charge sur ce disque. N'y relancez pas de test d'écriture tant que la sauvegarde n'est pas faite.";
}
