// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Saumon.Core;
using Saumon.Core.Reports;
using Saumon.Workers;
using Period = Saumon.Core.Period;

namespace Saumon;

/// Résultats de la session, historique, période, suppressions et rapports. Les textes viennent de Summary, IncidentText et Diagnosis : aucun classement n'est refait ici.
public partial class MainWindow
{
    /// Lignes de l'historique affichées d'emblée ; les autres à la demande, pour garder l'onglet immédiat avec des centaines de tests.
    internal const int FirstRows = 30, MoreRows = 50;

    /// Onglet « Maintenant » : les tests lancés depuis l'ouverture, les alertes survenues depuis, l'état actuel des composants. Rien d'autre.
    void ShowNow(List<TestResult> tests)
    {
        var s = Summary.Of(_now!, _sys!, tests);
        bool started = tests.Count > 0 || s.First != "";
        NowSummary.Children.Clear();
        Cards.Children.Clear();
        ReportButton.Visibility = started ? Visibility.Visible : Visibility.Collapsed;
        // Ce qui vient d'être testé ou signalé d'abord ; ce qui reste à tester ensuite.
        bool Pending(ComponentReport c) => c.Verdict == Verdict.Untested && c.Paths.Count == 0;
        bool look = false;
        if (!started)
        {
            var w = Welcome.Of(_now!, Summary.Of(_diag!, _sys!, _results), _diag!, PlanText.Profile(SelectedDepth).Intent.Split(',')[0]);
            Headline.Text = w.Title;
            SubHeadline.Text = w.Text;
            look = w.LookFirst;
            NowSummary.Children.Clear();
            if (w.Detail != "") NowSummary.Children.Add(Ui.Text(w.Detail, 6, "Muted"));
        }
        else
        {
            Headline.Text = s.Fact;
            SubHeadline.Text = string.Join(" ", new[] { s.Detail, _lastRun }.Where(t => t != ""));
            Fill(NowSummary, s, _now!, Cards, "Now");
        }
        SubHeadline.Visibility = SubHeadline.Text == "" ? Visibility.Collapsed : Visibility.Visible;
        SubHeadline.FontWeight = look ? FontWeights.SemiBold : FontWeights.Normal;
        Kicker.Visibility = LookButton.Visibility = look ? Visibility.Visible : Visibility.Collapsed;
        // Une seule action mise en avant : lire les faits déjà relevés passe avant une nouvelle charge.
        if (look || s.Urgent) StartButton.ClearValue(StyleProperty); else StartButton.SetResourceReference(StyleProperty, "Primary");
        StartButton.Padding = new Thickness(16, 9, 16, 9);
        StartButton.HorizontalAlignment = HorizontalAlignment.Stretch;

        if (_now!.Cascades.Any()) Cards.Children.Add(Ui.Section("Incidents de la session"));
        foreach (var i in _now.Cascades) Cards.Children.Add(IncidentCard(i, _now));
        var seen = _now.Components.Where(c => !Pending(c)).ToList();
        if (seen.Count > 0) Cards.Children.Add(Ui.Section("Par composant"));
        foreach (var c in seen) Cards.Children.Add(Card(c));
        if (tests.Count > 0) Cards.Children.Add(Ui.Section("Détail des tests"));
        foreach (var r in Enumerable.Reverse(tests)) Cards.Children.Add(TestRow(r, "", null));
        var pending = _now.Components.Where(Pending).ToList();
        if (pending.Count > 0) Cards.Children.Add(Ui.Section(started ? "Pas encore testés" : "Ne tester qu'un composant"));
        foreach (var c in pending) Cards.Children.Add(PendingRow(c));
    }

    /// Un composant pas encore testé : le choisir seul, en un clic, sans rien lancer.
    Border PendingRow(ComponentReport c)
    {
        var dock = new DockPanel();
        if (_rows.ContainsKey(c.Key))
        {
            var pick = Ui.Button("Choisir ce test seul", $"Ne choisir que ce test : {c.Title}", "Seul-" + Short(c.Key), () => Only(c.Key));
            pick.Margin = new Thickness(12, 0, 0, 0);
            pick.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(pick, Dock.Right);
            dock.Children.Add(pick);
        }
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Ui.Text(c.Title, 0, bold: true));
        foreach (var e in c.Evidence) text.Children.Add(Ui.Text(e.Display, 2, "Muted"));
        if (c.Next != "") text.Children.Add(Ui.Text(c.Next, 2, "Muted"));
        dock.Children.Add(text);
        var card = Ui.Card(dock);
        card.Padding = new Thickness(16, 8, 10, 8);
        card.Margin = new Thickness(0, 0, 0, 6);
        return card;
    }

    /// Tête de résultat : première précaution, autres risques, puis exécution, couverture, preuve et portée, jamais mélangés.
    void Fill(StackPanel p, Summary s, Diagnosis d, StackPanel cards, string id)
    {
        p.Children.Clear();
        if (s.First != "")
        {
            var body = new StackPanel();
            var first = Ui.Text("➜ " + s.First, 0, bold: true);
            AutomationProperties.SetAutomationId(first, id + "First");
            body.Children.Add(first);
            var row = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            if (s.Top?.Disk is { } key && _sys!.Disks.FirstOrDefault(x => x.Key == key) is { } disk)
                foreach (char l in disk.Letters)
                    row.Children.Add(Ui.Button($"Ouvrir {l}: pour copier mes fichiers", $"Ouvrir le disque {l}: dans l'Explorateur", $"{id}Backup-{l}", async () => await Apply(new Fix($"Ouvrir {l}:", FixKind.Open, $@"{l}:\"), null)));
            if (row.Children.OfType<Button>().FirstOrDefault() is { } main) main.SetResourceReference(StyleProperty, "Primary"); // l'action prioritaire, et elle seule
            int cascades = d.Cascades.Count();
            if (cascades > 0) row.Children.Add(Ui.Button(cascades > 1 ? $"Voir les {cascades} incidents" : "Voir l'incident", "Voir les incidents et leurs preuves", id + "Incidents", () => Reveal(cards, x => x is Border { Tag: Incident })));
            if (s.Top is { } top && d.Components.FirstOrDefault(c => c.Key == top.Component) is { } c0)
                row.Children.Add(Ui.Button(c0.Key.StartsWith("disk", StringComparison.Ordinal) ? "Comprendre le rôle du disque et de sa liaison" : "Voir le détail de cette piste", $"Voir le détail : {c0.Title}", id + "Detail",
                    () => Reveal(cards, x => x is Border { Tag: ComponentReport r } && r.Key == c0.Key)));
            body.Children.Add(row);
            var card = Ui.Card(body);
            card.Margin = new Thickness(0, 12, 0, 0);
            card.SetResourceReference(Border.BorderBrushProperty, s.Urgent ? "Suspect" : "Line");
            p.Children.Add(card);
        }
        if (s.Also.Count > 0)
        {
            p.Children.Add(Ui.Text("À garder à l'œil aussi", 12, bold: true));
            foreach (var a in s.Also) p.Children.Add(Ui.Text("• " + a, 4));
        }
        var grid = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        foreach (var (name, text) in new[] { ("Exécution", s.Execution), ("Couverture", s.Coverage), ("Preuve", s.Proof), ("Portée", s.Scope) })
        {
            int n = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var a = Ui.Text(name, 2, "Muted");
            var b = Ui.Text(char.ToUpperInvariant(text[0]) + text[1..], 2);
            a.Margin = new Thickness(0, 2, 16, 2);
            AutomationProperties.SetName(b, $"{name} : {b.Text}");
            Grid.SetRow(a, n); Grid.SetRow(b, n); Grid.SetColumn(b, 1);
            grid.Children.Add(a); grid.Children.Add(b);
        }
        p.Children.Add(grid);
    }

    /// Amène une fiche à l'écran et y place le focus : du résumé aux preuves en deux actions.
    static void Reveal(StackPanel cards, Func<UIElement, bool> which) { if (cards.Children.OfType<FrameworkElement>().FirstOrDefault(x => which(x)) is { } card) Reveal(card); }
    static void Reveal(FrameworkElement card)
    {
        card.BringIntoView(new Rect(0, 0, card.ActualWidth, Math.Max(card.ActualHeight, (card.Parent as FrameworkElement)?.ActualHeight ?? 0)));
        card.Focusable = true;
        System.Windows.Input.KeyboardNavigation.SetIsTabStop(card, false);
        card.FocusVisualStyle = null;
        card.Focus();
    }

    void Look_Click(object sender, RoutedEventArgs e)
    {
        HistoryTab.IsSelected = true;
        PastScroll.ScrollToTop();
        Dispatcher.BeginInvoke(PastFact.Focus, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    Border TestRow(TestResult r, string suffix, string? action) => HistoryRow(r.Name, r.Start, $"{Ui.Sign(Ui.Of(r.Status))} {Report.StatusText(r)}, {Report.Length(r)}{suffix}", Ui.Brush(Ui.Of(r.Status)),
        RecoveredText.Lines(r).Concat(LoadText.Lines(r)).Concat(CpuText.Lines(r)).Concat(RamText.Lines(r)).Concat(r.Gpus != null || r.Errors.Any(e => e.Gpu != null) ? GpuText.Lines(r) : []).Concat(DiskText.Lines(r)).Concat(r.Board != null ? BoardText.Lines(r.Board) : []).Concat(r.Errors.Where(e => (r.Cpu == null || e.Fault == null) && e.Gpu == null && e.Disk == null && e.Ram == null).Take(5).Select(x => x.Text)).Concat(r.Errors.Count > 5 ? [$"Et {r.Errors.Count - 5} autres erreurs"] : []).Concat(CpuText.Notes(r)).Concat(r.Status is TestStatus.PcCrash or TestStatus.AppCrash ? [$"Étape en cours : {r.LastStep}"] : []),
        action, () =>
        {
            if (!_confirm(new("Supprimer un test", $"Supprimer définitivement le résultat « {r.Name} » du {r.Start:dd/MM/yyyy à HH:mm} ?", ["Ses preuves détaillées seront perdues.", "Le journal de Windows n'est pas modifié."], "Supprimer ce test"))) return false;
            _ = Remove(r);
            return false;
        }, () => Details(CpuDetail(r), RamDetail(r), GpuDetail(r), DiskDetail(r)));

    // ---- Historique

    void ShowPast(List<TestResult> results)
    {
        var s = Summary.Of(_diag!, _sys!, results);
        PastFact.Text = s.Fact;
        Fill(PastSummary, s, _diag!, PastCards, "Past");
        if (s.Detail != "") PastSummary.Children.Insert(0, Ui.Text(s.Detail, 6));
        PastHeadline.Text = $"Bilan des {HistoryDays} derniers jours : {char.ToLowerInvariant(_diag!.Headline[0])}{_diag.Headline[1..]}";
        PeriodPanel.Visibility = _diag.ResetAt != null ? Visibility.Visible : Visibility.Collapsed;
        PeriodText.Text = _diag.ResetAt is { } reset
            ? $"Nouvelle période depuis le {reset:dd/MM/yyyy à HH:mm}. {Diagnosis.Plural(_diag.Archived, "élément antérieur est archivé", "éléments antérieurs sont archivés")} : consultables plus bas, ils ne comptent plus. Les problèmes encore signalés par les composants restent affichés."
            : "";
        int tests = results.Count;
        PastSub.Text = (_diag.History.Readable ? "D'après le journal de Windows" : "L'historique de Windows est illisible")
            + (tests == 0 ? ", aucun test effectué pour l'instant" : $" et {Diagnosis.Plural(tests, "test effectué", "tests effectués")}") + ". Ce bilan ne change rien à l'onglet « Maintenant ».";
        if (_diag.Incidents.Count > 0) PastSub.Text += $" {Report.Counts(_diag)}.";
        ReportNote.Text = $"Une page web, un fichier JSON pour les outils et les IA, ou les deux : enregistrés sur ce PC, jamais envoyés. {s.Scope}";
        ClearPanel.Visibility = tests + _repairs.Count > 0 || Store.HasTraces ? Visibility.Visible : Visibility.Collapsed;
        ClearNote.Text = tests + _repairs.Count == 0 ? "Efface ce qui reste des essais supprimés : la trace du dernier essai et la chronologie technique." : $"Efface {Diagnosis.Plural(tests, "résultat de test", "résultats de test")} et {Diagnosis.Plural(_repairs.Count, "réparation déclarée", "réparations déclarées")}, sans retour possible. Le journal de Windows{(_period.Latest != null ? " et la réinitialisation en cours restent" : " reste")} en place. Pour repartir de zéro sans rien perdre, utilisez plutôt « Réinitialiser toutes les alertes matérielles ».";

        PastCards.Children.Clear();
        if (_diag.Cascades.Any()) PastCards.Children.Add(Ui.Section("Incidents enregistrés"));
        foreach (var i in _diag.Cascades) PastCards.Children.Add(IncidentCard(i, _diag));
        PastCards.Children.Add(Ui.Section("Bilan par composant"));
        foreach (var c in _diag.Components) PastCards.Children.Add(Card(c));
        ShowHistory();
    }

    void ShowHistory()
    {
        PastCards.Children.Add(Ui.Section("Tests, réparations et réinitialisations"));
        bool Old(DateTime t) => _period.Archived(t);
        var latest = _period.Latest;
        var rows = _results.Select(r => (When: r.Start, Row: (Func<Border>)(() => TestRow(r, Old(r.Start) ? " · archivé (avant la réinitialisation)" : "", "Supprimer…"))))
            .Concat(_repairs.Select(p => (When: p.Value, Row: (Func<Border>)(() => HistoryRow(_diag!.Components.FirstOrDefault(c => c.Key == p.Key)?.Title ?? (p.Key == "software" ? "Pilotes et logiciels" : "Composant retiré"), p.Value,
                "Réparé ou remplacé", "Accent", ["Les signes et les tests antérieurs sont ignorés pour ce composant. « Annuler » les fait compter de nouveau."], "Annuler cette réparation", () => { _ = SetRepair(p.Key, null); return false; })))))
            .Concat(_period.File.Resets.Select(x => (When: x.At.ToLocalTime(), Row: (Func<Border>)(() => HistoryRow("Réinitialisation des alertes matérielles", x.At.ToLocalTime(),
                x.Undone is { } u ? $"Annulée le {u.ToLocalTime():dd/MM/yyyy à HH:mm}" : x == latest ? (_period.State == PeriodState.Future ? "Ignorée : datée après l'heure actuelle" : "Période active") : "Remplacée par une réinitialisation plus récente",
                x.Undone == null && x == latest ? "Accent" : "Muted",
                x.Undone == null && x == latest ? ["Les incidents et tests antérieurs restent consultables mais ne comptent plus. Annuler les fait compter de nouveau, avec tout ce qui a été observé depuis."] : [],
                x.Undone == null && x == latest ? "Annuler la dernière réinitialisation" : null, () => { UndoReset(); return false; })))))
            .OrderByDescending(x => x.When).ToList();
        AddRows([.. rows.Select(r => r.Row)], 0, FirstRows);
        if (rows.Count == 0) PastCards.Children.Add(Ui.Text("Aucun test pour l'instant.", 0, "Muted"));
    }

    /// Par paquets : la fenêtre répond toujours, même avec des centaines de tests.
    void AddRows(List<Func<Border>> rows, int from, int count)
    {
        foreach (var r in rows.Skip(from).Take(count)) PastCards.Children.Add(r());
        int next = from + count, left = rows.Count - next;
        if (left <= 0) return;
        string label = left > MoreRows ? $"Afficher {MoreRows} éléments plus anciens ({left} restants)" : $"Afficher la fin ({Diagnosis.Plural(left, "élément")})";
        Button more = null!;
        more = Ui.Button(label, label, "PastMore", () =>
        {
            int at = PastCards.Children.IndexOf(more);
            PastCards.Children.Remove(more);
            AddRows(rows, next, MoreRows);
            Reveal((FrameworkElement)PastCards.Children[at]);
        });
        PastCards.Children.Add(more);
    }

    /// action null : ligne sans bouton. undo rend vrai si quelque chose a changé. more : preuves et rejeux, construits seulement quand la ligne est affichée.
    Border HistoryRow(string title, DateTime when, string status, string color, IEnumerable<string> details, string? action, Func<bool> undo, Func<UIElement?>? more = null)
    {
        var body = new StackPanel();
        body.Children.Add(Ui.Text(title, 0, bold: true));
        body.Children.Add(Ui.Text($"{when:dd/MM/yyyy HH:mm}  {status}", 2, color));
        // Long détail replié : les premières lignes suffisent à lire la liste.
        var lines = details.ToList();
        foreach (var d in lines.Take(3)) body.Children.Add(Ui.Long(d, 4, "Muted"));
        if (lines.Count > 3) body.Children.Add(Folded($"Voir la suite ({lines.Count - 3} lignes)", lines.Skip(3), 8));
        if (more?.Invoke() is { } extra) body.Children.Add(extra);
        var dock = new DockPanel();
        if (action != null)
        {
            var button = Ui.Button(action, $"{action} : {title}, {when:dd/MM HH:mm}", "", () => { });
            button.MaxWidth = 200;
            button.VerticalAlignment = VerticalAlignment.Top;
            button.Margin = new Thickness(12, 0, 0, 0);
            button.Click += async (_, _) => { if (_guard.Idle && undo()) await Diagnose(); };
            DockPanel.SetDock(button, Dock.Right);
            dock.Children.Add(button);
        }
        dock.Children.Add(body);
        return Ui.Card(dock);
    }

    /// Lignes repliées, créées seulement à l'ouverture.
    static Expander Folded(string header, IEnumerable<string> lines, double top)
    {
        var e = new Expander { Header = header, Margin = new Thickness(0, top, 0, 0) };
        e.Expanded += (_, _) =>
        {
            if (e.Content != null) return;
            var p = new StackPanel();
            foreach (var l in lines) p.Children.Add(Ui.Text(l, 4, "Muted"));
            e.Content = p;
        };
        return e;
    }

    // ---- Période et réparations

    /// Réinitialiser : la limite est fixée à la confirmation. Le nouveau diagnostic n'apparaît qu'après un enregistrement réussi.
    async void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (_sys == null || _diag == null) return;
        var sys = _sys;
        // Ce qui restera visible : état actuel des composants et alertes logicielles autonomes.
        var stays = Diagnosis.Build(sys, _diag.History, _results.ToList(), new(_repairs), null, Period.Resolve(_period.WithReset(DateTime.UtcNow, sys.Disks, "aperçu"), PeriodState.Active, DateTime.UtcNow));
        var remaining = stays.Components.SelectMany(c => c.Evidence.Where(x => x.Effective > 0).Select(x => $"{c.Title} : {x.Text}")).Take(6).ToList();
        int active = _diag.Components.Where(c => c.Key != "software").Sum(c => c.Evidence.Count(x => x.Last != null && x.Effective > 0));
        var details = new List<string> { active == 0 ? "Aucun incident matériel actif à archiver." : $"{Diagnosis.Plural(active, "signe matériel actif sera archivé", "signes matériels actifs seront archivés")}." };
        details.AddRange(remaining.Count == 0 ? ["Aucun avertissement ne restera affiché."] : remaining.Select(r => "Restera affiché · " + r));
        var outcome = ResetFlow.Run(_guard,
            () => _confirm(new("Réinitialiser toutes les alertes matérielles",
                "Repartir de zéro pour le diagnostic matériel ?\n\nLes anciens incidents et les anciens tests resteront consultables. Seuls les nouveaux résultats compteront pour évaluer le matériel. Les problèmes toujours signalés par les composants resteront visibles. Vous pourrez annuler cette action depuis l'historique.",
                details, "Réinitialiser", "Ce n'est ni une réparation, ni une validation : aucun journal de Windows n'est effacé, aucun test n'est supprimé.")),
            () => _period.WithReset(DateTime.UtcNow, sys.Disks, Guid.NewGuid().ToString("N")[..12]),
            Store.SavePeriod);
        await AfterPeriodChange(outcome, "La réinitialisation");
    }

    void Undo_Click(object sender, RoutedEventArgs e) => UndoReset();

    void UndoReset()
    {
        var outcome = ResetFlow.Run(_guard,
            () => _confirm(new("Annuler la dernière réinitialisation", "Annuler la dernière réinitialisation des alertes matérielles ?",
                ["Les incidents et tests d'avant cette réinitialisation compteront de nouveau.", "Tout ce qui a été observé depuis reste pris en compte."], "Annuler la réinitialisation")),
            () => _period.WithUndo(DateTime.UtcNow), Store.SavePeriod);
        _ = AfterPeriodChange(outcome, "L'annulation");
    }

    async Task AfterPeriodChange((ResetOutcome Outcome, string Detail, PeriodFile? Saved) r, string what)
    {
        switch (r.Outcome)
        {
            case ResetOutcome.Busy: Say($"{what} attendra : {r.Detail.ToLowerInvariant()}.", "periode"); break;
            case ResetOutcome.Failed: Say($"{what} n'a pas pu être enregistrée ({r.Detail}). Rien n'a changé : le diagnostic affiché reste celui d'avant.", "periode", true); break;
            case ResetOutcome.Done:
                _period = Period.Resolve(r.Saved, PeriodState.Active, DateTime.UtcNow);
                Hush("periode");
                await Diagnose();
                PastScroll.ScrollToTop();
                PastFact.Focus();
                break;
        }
        UpdateTotal();
    }

    async void Repair(ComponentReport c)
    {
        bool soft = c.Key == "software";
        if (!_guard.Idle || !_confirm(new("Déclarer une réparation", soft ? "Avez-vous réglé ce problème, par exemple en mettant à jour ou en retirant le programme en cause ?" : $"Avez-vous réparé, réglé ou remplacé ce composant ?\n\n{c.Title}",
            [$"Date retenue : maintenant, le {DateTime.Now:dd/MM/yyyy à HH:mm}. Les signes et les tests antérieurs ne compteront plus, pour ce composant seulement.", "Un problème encore signalé par le composant restera affiché.",
             "Rien n'est supprimé. Pour revenir en arrière : « Annuler cette réparation », dans « Tests, réparations et réinitialisations »."], "Déclarer la réparation"))) return;
        await SetRepair(c.Key, DateTime.Now);
    }

    /// Déclare (at) ou annule (null) une réparation. Elle ne lève un écart, donc une question sur les sauvegardes, qu'une fois sur le disque.
    async Task SetRepair(string key, DateTime? at)
    {
        var next = new Dictionary<string, DateTime>(_repairs);
        if (at is { } t) next[key] = t; else next.Remove(key);
        string title = _diag?.Components.FirstOrDefault(c => c.Key == key)?.Title is { } n ? $" ({n})" : "";
        if (!Kept(Store.SaveRepairs(next), "reparation-" + Short(key), (at != null ? "La réparation déclarée" : "L'annulation de la réparation") + title, () => _ = SetRepair(key, at))) return;
        _repairs = next;
        await Diagnose();
    }

    async Task Remove(TestResult r)
    {
        using var seat = Seat(() => _ = Remove(r));
        if (seat == null) return;
        var next = _results.Where(x => x != r).ToList();
        string about = $"test-{r.Start:yyyyMMddHHmmss}-{Short(r.Key)}", what = $"La suppression du test « {r.Name} » du {r.Start:dd/MM à HH:mm}";
        if (!Kept(Store.SaveResults(next), about, what, () => _ = Remove(r))) return;
        _results = next;
        // Une trace de cet essai, restée en attente, le ferait réapparaître à la prochaine ouverture.
        if (Store.ForgetRunning(r) is { } why) Say($"{what} est faite, mais sa trace n'a pas pu être retirée ({why.TrimEnd('.')}) : il peut réapparaître à la prochaine ouverture.", "enregistrement-" + about, true, () => _ = Remove(r));
        await Diagnose();
    }

    async void Clear_Click(object sender, RoutedEventArgs e)
    {
        // Destructif et distinct de « Réinitialiser » : la limite de réinitialisation reste, aucune alerte archivée ne revient en silence.
        if (!_guard.Idle) { Say($"La suppression attendra : {_guard.Why.ToLowerInvariant()}."); return; }
        var details = new List<string>
        {
            $"{Diagnosis.Plural(_results.Count, "résultat de test sera supprimé", "résultats de test seront supprimés")} définitivement, y compris les preuves détaillées.",
            _repairs.Count == 0 ? "Aucune réparation déclarée." : $"{Diagnosis.Plural(_repairs.Count, "réparation déclarée sera oubliée", "réparations déclarées seront oubliées")} : les incidents de Windows qu'elles masquaient compteront de nouveau, sauf s'ils précèdent la réinitialisation.",
            "L'historique de Windows n'est pas effacé et reste pris en compte.",
            _period.Latest != null ? "La réinitialisation en cours reste en place : les alertes antérieures restent archivées." : "Aucune réinitialisation n'est en place.",
        };
        if (!_confirm(new("Supprimer les tests et réparations", "Supprimer définitivement tous les tests et les réparations déclarées ?", details, "Supprimer définitivement",
            "Pour repartir de zéro sans rien supprimer, utilisez plutôt « Réinitialiser toutes les alertes matérielles ».")))
            return;
        int shown = _results.Count;
        using var seat = Seat(() => Clear_Click(this, new()));
        if (seat == null) return;
        if (_results.Count != shown)
        {
            // Ce qui n'a jamais été montré n'est pas supprimé.
            Say("Rien n'a été supprimé : d'autres tests viennent d'être ajoutés à l'historique. Ils sont maintenant affichés ; recommencez si vous voulez aussi les supprimer.", "enregistrement-tout", true);
            await Diagnose();
            return;
        }
        // Une étape après l'autre : la première refusée arrête tout, et la fenêtre montre ce qui est vraiment sur le disque.
        // La trace du dernier essai part après l'historique : tant qu'une étape échoue, elle reste récupérable.
        (string Name, Func<string?> Do, Action Done)[] steps =
        [
            (Diagnosis.Plural(_results.Count, "résultat de test", "résultats de test"), Store.EraseResults, () => { _results = []; _lastRun = ""; }),
            (Diagnosis.Plural(_repairs.Count, "réparation déclarée", "réparations déclarées"), Store.EraseRepairs, () => _repairs = []),
            ("la trace du dernier essai", Store.ClearRunning, () => { }),
            ("la chronologie des essais", Store.ClearChronicle, () => { }),
        ];
        int n = 0;
        string? why = null;
        for (; n < steps.Length && (why = steps[n].Do()) == null; n++) steps[n].Done();
        if (why == null) Hush([.. _notices.Select(x => x.Topic).Where(t => t.StartsWith("enregistrement-", StringComparison.Ordinal))]);
        else
            Say((n == 0 ? $"Rien n'a été supprimé ({why.TrimEnd('.')})." : $"Suppression incomplète ({why.TrimEnd('.')}). Supprimé : {string.Join(", ", steps.Take(n).Select(s => s.Name))}. Toujours là : {string.Join(", ", steps.Skip(n).Select(s => s.Name))}.")
                + (n is 1 or 2 && Store.TracePending ? " À la prochaine ouverture, ce dernier essai pourra réapparaître dans l'historique." : ""), "enregistrement-tout", true, () => Clear_Click(this, new()));
        await Diagnose();
    }

    // ---- Rapports

    async void Report_Click(object sender, RoutedEventArgs e) => await SaveReport(false);
    async void FullReport_Click(object sender, RoutedEventArgs e) => await SaveReport(true);

    /// Remplacé par la recette : aucune boîte de dialogue n'y est ouverte.
    internal Func<ExportAsk, ExportChoice?> AskExport { get; set; }

    /// Photo de ce que l'onglet montre : mêmes tests, même diagnostic, sans relire Windows. Un test en cours est signalé, jamais pris pour une coupure.
    internal ReportSnapshot Shot(bool full)
    {
        var (state, note) = _guard.Campaign ? (TraceState.Active, "Une campagne est en cours. Le test qui tourne ne figure pas encore dans ce rapport.") : ReportCommand.Look(_shown, add: false);
        return ReportSnapshot.Take(_sys!, full ? _diag! : _now!, full ? _shown : _session.Of(_shown), full, full ? _missing : "", trace: state, note: note);
    }
    internal string Compose(bool full) => Report.Html(Shot(full));

    /// Rapport enregistré là où l'utilisateur l'a demandé. Rien n'est ouvert sans un clic, et un échec d'ouverture n'est jamais dit comme un échec d'enregistrement.
    async Task SaveReport(bool full, bool direct = false)
    {
        if (_now == null || _diag == null) { Say("La lecture du PC n'est pas encore finie. Réessayez dans un instant.", "rapport", false, () => _ = SaveReport(full, direct)); return; }
        string name = full ? "Rapport complet" : "Rapport de session";
        if (AskExport(new(full ? "Exporter le rapport complet" : "Exporter la session", full ? "Ce rapport contient tout l'historique gardé par l'application." : "Ce rapport contient la session en cours : les tests lancés depuis l'ouverture, et le test interrompu s'il vient d'être retrouvé.",
            $"{name} Saumon {DateTime.Now:yyyy-MM-dd HH-mm}", direct)) is not { } to) return;
        var shot = Shot(full);
        var saved = await Task.Run(() => to.Formats == ReportFormats.Both ? ReportFiles.SavePair(shot, to.Path) : ReportFiles.SaveOne(shot, to.Path, to.Formats));
        if (!saved.Ok)
        {
            Say($"Le rapport n'a pas été enregistré ({saved.Problem}). Rien n'a été créé, et vos anciens rapports sont intacts. Choisissez un autre dossier, par exemple Documents.", "rapport", true, () => _ = SaveReport(full, direct));
            return;
        }
        var open = new List<NoticeAction>();
        if (saved.Html is { } page) open.Add(new("Ouvrir la page", "ReportOpenPage", () => Show(page, "la page")));
        open.Add(new("Ouvrir le dossier", "ReportOpenFolder", () => Show(saved.Folder!, "le dossier")));
        Say($"Rapport enregistré : {string.Join(" et ", saved.Files)}. Identifiant : {shot.Id}.", "rapport", actions: open);

        void Show(string path, string what)
        {
            try { _host.Open(new ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
            { Say($"Le rapport est bien enregistré, mais {what} n'a pas pu s'ouvrir ({ex.Message.TrimEnd('.')}). Emplacement : {path}", "rapport-ouverture"); }
        }
    }

    // ---- Fiches

    /// Encadré d'un incident : ce qui s'est passé, ce qu'on sait, le risque, à vérifier en premier, puis pourquoi ce rapprochement et les preuves, repliés.
    /// Mêmes textes que le rapport (IncidentText) : la fenêtre ne refait aucun classement.
    Border IncidentCard(Incident i, Diagnosis d)
    {
        var body = new StackPanel();
        string Name(string key) => d.Components.FirstOrDefault(c => c.Key == key)?.Title ?? IncidentText.Safe(key);
        var verdict = i.HasProof ? Verdict.Faulty : Verdict.Suspect;
        var title = Ui.Text($"{Ui.Sign(verdict)} {IncidentText.What(i)}", 0, Ui.Brush(verdict), true);
        title.FontSize = 16;
        body.Children.Add(title);
        body.Children.Add(Ui.Text($"Le {i.Start.ToLocalTime():dd/MM/yyyy à HH:mm} · {IncidentText.Title(i)}" + (IncidentText.Title(i).EndsWith(i.Attribution, StringComparison.OrdinalIgnoreCase) ? "" : $" · solidité de l'attribution : {i.Attribution.ToLowerInvariant()}"), 2, "Muted"));
        if (i.Members.Count > 1) foreach (var l in IncidentText.Timeline(i)) body.Children.Add(Ui.Text("• " + l, 4));
        body.Children.Add(Ui.Text("Risque pour vos données", 12, bold: true));
        body.Children.Add(Ui.Text(IncidentText.Risk(i)));
        var checks = IncidentText.Checks(i).ToList();
        if (checks.Count > 0)
        {
            body.Children.Add(Ui.Text("À vérifier en premier", 12, bold: true));
            foreach (var (l, n) in checks.Select((l, n) => (l, n))) body.Children.Add(Ui.Text($"{n + 1}. {l}"));
        }
        body.Children.Add(Ui.Text("Ce qu'on sait", 12, bold: true));
        foreach (var l in IncidentText.Known(i, d.Coverage, Name)) body.Children.Add(Ui.Text(l));
        body.Children.Add(Folded("Voir les preuves", (i.Members.Count > 1 ? [] : IncidentText.Timeline(i)).Concat(IncidentText.Proofs(i)), 10));
        body.Children.Add(Folded("Pourquoi ces événements sont-ils rapprochés ?", IncidentText.Why(i), 6));
        var card = Ui.Card(body);
        card.Tag = i;
        AutomationProperties.SetName(card, $"Incident du {i.Start.ToLocalTime():dd/MM à HH:mm} : {IncidentText.What(i)}");
        return card;
    }

    Border Card(ComponentReport c)
    {
        var body = new StackPanel();
        var title = Ui.Text(c.Title, 0, bold: true);
        title.FontSize = 16;
        body.Children.Add(title);
        body.Children.Add(Ui.Text($"{Ui.Sign(c.Verdict)} {c.VerdictText}", 2, Ui.Brush(c.Verdict), true));
        foreach (var e in c.Evidence.Take(6)) body.Children.Add(Ui.Long(e.Relief == "" ? e.Display : $"{e.Display}\n{e.Relief}", 6, e.Effective == 0 ? "Muted" : "Ink"));
        if (c.Evidence.Count > 6) body.Children.Add(Folded($"Voir les {c.Evidence.Count - 6} autres signes", c.Evidence.Skip(6).Select(e => e.Display).ToList(), 6));
        if (c.Cpu is { } cover)
        {
            body.Children.Add(Ui.Text(cover.Headline, 6));
            body.Children.Add(Folded("Voir ce qui a été couvert", cover.Lines().ToList(), 6));
        }
        foreach (var p in c.Passed.TakeLast(3)) body.Children.Add(Ui.Text(p, 4, "Muted"));
        if (c.Passed.Count > 3) body.Children.Add(Folded($"Voir les {c.Passed.Count - 3} lignes précédentes", c.Passed.SkipLast(3).ToList(), 6));
        foreach (var p in c.Paths) body.Children.Add(Ui.Text(p, 4, "Muted"));
        if (c.Advice.Count > 0)
        {
            body.Children.Add(Ui.Text("À faire", 12, bold: true));
            foreach (var a in c.Advice)
            {
                body.Children.Add(Ui.Text(a.Text));
                if (a.Fixes.Length == 0) continue;
                var row = new WrapPanel { Margin = new Thickness(0, 6, 0, 6) };
                foreach (var f in a.Fixes)
                {
                    Button b = null!;
                    b = Ui.Button(f.Label, f.Kind == FixKind.RunTest ? $"{f.Label}, {c.Title}" : f.Label, "", async () => await Apply(f, b));
                    row.Children.Add(b);
                }
                body.Children.Add(row);
            }
        }
        // Minutes de test qui manquent : après les précautions, jamais avant.
        if (c.Next != "") body.Children.Add(Ui.Text(c.Next, 8, "Muted"));
        if (!c.Live && c.Verdict >= Verdict.Watch && c.Evidence.Any(e => e.Last != null && e.Effective > 0 && e.Weight >= 2))
        {
            var fixedIt = Ui.Button(c.Key == "software" ? "J'ai réglé ce problème…" : "J'ai réparé ou remplacé ce composant…", $"Déclarer une réparation : {c.Title}", "Repare-" + Short(c.Key), () => Repair(c));
            fixedIt.Margin = new Thickness(0, 12, 0, 0);
            body.Children.Add(fixedIt);
        }
        var card = Ui.Card(body);
        card.Tag = c;
        AutomationProperties.SetName(card, $"{c.Title} : {c.VerdictText}");
        return card;
    }

    /// Un conseil prépare un test, ouvre une page ou un dossier, ou lance un outil de Windows après avoir dit son but, sa portée et son effet.
    async Task Apply(Fix f, FrameworkElement? from)
    {
        if (f.Kind == FixKind.RunTest) { OpenPrep(f.Target, from); return; }
        if (f.Confirm != null && !_confirm(new(f.Label, f.Confirm, ["Windows demandera ensuite votre autorisation. La refuser n'a aucune conséquence."], f.Target == "shutdown.exe" ? "Redémarrer maintenant" : "Continuer"))) return;
        var psi = f.Kind switch
        {
            FixKind.AdminConsole => new ProcessStartInfo("cmd.exe", $"/c title {f.Label} & {f.Target} & echo. & pause") { Verb = "runas" },
            FixKind.AdminProgram => new ProcessStartInfo(f.Target, f.Args) { Verb = "runas", WindowStyle = f.Target == "shutdown.exe" ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal },
            _ => new ProcessStartInfo(f.Target),
        };
        psi.UseShellExecute = true;
        try
        {
            using var p = _host.Open(psi);
            if (f.Kind != FixKind.AdminProgram || p == null) return;
            await p.WaitForExitAsync();
            if (p.ExitCode != 0) Say($"« {f.Label} » n'a pas abouti (code {p.ExitCode}). Rien n'a changé. Réessayez une fois ; sinon, votre PC ne le permet peut-être pas.");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { Say($"« {f.Label} » : autorisation refusée, rien n'a été lancé. Vous pouvez réessayer ou continuer sans."); }
        catch (System.ComponentModel.Win32Exception ex) { Say($"« {f.Label} » n'a pas pu démarrer : {ex.Message}"); }
    }
}
