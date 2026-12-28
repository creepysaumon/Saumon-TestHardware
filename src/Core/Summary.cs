// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Text.RegularExpressions;
using Saumon.Workers;

namespace Saumon.Core;

/// Un fait établi et la première précaution qu'il appelle. Disk : clé du disque dont les fichiers sont à sauvegarder d'abord.
public sealed record Finding(int Rank, string Component, string Fact, string Detail, string First, DateTime? At = null, string? Disk = null)
{
    /// At est la dernière activité connue d'un essai coupé, pas l'heure du fait lui-même.
    public bool Last { get; init; }
}

/// Tête de résultat, commune à la fenêtre et au rapport : le fait le plus important, l'action prioritaire, puis ce qui a tourné, ce qui a été couvert et ce qui est prouvé.
/// Ce n'est pas un second diagnostic : tout vient des verdicts, signes et incidents déjà retenus par Diagnosis.
public sealed class Summary
{
    public required string Fact { get; init; }
    public string Detail { get; init; } = "";
    /// Vide : aucune précaution particulière.
    public string First { get; init; } = "";
    public Finding? Top { get; init; }
    /// Autres pistes ou risques, gardés visibles.
    public required IReadOnlyList<string> Also { get; init; }
    public required string Execution { get; init; }
    public required string Coverage { get; init; }
    public required string Proof { get; init; }
    /// Tests et événements réellement pris en compte, avec leurs dates.
    public required string Scope { get; set; }
    public bool Urgent => Top?.Disk != null;

    public const string Backup = "En premier, sauvegardez vos fichiers importants avant de relancer des tests.";

    public static Summary Of(Diagnosis d, SystemInfo sys, IReadOnlyList<TestResult> results)
    {
        var active = results.Where(r => !Proofs.Simulated(r)).Where(r => Counts(d, r.Key, r.Start) || r.Errors.Any(e => Counts(d, e.Key, r.Start))).ToList();
        var all = Findings(d, sys, active).OrderBy(f => f.Rank).ThenByDescending(f => f.At).ToList();
        var top = all.FirstOrDefault();
        var also = all.Skip(1).DistinctBy(f => f.Component).Where(f => f.Component != top!.Component && f.Fact != top.Fact).Select(f => f.Fact).ToList();
        var said = all.Select(f => f.Component).ToHashSet();
        also.AddRange(d.Components.Where(c => c.Verdict >= Verdict.Suspect && !said.Contains(c.Key)).Select(c => $"{c.Title} : {c.VerdictText.ToLowerInvariant()}, piste à vérifier."));
        string when = top?.At is { } at ? d.Live == null ? $"{(top.Last ? "Dernière activité enregistrée" : "Relevé")} le {at:dd/MM/yyyy à HH:mm}. " : top.Last ? $"Dernière activité enregistrée à {at:HH:mm}. " : $"À {at:HH:mm}. " : "";
        return new Summary
        {
            Fact = top?.Fact ?? d.Headline, Detail = top == null ? "" : when + top.Detail, First = top?.First ?? "", Top = top, Also = also,
            Execution = Executed(active), Coverage = Covered(d, active), Proof = Proven(d, active), Scope = Reach(d, results),
        };
    }

    /// Même règle que le diagnostic : ce qui précède une réparation, une réinitialisation ou la session ne compte pas.
    static bool Counts(Diagnosis d, string key, DateTime t) => d.Components.FirstOrDefault(c => c.Key == key) is { } c
        ? c.Since is not { } s || Period.ToUtc(t) > Period.ToUtc(s)
        : (d.ResetAt ?? d.Live) is not { } start || Period.ToUtc(t) > Period.ToUtc(start);

    static string Name(DiskInfo d) => d.Letters == "" ? $"le disque {d.Model} (sans lettre)" : $"le disque {string.Join(" ", d.Letters.Select(l => l + ":"))} ({d.Model})";
    static string Short(DiskInfo d) => d.Letters == "" ? $"Le disque {d.Model}" : $"Le disque {string.Join(" ", d.Letters.Select(l => l + ":"))}";
    static bool Data(TestError e, string key) => e.Key == key && Proofs.Data(e);

    static IEnumerable<Finding> Findings(Diagnosis d, SystemInfo sys, List<TestResult> results)
    {
        foreach (var c in d.Components.Where(c => c.Verdict >= Verdict.Suspect))
        {
            var disk = sys.Disks.FirstOrDefault(x => x.Key == c.Key);
            var mine = results.Where(r => Counts(d, c.Key, r.Start) && Identity.Of(r, c.Key, sys) is Fit.Same or Fit.Adjusted).ToList();
            var strong = c.Evidence.Where(e => e.Effective >= 2).ToList();
            if (disk != null)
            {
                // Une donnée fausse passe avant tout : c'est un fait mesuré, et vos fichiers sont en jeu.
                if (c.Verdict == Verdict.Faulty && mine.LastOrDefault(r => r.Errors.Any(e => Data(e, c.Key))) is { } bad)
                {
                    var state = Proofs.Best(bad.Errors.Where(e => Data(e, c.Key)));
                    yield return new(0, c.Key, $"Sur {Name(disk)}, la donnée relue diffère de celle écrite dans le fichier de test.",
                        (state switch { Confirmation.Confirmed or Confirmation.Independent => "Une seconde lecture a confirmé l'écart.", Confirmation.Negative => "La seconde lecture n'a pas retrouvé l'écart : il a été vérifié une fois.", _ => "L'écart a été vérifié une fois ; aucune seconde lecture n'a pu être faite." }) + (bad.Disk?.End == DiskSummary.Integrity ? " Les écritures de test ont été arrêtées." : "") + After(bad),
                        "Sauvegardez vos fichiers importants avant de solliciter à nouveau ce disque.", RecoveredText.At(bad, bad.Errors.First(e => Data(e, c.Key))), c.Key);
                    continue;
                }
                if (strong.FirstOrDefault(e => e.Last == null && e.Effective >= 3) is { } sign0)
                    yield return new(1, c.Key, $"Un risque est signalé sur {Name(disk)}. Vos fichiers peuvent être en danger.",
                        $"{Plain(sign0.Text)}" + (Seen(d, c.Key, "systeme-fichiers") is { } also ? $" Windows a aussi noté un problème d'écriture le {Local(also):dd/MM/yyyy à HH:mm}." : ""), Backup, Disk: c.Key);
                else if (Seen(d, c.Key, "systeme-fichiers") is { } lost)
                    yield return new(1, c.Key, $"Windows signale un problème d'écriture sur {Name(disk)}. La cause reste à vérifier.", $"{Plain(lost.Text)} L'incident relevé ne suffit pas à identifier une pièce défectueuse.", Backup, Local(lost), c.Key);
                else if (c.Verdict == Verdict.Faulty && mine.LastOrDefault(r => r.Errors.Any(e => e.Key == c.Key)) is { } io)
                    yield return new(1, c.Key, $"Des erreurs ont été relevées en testant {Name(disk)}.", Plain(io.Errors.First(e => e.Key == c.Key).Text) + After(io), Backup, RecoveredText.At(io), c.Key);
                else if (Seen(d, c.Key, "stockage") is { } reset)
                {
                    bool mute = reset.Text.Contains("réinitialisé", StringComparison.Ordinal);
                    yield return new(3, c.Key, mute ? $"{Short(disk)} a cessé de répondre. La cause reste à vérifier." : $"Windows signale des erreurs sur {Name(disk)}. La cause reste à vérifier.",
                        (mute ? $"Windows a réinitialisé la communication avec {Name(disk)}." : Plain(reset.Text)) + $" {(d.Incidents.Count > 1 ? "Les incidents relevés ne suffisent" : "L'incident relevé ne suffit")} pas à identifier une pièce défectueuse.", Backup, Local(reset), c.Key);
                }
                else yield return new(3, c.Key, $"{Short(disk)} est à examiner. La cause reste à vérifier.", Plain(strong.FirstOrDefault()?.Text ?? ""), Backup, strong.FirstOrDefault()?.Last, c.Key);
                continue;
            }
            string family = c.Key.Split(':')[0];
            if (c.Verdict == Verdict.Faulty && mine.LastOrDefault(r => r.Errors.Any(e => e.Key == c.Key)) is { } wrong)
            {
                yield return new(2, c.Key, $"Le test « {wrong.Name} » a donné des résultats faux.",
                    family switch
                    {
                        "cpu" => "Cet écart oriente vers le processeur, mais la mémoire, l'alimentation ou un réglage du BIOS peuvent donner le même effet.",
                        "ram" => "Cet écart oriente vers la mémoire : une barrette, son emplacement, un réglage XMP/EXPO ou le processeur restent possibles.",
                        "gpu" => "Cet écart oriente vers cette carte : un overclocking, son alimentation ou sa température restent possibles.",
                        _ => "Cet écart a été mesuré sur ce test : il ne suffit pas à identifier une pièce défectueuse.",
                    } + After(wrong),
                    family == "gpu" ? "Enregistrez votre travail, retirez tout overclocking, puis refaites le test de cette carte seule."
                        : "Gardez une sauvegarde à jour, remettez les réglages d'origine du BIOS, puis refaites ce test seul.", RecoveredText.At(wrong, wrong.Errors.First(e => e.Key == c.Key)));
                continue;
            }
            if (mine.LastOrDefault(r => r.Key == c.Key && r.Status == TestStatus.PcCrash) is { } stop) { yield return PcStop(stop, c.Key); continue; }
            if (mine.LastOrDefault(r => r.Key == c.Key && r.Status == TestStatus.Crashed) is { } crash && strong.Any(e => e.Last == crash.Start))
            {
                yield return new(5, c.Key, $"Le processus du test « {crash.Name} » s'est arrêté anormalement.", "Aucun calcul faux n'a été vérifié : cela seul ne prouve pas une panne.",
                    "Enregistrez votre travail, puis refaites ce test seul pour voir si l'arrêt revient.", crash.Start.AddSeconds(crash.Seconds));
                continue;
            }
            // Contrôleur partagé : le disque concerné n'est pas connu, mais des fichiers sont en jeu.
            if (c.Key == "platform" && Seen(d, c.Key, "stockage") is { Candidates.Length: > 0 } port)
            {
                var on = sys.Disks.Where(x => port.Candidates.Contains(x.Key)).Select(x => Name(x)).ToList();
                yield return new(3, c.Key, "Un disque a cessé de répondre. Lequel et pourquoi restent à vérifier.", $"Windows a signalé un contrôleur partagé par {string.Join(" et ", on)}.", Backup, Local(port), port.Candidates[0]);
                continue;
            }
            if (strong.FirstOrDefault() is { } sign)
            {
                bool programs = sign.Text.Contains("programmes sans rapport entre eux", StringComparison.Ordinal);
                yield return new(programs ? 7 : 6, c.Key, programs ? "Plusieurs programmes sans rapport entre eux ont planté. La cause reste à vérifier." : $"{c.Title} : {char.ToLowerInvariant(sign.Text[0])}{Plain(sign.Text)[1..]}",
                    programs ? Plain(sign.Text) : "Aucun calcul faux n'a été vérifié : c'est une piste, pas une panne établie.", Next(c, family, programs), sign.Last);
            }
        }
        // Charge combinée interrompue : le signe reste faible, le fait non.
        if (results.LastOrDefault(r => r.Status == TestStatus.PcCrash) is { } last && d.Components.FirstOrDefault(c => c.Key == last.Key) is { Verdict: Verdict.Watch }) yield return PcStop(last, last.Key);
        if (d.Live != null && results.LastOrDefault() is { Status: TestStatus.AppCrash } app)
            yield return new(8, app.Key, $"{RecoveredText.Fact(app)}.", $"{(app.Cut?.Cause == Interruption.Unknown ? "On ne sait pas si Windows a redémarré." : "Windows n'a pas redémarré.")} Cela ne désigne aucun composant, et le résultat de ce test reste inconnu.",
                "Refaites le même test : un nouvel arrêt à la même étape est à signaler.", RecoveredText.At(app)) { Last = true };
    }

    static Finding PcStop(TestResult r, string key) => new(4, key, $"{RecoveredText.Fact(r)}.", (r.Errors.Any(Proofs.Verified) ? "Des écarts ont été relevés avant cet arrêt : ils sont décrits à part." : "Aucun écart n'était enregistré.") + " Cet arrêt ne dit ni sa cause, ni la pièce en cause.",
        key == "power" ? "Vérifiez vos derniers fichiers modifiés, puis testez chaque composant seul avant de soupçonner l'alimentation." : "Vérifiez vos derniers fichiers modifiés, puis refaites ce test seul, plus court, en surveillant les températures.", RecoveredText.At(r)) { Last = true };

    /// Essai coupé après l'écart : les deux faits restent séparés.
    static string After(TestResult r) => RecoveredText.Cut(r) ? $" Le test a ensuite été coupé, il n'est pas allé au bout{(r.Status == TestStatus.PcCrash ? ", et Windows a redémarré depuis" : "")}. Dernière activité enregistrée {RecoveredText.After(r.Seconds)} après son début." : "";

    static string Next(ComponentReport c, string family, bool programs) => family switch
    {
        _ when programs => "Mettez à jour l'antivirus et les pilotes, puis testez le processeur et la mémoire, chacun seul.",
        "gpu" => "Réinstallez le pilote graphique et retirez tout overclocking avant de tester la carte seule.",
        "cpu" or "ram" => "Remettez les réglages d'origine du BIOS, puis testez le processeur et la mémoire, chacun seul.",
        "software" => "Installez les mises à jour de Windows et des pilotes, puis surveillez si l'incident revient.",
        _ => c.Advice.FirstOrDefault()?.Text ?? "Testez chaque composant seul pour isoler la cause.",
    };

    /// Dernière observation active de cette famille qui vise ce composant.
    static Observation? Seen(Diagnosis d, string key, string kind) => d.Incidents.SelectMany(i => i.Members).Where(o => o.Kind == kind && o.Target == key).MaxBy(o => o.Time);
    static DateTime Local(Observation o) => o.Time.ToLocalTime();

    /// Première phrase utile d'un signe : le conseil de sauvegarde est donné à part, le code technique reste dans les preuves.
    static string Plain(string text)
    {
        text = Regex.Replace(text.Replace(DiskText.DataFirst, "").Trim(), @" \((stornvme|storahci|iaStorAC|iaStorVD|disk|Ntfs|WHEA|nvlddmkm) ?\d*\)| \(4101\)", "");
        text = Regex.Replace(text, @" : 1 fois, la dernière le [0-9/]+ [0-9:]+", "");
        return text == "" || text.EndsWith('.') ? text : text + ".";
    }

    static string Executed(List<TestResult> l)
    {
        if (l.Count == 0) return "aucun test lancé.";
        int N(params TestStatus[] s) => l.Count(r => s.Contains(r.Status));
        var parts = new List<string>();
        void Add(int n, string one, string many) { if (n > 0) parts.Add(Diagnosis.Plural(n, one, many)); }
        Add(N(TestStatus.Ok), "test terminé sans erreur", "tests terminés sans erreur");
        Add(N(TestStatus.Errors), "test avec erreurs", "tests avec erreurs");
        Add(N(TestStatus.Crashed, TestStatus.PcCrash, TestStatus.AppCrash), "test coupé par un arrêt anormal", "tests coupés par un arrêt anormal");
        Add(N(TestStatus.Stopped), "test arrêté à votre demande", "tests arrêtés à votre demande");
        Add(N(TestStatus.Skipped), "test non concluant", "tests non concluants");
        Add(N(TestStatus.Inventory), "consultation sans test", "consultations sans test");
        return string.Join(", ", parts) + ".";
    }

    static string Covered(Diagnosis d, List<TestResult> l)
    {
        static string List(IEnumerable<string> s) { var all = s.Distinct().ToList(); return string.Join(", ", all.Take(5)) + (all.Count > 5 ? $" et {all.Count - 5} de plus" : ""); }
        var full = d.Components.Where(c => l.Any(r => r.Key == c.Key && r.Status == TestStatus.Ok)).ToList();
        var part = d.Components.Where(c => !full.Contains(c) && l.Any(r => r.Key == c.Key && r.Status is not (TestStatus.Ok or TestStatus.Inventory))).ToList();
        var none = d.Components.Where(c => c.Key is not ("software" or "gpu" or "platform") && !full.Contains(c) && !part.Contains(c)).ToList();
        var parts = new List<string>();
        if (full.Count > 0) parts.Add("test mené au bout : " + List(full.Select(c => c.Title)));
        if (part.Count > 0) parts.Add("test incomplet ou en erreur : " + List(part.Select(c => c.Title)));
        if (none.Count > 0) parts.Add("pas testé : " + List(none.Select(c => c.Title)));
        // Le journal peut être lisible maintenant et ne pas l'avoir été pendant un test : le résultat garde ce qu'il savait.
        int blind = l.Count(r => r is { Status: TestStatus.Ok, WindowsReadable: false });
        return string.Join(" ; ", parts) + "." + (blind == 0 ? "" : $" Incidents Windows non vérifiables pour {Diagnosis.Plural(blind, "test réussi", "tests réussis")}.") + (d.Coverage == "" ? "" : " " + d.Coverage);
    }

    static string Proven(Diagnosis d, List<TestResult> l)
    {
        var data = l.SelectMany(r => r.Errors).Where(e => Data(e, e.Key)).ToList();
        var parts = new List<string>();
        if (data.Count > 0) parts.Add($"{Diagnosis.Plural(data.Count, "donnée relue fausse", "données relues fausses")}, {(data.All(e => Proofs.State(e) >= Confirmation.Confirmed) ? "retrouvée à la seconde lecture" : data.All(e => Proofs.State(e) == Confirmation.NotTried) ? "sans seconde lecture possible" : "pas toujours retrouvée à la seconde lecture")}");
        if (d.FalseComparisons > 0) parts.Add(Diagnosis.Plural((int)Math.Min(d.FalseComparisons, int.MaxValue), "comparaison fausse vérifiée", "comparaisons fausses vérifiées"));
        if (parts.Count > 0) return $"{string.Join(" et ", parts)}. L'écart est réel sur ce chemin de test ; il ne dit pas à lui seul quelle pièce changer.";
        if (l.Any(r => r.Errors.Count > 0)) return "des erreurs ont été relevées par un test. Elles ne disent pas à elles seules quelle pièce changer.";
        return d.Incidents.Count > 0 ? $"{Diagnosis.Plural(d.Incidents.Count, "incident relevé", "incidents relevés")}, aucune comparaison fausse vérifiée. Ce sont des pistes, pas des preuves."
            : d.Components.Any(c => c.Evidence.Any(e => e.Effective > 0)) ? "un signe est déclaré par le matériel ou relevé par Windows, aucune comparaison fausse vérifiée."
            : l.All(r => r.Status == TestStatus.Inventory) ? "rien n'a encore été vérifié." : "aucun écart relevé. Cela ne prouve pas que les pièces sont saines.";
    }

    static string Reach(Diagnosis d, IReadOnlyList<TestResult> results)
    {
        if (d.Live is { } live) return $"Session en cours : tests et alertes depuis le {live:dd/MM/yyyy à HH:mm}. Le passé n'est pas compté : il est dans l'onglet « Historique ».";
        string log = d.History.Readable ? $"Journal de Windows lu depuis le {d.History.Since:dd/MM/yyyy}" : "Journal de Windows illisible : des incidents peuvent manquer";
        string tests = results.Count == 0 ? "aucun test conservé" : $"{Diagnosis.Plural(results.Count, "test conservé", "tests conservés")} depuis le {results.Min(r => r.Start):dd/MM/yyyy}";
        return $"{log} ; {tests}." + (d.ResetAt is { } r ? $" Seuls les faits matériels postérieurs au {r:dd/MM/yyyy à HH:mm} comptent ; les plus anciens sont archivés. Les alertes de pilotes et de logiciels restent comptées." : "");
    }
}

/// Écran d'accueil de l'onglet « Maintenant », tant que rien n'a été testé : une situation, une phrase, une action.
/// LookFirst : des faits anciens méritent d'être lus avant de lancer une charge.
/// Le fait et sa première précaution d'abord ; Detail (date, portée) ensuite.
public sealed record Welcome(string Title, string Text, bool LookFirst, string Detail = "")
{
    public static Welcome Of(Diagnosis now, Summary past, Diagnosis history, string profile)
    {
        string unread = history.History.Readable ? "" : " Le journal de Windows est illisible : absence d'information ne veut pas dire absence d'incident. Les tests restent possibles.";
        if (past.First != "")
            return new(past.Fact, "➜ " + past.First, true, $"{past.Detail}{unread}".Trim());
        string quiet = !history.History.Readable ? unread : history.Incidents.Count == 0 ? " Aucun incident matériel dans la période lue." : $" {Diagnosis.Plural(history.Incidents.Count, "incident ancien ou isolé est consultable", "incidents anciens ou isolés sont consultables")} dans l'historique.";
        return new(now.Headline, $"Le parcours {profile} est prêt à lancer. Vous pouvez aussi ne choisir qu'un composant ci-dessous.{quiet}", false);
    }
}
