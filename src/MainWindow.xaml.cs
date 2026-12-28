// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Saumon.Core;
using Saumon.Core.Updates;
using Saumon.Workers;
using Period = Saumon.Core.Period;

namespace Saumon;

/// Ouverture, disposition et messages. Préparation, test en cours, résultats et preuves : un fichier chacun.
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

    readonly RunnerHost _host;
    readonly Func<Ask, Answer> _ask;
    readonly Func<Confirm, bool> _confirm;

    /// host, ask et confirm : remplacés par la recette, qui conduit la vraie fenêtre sans matériel, sans moteur et sans boîte de dialogue.
    /// updates : null hors de la fenêtre ordinaire, donc ni réseau ni mise à jour ; after : mise à jour que cette fenêtre doit confirmer.
    public MainWindow(RunnerHost? host = null, Func<Ask, Answer>? ask = null, Func<Confirm, bool>? confirm = null, UpdateService? updates = null, string? after = null)
    {
        (_updates, _after) = (updates, after);
        _host = host ?? RunnerHost.Real;
        _ask = ask ?? ShowAsk;
        _confirm = confirm ?? (c => ConfirmWindow.Ask(this, c));
        AskExport = a => ExportWindow.Ask(this, a);
        Theme.Apply(Application.Current.Resources, SystemParameters.HighContrast);
        InitializeComponent();
        Fit(SystemParameters.WorkArea.Size);
        Logo.Source = System.Windows.Media.Imaging.BitmapDecoder.Create(new Uri("pack://application:,,,/saumon.ico"),
            System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames.MaxBy(f => f.PixelWidth);
        SetUpUpdates();
        ProfileLabels();
        SystemParameters.StaticPropertyChanged += Contrast;
        Closed += (_, _) => SystemParameters.StaticPropertyChanged -= Contrast;
        SizeChanged += (_, _) => Arrange();
        PreviewKeyDown += (_, e) => { if (e.Key != Key.Escape) return; if (_prep != null) { e.Handled = true; ClosePrep(); } else if (UpdateView.IsVisible) { e.Handled = true; CloseUpdateView(); } };
        Log.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(Log_Scrolled));
        Loaded += async (_, _) => await LoadAsync();
        Closing += OnClosing;
        _clock.Tick += async (_, _) => { UpdateClock(); await UpdateMetrics(); };
    }

    void Contrast(object? sender, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName == nameof(SystemParameters.HighContrast)) Theme.Apply(Application.Current.Resources, SystemParameters.HighContrast); }

    // ---- Disposition : unités WPF (1/96 de pouce), donc déjà corrigées de la mise à l'échelle de Windows.

    /// La fenêtre tient dans la zone de travail, barre des tâches exclue.
    internal void Fit(Size area)
    {
        MinWidth = Math.Min(MinWidth, area.Width);
        MinHeight = Math.Min(MinHeight, area.Height);
        Width = Math.Min(Width, area.Width);
        Height = Math.Min(Height, area.Height);
    }

    internal bool Compact { get; private set; }

    /// 360, puis jusqu'à 420 une fois la largeur de lecture des résultats servie (820, marges et barre de défilement comprises : 880).
    static double SideWidth(double client) => Math.Clamp(client - 880, 360, 420);
    bool _wasPreparing;

    /// Trop peu de largeur ou de hauteur pour deux colonnes : la préparation devient un onglet, l'action reste visible sous la fenêtre.
    void Arrange()
    {
        NoticeScroll.MaxHeight = Math.Max(70, ActualHeight * 0.28);
        WriteScroll.MaxHeight = Math.Max(54, ActualHeight * 0.16);
        bool compact = ActualWidth < 900 || ActualHeight < 600;
        // Avant le retour anticipé : la colonne suit aussi une largeur qui change sans changer de disposition.
        SideColumn.Width = new GridLength(compact ? 0 : SideWidth(((FrameworkElement)Content).ActualWidth));
        if (compact == Compact) return;
        Compact = compact;
        var focus = (Keyboard.FocusedElement ?? FocusManager.GetFocusedElement(this)) as FrameworkElement;
        bool preparing = focus != null && PrepareScroll.IsAncestorOf(focus) || _wasPreparing && NowTab.IsSelected;
        double at = PrepareScroll.VerticalOffset;
        if (compact)
        {
            SideBody.Child = null; SideFoot.Child = null;
            PrepareTab.Content = PrepareScroll;
            PrepareScroll.Margin = new Thickness(0, 14, 0, 0);
            CompactFoot.Child = ActionBar;
            DockPanel.SetDock(ActionButtons, Dock.Right);
            Recap.Margin = new Thickness(0, 0, 12, 0);
            ActionButtons.MinWidth = 132;
        }
        else
        {
            _wasPreparing = PrepareTab.IsSelected;
            if (_wasPreparing) NowTab.IsSelected = true;
            PrepareTab.Content = null; CompactFoot.Child = null;
            PrepareScroll.Margin = default;
            SideBody.Child = PrepareScroll; SideFoot.Child = ActionBar;
            DockPanel.SetDock(ActionButtons, Dock.Bottom);
            Recap.Margin = new Thickness(0, 0, 0, 10);
            ActionButtons.MinWidth = 0;
        }
        Side.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        PrepareTab.Visibility = CompactFoot.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        Main.Margin = compact ? new Thickness(16, 8, 8, 8) : new Thickness(24, 16, 16, 16);
        if (_run == null) RunDetails.IsExpanded = !compact;
        // Les réglages en cours restent sous les yeux : leur onglet s'ouvre si le clavier y était ou si on l'avait quitté en agrandissant.
        if (compact && preparing && PrepareTab.IsEnabled && _prep == null && !UpdateView.IsVisible) PrepareTab.IsSelected = true;
        UpdateTotal();
        focus?.Focus();
        Dispatcher.BeginInvoke(() => { PrepareScroll.ScrollToVerticalOffset(at); if (focus is { IsVisible: true, IsKeyboardFocused: false }) focus.Focus(); }, DispatcherPriority.Loaded);
    }

    // ---- Messages

    /// Bouton d'un message : consulter ou enregistrer, jamais modifier l'historique. Il reste utilisable pendant un test.
    internal sealed record NoticeAction(string Label, string Id, Action Do);

    /// Again : ce que « Réessayer » relance ; null, pas de bouton.
    sealed record Notice(string Topic, bool Alert, string Text, Action? Again = null, IReadOnlyList<NoticeAction>? Actions = null);
    readonly List<Notice> _notices = [];

    /// Un message par sujet : le suivant du même sujet le remplace, jamais celui d'un autre. Les alertes restent en tête et ne prennent pas le focus.
    void Say(string text, string topic = "action", bool alert = false, Action? again = null, IReadOnlyList<NoticeAction>? actions = null)
    {
        _notices.RemoveAll(n => n.Topic == topic);
        var fresh = new Notice(topic, alert, text, again, actions);
        _notices.Add(fresh);
        ShowNotices(fresh);
    }

    void Hush(params string[] topics) { if (_notices.RemoveAll(n => topics.Contains(n.Topic)) > 0) ShowNotices(null); }

    void ShowNotices(Notice? fresh)
    {
        Notices.Children.Clear();
        foreach (var n in _notices.OrderByDescending(n => n.Alert))
        {
            var close = Ui.Button("Fermer", $"Fermer ce message : {(n.Alert ? "alerte" : "information")}", "NoticeClose-" + n.Topic, () => Hush(n.Topic));
            close.Margin = new Thickness(12, 0, 0, 0);
            close.VerticalAlignment = VerticalAlignment.Top;
            var text = Ui.Text((n.Alert ? "▲ Alerte. " : "● Information. ") + n.Text, 0, "AlertInk");
            text.VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetAutomationId(text, "Notice-" + n.Topic);
            AutomationProperties.SetLiveSetting(text, n.Alert ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite);
            var dock = new DockPanel();
            DockPanel.SetDock(close, Dock.Right);
            dock.Children.Add(close);
            if (n.Again is { } again)
            {
                var retry = Ui.Button("Réessayer", $"Réessayer : {n.Text}", "NoticeRetry-" + n.Topic, () => { if (_guard.Idle) again(); else Say($"Cette action attendra : {_guard.Why.ToLowerInvariant()}."); });
                retry.Margin = new Thickness(12, 0, 0, 0);
                retry.VerticalAlignment = VerticalAlignment.Top;
                DockPanel.SetDock(retry, Dock.Right);
                dock.Children.Add(retry);
            }
            if (n.Actions is { Count: > 0 } actions)
            {
                var row = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
                foreach (var a in actions) row.Children.Add(Ui.Button(a.Label, a.Label, a.Id, a.Do));
                var body = new StackPanel();
                body.Children.Add(text);
                body.Children.Add(row);
                dock.Children.Add(body);
            }
            else dock.Children.Add(text);
            var box = new Border { Child = dock, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Padding = new Thickness(14, 8, 8, 8), Margin = new Thickness(0, 0, 0, 6) };
            box.SetResourceReference(Border.BackgroundProperty, n.Alert ? "AlertBg" : "Panel");
            box.SetResourceReference(Border.BorderBrushProperty, n.Alert ? "Suspect" : "Line");
            if (!n.Alert) text.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
            Notices.Children.Add(box);
            if (n == fresh) Announce(text);
        }
        NoticeScroll.Visibility = _notices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (fresh?.Alert == true) NoticeScroll.ScrollToTop();
    }

    /// Prévient un lecteur d'écran qu'une zone a changé, sans déplacer le focus.
    static void Announce(UIElement e) => (UIElementAutomationPeer.FromElement(e) ?? UIElementAutomationPeer.CreatePeerForElement(e))?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);

    // ---- Ouverture

    async Task LoadAsync()
    {
        var opened = DateTime.UtcNow;
        TestResult? interrupted = null;
        SubHeadline.Text = "Étape 1 sur 3 : recherche d'un test interrompu et des anciens résultats…";
        _results = Store.LoadResults();
        _repairs = Store.LoadRepairs();
        _notes = Store.LoadNotes();
        _period = Store.LoadPeriod();
        WarnUnread();
        using (var seat = CampaignPlace.Enter()) interrupted = seat == null ? Elsewhere() : Recover();
        SubHeadline.Text = "Étape 2 sur 3 : lecture des composants, des disques et des cartes graphiques…";
        var inventory = _host.CardsAsync(); // processus séparé, borné : un pilote bloqué ne fige pas l'interface
        // Nettoyage par le seul registre des sessions : aucun lecteur n'est parcouru, rien de douteux n'est supprimé.
        DiskSession.CleanReport? clean = null;
        _sys = await Task.Run(() => { clean = _host.CleanLeftovers(); return _host.ReadSystem(); });
        if (clean?.Kept.Where(k => !k.Contains("session encore en cours")).ToList() is { Count: > 0 } kept)
            Say($"Fichier(s) d'essai disque laissé(s) en place par prudence : {string.Join(" ; ", kept.Take(3))}. Ils ne sont supprimés que si leur appartenance à une session terminée est prouvée.", "fichiers");
        (_sys.GpuCards, _sys.GpuNote) = await inventory;
        if (_gpuCard != null && _sys.GpuCards.All(c => c.Id != _gpuCard)) _gpuCard = null;
        Store.MigrateDiskKeys(_results, _sys.Disks);
        Store.MigrateWindowsErrors(_results);
        Machine.Text = string.Join("\n", new[] { _sys.Cpu, _sys.Ram, string.Join(", ", _sys.Gpus), _sys.Board }.Where(t => t != ""));
        AdminButton.Visibility = !_sys.IsAdmin && _sys.Disks.Any(d => d.Nvme == null) ? Visibility.Visible : Visibility.Collapsed;
        BuildCores();
        _session = Session.Open(opened, _sys.Disks, interrupted);
        BuildPlan();
        SubHeadline.Text = $"Étape 3 sur 3 : lecture du journal de Windows sur {HistoryDays} jours…";
        await Diagnose();
        _guard.Loading = false;
        if (_period.Warning != "") Say(_period.Warning, "periode", true);
        UpdateTotal();
        await OpenUpdatesAsync();
    }

    /// Test interrompu retrouvé et rangé dans l'historique, avec tout ce qui manque. À appeler avec la place : jamais pendant un test. Ne lance rien.
    TestResult? Recover()
    {
        Store.Join(_results);
        var recovery = Store.RecoverInterrupted(_results);
        _missing = Store.ResultsNote;
        bool cut = recovery.Added != null && RecoveredText.Cut(recovery.Added);
        if (recovery.Added is { } found) Say(Recovered(found) + (recovery.Problem == null ? " Le résultat est gardé dans l'historique." : ""), "reprise", cut || found.Errors.Count > 0, actions: [new("Enregistrer le rapport (page web et JSON)", "RecoveryReport", () => _ = SaveReport(!cut, true))]);
        if (recovery.Warning != "") Say(recovery.Warning, "trace-abimee", true);
        if (recovery.Problem is { } lost)
            Say($"La trace du dernier essai n'a pas encore pu être enregistrée dans l'historique ({lost.TrimEnd('.')}). Elle est conservée à part. Libérez de l'espace ou rendez l'accès au dossier de l'application, puis cliquez sur « Réessayer » : aucun test n'est lancé. Tant que l'enregistrement échoue, aucun test ne démarre, pour ne pas l'écraser.", "trace", true, RetryRecovery);
        else Hush("trace");
        return cut ? recovery.Added : null;
    }

    /// Un test tourne ailleurs : ce n'est pas une coupure, et sa trace n'est pas touchée.
    TestResult? Elsewhere()
    {
        Say("Un test tourne en ce moment avec le même historique, dans une autre session de Windows ou en ligne de commande. Il n'est ni arrêté, ni pris pour un test interrompu. Son résultat pourra être affiché ici une fois le test fini.", "place", false, RetryRecovery);
        return null;
    }

    async void RetryRecovery()
    {
        TestResult? interrupted;
        using (var seat = Seat(RetryRecovery))
        {
            if (seat == null) return;
            interrupted = Recover();
        }
        // Le test retrouvé fait partie de ce qui se passe maintenant, comme à l'ouverture.
        if (interrupted != null && Session.Open(DateTime.UtcNow, _sys!.Disks, interrupted) is var back && back.StartUtc < _session.StartUtc) _session = _session with { StartUtc = back.StartUtc };
        WarnUnread();
        await Diagnose();
    }

    /// Place prise le temps de changer l'historique, et essais ajoutés ailleurs entre-temps. Null : un test tourne ailleurs, et c'est dit.
    IDisposable? Seat(Action again)
    {
        if (CampaignPlace.Enter() is { } seat) { Hush("place"); Store.Join(_results); return seat; }
        Say($"Rien n'a changé : {CampaignPlace.Taken}. Attendez la fin de ses tests, puis réessayez.", "place", true, again);
        return null;
    }

    /// Fichiers illisibles, lus en partie ou refusés par Windows : dit une fois chacun. Un refus d'accès peut n'être que passager : il se réessaie d'un clic.
    void WarnUnread()
    {
        _missing = Store.ResultsNote;
        foreach (var (topic, state, text) in new[] { ("historique", Store.ResultsState, Store.ResultsWarning), ("reparations", Store.RepairsState, Store.RepairsWarning), ("carnet", Store.NotesState, Store.NotesWarning) })
            if (text == "") Hush(topic); else Say(text, topic, true, state == FileState.Denied ? Reread : null);
    }

    /// Tests du diagnostic affiché : un export part d'eux, pas d'une liste qu'un test en cours a pu allonger depuis.
    List<TestResult> _shown = [];

    /// Ce qui manque à l'historique affiché, rappelé dans les rapports de cette session.
    string _missing = "";

    async void Reread()
    {
        Store.SettleResults(_results);
        Store.MigrateWindowsErrors(_results);
        Store.SettleRepairs(_repairs);
        Store.SettleNotes(Notes);
        WarnUnread();
        await Diagnose();
    }

    /// Ce que l'ouverture a retrouvé, la dernière étape connue, ce qui reste inconnu et ce qui est possible. Aucun composant n'est jamais désigné.
    static string Recovered(TestResult r) => (r.Status switch
    {
        TestStatus.AppCrash or TestStatus.PcCrash => $"{RecoveredText.Fact(r, $" lancé le {r.Start:dd/MM à HH:mm}")}. {string.Join(" ", RecoveredText.Lines(r))} Cette coupure ne désigne aucun composant. Rien n'est relancé. "
            + (r.Status == TestStatus.PcCrash ? "Vérifiez d'abord vos derniers fichiers, puis refaites ce test seul pour voir si l'arrêt se reproduit." : "Vous pouvez refaire ce test quand vous le souhaitez."),
        _ when r.Cut != null => $"{string.Join(" ", RecoveredText.Lines(r))} Test « {r.Name} », lancé le {r.Start:dd/MM à HH:mm}. Rien n'est relancé.",
        _ => $"L'application s'est fermée juste après le test « {r.Name} » lancé le {r.Start:dd/MM à HH:mm}. Son résultat a été retrouvé : {Report.StatusInline(r)}.",
    }) + (r.Status is TestStatus.AppCrash or TestStatus.PcCrash ? string.Concat(r.Notes.Select(n => " " + n)) : "");

    /// Modification demandée par un bouton. L'état voulu est d'abord écrit ; la fenêtre, les exports et les protections ne le prennent qu'ensuite (vrai).
    /// Refusé : le dernier état enregistré reste partout, c'est dit, et « Réessayer » refait cette action, elle seule. Une autre sauvegarde ne la valide jamais après coup.
    bool Kept(string? why, string about, string what, Action again)
    {
        if (why == null) { Hush("enregistrement-" + about); return true; }
        Say($"{what} n'a pas pu être enregistrée ({why.TrimEnd('.')}). Rien n'a changé : l'application garde le dernier état enregistré.", "enregistrement-" + about, true, again);
        return false;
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
        _shown = results;
        ShowPast(results);
        ShowNow(session.Of(results));
        ShowGuides();
        HistoryTab.IsEnabled = GuidesTab.IsEnabled = !_guard.Campaign;
        UpdateTotal();
    }

    void Admin_Click(object sender, RoutedEventArgs e)
    {
        if (!_confirm(new("Lire la santé des disques", "Rouvrir l'application avec les droits d'administrateur ?",
            ["But : lire la santé que certains disques ne donnent qu'à un administrateur.", "Effet : cette fenêtre se ferme et une autre s'ouvre ; l'historique est conservé.", "Rien n'est modifié sur le PC, et ces droits s'arrêtent avec l'application."], "Rouvrir"))) return;
        try
        {
            _host.Open(new ProcessStartInfo(Environment.ProcessPath!, "--restart") { UseShellExecute = true, Verb = "runas" });
            Close();
        }
        catch (System.ComponentModel.Win32Exception) { Say("Autorisation refusée : l'application reste ouverte sans ces droits. Tous les tests restent possibles ; seule la santé de certains disques reste inconnue."); }
    }
}
