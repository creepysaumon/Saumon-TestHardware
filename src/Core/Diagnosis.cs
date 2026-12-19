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
}

public sealed class ComponentReport
{
    public required string Key { get; init; }
    public required string Title { get; init; }
    public List<Evidence> Evidence { get; } = [];
    public List<string> Passed { get; } = [];
    public List<Advice> Advice { get; } = [];
    public Verdict Verdict { get; set; }
    /// Les tests réussis suffisent à considérer le composant comme sain.
    public bool Proven { get; set; }
    /// Ce qu'il manque pour lever les soupçons.
    public string Next { get; set; } = "";
    public DateTime? Repaired { get; set; }
    /// Réinitialisation globale qui s'applique à ce composant (heure locale), si elle est plus récente que sa réparation.
    public DateTime? Reset { get; set; }
    /// Limite effective : la plus récente de la réinitialisation globale et de la réparation. Ce qui la précède ne compte plus.
    public DateTime? Since => Reset is { } r && (Repaired is not { } p || Period.ToUtc(r) >= Period.ToUtc(p)) ? r : Repaired;
    public int Score => Evidence.Sum(e => e.Effective);

    public string VerdictText => Verdict switch
    {
        Verdict.Faulty => "Erreurs constatées",
        Verdict.Suspect => "Suspect",
        Verdict.Watch => "À surveiller",
        Verdict.Clean => Proven ? "Sain d'après les tests" : "Aucune erreur trouvée",
        _ => Reset != null && Since == Reset ? "À tester depuis la réinitialisation" : "Pas encore testé",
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

    /// period : réinitialisation globale des alertes matérielles. Elle ne touche pas « Pilotes et logiciels », dont les alertes autonomes restent.
    public static Diagnosis Build(SystemInfo sys, EventHistory history, List<TestResult> results, Dictionary<string, DateTime>? repairs = null, DateTime? at = null, Period? period = null)
    {
        var now = at ?? DateTime.Now;
        repairs ??= [];
        period ??= Period.Empty;
        DateTime? reset = period.StartUtc?.ToLocalTime();
        var d = new Diagnosis { History = history, ResetAt = reset, PeriodWarning = period.Warning };
        ComponentReport Add(string key, string title)
        {
            var c = new ComponentReport { Key = key, Title = title, Repaired = repairs.TryGetValue(key, out var t) ? t : null, Reset = key == "software" ? null : reset };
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
        var power = Add("power", "Alimentation et carte mère");
        var soft = Add("software", "Pilotes et logiciels");
        ComponentReport? Get(string key) => d.Components.FirstOrDefault(c => c.Key == key);
        // Ce qui précède une réparation ou la réinitialisation ne concerne plus le diagnostic actif. Comparaison en UTC : changement d'heure sans effet.
        static bool Counts(ComponentReport? c, DateTime t) => c != null && (c.Since is not { } s || Period.ToUtc(t) > Period.ToUtc(s));
        // Éléments archivés par la seule réinitialisation globale, pour l'annoncer (jamais pour un verdict).
        d.Archived = period.StartUtc == null ? 0
            : results.Count(r => period.Archived(r.Start)) + history.BugChecks.Count(b => period.Archived(b.Time))
              + history.Events.Concat(results.SelectMany(r => r.Windows ?? [])).Where(e => period.Archived(e.Time)).Select(e => (e.Record, e.Time, e.Text)).Distinct().Count();

        // 1. Tests de l'application.
        var passes = new List<TestResult>();
        foreach (var r in results)
        {
            string when = $"{r.Start:dd/MM HH:mm}";
            if (r.Cpu is { Simulated: true } or { Mode: "replay" }) continue; // simulation ou rejeu : jamais un signe de santé
            if (r.Gpus?.Any(g => g.Simulated || g.Mode == "replay") == true) continue;
            foreach (var g in r.Errors.Where(e => e.Fault?.Origin != CpuFault.Injection && e.Gpu?.Origin != CpuFault.Injection).GroupBy(e => e.Key))
                if (Get(g.Key) is { } c && Counts(c, r.Start))
                {
                    bool card = g.Key.StartsWith("gpu:", StringComparison.Ordinal);
                    long exact = g.Key == "cpu" && r.Cpu is { } s ? Math.Max(s.Faults, g.Count())
                        : card ? Math.Max(g.Sum(e => e.Gpu?.Count ?? 1), r.Gpus?.Where(x => x.Target.Key == g.Key).Sum(x => x.Faults) ?? 0) : g.Count();
                    bool proof = g.Any(e => e.Fault != null || e.Gpu != null); // un écart vérifié reste une preuve, même si le test plante ensuite
                    c.Evidence.Add(new(r.Status == TestStatus.Crashed && !proof ? 5 : 10,
                        $"Test « {r.Name} » du {when} : {(exact >= 200 && r.Cpu == null && !card ? "au moins 200 erreurs" : Plural((int)Math.Min(exact, int.MaxValue), "erreur"))}. {(proof && g.Key == "cpu" ? CpuText.Conclusion(r) : proof && card ? GpuText.Conclusion(r) : g.First().Text)}", r.Start));
                }
            // Référence du processeur contredite par lui-même pendant un test de carte : signe contre le processeur, la carte n'est pas en cause.
            if (r.Gpus?.Sum(g => g.CpuDisagreements) is > 0 and var disagree && Counts(cpu, r.Start))
                cpu.Evidence.Add(new(5, $"Pendant le test « {r.Name} » du {when}, le processeur a donné {Plural((int)Math.Min(disagree, int.MaxValue), "fois")} deux résultats différents pour un même calcul de référence. La carte n'est pas en cause pour ces calculs : signe d'un processeur ou d'une mémoire vive instable", r.Start));
            if (Get(r.Key) is not { } own || !Counts(own, r.Start)) continue;
            if (r.Status == TestStatus.PcCrash)
                own.Evidence.Add(new(5, $"Le PC s'est arrêté pendant le test « {r.Name} » du {when}, à l'étape « {r.LastStep} »", r.Start.AddSeconds(r.Seconds)));
            // Une entrée réussie sans durée acquise (essai, rejeu, protocole incomplet) n'influence aucun verdict, même par sa seule présence.
            if (r.Status == TestStatus.Ok && r.Cpu is not { Technical: true } && Earned(r) > 0) passes.Add(r);
        }
        var ramErrors = results.Where(r => r.Id == "ram" && Counts(ram, r.Start) && Counts(cpu, r.Start)).SelectMany(r => r.Errors.Select(e => (r.Start, e))).Where(x => x.e.Key == "ram" && x.e.Core >= 0).ToList();
        if (ramErrors.Count >= 5 && ramErrors.Select(x => x.e.Core).Distinct().Count() == 1)
            cpu.Evidence.Add(new(3, $"Toutes les erreurs de mémoire ont été vues par le même cœur ({ramErrors[0].e.Core}) : le processeur est plus probable que la RAM", ramErrors.Max(x => x.Start)));

        // 2. Journal de Windows, complété par les incidents gardés avec les tests (journal effacé depuis, ou illisible).
        var events = history.Events.ToList();
        foreach (var r in results)
            foreach (var e in r.Windows ?? [])
                if (!events.Any(h => e.Record != 0 && h.Record != 0 ? h.Record == e.Record && Math.Abs((h.Time - e.Time).TotalSeconds) < 1
                    : h.Key == e.Key && h.Text == e.Text && h.Time >= r.Start && h.Time <= r.Start.AddSeconds(r.Seconds + 5))) events.Add(e);
        foreach (var g in events.Where(e => Counts(Get(e.Key), e.Time)).GroupBy(e => (e.Key, e.Text)))
        {
            var last = g.Max(e => e.Time);
            Get(g.Key.Key)!.Evidence.Add(new(g.First().Weight, $"{g.Key.Text} : {Plural(g.Count(), "fois", "fois")}, la dernière le {last:dd/MM/yyyy HH:mm}", last));
        }
        AnalyseBugChecks(history.BugChecks, sys, cpu, ram, gpu, soft, Get, (c, t) => Counts(c, t), period.Archived);

        // 3. Caractéristiques connues du matériel.
        if (sys.CpuFamily == 6 && sys.CpuModel is 0xB7 or 0xBF && Regex.IsMatch(sys.Cpu, @"i[79]-1[34]\d{3}|i5-1[34]6\d{2}K"))
        {
            if (sys.Microcode is > 0 and < 0x12B)
                cpu.Evidence.Add(new(3, $"Modèle touché par le défaut de tension des Intel 13e/14e génération, et microcode 0x{sys.Microcode:X} antérieur au correctif 0x12B"));
            else
                cpu.Evidence.Add(new(1, $"Modèle touché par le défaut de tension des Intel 13e/14e génération. Le correctif est actif (microcode 0x{sys.Microcode:X}), mais il ne répare pas un processeur déjà abîmé", cpu.Repaired ?? DateTime.MinValue));
        }
        foreach (var disk in sys.Disks)
        {
            var c = Get(disk.Key)!;
            if (disk.Health is 1 or 2) c.Evidence.Add(new(5, "Windows déclare ce disque en mauvaise santé"));
            // Compteur cumulatif après une réinitialisation : seule une hausse mesurée sur le même disque est une nouvelle erreur.
            bool sinceReset = c.Reset != null && c.Since == c.Reset;
            var baseline = sinceReset ? period.Baseline(disk.Key) : null;
            if (disk.Nvme is not { } n)
            {
                if (baseline?.MediaErrors > 0) c.Evidence.Add(new(0, $"{baseline.MediaErrors} erreur(s) d'intégrité relevée(s) au moment de la réinitialisation ; compteur illisible actuellement : évolution inconnue"));
                continue;
            }
            if (n.CriticalWarning != 0) c.Evidence.Add(new(5, $"Alerte critique du disque (code {n.CriticalWarning})"));
            if (!sinceReset) { if (n.MediaErrors > 0) c.Evidence.Add(new(5, $"{n.MediaErrors} erreur(s) d'intégrité enregistrée(s) par le disque")); }
            else
            {
                string? unknown = baseline == null ? "le disque n'a pas été relevé au moment de la réinitialisation"
                    : disk.Serial == "" || baseline.Serial != disk.Serial ? "identité du disque non garantie"
                    : baseline.MediaErrors is not { } read ? "le compteur était illisible au moment de la réinitialisation"
                    : n.MediaErrors < read ? $"le compteur a baissé depuis la réinitialisation ({read} → {n.MediaErrors}), ce qui ne signifie pas une réparation"
                    : null;
                if (unknown != null)
                {
                    if (n.MediaErrors > 0 || baseline?.MediaErrors > n.MediaErrors)
                        c.Evidence.Add(new(1, $"{n.MediaErrors} erreur(s) d'intégrité enregistrée(s) par le disque depuis sa mise en service ; évolution inconnue depuis la réinitialisation : {unknown}"));
                }
                else
                {
                    ulong before = baseline!.MediaErrors!.Value, fresh = n.MediaErrors - before;
                    if (fresh > 0) c.Evidence.Add(new(5, $"{Plural((int)Math.Min(fresh, int.MaxValue), "nouvelle erreur d'intégrité", "nouvelles erreurs d'intégrité")} depuis la réinitialisation ({before} → {n.MediaErrors})"));
                    if (before > 0) c.Evidence.Add(new(0, $"{before} erreur(s) d'intégrité enregistrée(s) avant la réinitialisation : contexte, sans effet sur le diagnostic actif"));
                }
            }
            if (n.SparePct < n.SpareThreshold) c.Evidence.Add(new(5, $"Réserve de secours épuisée ({n.SparePct} %)"));
            if (n.UsedPct >= 100) c.Evidence.Add(new(2, $"Usure au-delà de la durée prévue ({n.UsedPct} %)"));
            if (n.TemperatureC >= 75) c.Evidence.Add(new(2, $"Température élevée ({n.TemperatureC} °C)"));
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

        foreach (var c in d.Components)
            if (c.Verdict >= Verdict.Suspect || c.Verdict == Verdict.Watch && c.Evidence.Any(e => e.Weight >= 2 && e.Effective > 0))
                c.Advice.AddRange(Core.Advice.For(c, sys));
        if (soft.Evidence.Count == 0) d.Components.Remove(soft);
        else if (soft.Verdict == Verdict.Untested) soft.Verdict = Verdict.Clean;
        if (cards.Count > 0 && gpu.Evidence.Count == 0 && legacy.Count == 0) d.Components.Remove(gpu);

        var order = d.Components.OrderByDescending(c => c.Verdict).ThenByDescending(c => c.Score).ToList();
        d.Components.Clear();
        d.Components.AddRange(order);

        var bad = order.Where(c => c.Verdict == Verdict.Faulty).Select(c => c.Title).ToList();
        var sus = order.Where(c => c.Verdict == Verdict.Suspect).Select(c => c.Title).ToList();
        int watch = order.Count(c => c.Verdict == Verdict.Watch);
        d.Headline = bad.Count > 0 ? $"Erreurs constatées : {string.Join(", ", bad)}"
            : sus.Count > 0 ? $"{Plural(sus.Count, "composant suspect", "composants suspects")}, en tête : {sus[0]}"
            : watch > 0 ? $"{Plural(watch, "composant")} à surveiller, aucun suspect"
            : reset is { } start && order.Any(c => c.Verdict == Verdict.Untested) ? $"Depuis la réinitialisation du {start:dd/MM/yyyy à HH:mm} : aucun nouveau signe, composants à tester"
            : order.Any(c => c.Verdict == Verdict.Untested) ? "Aucun signe d'instabilité pour l'instant, il reste des composants à tester"
            : order.Where(c => c != soft).All(c => c.Proven) ? "Tous les composants sont sains d'après les tests"
            : "Aucune erreur trouvée";
        return d;
    }

    /// Passage postérieur à une date ; sans date de référence, tous comptent (y compris un résultat sans date).
    static bool After(TestResult p, DateTime since) => since == DateTime.MinValue || p.Start > since;

    /// Secondes acquises par un test réussi. Les anciens fichiers ne donnent que la durée écoulée, à quelques secondes de la durée prévue.
    static double Earned(TestResult r) => r.Credit ?? (Math.Round(r.Seconds / 60) * 60 is var whole && Math.Abs(r.Seconds - whole) <= 3 ? whole : r.Seconds);

    static void Judge(ComponentReport c, List<TestResult> passes, DateTime now, Func<DateTime, double>? minutes = null)
    {
        var need = Needs(c.Key);
        double Minutes(DateTime since) => (minutes?.Invoke(since) ?? passes.Where(p => After(p, since)).Sum(Earned) / 60) + 1e-6; // arrondi binaire seulement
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
                if (done >= n.Clear) { w = failure ? 1 : 0; relief = $"{(failure ? "Atténué" : "Levé")} : {done:F0} min de tests réussis depuis"; }
                else
                {
                    if (done >= n.Ease && w > 1) { w = failure ? 2 : 1; relief = $"Atténué : {done:F0} min de tests réussis depuis"; }
                    missing = Math.Max(missing, n.Clear - done);
                }
            }
            if (!failure && w > 1 && (now - last).TotalDays > StaleDays) { w = 1; relief = $"Atténué : pas de récidive depuis {(now - last).TotalDays:F0} jours"; }
            c.Evidence[i] = e with { Effective = w, Relief = relief };
        }
        c.Evidence.Sort((a, b) => b.Effective != a.Effective ? b.Effective - a.Effective : b.Weight - a.Weight);

        int max = c.Evidence.Count == 0 ? 0 : c.Evidence.Max(e => e.Effective);
        double total = Minutes(DateTime.MinValue);
        c.Verdict = max >= 10 ? Verdict.Faulty : max >= 2 ? Verdict.Suspect : max == 1 ? Verdict.Watch : total > 1e-5 ? Verdict.Clean : Verdict.Untested;
        c.Proven = c.Verdict == Verdict.Clean && need is { } k && total >= k.Clear;
        foreach (var p in passes) c.Passed.Add($"Test du {p.Start:dd/MM HH:mm} réussi ({Duration(Earned(p))})");
        if (need == null) c.Passed.Add("Non testable directement : déduit des écrans bleus");
        if (c.Since is { } since && since == c.Reset) c.Passed.Add($"Réinitialisation du {since:dd/MM/yyyy à HH:mm} : les signes et les tests antérieurs sont archivés, consultables dans l'historique");
        else if (c.Repaired is { } rep) c.Passed.Add($"Réparé ou remplacé le {rep:dd/MM/yyyy HH:mm} : les signes antérieurs sont ignorés");

        if (max > 0 && missing > 0) c.Next = $"Encore {Math.Ceiling(missing):F0} min de tests réussis pour lever {(max >= 10 ? "l'essentiel du soupçon" : "les soupçons")}. Un nouvel incident remet le compteur à zéro.";
        else if (max > 0 && c.Evidence.Any(e => e.Effective > 0 && e.Weight >= 10)) c.Next = "Ce composant a déjà produit des erreurs : il reste à surveiller tant qu'il n'est pas réparé ou remplacé.";
        else if (c.Verdict == Verdict.Clean && !c.Proven && need is { } m) c.Next = $"Encore {Math.Ceiling(m.Clear - total):F0} min de tests réussis pour le considérer comme sain.";
    }

    static void AnalyseBugChecks(List<BugCheck> everything, SystemInfo sys, ComponentReport cpu, ComponentReport ram, ComponentReport gpu, ComponentReport soft,
        Func<string, ComponentReport?> get, Func<ComponentReport?, DateTime, bool> counts, Func<DateTime, bool> archived)
    {
        void Group(Func<BugCheck, bool> match, ComponentReport? c, int weight, string what)
        {
            var l = everything.Where(b => match(b) && counts(c, b.Time)).ToList();
            if (l.Count > 0) c!.Evidence.Add(new(weight, $"{Plural(l.Count, "écran bleu", "écrans bleus")} {what} ({Codes(l)}), le dernier le {l.Max(b => b.Time):dd/MM/yyyy}", l.Max(b => b.Time)));
        }
        Group(b => b.Code is 0x124 or 0x101 or 0x9C, cpu, 3, "d'origine matérielle");
        Group(b => b.Code is 0x10E or 0x113 or 0x116 or 0x117 or 0x119, gpu, 2, "du système graphique");
        var system = sys.Disks.FirstOrDefault(x => x.Letters.Contains(char.ToUpperInvariant(Environment.SystemDirectory[0])));
        Group(b => b.Code is 0x24 or 0x77 or 0x7A or 0x7B or 0xED or 0xF4, system == null ? null : get(system.Key), 2, "liés au disque système");
        Group(b => b.Code == 0x9F, soft, 2, "de gestion d'énergie d'un pilote");

        // Une même adresse à l'intérieur d'une page mémoire (12 bits bas) revient si le même code plante : piste logicielle.
        static ulong Place(BugCheck b) => b.Code is 0x3B or 0x1E or 0x7E && b.Args.Length > 1 ? b.Args[1] & 0xFFF : 0;
        var repeated = everything.Where(b => Place(b) != 0).GroupBy(b => (b.Code, b.Args[0], Place(b), archived(b.Time))).Where(g => g.Count() >= 2).SelectMany(g => g).ToHashSet();
        var softRepeated = repeated.Where(b => counts(soft, b.Time)).ToList();
        if (softRepeated.Count > 0)
            soft.Evidence.Add(new(2, $"{Plural(softRepeated.Count, "écran bleu", "écrans bleus")} au même endroit du code, le dernier le {softRepeated.Max(b => b.Time):dd/MM/yyyy} : cela oriente vers un pilote plutôt que vers une panne aléatoire", softRepeated.Max(b => b.Time)));
        foreach (var m in everything.Where(b => b.Module != null && counts(soft, b.Time)).GroupBy(b => (Module: b.Module!.ToUpperInvariant(), Old: archived(b.Time))).Where(g => g.Count() >= 2).OrderByDescending(g => g.Count()))
            soft.Evidence.Add(new(2, $"Windows cite {m.First().Module} dans {m.Count()} écrans bleus, le dernier le {m.Max(b => b.Time):dd/MM/yyyy}" +
                (m.Key.Module == "FLTMGR.SYS" ? ". Ce composant sert de passage aux antivirus et aux outils de sauvegarde" : ""), m.Max(b => b.Time)));

        foreach (var c in new[] { cpu, ram })
        {
            var corrupt = everything.Where(b => Corruption.Contains(b.Code) && !repeated.Contains(b) && counts(c, b.Time)).ToList();
            if (corrupt.Count == 0) continue;
            var last = corrupt.Max(b => b.Time);
            int kinds = corrupt.Select(b => b.Code).Distinct().Count();
            c.Evidence.Add(corrupt.Count >= 3 && kinds >= 3
                ? new(2, $"{corrupt.Count} écrans bleus de {kinds} types différents ({Codes(corrupt)}), le dernier le {last:dd/MM/yyyy} : profil fréquent d'une mémoire ou d'un processeur instable, sans exclure un pilote", last, true)
                : new(1, $"{Plural(corrupt.Count, "écran bleu", "écrans bleus")} pouvant venir de la mémoire, du processeur ou d'un pilote ({Codes(corrupt)}), le dernier le {last:dd/MM/yyyy}", last, true));
        }
    }

    static string Codes(List<BugCheck> l) => string.Join(", ", l.GroupBy(b => b.Code).OrderByDescending(g => g.Count()).Select(g => $"0x{g.Key:X}" + (g.Count() > 1 ? $" ×{g.Count()}" : "")));
    public static string Plural(int n, string one, string? many = null) => $"{n} {(n > 1 ? many ?? one + "s" : one)}";
    public static string Duration(double s) => s < 90 ? $"{s:F0} s" : $"{Math.Floor(s / 60 + 0.5 / 60):F0} min"; // jamais arrondi vers le haut : 29 min 59 s ne sont pas 30 min
}
