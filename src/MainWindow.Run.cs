// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Saumon.Core;
using Saumon.Workers;

namespace Saumon;

/// Lancement, suivi et arrêt d'une campagne. L'affichage suit les événements du moteur ; une durée écoulée n'est jamais présentée comme un résultat.
public partial class MainWindow
{
    readonly Dictionary<int, Border> _cores = [];
    readonly HashSet<int> _badCores = [];
    CancellationTokenSource? _stop;
    Task? _run;
    bool _closeWhenDone, _stopping;
    IReadOnlyList<TestDef> _campaign = [];
    /// Du départ jusqu'à l'affichage du résultat : le récapitulatif décrit cette campagne, pas la sélection.
    CampaignPlan? _launched;
    int _index;
    TestDef? _current;
    /// Préparation avant les phases d'un test : hors de sa durée annoncée.
    bool _preparing;
    /// Horloges insensibles à un changement d'heure de Windows.
    readonly Stopwatch _testClock = new(), _signClock = new(), _stopClock = new();
    readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    /// Ce qui a été fait de la dernière campagne, par rapport à ce qui était prévu ; vide avant la première.
    string _lastRun = "";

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
        // Les questions qui suivent dépendent des essais passés : un historique que Windows refusait de lire est relu d'abord.
        if (Store.ResultsState == FileState.Denied || Store.RepairsState == FileState.Denied)
        {
            Reread();
            if (Store.ResultsState == FileState.Denied) { Say("Aucun test lancé : Windows refuse toujours la lecture de l'historique des tests, les résultats ne pourraient pas y être ajoutés. Fermez le programme qui l'utilise, puis réessayez."); return; }
        }
        // Cible, durée, octets maximum et espace laissé, rappelés et acceptés support par support, préparation du parcours carte mère comprise.
        var last = Answer.Yes;
        if (WriteApproval.Decide(tests, _sys!.Disks, _results, SinceFor, _host, a => last = _ask(a)) is not { } plan)
        {
            Say(last == Answer.No ? "Aucun test lancé : sans votre accord pour écrire le fichier de test, il ne restait rien à faire. Rien n'a été écrit. Vous pouvez consulter l'état du disque, qui n'écrit rien."
                : "Aucun test lancé : vous avez annulé. Rien n'a été écrit.");
            return;
        }
        ClosePrep(back: false);
        CloseUpdateView();

        // La place est prise avant toute charge : la mise à jour en cours s'interrompt et rend ses fichiers.
        _guard.Campaign = _testing = true;
        using var place = await TakePlaceAsync();
        if (place == null) { _guard.Campaign = _testing = false; UpdateTotal(); ShowUpdates(); return; }
        // Même historique, autre programme : jamais deux campagnes à la fois.
        using var seat = Seat(() => _ = RunTests(tests));
        if (seat == null) { _guard.Campaign = _testing = false; UpdateTotal(); ShowUpdates(); return; }
        _stop = new CancellationTokenSource();
        _badCores.Clear();
        Log.Items.Clear();
        Follow(true);
        foreach (var i in _cores.Keys) PaintCore(i, "");
        _session = _session.ForCampaign(DateTime.UtcNow, _results, _sys!.Disks);
        _launched = plan;
        _campaign = plan.Tests;
        int before = _results.Count;
        var dropped = PlanText.Dropped(tests, plan);
        RunScope.Text = string.Join("\n", dropped);
        RunScope.Visibility = dropped.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SetRunning(true);
        foreach (var d in dropped) AddLog(d);
        var runner = new TestRunner(_sys!.Disks) { Since = SinceFor, Host = _host, Machine = _sys, PlaceHeld = true };
        runner.Unsaved += why => Dispatcher.BeginInvoke(() =>
        {
            if (why == "") { Hush("trace-test"); AddLog("La trace du test est de nouveau enregistrée"); return; }
            Say($"Ce test n'est plus enregistré au fur et à mesure ({why.TrimEnd('.')}). S'il était coupé maintenant, ce qu'il a relevé depuis serait perdu. Libérez de l'espace sur le disque ou arrêtez le test. Si un écart ne peut pas être enregistré, le test s'arrêtera de lui-même.", "trace-test", true);
            AddLog($"La trace du test ne peut plus être enregistrée ({why})");
        });
        runner.Started += (t, i) => Dispatcher.BeginInvoke(() => Begin(t, i));
        runner.Message += (t, m) => Dispatcher.BeginInvoke(() => OnMessage(t, m));
        runner.Finished += r => Dispatcher.BeginInvoke(() => AddLog($"{r.Name} : {Report.StatusInline(r)}" + (r.Errors.Count > 0 ? $", {Diagnosis.Plural(r.Errors.Count, "erreur")}" : "")));
        string? halted = null;
        runner.Halted += why => { halted = why; Dispatcher.BeginInvoke(() => AddLog(why)); };
        var token = _stop.Token;
        var results = _results;
        _run = Task.Run(() => runner.RunAsync(plan, results, token));
        try { await _run; }
        finally { _run = null; _guard.Campaign = false; _stop.Dispose(); _stop = null; place.Dispose(); seat.Dispose(); Hush("trace-test"); }
        if (_closeWhenDone) { Close(); return; }
        RunTime.Text = "Tests finis : lecture de l'état des composants et du journal de Windows, puis affichage du résultat.";
        int done = _results.Skip(before).Count(r => r.Status is TestStatus.Ok or TestStatus.Errors or TestStatus.Inventory), chosen = tests.Count;
        _lastRun = $"Dernier lancement : {done} sur {chosen} {(chosen > 1 ? "tests choisis menés" : "test choisi mené")} au bout" + (_stopping ? ", arrêté à votre demande" : halted != null ? ", arrêté avant la fin" : "") + "." + string.Concat(dropped.Select(d => " " + d));
        await Task.Run(() => _sys.RefreshHealth(_host.Health));
        await Diagnose();
        _testing = false;
        SetRunning(false);
        ShowUpdates();
        if (halted != null) Say(halted, "campagne", true);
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
        Options.IsEnabled = PrepareTab.IsEnabled = !on;
        HistoryTab.IsEnabled = GuidesTab.IsEnabled = !on;
        NowTab.IsSelected = true;
        _current = null;
        _stopping = false;
        if (on)
        {
            Hush("action", "campagne", "reprise", "trace"); // la trace en attente est revérifiée par le moteur, qui prévient de nouveau si besoin
            RunTitle.Text = "Démarrage…"; RunStep.Text = ""; RunTime.Text = ""; RunNext.Text = ""; Metrics.Text = "";
            RunProgress.Visibility = Visibility.Hidden;
            RunDetails.IsExpanded = !Compact;
            ShowRecap();
            _signClock.Restart();
            _clock.Start();
            StopButton.Focus();
        }
        else { _clock.Stop(); _launched = null; RefreshPlan(); DiagnosisView.ScrollToTop(); Headline.Focus(); }
    }

    void Begin(TestDef t, int index)
    {
        _current = t;
        _index = index;
        _preparing = WriteApproval.IsActiveBoard(t) && t.BoardDisk != null;
        _testClock.Restart();
        _signClock.Restart();
        RunTitle.Text = t.Title;
        RunStep.Text = PlanText.Passive(t) ? "Étape : lecture, sans charge" : "Étape : démarrage du processus de test";
        RunNext.Text = index + 1 < _campaign.Count ? $"Ensuite : {_campaign[index + 1].Title}" : "Dernier test de la campagne";
        CoreGrid.Visibility = t.Workers.Any(w => w.Kind == "cpu") ? Visibility.Visible : Visibility.Collapsed;
        AddLog($"{t.Title} : début du test");
        UpdateClock();
    }

    /// Une fois par seconde : ce qui est connu, et rien de plus. Pas d'estimation pendant une préparation ou une finalisation.
    void UpdateClock()
    {
        if (_run == null) return;
        static string Since(Stopwatch s) => $"{(int)s.Elapsed.TotalMinutes}:{s.Elapsed.Seconds:00}";
        string rank = $"Test {_index + 1} sur {_campaign.Count}";
        double left = _current == null ? 0 : _timing.Run(_current) - _testClock.Elapsed.TotalSeconds;
        bool timed = _current != null && !_stopping && !_preparing && left > 0;
        RunProgress.Visibility = timed ? Visibility.Visible : Visibility.Hidden;
        if (timed) RunProgress.Value = 1 - left / _timing.Run(_current!);
        double after = _timing.Total(_campaign.Skip(_index + 1));
        RunTime.Text = _stopping ? $"Arrêt demandé il y a {Since(_stopClock)}. L'application attend la fin propre des processus de test et la suppression de ses fichiers temporaires." + (_closeWhenDone ? " La fenêtre se fermera ensuite." : "")
            : _current == null ? "Préparation de la campagne…"
            : _preparing ? $"{rank} · préparation du fichier temporaire depuis {Since(_testClock)} ({PlanText.Length(BoardCampaign.PrepareMax)} au plus), avant le début du test"
            : left > 0 ? PlanText.Tie($"{rank} · environ {Remaining(left)} pour ce test" + (after > 0 ? $"\nSession entière : environ {Remaining(left + after)}" : ""))
            : $"{rank} · durée prévue atteinte. Fin du test et enregistrement en cours ; le résultat n'est pas encore connu.";
        if (!_stopping && _current != null && !PlanText.Passive(_current) && _signClock.Elapsed.TotalSeconds > 30) RunTime.Text += $"\nAucune nouvelle du processus de test depuis {Since(_signClock)}. L'application l'arrêtera s'il est figé ; vous pouvez aussi arrêter.";
    }

    static string Remaining(double s) => s >= 90 ? $"{Timing.About(s)} restantes" : $"{Math.Max(5, Math.Ceiling(s / 5) * 5):0} s restantes";

    void OnMessage(TestDef t, Msg m)
    {
        _signClock.Restart();
        switch (m.T)
        {
            // Phase du parcours carte mère : la durée annoncée commence après la préparation du fichier.
            case "phase":
                bool preparing = m.Text == BoardCampaign.Preparation;
                if (_preparing && !preparing) _testClock.Restart();
                _preparing = preparing;
                RunStep.Text = "Étape : " + m.Text;
                AddLog(m.Text);
                UpdateClock();
                break;
            case "step": if (!WriteApproval.IsActiveBoard(t)) RunStep.Text = "Étape : " + m.Text; break;
            case "core": PaintCore(m.Core, m.State); break;
            case "error": AddLog("ERREUR  " + m.Text); if (m.Component == "cpu" && m.Core >= 0) { _badCores.Add(m.Core); PaintCore(m.Core, "error"); } break;
            case "note" or "skip" or "replay": AddLog(m.Text); break;
        }
    }

    void BuildCores()
    {
        foreach (var c in _sys!.Cores)
        {
            var cell = new Border
            {
                MinWidth = 52, Height = 32, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(6, 0, 6, 0), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1),
                Child = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 },
            };
            cell.SetResourceReference(Border.BorderBrushProperty, "Line");
            _cores[c.Index] = cell;
            CoreGrid.Children.Add(cell);
            PaintCore(c.Index, "");
        }
    }

    void PaintCore(int i, string state)
    {
        if (!_cores.TryGetValue(i, out var b)) return;
        if (_badCores.Contains(i)) state = "error";
        (string bg, string fg) = state switch { "run" => ("Accent", "OnAccent"), "ok" => ("CoreOk", "CoreOkInk"), "error" => ("CoreError", "CoreErrorInk"), _ => ("CoreIdle", "Muted") };
        b.SetResourceReference(Border.BackgroundProperty, bg);
        // Un signe accompagne la couleur.
        var text = (TextBlock)b.Child;
        text.Text = _sys!.Cores[i].Short + state switch { "run" => " …", "ok" => " ✓", "error" => " ✗", "none" => " –", _ => "" };
        text.SetResourceReference(TextBlock.ForegroundProperty, fg);
        string full = _sys!.Cores[i].Label + state switch { "run" => " : en test", "ok" => " : aucune erreur", "error" => " : erreurs", "none" => " : rien de vérifié", _ => " : en attente" };
        b.ToolTip = full;
        System.Windows.Automation.AutomationProperties.SetName(text, full);
    }

    // ---- Journal : suit la dernière ligne, sauf si l'utilisateur est remonté lire.

    bool _follow = true;
    int _unread;

    void Follow(bool on)
    {
        _follow = on;
        if (on) _unread = 0;
        LiveButton.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        LiveButton.Content = _unread == 0 ? "Revenir au direct" : $"Revenir au direct · {Diagnosis.Plural(_unread, "nouvelle ligne", "nouvelles lignes")}";
        if (on && Log.Items.Count > 0) Log.ScrollIntoView(Log.Items[^1]);
    }

    void Live_Click(object sender, RoutedEventArgs e) => Follow(true);

    void Log_Scrolled(object sender, ScrollChangedEventArgs e)
    {
        // Seul un défilement voulu change le suivi : une ligne ajoutée ou une fenêtre redimensionnée n'en est pas un.
        if (e.VerticalChange == 0 || e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0) return;
        bool bottom = e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - 1;
        if (bottom != _follow) Follow(bottom);
    }

    void AddLog(string text)
    {
        // Les plus anciennes lignes ne disparaissent pas sous les yeux de qui les relit.
        if (Log.Items.Count > (_follow ? 500 : 5000)) Log.Items.RemoveAt(0);
        Log.Items.Add($"{DateTime.Now:HH:mm:ss}  {text}");
        if (_follow) Log.ScrollIntoView(Log.Items[^1]);
        else { _unread++; Follow(false); }
    }

    bool _measuring;
    int _ticks;

    async Task UpdateMetrics()
    {
        if (_measuring || _ticks++ % 2 != 0) return;
        _measuring = true;
        try
        {
            string? target = _current is { } t ? TestRunner.Target(t) : null;
            bool gpuTest = _current?.Workers.Any(w => w.Kind == "gpu") == true;
            var gpu = gpuTest ? await Task.Run(() => GpuInfo.Read(target)) : null;
            var mem = Native.Memory();
            static string V(object? v, string unit) => v == null ? "indisponible" : $"{v}{unit}";
            Metrics.Text = $"Mémoire utilisée : {mem.Load} %" + (!gpuTest ? ""
                : gpu == null ? "\nCarte graphique : mesures indisponibles (aucune source fiable pour cette carte)"
                : $"\n{gpu.Name} : {V(gpu.TemperatureC, " °C")}, {V(gpu.Watts?.ToString("F0"), " W")}, {V(gpu.Mhz, " MHz")}, charge {V(gpu.LoadPct, " %")}");
        }
        finally { _measuring = false; }
    }

    /// Une seule demande d'arrêt part, même si l'utilisateur insiste ou ferme la fenêtre.
    void Stop_Click(object sender, RoutedEventArgs e)
    {
        if (_stopping || _stop == null) return;
        _stopping = true;
        _stopClock.Restart();
        StopButton.IsEnabled = false;
        StopButton.Content = "Arrêt en cours…";
        AddLog("Arrêt demandé");
        _stop.Cancel();
        UpdateClock();
        Announce(RunTitle);
    }

    void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_run == null && _updates is { Working: true } u && !_closing)
        {
            // Fermer n'est jamais un accord : la recherche ou le téléchargement s'arrête et supprime ses fichiers partiels.
            e.Cancel = _closing = true;
            Dispatcher.BeginInvoke(async () => { await u.YieldAsync(); Close(); });
            return;
        }
        if (_run == null) return;
        // On laisse les tests s'arrêter proprement (fichiers temporaires supprimés) avant de fermer.
        e.Cancel = true;
        _closeWhenDone = true;
        Stop_Click(this, new RoutedEventArgs());
        UpdateClock();
    }
}
