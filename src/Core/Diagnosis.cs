// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Text.RegularExpressions;

namespace Saumon.Core;

public enum Verdict { Untested, Clean, Watch, Suspect, Faulty }

/// Signe d'instabilité. Last : dernière apparition, ou null si le signe décrit l'état actuel (santé du disque, microcode),
/// que des tests réussis ne peuvent pas effacer. Effective : poids après les tests réussis depuis.
public sealed record Evidence(int Weight, string Text, DateTime? Last = null, bool Crashes = false)
{
    public int Effective { get; init; } = Weight;
    public string Relief { get; init; } = "";
    /// Dates de toutes les occurrences regroupées dans ce signe (vide : seulement Last). Sert à le rattacher à ses incidents.
    public DateTime[] When { get; init; } = [];
    /// Incidents auxquels ce signe appartient : des signes d'un même incident ne s'additionnent pas comme des pannes indépendantes.
    public int[] Incidents { get; init; } = [];
    /// Solidité de l'attribution, distincte de la gravité : « Cause indéterminée », « Piste à vérifier », « Effet secondaire possible »,
    /// « Écart reproduit sur ce chemin de test ». Vide : signe direct du composant.
    public string Solidity { get; init; } = "";
    /// Texte affiché : la solidité est ajoutée quand le texte ne la dit pas déjà.
    public string Display => Solidity != "" && !Text.Contains(Solidity, StringComparison.OrdinalIgnoreCase) ? $"{Text} ({Solidity.ToLowerInvariant()})" : Text;
}

public sealed class ComponentReport
{
    public required string Key { get; init; }
    public required string Title { get; init; }
    public List<Evidence> Evidence { get; } = [];
    public List<string> Passed { get; } = [];
    public List<Advice> Advice { get; } = [];
    public Verdict Verdict { get; set; }
    /// Les tests réussis atteignent le repère de durée du composant.
    public bool Proven { get; set; }
    /// Processeur seulement : cumul, plus longue session et couverture des tests réussis depuis le dernier incident.
    public CpuCoverage? Cpu { get; set; }
    /// Ce qu'il manque pour lever les soupçons.
    public string Next { get; set; } = "";
    /// Résumé par chemin (carte mère et interconnexions) : exercé, non exercé, observé passivement. Jamais un crédit.
    public List<string> Paths { get; } = [];
    /// Meilleur constat possible sans crédit (« Aucune anomalie observée sur les chemins testés »), affiché à la place de « Pas encore testé ».
    public string Observed { get; set; } = "";
    public DateTime? Repaired { get; set; }
    /// Fiche de l'onglet « Maintenant » : ni cumul de minutes, ni rappel du passé.
    public bool Live { get; init; }
    /// Réinitialisation globale qui s'applique à ce composant (heure locale), si elle est plus récente que sa réparation.
    public DateTime? Reset { get; set; }
    /// Limite effective : la plus récente de la réinitialisation globale et de la réparation. Ce qui la précède ne compte plus.
    public DateTime? Since => Reset is { } r && (Repaired is not { } p || Period.ToUtc(r) >= Period.ToUtc(p)) ? r : Repaired;
    /// Score de tri : les signes d'un même incident ne s'additionnent pas, seul le plus fort compte ; des signes indépendants s'additionnent.
    public int Score => Evidence.Select((e, i) => (e, i)).GroupBy(x => x.e.Incidents.Length == 0 ? $"#{x.i}" : string.Join(",", x.e.Incidents)).Sum(g => g.Max(x => x.e.Effective));

    public string VerdictText => Verdict switch
    {
        Verdict.Faulty => "Erreurs constatées",
        Verdict.Suspect => "Suspect",
        Verdict.Watch => "À surveiller",
        // Processeur : le cumul ne remplace pas un passage complet. On décrit ce qui a été observé, sans promettre la santé de la pièce.
        Verdict.Clean when Key == "cpu" => Cpu?.Deep != null ? "Profil approfondi réussi" : "Aucune erreur trouvée",
        Verdict.Clean => Proven ? "Sain d'après les tests" : "Aucune erreur trouvée",
        _ => Observed != "" ? Observed : !Live && Reset != null && Since == Reset ? "À tester depuis la réinitialisation" : "Pas encore testé",
    };
}

/// Croise les résultats des tests, l'historique de Windows et les réparations pour classer les composants.
public sealed class Diagnosis
{
    public List<ComponentReport> Components { get; } = [];
    public string Headline { get; private set; } = "";
    public EventHistory History { get; private init; } = new();
    /// Début de la période active (heure locale), ou null sans réinitialisation appliquée.
    public DateTime? ResetAt { get; private set; }
    /// Signes et tests antérieurs à la réinitialisation : archivés, consultables, sans effet sur le diagnostic actif.
    public int Archived { get; private set; }
    /// Fichier des réinitialisations illisible, d'une version future ou daté après l'heure actuelle : dit à l'utilisateur.
    public string PeriodWarning { get; private set; } = "";
    /// Incidents actifs : observations rapprochées par session, redémarrage, composant ou identifiants concordants.
    public List<Incident> Incidents { get; } = [];
    /// Comptes séparés : comparaisons fausses vérifiées, incidents, sessions de test indépendantes concernées.
    public long FalseComparisons { get; private set; }
    /// Données relues fausses sur un support : comptées à part des calculs.
    public long FalseData { get; private set; }
    public int IndependentSessions { get; private set; }
    /// Couverture limitée (journal illisible) : dit avec chaque incident.
    public string Coverage { get; private set; } = "";
    /// Incidents à montrer en encadré : plusieurs observations rapprochées, ou un rapprochement possible signalé.
    public IEnumerable<Incident> Cascades => Incidents.Where(i => i.Members.Count >= 2 || i.Possible.Count > 0);

    /// Codes d'écran bleu produits par des données ou instructions corrompues : mémoire, processeur ou pilote.
    static readonly HashSet<uint> Corruption = [0x0A, 0x19, 0x1A, 0x1E, 0x3B, 0x3D, 0x4E, 0x50, 0x7E, 0x7F, 0x8E, 0xBE, 0xC2, 0xC5, 0xD1, 0xFC, 0x109, 0x139, 0x154, 0x20001];

    /// Signe sans récidive depuis ce délai : il ne suffit plus à rendre un composant suspect.
    const int StaleDays = 30;

    /// Minutes de tests réussis, depuis le dernier incident, pour atténuer un soupçon puis pour le lever.
    static (double Ease, double Clear)? Needs(string key) => key.Split(':')[0] switch
    {
        "cpu" => (12, 60),
        "ram" => (12, 90),
        "gpu" => (8, 30),
        "disk" => (3, 24),
        "power" => (6, 30),
        _ => null, // les pilotes ne se testent pas directement
    };

    /// L'instant présent : tests et alertes de la session seulement, plus l'état actuel des composants. Mêmes règles que l'historique, autre point de départ.
    public static Diagnosis Now(SystemInfo sys, EventHistory history, List<TestResult> results, Session session, DateTime? at = null)
    {
        var now = at ?? DateTime.Now;
        return Build(sys, history.After(session.StartUtc), session.Of(results), null, now, session.AsPeriod(Period.ToUtc(now)), live: true);
    }

    /// Diagnostic de l'instant présent (onglet « Maintenant ») : début de la session en heure locale. Null : historique complet.
    public DateTime? Live { get; private set; }

    /// period : réinitialisation globale des alertes matérielles. Elle ne touche pas « Pilotes et logiciels », dont les alertes autonomes restent.
    public static Diagnosis Build(SystemInfo sys, EventHistory history, List<TestResult> results, Dictionary<string, DateTime>? repairs = null, DateTime? at = null, Period? period = null, bool live = false)
    {
        var now = at ?? DateTime.Now;
        repairs ??= [];
        period ??= Period.Empty;
        DateTime? reset = period.StartUtc?.ToLocalTime();
        var d = new Diagnosis { History = history, ResetAt = live ? null : reset, PeriodWarning = period.Warning, Live = live ? reset : null };
        string mark = live ? "l'ouverture de l'application" : "la réinitialisation"; // point de départ des compteurs cumulatifs
        ComponentReport Add(string key, string title)
        {
            var c = new ComponentReport { Key = key, Title = title, Repaired = repairs.TryGetValue(key, out var t) ? t : null, Reset = key == "software" ? null : reset, Live = live };
            d.Components.Add(c);
            return c;
        }
        var cards = sys.GpuCards ?? [];
        var cpu = Add("cpu", "Processeur"); var ram = Add("ram", "Mémoire vive"); var gpu = Add("gpu", cards.Count == 0 ? "Carte graphique" : "Système graphique (toutes cartes)");
        // Une fiche par carte : un succès sur l'une ne vaut rien pour l'autre. Une carte vue seulement par Windows reste visible, avec la raison.
        var usable = cards.Where(c => c.Available).ToList();
        var cardReports = new List<ComponentReport>();
        foreach (var card in cards)
        {
            var cr = Add(card.Key, card.Available ? TestDef.CardTitle(card, usable) : $"Carte graphique · {card.Name}");
            if (!card.Available) cr.Next = card.Reason;
            cardReports.Add(cr);
        }
        foreach (var key in results.SelectMany(r => r.Errors.Select(e => e.Key).Append(r.Key)).Where(k => k.StartsWith("gpu:", StringComparison.Ordinal)).Distinct().ToList())
            if (d.Components.All(c => c.Key != key))
            {
                string name = results.SelectMany(r => r.Gpus ?? []).FirstOrDefault(g => g.Target.Key == key)?.Target.Name ?? "inconnue";
                cardReports.Add(Add(key, $"Carte graphique · {name} (non détectée actuellement)"));
            }
        foreach (var disk in sys.Disks) Add(disk.Key, "Disque " + disk.Title);
        var power = Add("power", "Alimentation et stabilité sous charge combinée");
        // Signes matériels qui ne désignent aucun composant précis : jamais rangés d'office sous le processeur ou l'alimentation.
        var platform = Add("platform", "Carte mère et interconnexions");
        var soft = Add("software", "Pilotes et logiciels");
        ComponentReport? Get(string key) => d.Components.FirstOrDefault(c => c.Key == key);
        // Ce qui précède une réparation ou la réinitialisation ne concerne plus le diagnostic actif. Comparaison en UTC : changement d'heure sans effet.
        static bool Counts(ComponentReport? c, DateTime t) => c != null && (c.Since is not { } s || Period.ToUtc(t) > Period.ToUtc(s));
        // Éléments archivés par la seule réinitialisation globale, pour l'annoncer (jamais pour un verdict).
        d.Archived = period.StartUtc == null || live ? 0
            : results.Count(r => period.Archived(r.Start)) + history.BugChecks.Count(b => period.Archived(b.Time)) + Programs.Varied([.. history.Faults.Where(f => period.Archived(f.Time))]).Count
              + history.Events.Concat(results.SelectMany(r => r.Windows ?? [])).Where(e => period.Archived(e.Time)).Select(e => (e.Record, e.Time, e.Text)).Distinct().Count();

        // 1. Tests de l'application.
        var passes = new List<TestResult>();
        foreach (var r in results)
        {
            string when = $"{r.Start:dd/MM HH:mm}";
            if (Proofs.Simulated(r)) continue; // simulation ou rejeu : jamais un signe de santé
            // Injection volontaire et écart dû à la référence de l'hôte : jamais imputés au composant testé.
            foreach (var g in r.Errors.Where(Proofs.Real).GroupBy(e => e.Key))
                if (Get(g.Key) is { } c && Counts(c, r.Start))
                {
                    // Pièce changée ou identité incertaine : l'écart reste écrit, sans accuser la pièce d'aujourd'hui.
                    if (Identity.Of(r, g.Key, sys) is var fit && (fit == Fit.Other || fit == Fit.Unknown))
                    {
                        c.Evidence.Add(new(g.Any(Proofs.Verified) ? 1 : 0, $"Test « {r.Name} » du {when} : {Plural(g.Count(), "erreur")}, non attribuée{(g.Count() > 1 ? "s" : "")}. {Identity.Reason(r, g.Key, sys)}. Refaites le test pour savoir ce qu'il en est aujourd'hui", r.Start) { Solidity = "Attribution incertaine" });
                        continue;
                    }
                    // Disque figé plus de 3 s : ralentissement, distinct d'une donnée fausse et d'une erreur d'entrée-sortie.
                    var stalls = g.Where(Proofs.Stall).ToList();
                    if (stalls.Count > 0)
                        c.Evidence.Add(new(2, $"Test « {r.Name} » du {when} : le disque s'est figé plus de 3 s ({Plural(stalls.Count, "fois", "fois")}). Ralentissement sans donnée fausse ni erreur d'entrée-sortie : à surveiller, ce n'est pas une corruption", r.Start));
                    if (stalls.Count == g.Count()) continue;
                    bool card = g.Key.StartsWith("gpu:", StringComparison.Ordinal);
                    long exact = g.Key == "cpu" && r.Cpu is { } s ? Math.Max(s.Faults, g.Count()) : g.Key == "ram" && r.Ram is { } rs ? Math.Max(rs.Faults, g.Count())
                        : card ? Math.Max(g.Sum(e => e.Gpu?.Count ?? 1), r.Gpus?.Where(x => x.Target.Key == g.Key).Sum(x => x.Faults) ?? 0) : g.Count();
                    if (!card && g.Key.StartsWith("disk", StringComparison.Ordinal)) exact -= stalls.Count;
                    var data = g.FirstOrDefault(e => e.Disk is { Kind: DiskFault.Data })?.Disk;
                    bool proof = g.Any(Proofs.Verified); // un écart vérifié reste une preuve, même si le test plante ensuite
                    // Blocage avant tout travail : rien n'a été vérifié, la cause est inconnue. Il pèse moins qu'un arrêt en plein travail.
                    c.Evidence.Add(new(r.Status == TestStatus.Crashed && !proof ? g.All(e => Proofs.Stall(e) || e.Kind == TestRunner.NeverStarted) ? 2 : 5 : 10,
                        $"Test « {r.Name} » du {when} : {(exact >= 200 && r.Cpu == null && r.Ram == null && !card ? "au moins 200 erreurs" : Plural((int)Math.Min(exact, int.MaxValue), "erreur"))}. {(proof && g.Key == "cpu" ? CpuText.Conclusion(r) : proof && card ? GpuText.Conclusion(r) : data != null ? $"Donnée relue différente de celle écrite. {DiskText.Fault(data)} {DiskText.DataFirst}" : proof && g.Key == "ram" ? RamText.Conclusion(r) : g.First(e => !Proofs.Stall(e)).Text)}", r.Start)
                        { Solidity = !proof ? "" : Proofs.Solidity(Proofs.Best(g), exact) });
                    // Carte intégrée : sa mémoire est la mémoire vive. Un écart de mémoire n'invente pas une panne de mémoire vidéo dédiée.
                    if (card && g.Any(e => e.Gpu is { Kind: "mémoire" }) && (r.Gpus?.FirstOrDefault(x => x.Target.Key == g.Key)?.Target.Shared ?? cards.FirstOrDefault(x => x.Key == g.Key)?.Shared) == true && Counts(ram, r.Start))
                        ram.Evidence.Add(new(1, $"Test « {r.Name} » du {when} : écart dans la mémoire d'une carte intégrée, qui utilise la mémoire vive. Piste à vérifier par le test de la mémoire", r.Start) { Solidity = "Piste à vérifier" });
                }
            // Référence du processeur devenue inutilisable : les comparaisons qui en dépendent ne concluent rien et la carte n'en reçoit aucun crédit.
            if (r.Gpus?.Any(g => g.End == GpuSummary.BadReference) == true && Counts(cpu, r.Start))
            {
                cpu.Evidence.Add(new(2, $"Pendant le test « {r.Name} » du {when}, la référence de contrôle calculée par le processeur est devenue inutilisable : les comparaisons qui en dépendaient ne sont pas concluantes, la carte n'en reçoit aucun crédit. Piste à vérifier : processeur, mémoire vive ou chemin mémoire de l'hôte", r.Start) { Solidity = "Piste à vérifier" });
                if (Counts(ram, r.Start)) ram.Evidence.Add(new(1, $"Référence du processeur inutilisable pendant le test « {r.Name} » du {when} : la mémoire vive reste une piste", r.Start) { Solidity = "Piste à vérifier" });
            }
            // Test du disque : la référence calculée par l'hôte s'est contredite. Le disque n'est pas mis en cause, ses résultats dépendants sont suspendus.
            if (r.Errors.Any(e => e.Disk?.Origin == DiskFault.Reference) && Counts(cpu, r.Start))
                cpu.Evidence.Add(new(2, $"Pendant le test « {r.Name} » du {when}, le calcul de contrôle fait par le processeur et la mémoire s'est contredit : les écarts relevés ne sont pas attribués au disque et les résultats qui en dépendent sont suspendus", r.Start) { Solidity = "Piste à vérifier" });
            // Même chose pendant le test de la mémoire : la valeur attendue a changé, l'essai ne juge plus rien.
            if (r.Ram?.ReferenceFaults > 0 && Counts(cpu, r.Start))
            {
                cpu.Evidence.Add(new(2, $"Pendant le test « {r.Name} » du {when}, les calculs de contrôle se sont contredits : verdict de la mémoire suspendu. Piste à vérifier du côté du processeur, sans exclure la mémoire", r.Start) { Solidity = "Piste à vérifier" });
                if (Counts(ram, r.Start)) ram.Evidence.Add(new(1, $"Verdict suspendu pendant le test « {r.Name} » du {when} : la mémoire vive reste une piste", r.Start) { Solidity = "Piste à vérifier" });
            }
            // Référence du processeur contredite par lui-même pendant un test de carte : signe contre le processeur, la carte n'est pas en cause.
            if (r.Gpus?.Sum(g => g.CpuDisagreements) is > 0 and var disagree && Counts(cpu, r.Start))
                cpu.Evidence.Add(new(5, $"Pendant le test « {r.Name} » du {when}, le processeur a donné {Plural((int)Math.Min(disagree, int.MaxValue), "fois")} deux résultats différents pour un même calcul de référence. La carte n'est pas en cause pour ces calculs : signe possible d'un processeur ou d'une mémoire vive instable, à confirmer par le test du processeur", r.Start));
            // Parcours carte mère : résumé par chemin, hypothèses vérifiables, aucun crédit à un composant.
            if (r.Board is { Simulated: false } && Counts(platform, r.Start) && Identity.Of(r, "platform", sys) != Fit.Same)
                platform.Evidence.Add(new(0, $"Parcours du {when} non repris ici. {Identity.Reason(r, "platform", sys)}", r.Start));
            else if (r.Board is { Simulated: false } bs && Counts(platform, r.Start))
            {
                platform.Paths.Clear();
                platform.Paths.AddRange(bs.Paths.Select(p => $"{p.Name} : {p.State}" + (p.Detail != "" ? $" ({p.Detail})" : "")));
                foreach (var h in bs.Hypotheses) platform.Evidence.Add(new(1, $"Parcours du {when} : {h}", r.Start) { Solidity = "Piste à vérifier" });
                if (bs.Halt != "") platform.Evidence.Add(new(1, $"Parcours du {when} arrêté par sécurité : {bs.Halt}. Cause non localisée", r.Start) { Solidity = "Piste à vérifier" });
                foreach (var l in bs.Lost) platform.Evidence.Add(new(1, $"Parcours du {when} : {l}", r.Start) { Solidity = "Piste à vérifier" });
                // Un simple inventaire ne change pas le constat du dernier parcours ; un parcours plus récent le remplace.
                if (r.Status != TestStatus.Inventory) platform.Observed = bs.Complete && !bs.Anomaly && bs.Verdict == BoardSummary.Best ? BoardSummary.Best : "";
            }
            if (Get(r.Key) is not { } own || !Counts(own, r.Start)) continue;
            // Le PC s'est arrêté avec d'autres pièces, ou rien ne dit que c'étaient celles-ci : l'arrêt reste écrit, la pièce d'aujourd'hui n'est pas soupçonnée.
            if (r.Status == TestStatus.PcCrash && Identity.Of(r, r.Key, sys) is Fit.Other or Fit.Unknown)
            {
                own.Evidence.Add(new(0, $"Le PC s'est arrêté pendant le test « {r.Name} » du {when}, à l'étape « {r.LastStep} ». {Identity.Reason(r, r.Key, sys)} : cet arrêt n'est pas attribué", r.Start.AddSeconds(r.Seconds)) { Solidity = "Attribution incertaine" });
                continue;
            }
            // Charge combinée : le nom du test (« Alimentation ») n'est pas une cause. Un seul composant chargé : piste à vérifier, sans preuve de calcul faux.
            if (r.Status == TestStatus.PcCrash && own == power)
                own.Evidence.Add(new(1, $"Le PC s'est arrêté pendant la charge combinée « {r.Name} » du {when}, à l'étape « {r.LastStep} » : instabilité sous charge combinée, cause à isoler (processeur, mémoire, carte graphique ou alimentation)", r.Start.AddSeconds(r.Seconds)) { Solidity = "Cause indéterminée" });
            else if (r.Status == TestStatus.PcCrash)
                own.Evidence.Add(new(5, $"Le PC s'est arrêté pendant le test « {r.Name} » du {when}, à l'étape « {r.LastStep} » : piste à vérifier, aucun calcul faux n'a été vérifié", r.Start.AddSeconds(r.Seconds)) { Solidity = "Piste à vérifier" });
            // L'application elle-même s'est arrêtée : observation sans poids, un défaut du programme, un pilote ou une fermeture forcée l'expliquent aussi.
            else if (r.Status == TestStatus.AppCrash)
                own.Evidence.Add(new(0, $"L'application s'est arrêtée pendant le test « {r.Name} » du {when}, à l'étape « {r.LastStep} », sans redémarrage de Windows. Cela ne désigne aucun composant. Refaites le même test : un nouvel arrêt à la même étape est à signaler", r.Start.AddSeconds(r.Seconds)) { Solidity = "Cause indéterminée" });
            // Une entrée réussie sans durée acquise (essai, rejeu, protocole incomplet) n'influence aucun verdict, même par sa seule présence.
            if (Earned(r) > 0)
            {
                if (Identity.Of(r, r.Key, sys) == Fit.Same) passes.Add(r);
                else own.Evidence.Add(new(0, $"Réussite du {when} non comptée. {Identity.Reason(r, r.Key, sys)}", r.Start));
            }
        }
        foreach (var r in results.Where(r => r.Ram != null && !Proofs.Simulated(r) && Counts(ram, r.Start) && Counts(cpu, r.Start)))
            if (OneReader(r) is var (weight, target, said) && said != "") (target == "cpu" ? cpu : ram).Evidence.Add(new(weight, $"Test « {r.Name} » du {r.Start:dd/MM HH:mm} : {said}", r.Start) { Solidity = "Piste à vérifier" });

        // 2. Journal de Windows, complété par les incidents gardés avec les tests (journal effacé depuis, ou illisible).
        var events = history.Events.ToList();
        foreach (var r in results)
            foreach (var e in (r.Windows ?? []).Select(EventHistory.Normalize))
                if (!events.Any(h => e.Record != 0 && h.Record != 0 ? h.Record == e.Record && (h.Provider == null || e.Provider == null || h.Provider == e.Provider) && Math.Abs((h.Time - e.Time).TotalSeconds) < 1
                    : h.Key == e.Key && h.Text == e.Text && h.Time >= r.Start && h.Time <= r.Start.AddSeconds(r.Seconds + 5))) events.Add(e);
        events = Identity.Review(events, results, sys);
        foreach (var g in events.Where(e => Counts(Get(e.Key), e.Time)).GroupBy(e => (e.Key, e.Text)))
        {
            var last = g.Max(e => e.Time);
            int weight = g.First().Weight;
            string text = $"{g.Key.Text} : {Plural(g.Count(), "fois", "fois")}, la dernière le {last:dd/MM/yyyy HH:mm}";
            // Arrêts brutaux répétés : piste à vérifier, jamais une preuve de panne d'alimentation (Microsoft Learn, Kernel-Power 41).
            // Erreur corrigée d'une liaison, revenue pendant des tests : la piste gagne de l'intérêt, sans verdict sur un composant.
            if (g.Key.Key == "platform" && weight == 1 && g.Where(e => results.Any(r => r.Status != TestStatus.Inventory && r.Board is not { Simulated: true } && e.Time >= r.Start && e.Time <= r.Start.AddSeconds(r.Seconds + 5))).Select(e => e.Time).Distinct().Count() is >= 2 and var loaded)
            { weight = 2; text += $", dont {loaded} fois pendant des tests : la répétition sous charge renforce cette piste, sans désigner de composant"; }
            if (g.Key.Text == EventHistory.AbruptText && g.Select(e => e.Time).Distinct().Count() >= 3) { weight = 2; text += " : piste à vérifier (alimentation, carte mère ou PC figé), pas une preuve"; }
            Get(g.Key.Key)!.Evidence.Add(new(weight, text, last) { When = [.. g.Select(e => e.Time)], Solidity = g.Key.Key == "platform" || g.Key.Text == EventHistory.AbruptText ? "Cause indéterminée" : "" });
        }
        AnalyseBugChecks(history.BugChecks, sys, cpu, ram, gpu, soft, platform, Get, (c, t) => Counts(c, t), period.Archived);
        Programs.Analyse(history, cpu, ram, soft, Counts, Corruption.Contains);

        // 2 bis. Historique croisé des disques et de leurs emplacements : une même unité sur plusieurs chemins, ou plusieurs unités sur un seul.
        var failures = results.Where(r => r.Disk is { Path: not "", Simulated: false } && Counts(Get(r.Key) ?? platform, r.Start)
            && !Proofs.Simulated(r) && r.Errors.Any(e => !Proofs.Stall(e) && Proofs.Real(e))).ToList();
        foreach (var unit in failures.GroupBy(r => r.Key).Where(g => g.Select(r => r.Disk!.Path).Distinct().Count() >= 2))
            Get(unit.Key)?.Evidence.Add(new(1, $"Ce même disque a donné des erreurs à {unit.Select(r => r.Disk!.Path).Distinct().Count()} emplacements différents : ces essais comparables renforcent la piste du disque lui-même, plutôt que celle d'un emplacement ou d'un câble", unit.Max(r => r.Start)) { Solidity = "Piste à vérifier" });
        foreach (var place in failures.GroupBy(r => r.Disk!.Path).Where(g => g.Select(r => r.Key).Distinct().Count() >= 2 && Counts(platform, g.Max(r => r.Start))))
        {
            var units = place.Select(r => r.Key).Distinct().ToList();
            bool elsewhere = units.Any(u => results.Any(r => r.Key == u && r.Status == TestStatus.Ok && r.Disk is { Path: not "" } x && x.Path != place.Key));
            platform.Evidence.Add(new(2, $"{units.Count} disques différents ont donné des erreurs au même emplacement ou derrière le même contrôleur{(elsewhere ? ", et au moins l'un d'eux réussit ailleurs" : "")} : ces essais comparables renforcent la piste de l'emplacement, du câble ou de la carte mère, sans la prouver", place.Max(r => r.Start)) { Solidity = "Piste à vérifier" });
        }

        // 3. Caractéristiques connues du matériel.
        if (sys.CpuFamily == 6 && sys.CpuModel is 0xB7 or 0xBF && Regex.IsMatch(sys.Cpu, @"i[79]-1[34]\d{3}|i5-1[34]6\d{2}K"))
        {
            if (sys.Microcode is > 0 and < 0x12B)
                cpu.Evidence.Add(new(3, $"Modèle touché par le défaut de tension des Intel 13e/14e génération, et microcode 0x{sys.Microcode:X} antérieur au correctif 0x12B"));
            else
                cpu.Evidence.Add(new(live ? 0 : 1, $"Modèle touché par le défaut de tension des Intel 13e/14e génération. Le correctif est actif (microcode 0x{sys.Microcode:X}), mais il ne répare pas un processeur déjà abîmé", cpu.Repaired ?? DateTime.MinValue));
        }
        var owner = Topology.SharedControllers(sys.Devices, sys.Disks);
        foreach (var disk in sys.Disks)
        {
            var c = Get(disk.Key)!;
            if (disk.Health == 2) c.Evidence.Add(new(5, $"Windows déclare ce disque en mauvaise santé. {DiskText.DataFirst}") { Solidity = "État déclaré par Windows" });
            else if (disk.Health == 1) c.Evidence.Add(new(3, "Windows signale un avertissement sur l'état de ce disque") { Solidity = "État déclaré par Windows" });
            if (disk.Mapping != "") c.Evidence.Add(new(0, $"Portée limitée : {disk.Mapping}"));
            if (disk.Counters is { } rc)
            {
                // Compteurs de Windows, sans interprétation propre à un fabricant.
                ulong uncorrected = (rc.ReadErrors ?? 0) + (rc.WriteErrors ?? 0);
                if (uncorrected > 0) c.Evidence.Add(new(live ? 0 : 3, $"Windows compte {uncorrected} erreur(s) de lecture ou d'écriture non corrigée(s) sur ce disque{(live ? " depuis sa mise en service" : "")}. {DiskText.DataFirst}") { Solidity = "Compteur de Windows" });
                if (disk.Media != "HDD" && disk.Nvme == null && rc.WearPct >= 100) c.Evidence.Add(new(2, $"Usure déclarée au-delà de la durée prévue ({rc.WearPct} %) : à surveiller, ce n'est pas une preuve de panne") { Solidity = "Compteur de Windows" });
            }
            // Compteur cumulatif après une réinitialisation : seule une hausse mesurée sur le même disque est une nouvelle erreur.
            bool sinceReset = c.Reset != null && c.Since == c.Reset;
            var baseline = sinceReset ? period.Baseline(disk.Key) : null;
            if (disk.Nvme is not { } n)
            {
                if (baseline?.MediaErrors > 0) c.Evidence.Add(new(0, $"{baseline.MediaErrors} erreur(s) d'intégrité relevée(s) à {mark} ; compteur illisible actuellement : évolution inconnue"));
                continue;
            }
            // Deux espaces de noms d'un même contrôleur NVMe rendent le même journal global : une seule alerte, rappelée sur l'autre disque.
            if (owner.TryGetValue(disk.Key, out var main))
            {
                bool danger = n.CriticalWarning != 0 || n.MediaErrors > 0 || n.SparePct < n.SpareThreshold;
                c.Evidence.Add(danger ? new(1, $"Même contrôleur NVMe que « {main} », où son alerte globale est comptée une seule fois. Les données de ce volume sont aussi concernées. {DiskText.DataFirst}") { Solidity = "État déclaré par le disque" }
                    : new(0, $"Même contrôleur NVMe que « {main} » : santé commune, affichée une seule fois"));
                continue;
            }
            // Alerte active : visible quelle que soit la réinitialisation.
            if (n.CriticalWarning != 0) c.Evidence.Add(new(n.ReadOnly ? 8 : 5, $"Le disque déclare une alerte critique : {string.Join(", ", n.Warnings)}. Les écritures de test sont bloquées. {DiskText.DataFirst}") { Solidity = "État déclaré par le disque" });
            if (!sinceReset) { if (n.MediaErrors > 0) c.Evidence.Add(new(5, $"{n.MediaErrors} erreur(s) d'intégrité enregistrée(s) par le disque")); }
            else
            {
                string? unknown = baseline == null ? $"le disque n'a pas été relevé à {mark}"
                    : disk.Serial == "" || baseline.Serial != disk.Serial ? "identité du disque non garantie"
                    : baseline.MediaErrors is not { } read ? $"le compteur était illisible à {mark}"
                    : n.MediaErrors == null ? "le compteur est illisible actuellement"
                    : n.MediaErrors < read ? $"le compteur a baissé depuis {mark} ({read} → {n.MediaErrors}), ce qui ne signifie pas une réparation"
                    : null;
                if (unknown != null)
                {
                    if (n.MediaErrors == null)
                        c.Evidence.Add(new(0, $"Erreurs d'intégrité : compteur illisible actuellement ({(baseline?.MediaErrors is { } was ? $"{was} à {mark}" : "aucun relevé antérieur")}) : évolution inconnue"));
                    else if (n.MediaErrors > 0 || baseline?.MediaErrors > n.MediaErrors)
                        c.Evidence.Add(new(live ? 0 : 1, $"{n.MediaErrors} erreur(s) d'intégrité enregistrée(s) par le disque depuis sa mise en service ; évolution inconnue depuis {mark} : {unknown}"));
                }
                else
                {
                    UInt128 before = baseline!.MediaErrors!.Value, fresh = n.MediaErrors!.Value - before;
                    if (fresh > 0) c.Evidence.Add(new(5, $"{Plural((int)UInt128.Min(fresh, int.MaxValue), "nouvelle erreur d'intégrité", "nouvelles erreurs d'intégrité")} depuis {mark} ({before} → {n.MediaErrors})"));
                    if (before > 0) c.Evidence.Add(new(0, $"{before} erreur(s) d'intégrité enregistrée(s) avant {mark} : contexte, sans effet sur le diagnostic actif"));
                }
            }
            if (n.SparePct < n.SpareThreshold) c.Evidence.Add(new(5, $"Réserve de secours épuisée ({n.SparePct} %)"));
            if (n.UsedPct >= 100) c.Evidence.Add(new(2, $"Endurance consommée au-delà de la durée prévue ({n.UsedPct} %) : à surveiller, ce n'est pas une preuve de panne") { Solidity = "État déclaré par le disque" });
            if (DiskText.Heat(n) is { } heat) c.Evidence.Add(new(heat.Weight, heat.Text) { Solidity = "État déclaré par le disque" });
        }

        // Erreur PCI Express désignant un périphérique : candidats derrière le même port, d'après l'arbre des périphériques. Aucune propagation.
        if (sys.Devices.Count > 0)
            for (int i = 0; i < platform.Evidence.Count; i++)
                if (Regex.Match(platform.Evidence[i].Text, @"WHEA 17\), périphérique ([0-9A-F]{4}):([0-9A-F]{4})(?:, place \d+:([0-9A-F]{2}):([0-9A-F]{2})\.(\d))?") is { Success: true } m
                    && Topology.Candidates(sys.Devices, m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Success ? (Convert.ToInt32(m.Groups[3].Value, 16), Convert.ToInt32(m.Groups[4].Value, 16), m.Groups[5].Value[0] - '0') : null) is { Count: > 0 } cand)
                    platform.Evidence[i] = platform.Evidence[i] with { Text = platform.Evidence[i].Text + $". Candidats à vérifier : {string.Join(", ", cand)} ; aucun n'est déclaré défaillant" };

        // 3 bis. Observations actives, regroupées en incidents par une seule fonction pure, partagée par la fenêtre et les rapports.
        var obs = new List<Observation>();
        foreach (var r in results)
        {
            if (Proofs.Simulated(r)) continue;
            string session = $"{r.Id}@{Period.ToUtc(r.Start):yyyyMMddHHmmssfff}";
            Observation Seen(string kind, string target, int weight, string text) => new()
            {
                Source = ObservationSource.Test, Kind = kind, Target = target, TargetReliable = target != "power", Time = Period.ToUtc(r.Start), End = Period.ToUtc(r.Start.AddSeconds(r.Seconds)), Session = session,
                Phase = r.LastStep, Boot = r.Boot is { } b ? Period.ToUtc(b) : null, Weight = weight, Text = text,
            };
            bool Mine(string target) => Counts(Get(target) ?? Get(r.Key), r.Start);
            int before = obs.Count;
            // Une observation par composant en écart : la carte graphique ne fait pas oublier le disque, ni l'inverse.
            foreach (var g in r.Errors.Where(Proofs.Real).GroupBy(e => e.Key).Where(g => Mine(g.Key)))
            {
                var proofs = g.Where(Proofs.Verified).ToList();
                if (proofs.Count > 0)
                {
                    long data = proofs.Count(Proofs.Data), wrong = proofs.Count - data;
                    if (wrong > 0) wrong = g.Key == "cpu" && r.Cpu is { } s ? Math.Max(s.Faults, wrong) : g.Key == "ram" && r.Ram is { } m ? Math.Max(m.Faults, wrong)
                        : g.Key.StartsWith("gpu", StringComparison.Ordinal) ? Math.Max(proofs.Sum(e => e.Gpu?.Count ?? 1), r.Gpus?.Where(x => x.Target.Key == g.Key).Sum(x => x.Faults) ?? 0) : wrong;
                    obs.Add(Seen(wrong > 0 ? "calcul" : "donnees", g.Key, 10, $"Test « {r.Name} » : {string.Join(" et ", new[] { wrong > 0 ? Plural((int)Math.Min(wrong, int.MaxValue), "comparaison fausse", "comparaisons fausses") : "", data > 0 ? Plural((int)data, "donnée relue fausse", "données relues fausses") : "" }.Where(x => x != ""))}")
                        with { TargetReliable = Identity.Of(r, g.Key, sys) is Fit.Same or Fit.Adjusted, Proof = true, Comparisons = wrong, Falsified = data, FalseData = data > 0, Confirmed = Proofs.Best(proofs), Replay = proofs.Select(Proofs.ReplayLabel).FirstOrDefault(x => x != "") ?? "" });
                }
                var rest = g.Where(e => !Proofs.Verified(e) && !Proofs.Halted(e)).ToList();
                if (rest.Count == 0) continue;
                obs.Add(rest.All(Proofs.Stall) ? Seen("ralentissement", g.Key, 2, $"Disque figé plus de 3 s pendant le test « {r.Name} »") : Seen("erreurs", g.Key, 10, $"Test « {r.Name} » : {Plural(rest.Count, "erreur")}"));
            }
            if (!Mine(r.Key)) continue;
            // Fin anormale ou référence perdue : dites en plus des écarts, jamais à leur place.
            bool reference = r.Gpus?.Any(g => g.End == GpuSummary.BadReference || g.CpuDisagreements > 0) == true || r.Ram?.ReferenceFaults > 0;
            if (r.Status == TestStatus.PcCrash) obs.Add(Seen("arret-pc", r.Key, r.Key == "power" ? 1 : 5, $"Arrêt du PC pendant le test « {r.Name} », à l'étape « {r.LastStep} »"));
            else if (r.Status == TestStatus.AppCrash) obs.Add(Seen("appli-plantee", r.Key, 0, $"L'application s'est arrêtée pendant le test « {r.Name} », à l'étape « {r.LastStep} » (pas une preuve matérielle)"));
            else if (r.Status == TestStatus.Crashed) obs.Add(Seen("test-plante", r.Key, 0, $"Le test « {r.Name} » s'est arrêté anormalement (pas une preuve matérielle)"));
            if (reference) obs.Add(Seen("reference", r.Key, 2, $"Référence du processeur inutilisable ou contredite pendant le test « {r.Name} »"));
            if (obs.Count == before && (r.Windows ?? []).Any(e => Counts(Get(EventHistory.Normalize(e).Key), e.Time))) obs.Add(Seen("session", r.Key, 0, $"Test « {r.Name} »"));
        }
        foreach (var e in events.Where(e => Counts(Get(e.Key), e.Time)))
            obs.Add(new Observation
            {
                Source = ObservationSource.Windows, Target = e.Key, Candidates = e.Candidates ?? [], Time = Period.ToUtc(e.Time), Provider = e.Provider, Code = e.Code, Record = e.Record,
                Weight = e.Weight, Text = e.Text, Limited = e.Provider == null,
                TargetReliable = e.Key is not ("platform" or "power"),
                Kind = e.Key switch
                {
                    "gpu" => "graphique", "cpu" => "processeur", "ram" => "memoire",
                    "power" => "arret-brutal",
                    "platform" => e.Candidates is { Length: > 0 } ? "stockage" : "liaison",
                    _ when e.Key.StartsWith("disk", StringComparison.Ordinal) => e.Provider is "Ntfs" or "Microsoft-Windows-Ntfs" ? "systeme-fichiers" : "stockage",
                    _ when e.Key.StartsWith("gpu", StringComparison.Ordinal) => "graphique",
                    _ => e.Key,
                },
            });
        foreach (var x in history.Restarts.Where(x => x.BugCheck != 0 && !period.Archived(x.Time)))
            obs.Add(new Observation { Source = ObservationSource.Restart, Kind = "redemarrage", Time = Period.ToUtc(x.Time), Record = x.Record, Provider = "Microsoft-Windows-Kernel-Power", Code = 41, BugCheck = x.BugCheck, TargetReliable = false, Text = $"Redémarrage noté par Windows après l'écran bleu 0x{x.BugCheck:X}" });
        foreach (var b in history.BugChecks.Where(b => !period.Archived(b.Time)))
            obs.Add(new Observation { Source = ObservationSource.BlueScreen, Kind = "ecran-bleu", Time = Period.ToUtc(b.Time), BugCheck = b.Code, TargetReliable = false, Weight = 1, Text = $"Écran bleu 0x{b.Code:X}" + (b.Module != null ? $", module cité : {b.Module}" : "") });
        d.Incidents.AddRange(Correlation.Group(obs));
        d.Coverage = history.Gaps != "" ? history.Gaps + (history.ProgramsReadable ? "" : " Les plantages de programmes notés par Windows étaient illisibles.") : !history.Readable ? "Le journal de Windows était illisible : couverture limitée, des événements peuvent manquer." : !history.ProgramsReadable ? "Les plantages de programmes notés par Windows étaient illisibles : couverture limitée." : "";
        d.FalseComparisons = d.Incidents.Sum(i => i.Comparisons);
        d.FalseData = d.Incidents.Sum(i => i.Falsified);
        d.IndependentSessions = d.Incidents.SelectMany(i => i.Members.Select(m => m.Session)).OfType<string>().Distinct().Count();
        // Chaque signe est rattaché aux incidents de ses occurrences : même cible (ou cible inconnue) et même heure, ou pendant la session.
        foreach (var c in d.Components)
            for (int i = 0; i < c.Evidence.Count; i++)
            {
                var e = c.Evidence[i];
                var times = (e.When.Length > 0 ? e.When : e.Last is { } l ? [l] : []).Select(Period.ToUtc).ToList();
                if (times.Count == 0) continue;
                bool Mine(Observation m) => m.Target == c.Key || m.Candidates.Contains(c.Key) || m.Target == null || !m.TargetReliable;
                var ids = d.Incidents.Where(inc => inc.Members.Any(m => times.Contains(m.Time) && (Mine(m) || m.Session != null)
                    || Mine(m) && m.End is { } end && times.Any(t => t >= m.Time && t <= end.AddSeconds(5)))).Select(inc => inc.Id).ToArray();
                if (ids.Length > 0) c.Evidence[i] = e with { Incidents = ids };
            }

        // 4. Les tests réussis depuis chaque signe l'atténuent ou le lèvent.
        foreach (var c in d.Components.Where(c => c != soft && c != gpu))
        {
            var own = passes.Where(p => p.Key == c.Key).ToList();
            // Identité non garantie : les sessions ne se cumulent pas, seule la meilleure compte.
            if (c.Key.StartsWith("gpu:n", StringComparison.Ordinal)) Judge(c, own, now, since => own.Where(p => After(p, since)).Select(Earned).DefaultIfEmpty(0).Max() / 60);
            else Judge(c, own, now);
        }
        // Système graphique : ses signes ne désignent aucune carte. Seuls les tests de toutes les cartes présentes les atténuent, et jamais plus que la moins testée.
        var legacy = passes.Where(p => p.Key == "gpu").ToList();
        // Processeur : cumul, plus longue session et couverture, calculés sur les seuls tests qui suivent le dernier incident pertinent.
        DateTime? cpuFrom = new[] { cpu.Evidence.Where(e => e.Weight > 0).Select(e => e.Last).Max(), cpu.Since }.Max();
        cpu.Cpu = CpuCoverage.Of(passes.Where(p => p.Key == "cpu" && After(p, cpuFrom ?? DateTime.MinValue)).OrderBy(p => p.Start).ToList(), Earned, cpuFrom,
            // Un écart de disque gardé au-delà de la limite ne prouve pas que les essais voisins le sont aussi.
            results.Count >= Store.Kept && results.TakeLast(Store.Kept).Min(r => r.Start) > (cpuFrom ?? DateTime.MinValue));
        if (!live && cpu is { Verdict: Verdict.Clean, Proven: true, Cpu: not null and { Deep: null } })
            cpu.Next = "Le repère de 60 min cumulées est atteint, sans passage complet de 60 min dont la couverture soit connue. Seul le profil approfondi enchaîne toutes ses phases sur cette durée.";
        var testable = cardReports.Where(c => usable.Any(u => u.Key == c.Key)).ToList();
        double CardMinutes(ComponentReport c, DateTime since) => c.Key.StartsWith("gpu:n", StringComparison.Ordinal)
            ? passes.Where(p => p.Key == c.Key && After(p, since)).Select(Earned).DefaultIfEmpty(0).Max() / 60
            : passes.Where(p => p.Key == c.Key && After(p, since)).Sum(Earned) / 60;
        Judge(gpu, legacy, now, since => legacy.Where(p => After(p, since)).Sum(Earned) / 60 + (testable.Count == 0 ? 0 : testable.Min(c => CardMinutes(c, since))));
        if (legacy.Count > 0 && cards.Count > 0) gpu.Passed.Add("Tests d'une version précédente : couverture inconnue, attribués à aucune carte précise");
        DateTime? lastGlobal = gpu.Evidence.Where(e => e.Last != null).Select(e => e.Last).Max();
        foreach (var c in cardReports.Where(c => results.Any(r => r.Key == c.Key)))
        {
            var since = new[] { c.Evidence.Where(e => e.Last != null).Select(e => e.Last).Max(), lastGlobal, c.Since }.Max() ?? DateTime.MinValue;
            var mine = passes.Where(p => p.Key == c.Key && After(p, since)).ToList();
            string profiles = mine.Count == 0 ? "aucun profil terminé" : "profils terminés : " + string.Join(", ", mine.GroupBy(p => p.Profile ?? "?").Select(g => g.Count() > 1 ? $"{g.Key} ×{g.Count()}" : g.Key));
            c.Passed.Add($"Depuis le dernier incident pertinent : {Duration(mine.Sum(Earned))} validées, plus longue session complète {Duration(mine.Select(Earned).DefaultIfEmpty(0).Max())}, {profiles}");
            if (c.Key.StartsWith("gpu:n", StringComparison.Ordinal)) c.Passed.Add("Identité de la carte non garantie : ses tests ne se cumulent pas d'une session à l'autre");
        }

        // Mémoire et processeur innocentés : les écrans bleus qui les accusaient restent à expliquer.
        var shared = cpu.Evidence.Where(e => e.Crashes).ToList();
        if (shared.Count > 0 && shared.All(e => e.Effective == 0) && ram.Evidence.Where(e => e.Crashes) is var ramCrashes && ramCrashes.Any() && ramCrashes.All(e => e.Effective == 0))
        {
            var last = shared.Max(e => e.Last!.Value);
            if (Counts(soft, last))
                soft.Evidence.Add(new(2, "Le processeur et la mémoire ont réussi de longs tests depuis les derniers écrans bleus : un pilote devient l'explication la plus probable", last));
        }
        Judge(soft, [], now);

        // Incidents qui portent tout le soupçon d'un composant : ses signes forts appartiennent tous à des incidents qui touchent aussi d'autres composants.
        List<int>? Driving(ComponentReport c)
        {
            var strong = c.Evidence.Where(e => e.Effective >= 2).ToList();
            return strong.Count == 0 || strong.Any(e => e.Incidents.Length == 0) ? null : strong.SelectMany(e => e.Incidents).Distinct().Order().ToList();
        }
        List<ComponentReport> Touched(int id) => d.Components.Where(x => x.Evidence.Any(e => e.Effective > 0 && e.Incidents.Contains(id))).ToList();
        foreach (var c in d.Components)
            if (c.Verdict >= Verdict.Suspect || c.Verdict == Verdict.Watch && c.Evidence.Any(e => e.Weight >= 2 && e.Effective > 0))
            {
                var others = Driving(c)?.SelectMany(Touched).Where(x => x != c).Distinct().ToList() ?? [];
                if (others.Count == 0) { c.Advice.AddRange(Core.Advice.For(c, sys)); continue; }
                // Symptômes corrélés : une seule série de conseils, celle de l'incident, plus le test du composant.
                c.Advice.Add(new($"Ce signe fait partie d'un incident qui touche aussi : {string.Join(", ", others.Select(x => x.Title))}. Il n'est pas compté comme une panne indépendante : commencez par « À vérifier en premier » dans l'encadré de l'incident."));
                if (Core.Advice.For(c, sys).FirstOrDefault(a => a.Fixes.Any(x => x.Kind == FixKind.RunTest)) is { } test) c.Advice.Add(test);
            }
        if (platform.Evidence.Count == 0 && platform.Paths.Count == 0) d.Components.Remove(platform);
        if (soft.Evidence.Count == 0) d.Components.Remove(soft);
        else if (soft.Verdict == Verdict.Untested) soft.Verdict = Verdict.Clean;
        if (cards.Count > 0 && gpu.Evidence.Count == 0 && legacy.Count == 0) d.Components.Remove(gpu);

        var order = d.Components.OrderByDescending(c => c.Verdict).ThenByDescending(c => c.Score).ToList();
        d.Components.Clear();
        d.Components.AddRange(order);

        var bad = order.Where(c => c.Verdict == Verdict.Faulty).Select(c => c.Title).ToList();
        var sus = order.Where(c => c.Verdict == Verdict.Suspect).Select(c => c.Title).ToList();
        int watch = order.Count(c => c.Verdict == Verdict.Watch);
        // Tous les suspects viennent d'un seul et même incident sans cause établie : un incident, pas plusieurs pannes.
        var drivers = order.Where(c => c.Verdict == Verdict.Suspect).Select(Driving).ToList();
        Incident? single = bad.Count == 0 && drivers.Count > 0 && drivers.All(x => x is { Count: 1 }) && drivers.Select(x => x![0]).Distinct().Count() == 1
            ? d.Incidents.First(i => i.Id == drivers[0]![0]) : null;
        if (single != null && single.Attribution == Correlation.Undetermined && (Touched(single.Id).Count >= 2 || single.Members.Count >= 2))
        {
            d.Headline = $"{IncidentText.Title(single)} ({(sus.Count > 1 ? "pistes" : "piste")} : {string.Join(", ", sus)})";
            return d;
        }
        // Deux alertes indépendantes restent deux alertes : le titre cite aussi les suspects qui accompagnent une erreur constatée.
        d.Headline = bad.Count > 0 ? $"Erreurs constatées : {string.Join(", ", bad)}" + (sus.Count > 0 ? $" ; {Plural(sus.Count, "autre composant suspect", "autres composants suspects")} : {string.Join(", ", sus)}" : "")
            : sus.Count > 0 ? $"{Plural(sus.Count, "composant suspect", "composants suspects")}, en tête : {sus[0]}"
            : live && watch == 0 ? LiveHeadline(results)
            : watch > 0 ? $"{Plural(watch, "composant")} à surveiller, aucun suspect"
            : reset is { } start && order.Any(c => c.Verdict == Verdict.Untested) ? $"Depuis la réinitialisation du {start:dd/MM/yyyy à HH:mm} : aucun nouveau signe, composants à tester"
            : order.Any(c => c.Verdict == Verdict.Untested) ? "Aucun signe d'instabilité pour l'instant, il reste des composants à tester"
            : order.Where(c => c != soft).All(c => c.Proven) ? "Aucune erreur trouvée, repères de durée atteints pour tous les composants"
            : "Aucune erreur trouvée";
        return d;
    }

    /// Aucun signe actif : ce que les tests de la session permettent de dire, ni plus, ni moins.
    static string LiveHeadline(List<TestResult> results)
    {
        int ok = results.Count(r => r.Status == TestStatus.Ok), open = results.Count(r => r.Status is not (TestStatus.Ok or TestStatus.Inventory));
        string unfinished = $"{Plural(open, "test non terminé", "tests non terminés")}, rien n'est conclu";
        return results.Count == 0 ? "Prêt à tester"
            : ok > 0 ? "Aucune erreur trouvée sur ce qui vient d'être testé" + (open > 0 ? $" ; {unfinished} pour le reste" : "")
            : open > 0 ? char.ToUpperInvariant(unfinished[0]) + unfinished[1..]
            : "État relevé, aucun composant testé";
    }

    /// Écarts de mémoire tous lus par le même cœur. Piste du processeur seulement si d'autres lecteurs vérifiés ont eu une occasion comparable, et si l'écart ne reste pas enregistré.
    static (int Weight, string Target, string Text) OneReader(TestResult r)
    {
        var f = r.Errors.Where(e => Proofs.Real(e) && e.Ram != null).Select(e => e.Ram!).ToList();
        if (f.Count < 5 || f.Any(x => !x.Located) || f.Select(x => x.Core).Distinct().Count() != 1) return (0, "", "");
        int core = f[0].Core, places = f.Select(x => x.Segment).Distinct().Count(), motifs = f.Select(x => x.Motif).Distinct().Count();
        long own = r.Ram!.Readers.FirstOrDefault(x => x.Core == core)?.Segments ?? 0;
        int others = r.Ram.Readers.Count(x => x.Core != core && x.Verified && x.Segments * 2 >= own && x.Faults == 0);
        // Même valeur fausse revue par un autre cœur : elle est dans la mémoire, quel que soit le lecteur.
        if (f.Any(x => x.Witness == Reread.SameWrong)) return (0, "", "");
        return others >= 2 && places >= 3 && motifs >= 2
            ? (2, "cpu", $"{Plural(f.Count, "écart")} de mémoire, à {Plural(places, "endroit")} et sur {Plural(motifs, "motif")}, tous lus par le même cœur ({f[0].Where}), alors que {Plural(others, "autre cœur a relu", "autres cœurs ont relu")} autant de mémoire sans écart. Piste à vérifier du côté du processeur")
            : (0, "ram", $"les écarts ont tous été lus par le même cœur ({f[0].Where}), mais {(others < 2 ? "trop peu d'autres cœurs ont eu la même occasion de les voir" : $"ils manquent de diversité ({Plural(places, "endroit")}, {Plural(motifs, "motif")})")} : cela ne désigne pas le processeur");
    }

    /// Passage postérieur à une date ; sans date de référence, tous comptent (y compris un résultat sans date).
    static bool After(TestResult p, DateTime since) => since == DateTime.MinValue || p.Start > since;

    /// Une durée écrite dans le fichier ne suffit pas : état, erreurs et bilan joint doivent tous dire la même chose. Même réponse pour le diagnostic, la fiche, la comparaison et les guides.
    /// Bilan absent : ancien fichier, au contenu inconnu mais légitime. Bilan présent mais incomplet, d'un autre mode, d'une version inconnue ou contredit : aucune durée.
    static bool Sound(TestResult r)
    {
        if (r.Status != TestStatus.Ok || r.Errors.Count > 0 || Proofs.Simulated(r) || Isolation.Pair(r.Id) || r.Planned is > 0 and var planned && r.Credit > planned + 1) return false;
        if (r.Ram is { Format: not RamSummary.Version } || r.Load is { Format: not LoadSummary.Version }) return false;
        return r.Key switch
        {
            "cpu" => r.Cpu is null or { Complete: true, Technical: false, Mode: not "all", Faults: 0 },
            "ram" => r.Ram is null or { Complete: true, Technical: false, Mode: "full", Faults: 0, ReferenceFaults: 0 },
            // Le relevé des pièces et le bilan commun sont arrivés ensemble : l'un sans l'autre n'est pas un ancien fichier.
            "power" => r.Load is { } l ? l.Complete && l.Halt == "" && l.Common >= l.Required : r.Machine == null,
            _ when r.Key.StartsWith("disk:", StringComparison.Ordinal) => r.Disk is null || r.Disk is { Complete: true, Mode: "full", DataFaults: 0, ReferenceFaults: 0 } d && d.Verified >= d.Written,
            _ when r.Key.StartsWith("gpu", StringComparison.Ordinal) => r.Gpus is null || r.Gpus.Count > 0 && r.Gpus.All(g => g is { Format: GpuSummary.Version, Complete: true, Technical: false, Mode: "full", Faults: 0 } && g.End != GpuSummary.BadReference && (r.Key == "gpu" || g.Target.Key == r.Key)),
            _ => true,
        };
    }

    /// Durée acquise et écrite comme telle ; zéro pour un ancien fichier qui ne la dit pas.
    internal static double Counted(TestResult r) => r.Credit > 0 ? Earned(r) : 0;

    /// Secondes acquises par un test réussi. Les anciens fichiers ne donnent que la durée écoulée, à quelques secondes de la durée prévue.
    internal static double Earned(TestResult r) => !Sound(r) ? 0 : r.Credit ?? (Math.Round(r.Seconds / 60) * 60 is var whole && Math.Abs(r.Seconds - whole) <= 3 ? whole : r.Seconds);

    /// Passage long dont le contenu est connu et complet.
    static bool Deep(TestResult p) => p.Key == "ram" ? p.Ram?.Depth == 3 : p.Key != "power" || p.Load is { Complete: true };
    /// Assez complet pour atténuer un soupçon : un premier tri de la mémoire ne suffit pas, même répété. Un ancien test au contenu inconnu peut seulement atténuer.
    static bool Eases(TestResult p) => p.Key != "ram" || (p.Ram != null ? p.Ram.Depth >= 2 : p.Seconds >= 700);

    static void Judge(ComponentReport c, List<TestResult> passes, DateTime now, Func<DateTime, double>? minutes = null)
    {
        var need = Needs(c.Key);
        double Minutes(DateTime since) => (minutes?.Invoke(since) ?? passes.Where(p => After(p, since) && Eases(p)).Sum(Earned) / 60) + 1e-6; // arrondi binaire seulement
        // Mémoire et charge combinée : une suite de passages courts ne vaut pas un passage long mené au bout. Seul le plus long, au contenu connu, peut lever un soupçon.
        bool whole = c.Key is "ram" or "power";
        double Session(DateTime since) => !whole ? Minutes(since) : passes.Where(p => After(p, since) && Deep(p)).Select(Earned).DefaultIfEmpty(0).Max() / 60 + 1e-6;
        double missing = 0;
        for (int i = 0; i < c.Evidence.Count; i++)
        {
            var e = c.Evidence[i];
            if (e.Last is not { } last) continue;
            double done = Minutes(last);
            bool failure = e.Weight >= 10; // vraie erreur de calcul ou de données : jamais totalement effacée sans réparation
            int w = e.Weight;
            string relief = "";
            if (need is { } n)
            {
                if (Session(last) >= n.Clear) { w = failure ? 1 : 0; relief = $"{(failure ? "Atténué" : "Levé")} : {done:F0} min de tests réussis depuis"; }
                else
                {
                    if (done >= n.Ease && w > 1) { w = failure ? 2 : 1; relief = $"Atténué : {done:F0} min de tests réussis depuis"; }
                    missing = Math.Max(missing, whole ? n.Clear : n.Clear - done);
                }
            }
            if (!failure && w > 1 && (now - last).TotalDays > StaleDays) { w = 1; relief = $"Atténué : pas de récidive depuis {(now - last).TotalDays:F0} jours"; }
            c.Evidence[i] = e with { Effective = w, Relief = relief };
        }
        c.Evidence.Sort((a, b) => b.Effective != a.Effective ? b.Effective - a.Effective : b.Weight - a.Weight);

        int max = c.Evidence.Count == 0 ? 0 : c.Evidence.Max(e => e.Effective);
        double total = whole ? passes.Sum(Earned) / 60 : Minutes(DateTime.MinValue);
        c.Verdict = max >= 10 ? Verdict.Faulty : max >= 2 ? Verdict.Suspect : max == 1 ? Verdict.Watch : total > 1e-5 ? Verdict.Clean : Verdict.Untested;
        c.Proven = c.Verdict == Verdict.Clean && need is { } k && Session(DateTime.MinValue) >= k.Clear;
        foreach (var p in passes) c.Passed.Add($"Test du {p.Start:dd/MM HH:mm} réussi ({Duration(Earned(p))})");
        if (need == null) c.Passed.Add(c.Key == "platform" ? "Non testable directement : déduit des signes de Windows, à localiser par les tests des autres composants" : "Non testable directement : déduit des écrans bleus");
        // Disque : aucune minute de test ne passe avant la sauvegarde.
        string safe = c.Key.StartsWith("disk", StringComparison.Ordinal) && max >= 2 ? "Une fois vos fichiers importants sauvegardés : " : "";
        string Later(string s) => safe == "" ? s : safe + char.ToLowerInvariant(s[0]) + s[1..];
        if (c.Live) { c.Next = max == 0 ? c.Next : Later("Refaites ce test pour voir si l'erreur revient."); return; }
        if (c.Since is { } since && since == c.Reset) c.Passed.Add($"Réinitialisation du {since:dd/MM/yyyy à HH:mm} : les signes et les tests antérieurs sont archivés, consultables dans l'historique");
        else if (c.Repaired is { } rep) c.Passed.Add($"Réparé ou remplacé le {rep:dd/MM/yyyy HH:mm} : les signes antérieurs sont ignorés");

        if (max > 0 && missing > 0 && whole) c.Next = Later($"Un passage de {missing:F0} min mené au bout, avec toutes ses étapes, est nécessaire pour lever {(max >= 10 ? "l'essentiel du soupçon" : "les soupçons")} : plusieurs passages courts ne le remplacent pas.");
        else if (max > 0 && missing > 0) c.Next = Later($"Encore {Math.Ceiling(missing):F0} min de tests réussis pour lever {(max >= 10 ? "l'essentiel du soupçon" : "les soupçons")}. Un nouvel incident remet le compteur à zéro.");
        else if (max > 0 && c.Evidence.Any(e => e.Effective > 0 && e.Weight >= 10)) c.Next = "Ce composant a déjà produit des erreurs : il reste à surveiller tant qu'il n'est pas réparé ou remplacé.";
        else if (c.Verdict == Verdict.Clean && !c.Proven && whole && need is { } w0) c.Next = $"Un passage de {w0.Clear:F0} min mené au bout est le repère le plus complet pour {(c.Key == "ram" ? "la mémoire" : "la charge combinée")} : plusieurs passages courts ne le remplacent pas."
            + (passes.Any(p => c.Key == "ram" ? p.Ram == null : p.Load == null) ? " Les tests d'une version précédente ne disent pas ce qu'ils ont vérifié." : "");
        else if (c.Verdict == Verdict.Clean && !c.Proven && need is { } m) c.Next = $"Encore {Math.Ceiling(m.Clear - total):F0} min de tests réussis pour {(c.Key == "cpu" ? $"atteindre le repère de {m.Clear:F0} min cumulées" : "le considérer comme sain")}.";
    }

    static void AnalyseBugChecks(List<BugCheck> everything, SystemInfo sys, ComponentReport cpu, ComponentReport ram, ComponentReport gpu, ComponentReport soft, ComponentReport platform,
        Func<string, ComponentReport?> get, Func<ComponentReport?, DateTime, bool> counts, Func<DateTime, bool> archived)
    {
        void Group(Func<BugCheck, bool> match, ComponentReport? c, int weight, string what)
        {
            var l = everything.Where(b => match(b) && counts(c, b.Time)).ToList();
            if (l.Count > 0) c!.Evidence.Add(new(weight, $"{Plural(l.Count, "écran bleu", "écrans bleus")} {what} ({Codes(l)}), le dernier le {l.Max(b => b.Time):dd/MM/yyyy}", l.Max(b => b.Time)) { When = [.. l.Select(b => b.Time)] });
        }
        Group(b => b.Code is 0x101 or 0x9C, cpu, 3, "d'origine matérielle");
        // 0x124 : le paramètre 1 donne la source de l'erreur (Microsoft Learn, bug check 0x124). 0x4 : PCI Express ; sinon rien ne localise le composant.
        Group(b => b.Code == 0x124 && b.Args is [4, ..], platform, 2, "0x124 signalés par une liaison PCI Express (carte graphique, disque NVMe, carte d'extension ou emplacement de la carte mère) : piste à vérifier");
        Group(b => b.Code == 0x124 && b.Args is not [4, ..], platform, 2, "d'origine matérielle non localisée : processeur, mémoire, carte mère ou alimentation restent possibles, aucun n'est désigné");
        Group(b => b.Code is 0x10E or 0x113 or 0x116 or 0x117 or 0x119, gpu, 2, "du système graphique");
        var system = sys.Disks.FirstOrDefault(x => x.Letters.Contains(char.ToUpperInvariant(Environment.SystemDirectory[0])));
        Group(b => b.Code is 0x24 or 0x77 or 0x7A or 0x7B or 0xED or 0xF4, system == null ? null : get(system.Key), 2, "liés au disque système");
        Group(b => b.Code == 0x9F, soft, 2, "de gestion d'énergie d'un pilote");

        // Une même adresse à l'intérieur d'une page mémoire (12 bits bas) revient si le même code plante : piste logicielle.
        static ulong Place(BugCheck b) => b.Code is 0x3B or 0x1E or 0x7E && b.Args.Length > 1 ? b.Args[1] & 0xFFF : 0;
        var repeated = everything.Where(b => Place(b) != 0).GroupBy(b => (b.Code, b.Args[0], Place(b), archived(b.Time))).Where(g => g.Count() >= 2).SelectMany(g => g).ToHashSet();
        var softRepeated = repeated.Where(b => counts(soft, b.Time)).ToList();
        if (softRepeated.Count > 0)
            soft.Evidence.Add(new(2, $"{Plural(softRepeated.Count, "écran bleu", "écrans bleus")} au même endroit du code, le dernier le {softRepeated.Max(b => b.Time):dd/MM/yyyy} : cela oriente vers un pilote plutôt que vers une panne aléatoire. Piste à vérifier, pas une preuve", softRepeated.Max(b => b.Time)) { When = [.. softRepeated.Select(b => b.Time)], Solidity = "Piste à vérifier" });
        foreach (var m in everything.Where(b => b.Module != null && counts(soft, b.Time)).GroupBy(b => (Module: b.Module!.ToUpperInvariant(), Old: archived(b.Time))).Where(g => g.Count() >= 2).OrderByDescending(g => g.Count()))
            soft.Evidence.Add(new(2, $"Windows cite {m.First().Module} dans {m.Count()} écrans bleus, le dernier le {m.Max(b => b.Time):dd/MM/yyyy}" +
                (m.Key.Module == "FLTMGR.SYS" ? ". Ce composant sert de passage aux antivirus et aux outils de sauvegarde" : "") + ". Piste à vérifier : un module cité n'est pas forcément fautif", m.Max(b => b.Time)) { When = [.. m.Select(b => b.Time)], Solidity = "Piste à vérifier" });

        foreach (var c in new[] { cpu, ram })
        {
            var corrupt = everything.Where(b => Corruption.Contains(b.Code) && !repeated.Contains(b) && counts(c, b.Time)).ToList();
            if (corrupt.Count == 0) continue;
            var last = corrupt.Max(b => b.Time);
            int kinds = corrupt.Select(b => b.Code).Distinct().Count();
            c.Evidence.Add(corrupt.Count >= 3 && kinds >= 3
                ? new(2, $"{corrupt.Count} écrans bleus de {kinds} types différents ({Codes(corrupt)}), le dernier le {last:dd/MM/yyyy} : profil fréquent d'une mémoire ou d'un processeur instable, sans exclure un pilote", last, true) { When = [.. corrupt.Select(b => b.Time)], Solidity = "Piste à vérifier" }
                : new(1, $"{Plural(corrupt.Count, "écran bleu", "écrans bleus")} pouvant venir de la mémoire, du processeur ou d'un pilote ({Codes(corrupt)}), le dernier le {last:dd/MM/yyyy}", last, true) { When = [.. corrupt.Select(b => b.Time)], Solidity = "Cause indéterminée" });
        }
    }

    static string Codes(List<BugCheck> l) => string.Join(", ", l.GroupBy(b => b.Code).OrderByDescending(g => g.Count()).Select(g => $"0x{g.Key:X}" + (g.Count() > 1 ? $" ×{g.Count()}" : "")));
    public static string Plural(int n, string one, string? many = null) => $"{n} {(n > 1 ? many ?? one + "s" : one)}";
    public static string Duration(double s) => s < 90 ? $"{s:F0} s" : $"{Math.Floor(s / 60 + 0.5 / 60):F0} min"; // jamais arrondi vers le haut : 29 min 59 s ne sont pas 30 min
}
