// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

namespace Saumon.Core;

/// Ce que la trace d'un essai coupé permet de dire, et ce qu'elle ne permet pas de dire. Jamais une cause matérielle, jamais une réussite.
public sealed class Interruption
{
    /// Windows a redémarré depuis la dernière activité ; l'application a disparu sans redémarrage ; l'essai était fini mais son résultat est perdu ; on ne sait pas.
    public const string Restart = "restart-observed", Vanished = "app-vanished", ResultLost = "result-lost", Unknown = "unknown";
    public string Cause { get; set; } = Unknown;
    /// Dernière activité réelle d'un processus de test. Null : la trace n'en a gardé aucune.
    public DateTime? ActivityUtc { get; set; }
    /// Même instant, en secondes depuis le début de l'essai, d'après un chronomètre qui ne recule jamais.
    public double? ActivityAt { get; set; }
    public string Role { get; set; } = "";
    /// Dernière écriture de la trace, et début de la dernière étape connue.
    public DateTime? WrittenUtc { get; set; }
    public DateTime? StepUtc { get; set; }
    /// Écarts annoncés par les processus de test, et ceux qui n'ont pas été gardés en détail.
    public int Reported { get; set; }
    public int Omitted { get; set; }
    /// Tests prévus ensuite et jamais lancés. Null : la trace ne garde pas le plan.
    public List<PlannedTest>? NotStarted { get; set; }
    /// La trace était abîmée : seule une partie a pu être relue.
    public bool Damaged { get; set; }
    /// L'heure de Windows a reculé depuis la dernière écriture.
    public bool ClockMoved { get; set; }
}

/// Phrases d'un essai coupé, les mêmes dans la fenêtre, le rapport et la ligne de commande.
public static class RecoveredText
{
    public static bool Cut(TestResult r) => r.Status is TestStatus.PcCrash or TestStatus.AppCrash;
    /// Heure de la dernière activité connue, jamais présentée comme l'heure de l'arrêt.
    public static DateTime At(TestResult r) => r.Cut?.ActivityUtc?.ToLocalTime() ?? r.Start.AddSeconds(r.Seconds);
    /// Heure d'un écart : la sienne si l'essai a été coupé et que la preuve la porte, sinon la fin de l'essai.
    public static DateTime At(TestResult r, TestError e) => !Cut(r) ? r.Start.AddSeconds(r.Seconds) : (e.Fault?.At ?? e.Gpu?.At ?? e.Ram?.At) is { } s ? r.Start.AddSeconds(s) : At(r);

    /// Le fait, et lui seul : un redémarrage observé n'est ni un écran bleu, ni une cause.
    public static string Fact(TestResult r, string when = "") => $"le test « {r.Name} »{when}" is var test && r.Status == TestStatus.PcCrash
        ? $"{Cap(test)} a été coupé à l'étape « {r.LastStep} », puis Windows a redémarré"
        : r.Cut?.Cause == Interruption.Unknown ? $"{Cap($"le test « {r.Name} »{when}")} a été coupé à l'étape « {r.LastStep} »"
        : $"L'application s'est arrêtée pendant le test « {r.Name} »{when}, à l'étape « {r.LastStep} »";
    static string Cap(string s) => char.ToUpperInvariant(s[0]) + s[1..];

    /// Une ancienne trace ne datait que les changements d'étape : son heure n'est pas celle de l'arrêt.
    public static string Last(TestResult r)
    {
        string when = $"le {At(r):dd/MM/yyyy à HH:mm:ss}, {After(r.Seconds)} après le début du test";
        return r.Cut?.ActivityUtc != null ? $"Dernière activité enregistrée : {when}."
            : $"Dernier changement d'étape enregistré : {when}. Aucune activité plus récente n'a été gardée : l'arrêt a pu avoir lieu bien plus tard.";
    }
    public static string After(double s) => s < 60 ? $"{Math.Floor(s):0} s" : s < 3600 ? $"{(int)s / 60} min {(int)s % 60:00} s" : $"{(int)s / 3600} h {(int)s % 3600 / 60:00} min {(int)s % 60:00} s";

    public static string Cause(TestResult r) => r.Cut?.Cause switch
    {
        Interruption.Unknown => "On ne sait pas si Windows a redémarré depuis : l'heure du PC a changé entre-temps.",
        Interruption.ResultLost => "Le test était fini, mais son résultat n'a pas pu être enregistré avant la fermeture de l'application.",
        _ when r.Status == TestStatus.PcCrash => "Windows a redémarré depuis. Cela ne dit pas si c'était un écran bleu, un arrêt brutal ou un redémarrage ordinaire, ni pourquoi.",
        _ => "Windows n'a pas redémarré depuis : seule l'application s'est arrêtée.",
    };

    /// Écarts retrouvés, ou ce que leur absence ne prouve pas.
    public static string Proof(TestResult r)
    {
        if (r.Cut is not { } c) return r.Errors.Count == 0 ? "Cette trace vient d'une version qui ne gardait pas les écarts pendant le test : il a pu y en avoir." : "";
        int real = r.Errors.Count(Proofs.Verified), all = r.Errors.Count;
        string more = c.Omitted > 0 ? $" {Diagnosis.Plural(c.Omitted, "autre écart a été compté", "autres écarts ont été comptés")} sans détail." : "";
        return real > 0 ? $"{Diagnosis.Plural(real, "écart vérifié a été enregistré", "écarts vérifiés ont été enregistrés")} avant l'arrêt : {(real > 1 ? "ils restent acquis" : "il reste acquis")}, même si le test n'est pas allé au bout.{more}"
            : all > 0 ? $"{Diagnosis.Plural(all, "erreur a été enregistrée", "erreurs ont été enregistrées")} avant l'arrêt, sans écart vérifié.{more}"
            : "Aucun écart n'était enregistré. Cela ne prouve pas qu'il n'y en a pas eu : ce qui arrive juste avant un arrêt peut ne pas atteindre le disque.";
    }

    public static string Rest(TestResult r) => r.Cut is not { } c || c.NotStarted == null ? "Tests prévus ensuite : plan inconnu."
        : c.NotStarted.Count == 0 ? "" : $"{(c.NotStarted.Count > 1 ? "Tests prévus et jamais lancés" : "Test prévu et jamais lancé")} : {string.Join(", ", c.NotStarted.Select(t => string.IsNullOrEmpty(t.Profile) ? t.Title : $"{t.Title} ({t.Profile})"))}.";

    /// Vide si l'essai n'a pas été repris après une coupure.
    public static IEnumerable<string> Lines(TestResult r)
    {
        if (!Cut(r) && r.Cut == null) yield break;
        yield return Last(r);
        yield return Cause(r);
        if (Proof(r) is { Length: > 0 } p) yield return p;
        if (r.Cut?.ActivityUtc != null) yield return $"Ce qui s'est passé après cette heure est inconnu. L'avancement est noté toutes les {RunTrace.Every:0} s environ.";
        if (r.Cut?.Damaged == true) yield return "La trace était abîmée : seule une partie a pu être relue. L'original est gardé à part.";
        if (Rest(r) is { Length: > 0 } n) yield return n;
    }
}
