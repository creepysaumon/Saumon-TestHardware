// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Saumon.Core;
using Saumon.Workers;
using Period = Saumon.Core.Period;

namespace Saumon;

public partial class MainWindow : Window
{
    const int HistoryDays = 60;

    SystemInfo? _sys;
    /// Historique complet (onglet « Historique ») et instant présent (onglet « Maintenant »).
    Diagnosis? _diag, _now;
    Session _session = Session.Open(DateTime.UtcNow, []);
    List<TestResult> _results = [];
    Dictionary<string, DateTime> _repairs = [];
    Period _period = Period.Empty;
    /// Une seule écriture à la fois, jamais pendant une campagne, un rejeu ou la reprise après coupure ; écarte les analyses dépassées.
    readonly ResetGuard _guard = new();
    List<TestDef> _plan = [];
    readonly HashSet<string> _unchecked = [];
    int? _cpuSeconds; // durée choisie pour le processeur seul, gardée pendant la session ; null suit le profil
    int? _gpuSeconds;   // durée choisie pour chaque carte graphique ; null suit le profil (1, 8 ou 30 min)
    readonly Dictionary<string, DiskLevel> _diskLevels = []; // niveau par disque ; absent : « État du support », sans écriture
    int? _diskSeconds;  // profil du test SSD sur fichier temporaire ; null suit le profil
    int _boardSeconds;  // parcours carte mère : 0 = analyse passive
    readonly Dictionary<string, string> _diskFolders = []; // dossier accessible choisi quand la racine d'un disque est refusée, gardé pendant la session
    List<TestDef> PlanNow() => TestDef.Plan(_sys!, SelectedDepth, _cpuSeconds, _gpuSeconds, _gpuCard, _diskLevels, _diskSeconds, _boardSeconds)
        .Select(t => _diskFolders.TryGetValue(t.BoardDisk ?? t.Key, out var f) ? t with { Folder = f } : t).ToList();
    string? _gpuCard;   // repère de la carte choisie ; null pour toutes
    readonly Dictionary<int, Border> _cores = [];
    readonly HashSet<int> _badCores = [];
    CancellationTokenSource? _stop;
    Task? _run;
    bool _closeWhenDone;
    DateTime _testStart;
    TestDef? _current;
    readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(2) };

    readonly RunnerHost _host;
    readonly Func<Ask, Answer> _ask;

    /// host et ask : remplacés par la recette, qui conduit la vraie fenêtre sans matériel, sans moteur et sans boîte de dialogue.
    public MainWindow(RunnerHost? host = null, Func<Ask, Answer>? ask = null)
    {
        _host = host ?? RunnerHost.Real;
        _ask = ask ?? ShowAsk;
        InitializeComponent();
        Logo.Source = System.Windows.Media.Imaging.BitmapDecoder.Create(new Uri("pack://application:,,,/saumon.ico"),
            System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames.MaxBy(f => f.PixelWidth);
        Loaded += async (_, _) => await LoadAsync();
        Closing += OnClosing;
        _clock.Tick += async (_, _) => await UpdateMetrics();
    }

    async Task LoadAsync()
    {
        var opened = DateTime.UtcNow;
        TestResult? interrupted = null;
        _results = Store.LoadResults();
        _repairs = Store.LoadRepairs();
        _period = Store.LoadPeriod();
        if (Store.ResultsUnread) AddBanner("L'historique des tests est illisible. Il ne sera pas effacé : une copie en est gardée avant le prochain enregistrement. Les anciens tests ne sont pas affichés.");
        var recovery = Store.RecoverInterrupted(_results);
        if (recovery.Added is { } crash)
        {
            if (crash.Status is TestStatus.AppCrash or TestStatus.PcCrash) interrupted = crash;
            AddBanner(Recovered(crash) + (recovery.Problem == null ? " La trace est gardée dans l'historique." : ""));
        }
        if (recovery.Problem is { } lost)
            AddBanner($"Attention : la trace du dernier essai n'a pas encore pu être enregistrée dans l'historique ({lost}). Elle est conservée à part. Libérez de l'espace ou rendez l'accès au dossier de l'application ; aucun test ne sera lancé avant, pour ne pas l'écraser.");
        var inventory = _host.CardsAsync(); // processus séparé, borné : un pilote bloqué ne fige pas l'interface
        // Nettoyage par le seul registre des sessions : aucun lecteur n'est parcouru, rien de douteux n'est supprimé.
        DiskSession.CleanReport? clean = null;
        _sys = await Task.Run(() => { clean = _host.CleanLeftovers(); return _host.ReadSystem(); });
        if (clean?.Kept.Where(k => !k.Contains("session encore en cours")).ToList() is { Count: > 0 } kept)
            AddBanner($"Fichier(s) d'essai disque laissé(s) en place par prudence : {string.Join(" ; ", kept.Take(3))}. Ils ne sont supprimés que si leur appartenance à une session terminée est prouvée.");
        (_sys.GpuCards, _sys.GpuNote) = await inventory;
        if (_gpuCard != null && _sys.GpuCards.All(c => c.Id != _gpuCard)) _gpuCard = null;
        Store.MigrateDiskKeys(_results, _sys.Disks);
        Store.MigrateWindowsErrors(_results);
        Machine.Text = string.Join("\n", new[] { _sys.Cpu, _sys.Ram, string.Join(", ", _sys.Gpus), _sys.Board }.Where(t => t != ""));
        AdminButton.Visibility = !_sys.IsAdmin && _sys.Disks.Any(d => d.Nvme == null) ? Visibility.Visible : Visibility.Collapsed;
        AdminButton.HorizontalAlignment = HorizontalAlignment.Left;
        foreach (var c in _sys.Cores)
        {
            var cell = new Border
            {
                Width = 52, Height = 34, Margin = new Thickness(0, 0, 6, 6), CornerRadius = new CornerRadius(4), ToolTip = c.Label,
                Child = new TextBlock { Text = c.Short, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 },
            };
            _cores[c.Index] = cell;
            CoreGrid.Children.Add(cell);
        }
        _session = Session.Open(opened, _sys.Disks, interrupted);
        BuildPlan();
        await Diagnose();
        _guard.Loading = false;
        if (_period.Warning != "") AddBanner(_period.Warning);
        UpdateTotal();
    }

    /// Ce que l'ouverture a retrouvé, sans jamais désigner de composant.
    static string Recovered(TestResult r) => (r.Status switch
    {
        TestStatus.AppCrash => $"L'application s'est arrêtée pendant le test « {r.Name} » lancé le {r.Start:dd/MM à HH:mm}, à l'étape « {r.LastStep} ». Windows n'a pas redémarré. Cela ne désigne aucun composant.",
        TestStatus.PcCrash => $"Le PC s'est arrêté le {r.Start.AddSeconds(r.Seconds):dd/MM à HH:mm} pendant le test « {r.Name} », à l'étape « {r.LastStep} ». Refaites le même test pour voir si l'arrêt se reproduit.",
        _ => $"L'application s'est fermée juste après le test « {r.Name} » lancé le {r.Start:dd/MM à HH:mm}. Son résultat a été retrouvé : {Report.StatusText(r.Status).ToLowerInvariant()}.",
    }) + (r.Status is TestStatus.AppCrash or TestStatus.PcCrash ? string.Concat(r.Notes.Select(n => " " + n)) : "");

    /// Enregistrement demandé par un bouton : un échec est dit, jamais passé sous silence.
    void Saved(string? why) { if (why != null) ShowBanner($"Cette modification n'a pas pu être enregistrée ({why}). Elle sera perdue à la fermeture de l'application."); }

    Depth SelectedDepth => Quick.IsChecked == true ? Depth.Quick : Deep.IsChecked == true ? Depth.Deep : Depth.Standard;

    void Depth_Changed(object sender, RoutedEventArgs e) { if (_sys != null) BuildPlan(); }

    void BuildPlan()
    {
        _plan = PlanNow();
        TestList.Children.Clear();
        bool gpuShown = false;
        foreach (var t in _plan)
        {
            if (t.Key.StartsWith("gpu", StringComparison.Ordinal) && !gpuShown) { gpuShown = true; TestList.Children.Add(GpuChoices()); }
            var text = new StackPanel();
            var title = new TextBlock { Text = $"{t.Title}, {Diagnosis.Duration(t.Seconds)}", TextWrapping = TextWrapping.Wrap };
            text.Children.Add(title);
            text.Children.Add(new TextBlock { Text = t.Description, TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Res("Muted") });
            var box = new CheckBox { Content = text, IsChecked = !_unchecked.Contains(t.Id), Margin = new Thickness(0, 2, 0, 6) };
            System.Windows.Automation.AutomationProperties.SetName(box, t.Title);
            box.Checked += (_, _) => { _unchecked.Remove(t.Id); UpdateTotal(); };
            box.Unchecked += (_, _) => { _unchecked.Add(t.Id); UpdateTotal(); };
            TestList.Children.Add(box);
            if (t.Id == "cpu") TestList.Children.Add(CpuDuration(title));
            if (t.Key.StartsWith("disk:", StringComparison.Ordinal)) TestList.Children.Add(DiskChoices(t));
            if (t.Id == "board") TestList.Children.Add(BoardChoices());
        }
        if (!gpuShown && _sys!.GpuCards != null) TestList.Children.Add(GpuChoices());
        UpdateTotal();
    }

    /// Durée du seul test processeur. Les autres lignes ne bougent pas, et le choix survit à un changement de profil.
    ComboBox CpuDuration(TextBlock title)
    {
        var box = new ComboBox { Margin = new Thickness(28, 0, 0, 10), HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 200 };
        System.Windows.Automation.AutomationProperties.SetName(box, "Durée du test processeur");
        box.Items.Add("Selon le profil");
        foreach (int s in CpuPlan.Durations) box.Items.Add(CpuPlan.ProfileName(s));
        box.SelectedIndex = _cpuSeconds is { } chosen ? Array.IndexOf(CpuPlan.Durations, chosen) + 1 : 0;
        box.SelectionChanged += (_, _) =>
        {
            _cpuSeconds = box.SelectedIndex <= 0 ? null : CpuPlan.Durations[box.SelectedIndex - 1];
            _plan = PlanNow();
            title.Text = $"{_plan.First(t => t.Id == "cpu").Title}, {Diagnosis.Duration(_plan.First(t => t.Id == "cpu").Seconds)}";
            UpdateTotal();
        };
        return box;
    }

    /// Disque : niveau d'intervention (consultation par défaut) et, pour le test sur fichier, durée et plafond d'écriture. Rien n'est écrit sans ce choix explicite.
    StackPanel DiskChoices(TestDef t)
    {
        var p = new StackPanel { Margin = new Thickness(28, 0, 0, 10) };
        var d = _sys!.Disks.First(x => x.Key == t.Key);
        TextBlock Note(string s) => new() { Text = s, TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Res("Muted"), Margin = new Thickness(0, 2, 0, 2) };
        foreach (var l in DiskText.Identity(d).Skip(1)) p.Children.Add(Note(l));
        if (!d.Testable) { p.Children.Add(Note($"Test sur fichier indisponible : {d.Untestable}.")); return p; }
        var level = new ComboBox { HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 260 };
        System.Windows.Automation.AutomationProperties.SetName(level, $"Niveau de test du disque {d.Title}");
        level.Items.Add("État du support (sans écriture)");
        level.Items.Add("Test d'intégrité sur fichier temporaire");
        level.SelectedIndex = _diskLevels.GetValueOrDefault(d.Key) == DiskLevel.File ? 1 : 0;
        level.SelectionChanged += (_, _) => { _diskLevels[d.Key] = level.SelectedIndex == 1 ? DiskLevel.File : DiskLevel.State; Dispatcher.BeginInvoke(BuildPlan); };
        p.Children.Add(level);
        if (level.SelectedIndex == 1)
        {
            var time = new ComboBox { HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 260, Margin = new Thickness(0, 4, 0, 0) };
            System.Windows.Automation.AutomationProperties.SetName(time, "Durée du test du disque");
            time.Items.Add("Selon le profil");
            foreach (var pr in DiskProfile.All) time.Items.Add(pr.Label);
            time.SelectedIndex = _diskSeconds is { } s ? Array.FindIndex(DiskProfile.All, x => x.Seconds == s) + 1 : 0;
            time.SelectionChanged += (_, _) => { _diskSeconds = time.SelectedIndex <= 0 ? null : DiskProfile.All[time.SelectedIndex - 1].Seconds; Dispatcher.BeginInvoke(BuildPlan); };
            p.Children.Add(time);
            p.Children.Add(Note("Un fichier temporaire neuf est créé, relu puis supprimé. Vos fichiers ne sont jamais lus ni modifiés. La cible et les limites sont rappelées avant le départ."));
        }
        return p;
    }

    /// Carte mère et interconnexions : analyse passive par défaut, ou chemins sollicités pendant 2, 8, 30 ou 60 min.
    ComboBox BoardChoices()
    {
        var box = new ComboBox { Margin = new Thickness(28, 0, 0, 10), HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 260 };
        System.Windows.Automation.AutomationProperties.SetName(box, "Durée du parcours carte mère et interconnexions");
        box.Items.Add("Analyse passive (sans charge)");
        foreach (int s in BoardPlan.Durations) box.Items.Add($"Chemins sollicités · {Diagnosis.Duration(s)}");
        box.SelectedIndex = _boardSeconds == 0 ? 0 : Array.IndexOf(BoardPlan.Durations, _boardSeconds) + 1;
        box.SelectionChanged += (_, _) => { _boardSeconds = box.SelectedIndex <= 0 ? 0 : BoardPlan.Durations[box.SelectedIndex - 1]; Dispatcher.BeginInvoke(BuildPlan); };
        return box;
    }

    /// Carte graphique : quelle carte (ou toutes, l'une après l'autre) et quelle durée par carte. Les cartes que Windows voit sans OpenCL restent listées avec leur raison.
    StackPanel GpuChoices()
    {
        var p = new StackPanel { Margin = new Thickness(0, 4, 0, 6) };
        var cards = _sys!.GpuCards ?? [];
        var usable = cards.Where(c => c.Available).ToList();
        TextBlock Note(string t) => new() { Text = t, TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Res("Muted"), Margin = new Thickness(0, 2, 0, 4) };
        if (usable.Count == 0)
        {
            p.Children.Add(Note("Carte graphique : aucune carte testable. " + (_sys.GpuNote != "" ? _sys.GpuNote : "OpenCL ne voit aucune carte graphique.")));
            foreach (var c in cards) p.Children.Add(Note($"{c.Name} : {c.Reason}"));
            return p;
        }
        var which = new ComboBox { Margin = new Thickness(0, 0, 0, 4), HorizontalAlignment = HorizontalAlignment.Stretch };
        System.Windows.Automation.AutomationProperties.SetName(which, "Carte graphique à tester");
        which.Items.Add(usable.Count > 1 ? $"Toutes les cartes ({usable.Count}), l'une après l'autre" : $"{usable[0].Name}");
        if (usable.Count > 1) foreach (var c in usable) which.Items.Add(TestDef.CardTitle(c, usable) + $" ({c.Kind})");
        which.SelectedIndex = _gpuCard == null || usable.Count == 1 ? 0 : usable.FindIndex(c => c.Id == _gpuCard) + 1;
        which.IsEnabled = usable.Count > 1;
        var time = new ComboBox { Margin = new Thickness(0, 0, 0, 4), HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 200 };
        System.Windows.Automation.AutomationProperties.SetName(time, "Durée du test de chaque carte graphique");
        time.Items.Add("Selon le profil");
        foreach (int s in TestDef.GpuDurations) time.Items.Add(GpuPlan.ProfileName(s));
        time.SelectedIndex = _gpuSeconds is { } chosen ? Array.IndexOf(TestDef.GpuDurations, chosen) + 1 : 0;
        void Changed()
        {
            _gpuCard = which.SelectedIndex <= 0 ? null : usable[which.SelectedIndex - 1].Id;
            _gpuSeconds = time.SelectedIndex <= 0 ? null : TestDef.GpuDurations[time.SelectedIndex - 1];
            Dispatcher.BeginInvoke(BuildPlan); // après la fin de l'événement : la liste est reconstruite
        }
        which.SelectionChanged += (_, _) => Changed();
        time.SelectionChanged += (_, _) => Changed();
        p.Children.Add(new TextBlock { Text = "Carte graphique", FontSize = 12, Foreground = Res("Muted") });
        p.Children.Add(which);
        p.Children.Add(new TextBlock { Text = "Durée par carte", FontSize = 12, Foreground = Res("Muted") });
        p.Children.Add(time);
        int n = _gpuCard == null ? usable.Count : 1;
        int each = _plan.FirstOrDefault(t => t.Key.StartsWith("gpu:", StringComparison.Ordinal))?.Seconds ?? 0;
        if (n > 1) p.Children.Add(Note($"{n} cartes × {Diagnosis.Duration(each)} = {Diagnosis.Duration(n * each)} au total. Chaque carte a son propre résultat."));
        foreach (var c in cards.Where(c => !c.Available)) p.Children.Add(Note($"{c.Name} : non testable. {c.Reason}"));
        foreach (var c in usable.Where(c => !c.Reliable)) p.Children.Add(Note($"{c.Name} : {c.IdentityNote}."));
        return p;
    }

    List<TestDef> Selected => _plan.Where(t => !_unchecked.Contains(t.Id)).ToList();

    void UpdateTotal()
    {
        int s = Selected.Sum(t => t.Seconds);
        TotalTime.Text = s == 0 ? "Choisissez au moins un composant." : $"Durée totale : environ {(s < 5400 ? $"{s / 60} min" : $"{s / 3600.0:F1} h")}";
        StartButton.IsEnabled = s > 0 && _guard.Idle;
        ResetButton.IsEnabled = _guard.Idle && _sys != null;
        ResetButton.ToolTip = _guard.Idle ? "Repartir de zéro : les anciens incidents et tests restent consultables, seuls les nouveaux résultats comptent." : $"Indisponible pour l'instant : {_guard.Why.ToLowerInvariant()}.";
    }

    async Task Diagnose()
    {
        var sys = _sys!;
        var results = _results.ToList();
        var repairs = new Dictionary<string, DateTime>(_repairs);
        var period = _period;
        var session = _session;
        int generation = _guard.NextGeneration();
        // Lecture du journal hors du fil de l'interface. Une analyse plus récente a pu être lancée entre-temps : la plus ancienne est écartée.
        var (diag, live) = await Task.Run(() =>
        {
            var history = _host.History(DateTime.Now.AddDays(-HistoryDays), sys.Disks);
            return (Diagnosis.Build(sys, history, results, repairs, null, period), Diagnosis.Now(sys, history, results, session));
        });
        if (!_guard.IsCurrent(generation)) return;
        _diag = diag;
        _now = live;
        ShowNow(session.Of(results));

        PastHeadline.Text = $"Bilan des {HistoryDays} derniers jours : {char.ToLowerInvariant(_diag.Headline[0])}{_diag.Headline[1..]}";
        PeriodText.Visibility = _diag.ResetAt != null ? Visibility.Visible : Visibility.Collapsed;
        PeriodText.Text = _diag.ResetAt is { } reset
            ? $"Nouvelle période depuis le {reset:dd/MM/yyyy à HH:mm}. {Diagnosis.Plural(_diag.Archived, "élément antérieur est archivé", "éléments antérieurs sont archivés")} : consultables dans l'historique, ils ne comptent plus. Les problèmes encore signalés par les composants restent affichés."
            : "";
        int tests = results.Count;
        PastSub.Text = (_diag.History.Readable ? "D'après le journal de Windows" : "L'historique de Windows est illisible")
            + (tests == 0 ? ", aucun test effectué pour l'instant" : $" et {Diagnosis.Plural(tests, "test effectué", "tests effectués")}") + ". Ce bilan ne change rien à l'onglet « Maintenant ».";
        if (_diag.Incidents.Count > 0) PastSub.Text += $" {Report.Counts(_diag)}.";
        HistoryTab.IsEnabled = !_guard.Campaign;
        ClearButton.Visibility = tests + _repairs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateTotal();
        PastCards.Children.Clear();
        ShowHistory();
        if (_diag.Cascades.Any()) PastCards.Children.Add(Section("Incidents enregistrés"));
        foreach (var i in _diag.Cascades) PastCards.Children.Add(IncidentCard(i, _diag));
        PastCards.Children.Add(Section("Bilan par composant"));
        foreach (var c in _diag.Components) PastCards.Children.Add(Card(c));
    }

    TextBlock Section(string title) => new() { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 16, Margin = new Thickness(0, 14, 0, 8) };

    /// Onglet « Maintenant » : les tests lancés depuis l'ouverture, les alertes survenues depuis, l'état actuel des composants. Rien d'autre.
    void ShowNow(List<TestResult> tests)
    {
        Headline.Text = _now!.Headline;
        SubHeadline.Text = tests.Count == 0
            ? "Choisissez la durée et les composants à gauche, puis « Lancer les tests ». Seul ce qui se passe à partir de maintenant s'affiche ici."
            : $"Résultats depuis le {tests.Min(r => r.Start):dd/MM à HH:mm}. Les anciens tests et les anciennes erreurs sont dans l'onglet « Historique ».";
        if (!_now.History.Readable) SubHeadline.Text += " Le journal de Windows est illisible : une alerte pendant les tests peut manquer.";
        ReportButton.Visibility = tests.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Cards.Children.Clear();
        foreach (var i in _now.Cascades) Cards.Children.Add(IncidentCard(i, _now));
        // Ce qui vient d'être testé ou signalé d'abord ; ce qui reste à tester ensuite.
        bool Pending(ComponentReport c) => c.Verdict == Verdict.Untested && c.Paths.Count == 0;
        foreach (var c in _now.Components.Where(c => !Pending(c))) Cards.Children.Add(Card(c));
        if (tests.Count > 0) Cards.Children.Add(Section("Détail des tests"));
        foreach (var r in Enumerable.Reverse(tests)) Cards.Children.Add(TestRow(r, "", null));
        if (tests.Count > 0 && _now.Components.Any(Pending)) Cards.Children.Add(Section("Pas encore testés"));
        foreach (var c in _now.Components.Where(Pending)) Cards.Children.Add(Card(c));
    }

    Border TestRow(TestResult r, string suffix, string? action) => HistoryRow(r.Name, r.Start, $"{Report.StatusText(r.Status)}, {Diagnosis.Duration(r.Seconds)}{suffix}", StatusBrush(r.Status),
        CpuText.Lines(r).Concat(r.Gpus != null ? GpuText.Lines(r) : []).Concat(DiskText.Lines(r)).Concat(r.Board != null ? BoardText.Lines(r.Board) : []).Concat(r.Errors.Where(e => (r.Cpu == null || e.Fault == null) && e.Gpu == null && e.Disk == null).Take(5).Select(x => x.Text)).Concat(r.Errors.Count > 5 ? [$"Et {r.Errors.Count - 5} autres erreurs"] : []).Concat(r.Notes).Concat(r.Status is TestStatus.PcCrash or TestStatus.AppCrash ? [$"Étape en cours : {r.LastStep}"] : []),
        action, () => { _results.Remove(r); Saved(Store.SaveResults(_results)); }, (UIElement?)CpuDetail(r) ?? GpuDetail(r) ?? DiskDetail(r));

    void ShowHistory()
    {
        PastCards.Children.Add(Section("Tests, réparations et réinitialisations"));
        bool Old(DateTime t) => _period.Archived(t);
        var latest = _period.Latest;
        var rows = _results.Select(r => (When: r.Start, Row: TestRow(r, (Old(r.Start) ? " · archivé (avant la réinitialisation)" : ""), "Supprimer")))
            .Concat(_repairs.Select(p => (When: p.Value, Row: HistoryRow(_diag!.Components.FirstOrDefault(c => c.Key == p.Key)?.Title ?? (p.Key == "software" ? "Pilotes et logiciels" : "Composant retiré"), p.Value,
                "Réparé ou remplacé", Res("Accent"), ["Les signes et les tests antérieurs sont ignorés."], "Annuler", () => { _repairs.Remove(p.Key); Saved(Store.SaveRepairs(_repairs)); }))))
            .Concat(_period.File.Resets.Select(x => (When: x.At.ToLocalTime(), Row: HistoryRow("Réinitialisation des alertes matérielles", x.At.ToLocalTime(),
                x.Undone is { } u ? $"Annulée le {u.ToLocalTime():dd/MM/yyyy à HH:mm}" : x == latest ? (_period.State == PeriodState.Future ? "Ignorée : datée après l'heure actuelle" : "Période active") : "Remplacée par une réinitialisation plus récente",
                Res(x.Undone == null && x == latest ? "Accent" : "Muted"),
                x.Undone == null && x == latest ? ["Les incidents et tests antérieurs restent consultables mais ne comptent plus. Annuler les fait compter de nouveau, avec tout ce qui a été observé depuis."] : [],
                x.Undone == null && x == latest ? "Annuler la dernière réinitialisation" : null, UndoReset))))
            .OrderByDescending(x => x.When).ToList();
        foreach (var r in rows) PastCards.Children.Add(r.Row);
        if (rows.Count == 0) PastCards.Children.Add(new TextBlock { Text = "Aucun test pour l'instant.", TextWrapping = TextWrapping.Wrap, Foreground = Res("Muted") });
    }

    /// action null : ligne sans bouton.
    Border HistoryRow(string title, DateTime when, string status, Brush color, IEnumerable<string> details, string? action, Action undo, UIElement? more = null)
    {
        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        body.Children.Add(new TextBlock { Text = $"{when:dd/MM/yyyy HH:mm}  {status}", Foreground = color, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap });
        // Long détail replié : les premières lignes suffisent à lire la liste.
        var lines = details.ToList();
        TextBlock Detail(string t) => new() { Text = t, TextWrapping = TextWrapping.Wrap, Foreground = Res("Muted"), Margin = new Thickness(0, 4, 0, 0) };
        foreach (var d in lines.Take(4)) body.Children.Add(Detail(d));
        if (lines.Count > 4)
        {
            var rest = new StackPanel();
            foreach (var d in lines.Skip(4)) rest.Children.Add(Detail(d));
            body.Children.Add(new Expander { Header = $"Voir la suite ({lines.Count - 4} lignes)", Content = rest, Margin = new Thickness(0, 8, 0, 0) });
        }
        if (more != null) body.Children.Add(more);
        var dock = new DockPanel();
        if (action != null)
        {
            var button = new Button { Content = new TextBlock { Text = action, TextWrapping = TextWrapping.Wrap, MaxWidth = 220 }, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12, 0, 0, 0) };
            System.Windows.Automation.AutomationProperties.SetName(button, $"{action} : {title}, {when:dd/MM HH:mm}");
            button.Click += async (_, _) => { undo(); await Diagnose(); };
            DockPanel.SetDock(button, Dock.Right);
            dock.Children.Add(button);
        }
        dock.Children.Add(body);
        return new Border { Background = Res("Panel"), CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 12, 16, 12), Margin = new Thickness(0, 0, 0, 8), Child = dock };
    }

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
            () => ConfirmWindow.Ask(this, "Réinitialiser toutes les alertes matérielles",
                "Repartir de zéro pour le diagnostic matériel ?\n\nLes anciens incidents et les anciens tests resteront consultables. Seuls les nouveaux résultats compteront pour évaluer le matériel. Les problèmes toujours signalés par les composants resteront visibles. Vous pourrez annuler cette action depuis l'historique.",
                details, "Réinitialiser", "Ce n'est ni une réparation, ni une validation : aucun journal de Windows n'est effacé, aucun test n'est supprimé."),
            () => _period.WithReset(DateTime.UtcNow, sys.Disks, Guid.NewGuid().ToString("N")[..12]),
            Store.SavePeriod);
        await AfterPeriodChange(outcome, "La réinitialisation");
    }

    void UndoReset()
    {
        var outcome = ResetFlow.Run(_guard,
            () => ConfirmWindow.Ask(this, "Annuler la dernière réinitialisation", "Annuler la dernière réinitialisation des alertes matérielles ?",
                ["Les incidents et tests d'avant cette réinitialisation compteront de nouveau.", "Tout ce qui a été observé depuis reste pris en compte."], "Annuler la réinitialisation"),
            () => _period.WithUndo(DateTime.UtcNow), Store.SavePeriod);
        _ = AfterPeriodChange(outcome, "L'annulation");
    }

    async Task AfterPeriodChange((ResetOutcome Outcome, string Detail, PeriodFile? Saved) r, string what)
    {
        switch (r.Outcome)
        {
            case ResetOutcome.Busy: ShowBanner($"{what} attendra : {r.Detail.ToLowerInvariant()}."); break;
            case ResetOutcome.Failed: ShowBanner($"{what} n'a pas pu être enregistrée ({r.Detail}). Rien n'a changé : le diagnostic affiché reste celui d'avant."); break;
            case ResetOutcome.Done:
                _period = Period.Resolve(r.Saved, PeriodState.Active, DateTime.UtcNow);
                Banner.Visibility = Visibility.Collapsed;
                await Diagnose();
                break;
        }
        UpdateTotal();
    }

    /// Incidents avec leur rejeu, puis détail par phase, famille et cœur.
    StackPanel? CpuDetail(TestResult r)
    {
        var faults = r.Errors.Where(e => e.Fault != null).Select(e => e.Fault!).ToList();
        if (faults.Count == 0 && r.Cpu == null) return null;
        var p = new StackPanel();
        TextBlock Text(string t, double top = 4) => new() { Text = t, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, 0) };
        foreach (var f in faults.Take(3))
        {
            foreach (var (l, i) in CpuText.Incident(f).Select((l, i) => (l, i))) p.Children.Add(Text(l, i == 0 ? 12 : 2));
            if (f.Arguments.Length == 0) continue;
            var row = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            var replay = new Button { Content = "Refaire ce calcul (12 s)", Margin = new Thickness(0, 0, 8, 4) };
            replay.Click += async (_, _) => await Replay(f, replay);
            var copy = new Button { Content = "Copier la commande", Margin = new Thickness(0, 0, 8, 4) };
            copy.Click += (_, _) => { try { Clipboard.SetText(f.Command); copy.Content = "Commande copiée"; } catch (System.Runtime.InteropServices.COMException) { copy.Content = "Presse-papiers occupé, réessayez"; } };
            row.Children.Add(replay); row.Children.Add(copy);
            p.Children.Add(row);
        }
        if (faults.Count > 3) p.Children.Add(Text($"{faults.Count - 3} autres écarts sont détaillés dans le rapport."));
        if (r.Cpu is { } s)
        {
            var d = new StackPanel();
            foreach (var x in s.Phases) d.Children.Add(Text($"{x.Name} : {x.State}" + (x.Blocks > 0 ? $", {CpuText.Number(x.Blocks)} blocs en {x.Actual:F0} s" : "") + (x.Faults > 0 ? $", {CpuText.Number(x.Faults)} écarts" : "")));
            d.Children.Add(Text("Familles de calculs", 12));
            foreach (var x in s.Families) d.Children.Add(Text($"{x.Name} : {x.State}" + (x.Blocks > 0 ? $", {CpuText.Number(x.Blocks)} blocs ({x.Paths})" : "")));
            d.Children.Add(Text("Blocs vérifiés par cœur", 12));
            foreach (var x in s.Cores) d.Children.Add(Text($"{x.Label} : {x.State}, {CpuText.Number(x.Solo)} seul, {CpuText.Number(x.Together)} en charge commune, {CpuText.Number(x.Return)} après la charge" + (x.Faults > 0 ? $", {CpuText.Number(x.Faults)} écarts" : ""), 2));
            p.Children.Add(new Expander { Header = "Détail par phase, famille et cœur", Content = d, Margin = new Thickness(0, 10, 0, 0) });
        }
        return p;
    }

    /// Écarts d'une carte graphique : preuve lisible, puis rejeu de 20 s et commande à copier. Puis détail des phases et familles.
    StackPanel? GpuDetail(TestResult r)
    {
        var faults = r.Errors.Where(e => e.Gpu != null).Select(e => e.Gpu!).ToList();
        if (faults.Count == 0 && r.Gpus is not { Count: > 0 }) return null;
        var p = new StackPanel();
        TextBlock Text(string t, double top = 4) => new() { Text = t, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, 0) };
        foreach (var f in faults.Take(3))
        {
            foreach (var (l, i) in GpuText.Incident(f).Select((l, i) => (l, i))) p.Children.Add(Text(l, i == 0 ? 12 : 2));
            if (f.Replay.Length == 0) { p.Children.Add(Text("Données insuffisantes pour rejouer ce cas.", 2)); continue; }
            var row = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            var replay = new Button { Content = f.Kind == "mémoire" ? "Refaire ce motif (20 s)" : f.Kind is "transfert" or "copie" ? "Refaire ce transfert (20 s)" : "Refaire ce calcul (20 s)", Margin = new Thickness(0, 0, 8, 4) };
            replay.Click += async (_, _) => await ReplayGpu(f, replay);
            var copy = new Button { Content = "Copier la commande", Margin = new Thickness(0, 0, 8, 4) };
            copy.Click += (_, _) => { try { Clipboard.SetText(f.Command); copy.Content = "Commande copiée"; } catch (System.Runtime.InteropServices.COMException) { copy.Content = "Presse-papiers occupé, réessayez"; } };
            row.Children.Add(replay); row.Children.Add(copy);
            p.Children.Add(row);
        }
        if (faults.Count > 3) p.Children.Add(Text($"{faults.Count - 3} autres preuves sont détaillées dans le rapport."));
        if (r.Gpus is { Count: > 0 } all)
        {
            var d = new StackPanel();
            foreach (var s in all)
            {
                foreach (var x in s.Phases) d.Children.Add(Text($"{x.Name} : {x.State}" + (x.Detail != "" ? $" ({x.Detail})" : "") + $", {GpuText.Exact(x.Actual)} sur {GpuText.Exact(x.Planned)}" + (x.Faults > 0 ? $", {GpuText.Number(x.Faults)} écarts" : "")));
                d.Children.Add(Text("Familles de contrôle", 12));
                foreach (var x in s.Families) d.Children.Add(Text($"{x.Name} : {x.State}" + (x.Blocks > 0 ? $", {GpuText.Number(x.Blocks)} lots" : ""), 2));
            }
            p.Children.Add(new Expander { Header = "Détail par phase et par famille", Content = d, Margin = new Thickness(0, 10, 0, 0) });
        }
        return p;
    }

    /// Le rejeu reprend la même carte dans une nouvelle allocation ; il n'entre ni dans l'historique, ni dans le diagnostic.
    /// Écart de données d'un disque : détail et « Refaire ce motif » sur un fichier neuf, avec un nouveau consentement.
    StackPanel? DiskDetail(TestResult r)
    {
        var faults = r.Errors.Where(e => e.Disk is { Kind: DiskFault.Data } && e.Disk.Origin == CpuFault.Divergence).Select(e => e.Disk!).ToList();
        var disk = _sys?.Disks.FirstOrDefault(d => d.Key == r.Key);
        if (disk != null && r.Disk?.End == DiskSummary.Denied && disk.Testable) return FolderChoice(disk);
        if (faults.Count == 0 || disk == null) return null;
        var p = new StackPanel();
        foreach (var f in faults.Take(3))
        {
            p.Children.Add(new TextBlock { Text = DiskText.Fault(f), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) });
            var replay = new Button { Content = "Refaire ce motif (fichier neuf, 30 s)", Margin = new Thickness(0, 6, 8, 4), HorizontalAlignment = HorizontalAlignment.Left };
            replay.Click += async (_, _) =>
            {
                if (!_guard.Idle) return;
                var (consent, why) = WriteApproval.DecideReplay(f, disk, _diskFolders.GetValueOrDefault(disk.Key, ""), _results, SinceFor(disk.Key), _host, _ask);
                if (why != null) ShowBanner($"Rejeu refusé : {why}. Rien n'a été écrit.");
                if (consent == null) return;
                _guard.Replay = true;
                replay.IsEnabled = false;
                replay.Content = "Rejeu en cours…";
                try { ShowBanner(await TestRunner.ReplayAsync(f, disk, consent, _host)); }
                catch (System.ComponentModel.Win32Exception ex) { ShowBanner($"Le rejeu n'a pas pu démarrer : {ex.Message}"); }
                finally { _guard.Replay = false; replay.IsEnabled = true; replay.Content = "Refaire ce motif (fichier neuf, 30 s)"; UpdateTotal(); }
            };
            p.Children.Add(replay);
        }
        return p;
    }

    /// Racine du disque refusée par Windows : proposer un dossier accessible du même disque, contrôlé comme la racine. Jamais un autre disque, jamais de demande de droits.
    StackPanel FolderChoice(DiskInfo disk)
    {
        var p = new StackPanel();
        p.Children.Add(new TextBlock { Text = $"Windows refuse la création du fichier d'essai à la racine de {disk.TestPath}. Rien n'a été écrit. Vous pouvez choisir un dossier de ce même disque où vous avez le droit d'écrire.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) });
        var row = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        void Use(string folder)
        {
            if (DiskSession.CheckFolder(disk.TestPath, folder) is { } why) { ShowBanner($"Dossier non retenu : {why}."); return; }
            _diskFolders[disk.Key] = folder;
            BuildPlan();
            ShowBanner($"Les prochains essais sur {disk.TestPath} utiliseront un fichier temporaire neuf dans {folder}. Relancez le test quand vous le souhaitez.");
        }
        string temp = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(System.IO.Path.GetTempPath()));
        if (DiskSession.CheckFolder(disk.TestPath, temp) == null)
        {
            var mine = new Button { Content = "Utiliser mon dossier temporaire", ToolTip = temp, Margin = new Thickness(0, 0, 8, 4) };
            mine.Click += (_, _) => Use(temp);
            row.Children.Add(mine);
        }
        var pick = new Button { Content = "Choisir un dossier de ce disque…", Margin = new Thickness(0, 0, 8, 4) };
        pick.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = $"Dossier accessible sur {disk.TestPath}", InitialDirectory = disk.TestPath };
            if (dlg.ShowDialog(this) == true) Use(System.IO.Path.TrimEndingDirectorySeparator(dlg.FolderName));
        };
        row.Children.Add(pick);
        p.Children.Add(row);
        return p;
    }

    async Task ReplayGpu(GpuFault f, Button button)
    {
        if (!_guard.Idle || MessageBox.Show(this, $"Refaire ce cas pendant 20 secondes sur la même carte ?\n\n{GpuText.Incident(f).First()}\n\nUne nouvelle allocation ne garantit pas les mêmes cellules. Enregistrez votre travail : une carte instable peut faire planter le pilote. Le résultat ne change pas le diagnostic.",
            "Refaire un cas", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        var label = button.Content;
        _guard.Replay = true;
        button.IsEnabled = false;
        UpdateTotal();
        button.Content = "Rejeu en cours…";
        try { ShowBanner(await TestRunner.ReplayAsync(f)); }
        catch (System.ComponentModel.Win32Exception ex) { ShowBanner($"Le rejeu n'a pas pu démarrer : {ex.Message}"); }
        finally { _guard.Replay = false; button.Content = label; button.IsEnabled = true; UpdateTotal(); }
    }

    /// Le rejeu charge un seul cœur et n'entre ni dans l'historique, ni dans le diagnostic.
    async Task Replay(CpuFault f, Button button)
    {
        if (!_guard.Idle || MessageBox.Show(this, $"Refaire ce calcul pendant 12 secondes sur la même cible ?\n\n{f.Where}\n\nLe PC peut planter si ce cœur est instable : enregistrez votre travail. Le résultat ne change pas le diagnostic.",
            "Refaire un calcul", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        var label = button.Content;
        _guard.Replay = true;
        button.IsEnabled = false;
        UpdateTotal();
        button.Content = "Calcul en cours…";
        try { ShowBanner(await TestRunner.ReplayAsync(f)); }
        catch (System.ComponentModel.Win32Exception ex) { ShowBanner($"Le rejeu n'a pas pu démarrer : {ex.Message}"); }
        finally { _guard.Replay = false; button.Content = label; button.IsEnabled = true; UpdateTotal(); }
    }

    static Brush StatusBrush(TestStatus s) => VerdictBrush(s switch
    {
        TestStatus.Ok => Verdict.Clean, TestStatus.Errors => Verdict.Faulty, TestStatus.Crashed or TestStatus.PcCrash => Verdict.Suspect, TestStatus.AppCrash => Verdict.Watch, _ => Verdict.Untested,
    });

    async void Repair(ComponentReport c)
    {
        bool soft = c.Key == "software";
        if (MessageBox.Show(this, (soft ? "Avez-vous réglé ce problème, par exemple en mettant à jour ou en retirant le programme en cause ?" : $"Avez-vous réparé, réglé ou remplacé ce composant ?\n\n{c.Title}")
            + "\n\nLes signes et les tests antérieurs ne compteront plus dans le diagnostic. Vous pourrez annuler depuis l'historique.", "Repartir de zéro", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        _repairs[c.Key] = DateTime.Now;
        Saved(Store.SaveRepairs(_repairs));
        await Diagnose();
    }

    /// Encadré d'un incident : chronologie, ce qu'on sait, à vérifier en premier, pourquoi ce rapprochement, preuves repliées.
    /// Mêmes textes que le rapport (IncidentText) : la fenêtre ne refait aucun classement.
    Border IncidentCard(Incident i, Diagnosis d)
    {
        var body = new StackPanel();
        TextBlock Text(string t, double top = 4, string brush = "Ink", bool bold = false) => new()
        { Text = t, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, 0), Foreground = Res(brush), FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
        string Name(string key) => d.Components.FirstOrDefault(c => c.Key == key)?.Title ?? IncidentText.Safe(key);
        body.Children.Add(new TextBlock { Text = IncidentText.Title(i), FontWeight = FontWeights.SemiBold, FontSize = 16, TextWrapping = TextWrapping.Wrap, Foreground = VerdictBrush(i.HasProof ? Verdict.Faulty : Verdict.Suspect) });
        body.Children.Add(Text($"Le {i.Start.ToLocalTime():dd/MM/yyyy à HH:mm} · solidité de l'attribution : {i.Attribution}", 2, "Muted"));
        foreach (var l in IncidentText.Timeline(i)) body.Children.Add(Text("• " + l, 4));
        body.Children.Add(Text("Ce qu'on sait", 12, bold: true));
        foreach (var l in IncidentText.Known(i, d.Coverage, Name)) body.Children.Add(Text(l));
        body.Children.Add(Text("Risque pour vos données", 12, bold: true));
        body.Children.Add(Text(IncidentText.Risk(i)));
        var checks = IncidentText.Checks(i).ToList();
        if (checks.Count > 0)
        {
            body.Children.Add(Text("À vérifier en premier", 12, bold: true));
            foreach (var (l, n) in checks.Select((l, n) => (l, n))) body.Children.Add(Text($"{n + 1}. {l}"));
        }
        body.Children.Add(new Expander { Header = "Pourquoi ces événements sont-ils rapprochés ?", Margin = new Thickness(0, 10, 0, 0), Content = Lines(IncidentText.Why(i)) });
        body.Children.Add(new Expander { Header = "Voir les preuves", Margin = new Thickness(0, 6, 0, 0), Content = Lines(IncidentText.Proofs(i)) });
        return new Border { Background = Res("Panel"), BorderBrush = Res("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 12, 16, 14), Margin = new Thickness(0, 0, 0, 10), Child = body };

        StackPanel Lines(IEnumerable<string> lines)
        {
            var p = new StackPanel();
            foreach (var l in lines) p.Children.Add(Text(l, 4, "Muted"));
            return p;
        }
    }

    Border Card(ComponentReport c)
    {
        var body = new StackPanel();
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var verdict = new TextBlock { Text = c.VerdictText, FontWeight = FontWeights.SemiBold, Foreground = VerdictBrush(c.Verdict), Margin = new Thickness(12, 0, 0, 0) };
        DockPanel.SetDock(verdict, Dock.Right);
        head.Children.Add(verdict);
        head.Children.Add(new TextBlock { Text = c.Title, FontWeight = FontWeights.SemiBold, FontSize = 16, TextWrapping = TextWrapping.Wrap });
        body.Children.Add(head);
        void Line(string t, Brush b) => body.Children.Add(new TextBlock { Text = t, TextWrapping = TextWrapping.Wrap, Foreground = b, Margin = new Thickness(0, 4, 0, 0) });
        foreach (var e in c.Evidence.Take(6)) Line(e.Relief == "" ? e.Display : $"{e.Display}\n{e.Relief}", Res(e.Effective == 0 ? "Muted" : "Ink"));
        if (c.Evidence.Count > 6) Line($"Et {c.Evidence.Count - 6} autres signes, détaillés dans le rapport.", Res("Muted"));
        foreach (var p in c.Passed.TakeLast(3)) Line(p, Res("Muted"));
        foreach (var p in c.Paths) Line(p, Res("Muted"));
        if (c.Next != "") Line(c.Next, Res("Accent"));
        if (c.Advice.Count > 0)
        {
            body.Children.Add(new TextBlock { Text = "À faire", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 0) });
            foreach (var a in c.Advice)
            {
                Line(a.Text, Res("Ink"));
                if (a.Fixes.Length == 0) continue;
                var row = new WrapPanel { Margin = new Thickness(0, 6, 0, 6) };
                foreach (var f in a.Fixes)
                {
                    var b = new Button { Content = f.Label, Margin = new Thickness(0, 0, 8, 4) };
                    b.Click += async (_, _) => await Apply(f);
                    row.Children.Add(b);
                }
                body.Children.Add(row);
            }
        }
        if (!c.Live && c.Verdict >= Verdict.Watch && c.Evidence.Any(e => e.Last != null && e.Effective > 0 && e.Weight >= 2))
        {
            var fixedIt = new Button { Content = c.Key == "software" ? "J'ai réglé ce problème" : "J'ai réparé ou remplacé ce composant", Margin = new Thickness(0, 12, 0, 0) };
            fixedIt.Click += (_, _) => Repair(c);
            body.Children.Add(fixedIt);
        }
        return new Border { Background = Res("Panel"), CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 12, 16, 14), Margin = new Thickness(0, 0, 0, 10), Child = body };
    }

    static Brush VerdictBrush(Verdict v) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(v switch
    {
        Verdict.Faulty => "#FF8A80", Verdict.Suspect => "#FFB74D", Verdict.Watch => "#E6D36A", Verdict.Clean => "#81C995", _ => "#A9B0BA",
    }));
    Brush Res(string key) => (Brush)FindResource(key);

    async Task Apply(Fix f)
    {
        if (f.Kind == FixKind.RunTest)
        {
            await RunTests(TestDef.Plan(_sys!, Depth.Deep).Where(t => t.Id == f.Target || f.Target == "gpu" && t.Key.StartsWith("gpu:", StringComparison.Ordinal)).ToList());
            return;
        }
        if (f.Confirm != null && MessageBox.Show(this, f.Confirm, f.Label, MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        var psi = f.Kind switch
        {
            FixKind.AdminConsole => new ProcessStartInfo("cmd.exe", $"/c title {f.Label} & {f.Target} & echo. & pause") { Verb = "runas" },
            FixKind.AdminProgram => new ProcessStartInfo(f.Target, f.Args) { Verb = "runas", WindowStyle = f.Target == "shutdown.exe" ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal },
            _ => new ProcessStartInfo(f.Target),
        };
        psi.UseShellExecute = true;
        try
        {
            using var p = Process.Start(psi);
            if (f.Kind != FixKind.AdminProgram || p == null) return;
            await p.WaitForExitAsync();
            if (p.ExitCode != 0) ShowBanner($"« {f.Label} » n'a pas abouti (code {p.ExitCode}). Réessayez une fois ; sinon, votre PC ne le permet peut-être pas.");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { } // autorisation refusée par l'utilisateur
        catch (System.ComponentModel.Win32Exception ex) { ShowBanner($"« {f.Label} » n'a pas pu démarrer : {ex.Message}"); }
    }

    async void Start_Click(object sender, RoutedEventArgs e) => await RunTests(Selected);

    /// Dernière réparation déclarée : les essais plus anciens ne bloquent plus. Une simple réinitialisation des alertes ne lève pas un risque pour les données.
    DateTime? SinceFor(string key) => _repairs.TryGetValue(key, out var r) ? r : null;

    /// Questions avant une campagne ou un rejeu. Pour une écriture, « Non » est la réponse par défaut ; fermer la question ou « Annuler » abandonne tout.
    Answer ShowAsk(Ask a)
    {
        bool start = a.Kind == AskKind.Start;
        return MessageBox.Show(this, a.Text + (a.Kind is AskKind.Write or AskKind.Backup ? "\n\nNon : les tests continuent sans écrire sur ce disque. Annuler : aucun test n'est lancé." : ""), a.Title,
            start ? MessageBoxButton.OKCancel : a.Kind == AskKind.Replay ? MessageBoxButton.YesNo : MessageBoxButton.YesNoCancel,
            a.Kind is AskKind.Start or AskKind.Backup ? MessageBoxImage.Warning : MessageBoxImage.Question, start ? MessageBoxResult.OK : MessageBoxResult.No) switch
        {
            MessageBoxResult.Yes or MessageBoxResult.OK => Answer.Yes,
            MessageBoxResult.No => Answer.No,
            _ => Answer.Cancel,
        };
    }

    async Task RunTests(List<TestDef> tests)
    {
        if (tests.Count == 0 || !_guard.Idle) return;
        // Cible, durée, octets maximum et espace laissé, rappelés et acceptés support par support, préparation du parcours carte mère comprise.
        if (WriteApproval.Decide(tests, _sys!.Disks, _results, SinceFor, _host, _ask) is not { } plan) return;

        _stop = new CancellationTokenSource();
        _badCores.Clear();
        Log.Items.Clear();
        foreach (var i in _cores.Keys) PaintCore(i, "");
        _guard.Campaign = true;
        _session = _session.ForCampaign(DateTime.UtcNow, _results, _sys!.Disks);
        SetRunning(true);
        var runner = new TestRunner(_sys!.Disks) { Since = SinceFor, Host = _host };
        runner.Message += (t, m) => Dispatcher.BeginInvoke(() => OnMessage(t, m));
        runner.Finished += r => Dispatcher.BeginInvoke(() => AddLog($"{r.Name} : {Report.StatusText(r.Status).ToLowerInvariant()}" + (r.Errors.Count > 0 ? $", {Diagnosis.Plural(r.Errors.Count, "erreur")}" : "")));
        string? halted = null;
        runner.Halted += why => { halted = why; Dispatcher.BeginInvoke(() => AddLog(why)); };
        var token = _stop.Token;
        var results = _results;
        _run = Task.Run(() => runner.RunAsync(plan, results, token));
        try { await _run; }
        finally { _run = null; _guard.Campaign = false; _stop.Dispose(); _stop = null; }
        if (_closeWhenDone) { Close(); return; }
        await Task.Run(() => _sys.RefreshHealth(_host.Health));
        await Diagnose();
        SetRunning(false);
        if (halted != null) ShowBanner(halted);
    }

    void SetRunning(bool on)
    {
        Native.SetThreadExecutionState(on ? 0x80000001 : 0x80000000); // pas de mise en veille pendant les tests
        RunView.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        DiagnosisView.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        StartButton.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        StopButton.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        StopButton.IsEnabled = on;
        StopButton.Content = "Arrêter";
        Options.IsEnabled = !on;
        HistoryTab.IsEnabled = !on;
        NowTab.IsSelected = true;
        Banner.Visibility = Visibility.Collapsed;
        _current = null;
        if (on) { RunTitle.Text = "Démarrage…"; RunStep.Text = ""; RunTime.Text = ""; RunProgress.Value = 0; Metrics.Text = ""; _clock.Start(); }
        else { _clock.Stop(); UpdateTotal(); }
    }

    void OnMessage(TestDef t, Msg m)
    {
        if (_current != t)
        {
            _current = t;
            _testStart = DateTime.Now;
            RunTitle.Text = t.Profile == null ? t.Title : $"{t.Title} ({t.Profile})";
            CorePanel.Visibility = t.Workers.Any(w => w.Kind == "cpu") ? Visibility.Visible : Visibility.Collapsed;
            AddLog($"{t.Title} : début du test");
        }
        switch (m.T)
        {
            case "progress":
                double elapsed = (DateTime.Now - _testStart).TotalSeconds;
                RunProgress.Value = Math.Min(1, elapsed / t.Seconds);
                int left = Math.Max(0, t.Seconds - (int)elapsed);
                RunTime.Text = $"Encore {left / 60}:{left % 60:D2} pour ce test";
                break;
            case "step": RunStep.Text = m.Text; break;
            case "core": PaintCore(m.Core, m.State); break;
            case "error": AddLog("ERREUR  " + m.Text); if (m.Component == "cpu" && m.Core >= 0) { _badCores.Add(m.Core); PaintCore(m.Core, "error"); } break;
            case "note" or "skip" or "replay": AddLog(m.Text); break;
        }
    }

    void PaintCore(int i, string state)
    {
        if (!_cores.TryGetValue(i, out var b)) return;
        if (_badCores.Contains(i)) state = "error";
        (string bg, string fg) = state switch { "run" => ("#FF9B85", "#2B0F08"), "ok" => ("#2E5A3D", "#DDF3E4"), "error" => ("#B3261E", "#FFFFFF"), _ => ("#33373E", "#A9B0BA") };
        b.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(bg));
        // Un signe accompagne la couleur.
        ((TextBlock)b.Child).Text = _sys!.Cores[i].Short + state switch { "run" => " …", "ok" => " ✓", "error" => " ✗", "none" => " –", _ => "" };
        ((TextBlock)b.Child).Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(fg));
        b.ToolTip = _sys!.Cores[i].Label + state switch { "run" => " : en test", "ok" => " : aucune erreur", "error" => " : erreurs", "none" => " : rien de vérifié", _ => "" };
    }

    void AddLog(string text)
    {
        if (Log.Items.Count > 500) Log.Items.RemoveAt(0);
        Log.Items.Add($"{DateTime.Now:HH:mm:ss}  {text}");
        Log.ScrollIntoView(Log.Items[^1]);
    }

    async Task UpdateMetrics()
    {
        string? target = _current is { } t ? TestRunner.Target(t) : null;
        bool gpuTest = _current?.Workers.Any(w => w.Kind == "gpu") == true;
        var gpu = gpuTest ? await Task.Run(() => GpuInfo.Read(target)) : null;
        var mem = Native.Memory();
        static string V(object? v, string unit) => v == null ? "indisponible" : $"{v}{unit}";
        Metrics.Text = $"Mémoire utilisée : {mem.Load} %" + (!gpuTest ? ""
            : gpu == null ? "     Carte graphique : mesures indisponibles (aucune source fiable pour cette carte)"
            : $"     {gpu.Name} : {V(gpu.TemperatureC, " °C")}, {V(gpu.Watts?.ToString("F0"), " W")}, {V(gpu.Mhz, " MHz")}, charge {V(gpu.LoadPct, " %")}");
    }

    void Stop_Click(object sender, RoutedEventArgs e)
    {
        StopButton.IsEnabled = false;
        StopButton.Content = "Arrêt en cours…";
        _stop?.Cancel();
    }

    void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_run == null) return;
        // On laisse les tests s'arrêter proprement (fichiers temporaires supprimés) avant de fermer.
        e.Cancel = true;
        _closeWhenDone = true;
        Stop_Click(this, new RoutedEventArgs());
    }

    void Clear_Click(object sender, RoutedEventArgs e)
    {
        // Destructif et distinct de « Réinitialiser » : la limite de réinitialisation reste, aucune alerte archivée ne revient en silence.
        if (!_guard.Idle) { ShowBanner($"« Tout effacer » attendra : {_guard.Why.ToLowerInvariant()}."); return; }
        var details = new List<string>
        {
            $"{Diagnosis.Plural(_results.Count, "résultat de test sera supprimé", "résultats de test seront supprimés")} définitivement, y compris les preuves détaillées.",
            _repairs.Count == 0 ? "Aucune réparation déclarée." : $"{Diagnosis.Plural(_repairs.Count, "réparation déclarée sera oubliée", "réparations déclarées seront oubliées")} : les incidents de Windows qu'elles masquaient compteront de nouveau, sauf s'ils précèdent la réinitialisation.",
            "L'historique de Windows n'est pas effacé et reste pris en compte.",
            _period.Latest != null ? "La réinitialisation en cours reste en place : les alertes antérieures restent archivées." : "Aucune réinitialisation n'est en place.",
        };
        if (!ConfirmWindow.Ask(this, "Tout effacer", "Effacer définitivement tous les tests et les réparations déclarées ?", details, "Tout effacer",
            "Pour repartir de zéro sans rien supprimer, utilisez plutôt « Réinitialiser toutes les alertes matérielles »."))
            return;
        _results.Clear();
        _repairs.Clear();
        Banner.Visibility = Visibility.Collapsed;
        string? a = Store.SaveResults(_results), b = Store.SaveRepairs(_repairs), c = Store.ClearTraces();
        Saved(a ?? b ?? c);
        _ = Diagnose();
    }

    void Report_Click(object sender, RoutedEventArgs e) { if (_now != null) SaveReport(_now, _session.Of(_results), "Rapport"); }
    void FullReport_Click(object sender, RoutedEventArgs e) { if (_diag != null) SaveReport(_diag, _results, "Rapport complet"); }

    void SaveReport(Diagnosis diagnosis, List<TestResult> results, string name)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog { FileName = $"{name} Saumon {DateTime.Now:yyyy-MM-dd HH-mm}.html", Filter = "Page web|*.html" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllText(dlg.FileName, Report.Html(_sys!, diagnosis, results));
            Process.Start(new ProcessStartInfo(dlg.FileName) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { ShowBanner($"Le rapport n'a pas pu être enregistré ou ouvert : {ex.Message}"); }
    }

    void Admin_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--restart") { UseShellExecute = true, Verb = "runas" });
            Close();
        }
        catch (System.ComponentModel.Win32Exception) { } // demande refusée par l'utilisateur
    }

    /// À la suite de ce qui est déjà affiché : un second message ne cache pas le premier.
    void AddBanner(string text) => ShowBanner(Banner.Visibility == Visibility.Visible ? BannerText.Text + "\n\n" + text : text);
    void ShowBanner(string text) { BannerText.Text = text; Banner.Visibility = Visibility.Visible; }
}
