// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Saumon.Core;
using Saumon.Workers;

namespace Saumon;

/// Préparation : profils, choix des tests et test ciblé proposé par un conseil.
/// Les contrôles sont créés une seule fois, puis mis à jour sur place : ni le focus, ni la position, ni les choix ne bougent.
public partial class MainWindow
{
    List<TestDef> _plan = [];
    readonly HashSet<string> _unchecked = [];
    int? _cpuSeconds; // durée choisie pour le processeur seul, gardée pendant la session ; null suit le profil
    int? _gpuSeconds;   // durée choisie pour chaque carte graphique ; null suit le profil (1, 8 ou 30 min)
    readonly Dictionary<string, DiskLevel> _diskLevels = []; // niveau par disque ; absent : « État du support », sans écriture
    int? _diskSeconds;  // durée commune des tests SSD sur fichier temporaire ; null suit le profil
    int _boardSeconds;  // parcours carte mère : 0 = analyse passive
    string? _boardSsd;  // SSD de ce parcours : null suit les disques cochés pour un test sur fichier, « aucun » n'écrit rien, sinon une clé précise
    string? _gpuCard;   // repère de la carte choisie ; null pour toutes
    readonly Dictionary<string, string> _diskFolders = []; // dossier accessible choisi quand la racine d'un disque est refusée, gardé pendant la session

    sealed record Row(FrameworkElement Group, CheckBox Box, TextBlock Title, TextBlock Time, TextBlock Text);
    readonly Dictionary<string, Row> _rows = [];
    readonly List<ComboBox> _profileTimes = [];
    TextBlock? _gpuNote;
    StackPanel? _diskTime;
    StackPanel? _boardDisk;
    ComboBox? _gpuWhich;

    /// Durées annoncées, réglées sur les tests déjà faits sur ce PC. Figées pendant une campagne.
    Timing _timing = Timing.Default;

    Depth SelectedDepth => Quick.IsChecked == true ? Depth.Quick : Deep.IsChecked == true ? Depth.Deep : Depth.Standard;
    List<TestDef> PlanAt(Depth d) => TestDef.Plan(_sys!, d, _cpuSeconds, _gpuSeconds, _gpuCard, _diskLevels, _diskSeconds, _boardSeconds, BoardSsd)
        .Select(t => _diskFolders.TryGetValue(t.BoardDisk ?? t.Key, out var f) ? t with { Folder = f } : t).ToList();
    /// Un SSD décoché n'est jamais sollicité par un autre parcours : il faut alors le choisir ici, nommément.
    string? BoardSsd => _boardSsd ?? (BoardSsds.FirstOrDefault(d => _diskLevels.GetValueOrDefault(d.Key) == DiskLevel.File && !_unchecked.Contains(d.Key))?.Key ?? (BoardSsds.Any(d => _diskLevels.GetValueOrDefault(d.Key) == DiskLevel.File) ? TestDef.NoBoardDisk : null));
    IEnumerable<DiskInfo> BoardSsds => _sys!.Disks.Where(d => d.Testable && d.Media != "HDD");
    List<TestDef> Chosen(List<TestDef> plan) => plan.Where(t => !_unchecked.Contains(t.Id)).ToList();
    List<TestDef> Selected => Chosen(_plan);

    void Depth_Changed(object sender, RoutedEventArgs e) { if (_sys != null) RefreshPlan(); }

    /// Chaque profil : une intention, une durée calculée sur cette machine et ces choix, et ce qu'il ne voit pas.
    void ProfileLabels()
    {
        foreach (var (radio, depth) in new[] { (Quick, Depth.Quick), (Standard, Depth.Standard), (Deep, Depth.Deep) })
        {
            var (intent, limit) = PlanText.Profile(depth);
            double s = _sys == null ? 0 : _timing.Total(Chosen(PlanAt(depth)));
            string time = s > 0 ? $"Environ {PlanText.Tie(Timing.About(s))}. " : "";
            if (radio.Content is not StackPanel p)
            {
                radio.Content = p = new StackPanel();
                p.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap });
                p.Children.Add(Ui.Note(""));
            }
            ((TextBlock)p.Children[0]).Text = intent;
            ((TextBlock)p.Children[1]).Text = time + limit;
            AutomationProperties.SetName(radio, $"{intent}. {time}{limit}");
        }
    }

    void BuildPlan()
    {
        TestList.Children.Clear();
        _rows.Clear();
        _profileTimes.Clear();
        _gpuNote = null; _diskTime = null; _boardDisk = null; _gpuWhich = null;
        var all = TestDef.Plan(_sys!, Depth.Standard);
        bool cards = false, disks = false;
        foreach (var t in all)
        {
            if (!cards && (t.Key.StartsWith("gpu", StringComparison.Ordinal) || t.Key.StartsWith("disk:", StringComparison.Ordinal) || t.Id == "power")) { cards = true; if (_sys!.GpuCards != null) TestList.Children.Add(GpuChoices()); }
            if (_diskTime == null && t.Id == "power" && _sys!.Disks.Any(d => d.Testable)) TestList.Children.Add(_diskTime = DiskTime());
            // Ce que les disques ont en commun est dit une fois ; le mode, la durée et les écritures restent sur chacun.
            if (!disks && t.Key.StartsWith("disk:", StringComparison.Ordinal)) { disks = true; TestList.Children.Add(Ui.Note("Disques : « Consulter l'état » lit la santé déclarée et le journal de Windows, sans rien écrire.")); }
            var text = new StackPanel();
            var title = new TextBlock { TextWrapping = TextWrapping.Wrap };
            // Durée à part, sur une seule ligne : le nom peut passer à la ligne, jamais « min » seul.
            var time = new TextBlock { Margin = new Thickness(12, 0, 0, 0) };
            var note = Ui.Note("");
            var line = new DockPanel();
            DockPanel.SetDock(time, Dock.Right);
            line.Children.Add(time);
            line.Children.Add(title);
            text.Children.Add(line);
            text.Children.Add(note);
            var box = new CheckBox { Content = text, IsChecked = !_unchecked.Contains(t.Id), Margin = new Thickness(0, 2, 0, 4), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetAutomationId(box, "Test-" + Short(t.Id));
            box.Checked += (_, _) => { _unchecked.Remove(t.Id); RefreshPlan(); };
            box.Unchecked += (_, _) => { _unchecked.Add(t.Id); RefreshPlan(); };
            var group = new StackPanel();
            group.Children.Add(box);
            if (t.Id == "cpu") group.Children.Add(CpuDuration());
            if (t.Key.StartsWith("disk:", StringComparison.Ordinal)) group.Children.Add(DiskChoices(t));
            if (t.Id == "board") group.Children.Add(BoardChoices());
            TestList.Children.Add(group);
            _rows[t.Id] = new(group, box, title, time, note);
        }
        RefreshPlan();
    }

    /// Repère stable pour la recette, sans numéro de série.
    string Short(string id) => _sys!.Disks.FindIndex(d => d.Key == id) is >= 0 and var i ? $"disque-{i + 1}" : _sys.GpuCards?.FindIndex(c => c.Key == id) is >= 0 and var g ? $"carte-{g + 1}" : id;

    /// Relit le plan et met les textes à jour sur place.
    void RefreshPlan()
    {
        _plan = PlanAt(SelectedDepth);
        if (_launched == null) _timing = new(_results);
        foreach (var (id, row) in _rows)
        {
            var t = _plan.FirstOrDefault(t => t.Id == id);
            row.Group.Visibility = t == null ? Visibility.Collapsed : Visibility.Visible;
            if (t == null) continue;
            var disk = _sys!.Disks.FirstOrDefault(d => d.Key == id);
            row.Title.Text = disk != null ? "Disque " + disk.Title : t.Title;
            row.Time.Text = PlanText.Tie(_timing.Row(t));
            row.Text.Text = PlanText.Tie(string.Join(". ", new[] { t.Description, _timing.Shortened(t) }.Where(x => x != "")));
            // Simple consultation : la liste juste dessous dit déjà « rien d'écrit », et l'explication est en tête des disques.
            row.Text.Visibility = disk is { Testable: true } && PlanText.Passive(t) ? Visibility.Collapsed : Visibility.Visible;
            AutomationProperties.SetName(row.Box, $"{t.Title}, {_timing.Row(t).Replace("<", "moins de")}");
        }
        if (_diskTime != null) _diskTime.Visibility = _plan.Any(WriteApproval.IsSsd) ? Visibility.Visible : Visibility.Collapsed;
        if (_boardDisk != null) _boardDisk.Visibility = _boardSeconds > 0 ? Visibility.Visible : Visibility.Collapsed;
        var gpus = _plan.Where(t => t.Key.StartsWith("gpu:", StringComparison.Ordinal)).ToList();
        if (_gpuNote != null) _gpuNote.Text = PlanText.Tie(gpus.Count == 0 ? "" : gpus.Count == 1 ? $"{PlanText.Length(gpus[0].Seconds)} pour cette carte."
            : $"{gpus.Count} cartes × {PlanText.Length(gpus[0].Seconds)} par carte = {PlanText.Length(gpus.Sum(t => t.Seconds))} en tout. Chaque carte a son propre résultat.");
        var kept = new List<string>();
        if (_cpuSeconds is { } c) kept.Add($"processeur {PlanText.Length(c)}");
        if (_gpuSeconds is { } g) kept.Add($"chaque carte graphique {PlanText.Length(g)}");
        if (_diskSeconds is { } s) kept.Add($"tests de disque sur fichier {PlanText.Length(s)}");
        OverridePanel.Visibility = kept.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        OverrideText.Text = PlanText.Tie($"Durées choisies à la main, gardées quel que soit le profil : {string.Join(" ; ", kept)}.");
        ProfileLabels();
        UpdateTotal();
    }

    void Override_Click(object sender, RoutedEventArgs e) { foreach (var b in _profileTimes) b.SelectedIndex = 0; Checked(SelectedDepth)?.Focus(); }
    RadioButton? Checked(Depth d) => d switch { Depth.Quick => Quick, Depth.Deep => Deep, _ => Standard };
    void All_Click(object sender, RoutedEventArgs e) { foreach (var r in _rows.Values) r.Box.IsChecked = true; }
    void None_Click(object sender, RoutedEventArgs e) { foreach (var r in _rows.Values) r.Box.IsChecked = false; }

    /// Ne garde qu'un test coché. Rien n'est lancé.
    void Only(string id)
    {
        if (_rows[id].Group.Visibility != Visibility.Visible && _gpuWhich != null) _gpuWhich.SelectedIndex = 0; // carte écartée par le choix d'une autre
        foreach (var (key, row) in _rows) row.Box.IsChecked = key == id;
        StartButton.Focus();
    }

    ComboBox Times(string name, string id, IEnumerable<string> labels, int selected, Action<int> changed)
    {
        var box = new ComboBox { Margin = new Thickness(28, 0, 0, 10), HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 220 };
        AutomationProperties.SetName(box, name);
        AutomationProperties.SetAutomationId(box, id);
        foreach (var l in labels) box.Items.Add(l);
        box.SelectedIndex = selected;
        box.SelectionChanged += (_, _) => { changed(box.SelectedIndex); RefreshPlan(); };
        return box;
    }

    /// Durée qui suit le profil, sauf choix explicite : première ligne de la liste.
    ComboBox Profiled(string name, string id, IEnumerable<string> labels, int[] seconds, int? chosen, Action<int?> set)
    {
        var box = Times(name, id, labels.Prepend("Durée du profil"), chosen is { } s ? Array.IndexOf(seconds, s) + 1 : 0, i => set(i <= 0 ? null : seconds[i - 1]));
        _profileTimes.Add(box);
        return box;
    }

    /// Durée du seul test processeur. Les autres lignes ne bougent pas, et le choix survit à un changement de profil.
    ComboBox CpuDuration() => Profiled("Durée du test processeur", "Duree-cpu", CpuPlan.Durations.Select(s => CpuPlan.ProfileName(s)), CpuPlan.Durations, _cpuSeconds, s => _cpuSeconds = s);

    /// Disque : consultation par défaut. Rien n'est écrit sans ce choix explicite, puis sans l'accord demandé au lancement.
    StackPanel DiskChoices(TestDef t)
    {
        var p = new StackPanel { Margin = new Thickness(28, 0, 0, 10) };
        var d = _sys!.Disks.First(x => x.Key == t.Key);
        foreach (var l in DiskText.Identity(d).Skip(1)) p.Children.Add(Ui.Note(l));
        if (!d.Testable) { p.Children.Add(Ui.Note($"Test sur fichier indisponible : {d.Untestable}. La consultation de l'état reste possible.")); return p; }
        var level = Times($"Que faire avec le disque {d.Title}", "Mode-" + Short(d.Key), ["Consulter l'état (rien d'écrit)", "Tester avec un fichier temporaire"], _diskLevels.GetValueOrDefault(d.Key) == DiskLevel.File ? 1 : 0,
            i => _diskLevels[d.Key] = i == 1 ? DiskLevel.File : DiskLevel.State);
        level.Margin = new Thickness(0, 0, 0, 4);
        p.Children.Add(level);
        return p;
    }

    /// Un seul réglage, visible dès qu'un disque est testé sur fichier : la durée est la même pour tous.
    StackPanel DiskTime()
    {
        var p = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
        p.Children.Add(Ui.Note("Test avec un fichier temporaire : un fichier neuf est créé, relu puis supprimé. Vos fichiers ne sont jamais lus ni modifiés. La cible et les limites sont rappelées avant le départ."));
        p.Children.Add(Ui.Note("Durée de chaque test de disque sur fichier (la même pour tous les disques)"));
        p.Children.Add(Profiled("Durée de chaque test de disque sur fichier", "Duree-disque", DiskProfile.All.Select(x => x.Label), [.. DiskProfile.All.Select(x => x.Seconds)], _diskSeconds, s => _diskSeconds = s));
        return p;
    }

    /// Carte mère et interconnexions : analyse passive par défaut, ou chemins sollicités pendant 2, 8, 30 ou 60 min.
    StackPanel BoardChoices()
    {
        var p = new StackPanel();
        p.Children.Add(BoardDuration());
        var ssds = BoardSsds.ToList();
        if (ssds.Count == 0) return p;
        _boardDisk = new StackPanel { Margin = new Thickness(28, 0, 0, 10) };
        _boardDisk.Children.Add(Ui.Note("SSD sollicité par ce parcours (un fichier temporaire y serait écrit, après votre accord)"));
        var box = Times("SSD sollicité par le parcours carte mère", "SSD-carte-mere", ["Seulement un SSD coché plus haut pour un test sur fichier", "Aucun SSD (rien d'écrit)", .. ssds.Select(d => d.Title)],
            _boardSsd == null ? 0 : _boardSsd == TestDef.NoBoardDisk ? 1 : ssds.FindIndex(d => d.Key == _boardSsd) + 2, i => _boardSsd = i <= 0 ? null : i == 1 ? TestDef.NoBoardDisk : ssds[i - 2].Key);
        (box.Margin, box.HorizontalAlignment, box.MaxWidth) = (new Thickness(0, 0, 0, 0), HorizontalAlignment.Stretch, 420);
        _boardDisk.Children.Add(box);
        p.Children.Add(_boardDisk);
        return p;
    }

    ComboBox BoardDuration() => Times("Durée du parcours carte mère et interconnexions", "Duree-carte-mere", BoardPlan.Durations.Select(s => $"Chemins sollicités · {PlanText.Length(s)}").Prepend("Analyse passive (sans charge)"),
        _boardSeconds == 0 ? 0 : Array.IndexOf(BoardPlan.Durations, _boardSeconds) + 1, i => _boardSeconds = i <= 0 ? 0 : BoardPlan.Durations[i - 1]);

    /// Carte graphique : quelle carte (ou toutes, l'une après l'autre) et quelle durée par carte. Les cartes que Windows voit sans OpenCL restent listées avec leur raison.
    StackPanel GpuChoices()
    {
        var p = new StackPanel { Margin = new Thickness(0, 4, 0, 6) };
        var cards = _sys!.GpuCards ?? [];
        var usable = cards.Where(c => c.Available).ToList();
        if (usable.Count == 0)
        {
            p.Children.Add(Ui.Note("Carte graphique : aucune carte testable. " + (_sys.GpuNote != "" ? _sys.GpuNote : "OpenCL, le programme de calcul fourni avec le pilote graphique, ne voit aucune carte.") + " Les autres tests restent possibles."));
            foreach (var c in cards) p.Children.Add(Ui.Note($"{c.Name} : {c.Reason}"));
            return p;
        }
        var which = Times("Carte graphique à tester", "Carte", (usable.Count > 1 ? usable.Select(c => TestDef.CardTitle(c, usable) + $" ({c.Kind})") : []).Prepend(usable.Count > 1 ? $"Toutes les cartes ({usable.Count}), l'une après l'autre" : usable[0].Name),
            _gpuCard == null || usable.Count == 1 ? 0 : usable.FindIndex(c => c.Id == _gpuCard) + 1, i => _gpuCard = i <= 0 ? null : usable[i - 1].Id);
        which.IsEnabled = usable.Count > 1;
        which.HorizontalAlignment = HorizontalAlignment.Stretch;
        which.MaxWidth = 420;
        which.Margin = new Thickness(0, 0, 0, 4);
        _gpuWhich = which;
        var time = Profiled("Durée du test, par carte graphique", "Duree-gpu", TestDef.GpuDurations.Select(s => GpuPlan.ProfileName(s)), TestDef.GpuDurations, _gpuSeconds, s => _gpuSeconds = s);
        time.Margin = new Thickness(0, 0, 0, 4);
        p.Children.Add(Ui.Note("Carte graphique"));
        p.Children.Add(which);
        p.Children.Add(Ui.Note("Durée par carte"));
        p.Children.Add(time);
        p.Children.Add(_gpuNote = Ui.Note(""));
        foreach (var c in cards.Where(c => !c.Available)) p.Children.Add(Ui.Note($"{c.Name} : non testable. {c.Reason}"));
        foreach (var c in usable.Where(c => !c.Reliable && c.IdentityNote != "")) p.Children.Add(Ui.Note($"{c.Name} : {c.IdentityNote}."));
        return p;
    }

    bool _writesOpen, _telling;
    string? _told;

    /// Récapitulatif au-dessus du bouton : ce que le prochain clic va faire, ou la campagne en cours. Toutes les valeurs viennent de PlanSummary.
    void ShowRecap()
    {
        var p = _launched is { } c ? PlanSummary.Of(c.Tests, _sys!.Disks, c, _timing) : PlanSummary.Of(_prep?.Tests ?? Selected, _sys!.Disks, timing: _timing);
        string state = _launched != null ? Compact ? "" : "En cours. Vous pouvez arrêter à tout moment."
            : _prep != null ? "Test ciblé en préparation. Votre sélection revient avec « Retour »."
            : !_guard.Idle && _guard.Why != "" ? $"{_guard.Why} : le lancement sera possible juste après."
            : p.Empty ? "Cochez au moins un composant pour lancer les tests." : "";
        void Line(TextBlock t, string text) { Put(t, text); Show(t, text != ""); }

        Put(TotalLabel, p.Empty ? "Aucun test sélectionné" : p.Accepted ? "Durée prévue" : "Durée totale estimée");
        Line(TotalTime, p.Empty ? "" : p.Time);
        AutomationProperties.SetName(TotalTime, p.Empty ? "" : $"{TotalLabel.Text} : {(p.Seconds > 0 ? "environ " : "")}{p.Time}");
        Line(TotalExtra, p.Extra);
        // Peu de place : la charge combinée tient en deux mots à côté des nombres, son détail reste sur la ligne du test.
        Line(TotalCount, p.Empty ? "" : p.Counts + (Compact && p.Load != "" ? " · charge combinée" : ""));
        Line(TotalLoad, Compact ? "" : p.Load);
        Line(TotalState, state);
        Line(TotalWrites, p.Empty ? "" : p.Written);
        TotalWrites.FontWeight = p.Writes.Count > 0 ? FontWeights.SemiBold : FontWeights.Normal;
        Show(WriteDetail, p.Writes.Count > 1);
        WriteList.Children.Clear();
        foreach (var w in p.Writes) WriteList.Children.Add(Ui.Note("• " + w.Text));
        WriteList.Children.Add(Ui.Note("Moins si l'espace libre est réduit. Vos fichiers ne sont ni lus ni modifiés."));
        // Une écriture prévue passe juste après la durée, pour l'œil comme pour un lecteur d'écran.
        int after = Recap.Children.IndexOf(TotalExtra) + 1;
        if ((Recap.Children[after] == TotalWrites) != p.Writes.Count > 0)
        {
            Recap.Children.Remove(TotalCount);
            Recap.Children.Insert(Recap.Children.IndexOf(p.Writes.Count > 0 ? WriteDetail : TotalExtra) + 1, TotalCount);
        }
        AutomationProperties.SetHelpText(StartButton, p.Spoken);

        // Dit une fois par changement de choix, jamais au rythme du chronomètre ni pendant l'ouverture.
        if (_launched != null || !_guard.Idle || p.Spoken == _told) return;
        bool first = _told == null;
        _told = p.Spoken;
        if (first || _telling) return;
        _telling = true;
        Dispatcher.BeginInvoke(() => { _telling = false; Announce(TotalTime.IsVisible ? TotalTime : TotalLabel); if (TotalWrites.IsVisible) Announce(TotalWrites); }, System.Windows.Threading.DispatcherPriority.Background);
    }

    void WriteDetail_Click(object sender, RoutedEventArgs e)
    {
        _writesOpen = !_writesOpen;
        Show(WriteScroll, _writesOpen);
        WriteButton.Content = _writesOpen ? "Masquer le détail" : "Détail par disque";
        AutomationProperties.SetName(WriteButton, _writesOpen ? "Masquer le détail des écritures par disque" : "Voir le détail des écritures par disque");
    }

    void UpdateTotal()
    {
        if (_sys == null) return;
        ShowRecap();
        if (_launched != null) return; // la barre décrit alors la campagne en cours
        StartButton.IsEnabled = CanStart;
        StartButton.Visibility = _prep != null ? Visibility.Collapsed : Visibility.Visible;
        StartButton.Content = Selected.Count > 0 && Selected.All(PlanText.Passive) ? "Lancer la lecture" : "Lancer les tests";
        ResetButton.IsEnabled = UndoButton.IsEnabled = _guard.Idle;
        ResetNote.Text = _guard.Idle ? "Ouvre une nouvelle période : seuls les prochains résultats compteront. Les anciens restent consultables ici et un risque toujours présent reste affiché. Annulable."
            : $"Indisponible pour l'instant : {_guard.Why.ToLowerInvariant()}.";
        ProfileLabels();
        if (_updates != null) Dispatcher.BeginInvoke(ShowUpdates); // une fois la place d'un essai rendue
    }

    bool CanStart => Selected.Count > 0 && _guard.Idle && _updates?.Phase != Core.Updates.UpdatePhase.Installing;

    // ---- Test ciblé, proposé par un conseil

    Targeted? _prep;
    Action? _prepReturn;

    /// Montre la cible, l'opération, la durée et les conséquences exactes. La sélection de gauche n'est pas touchée et rien n'est autorisé.
    void OpenPrep(string id, FrameworkElement? from) => OpenPrep(() => Targeted.For(_sys!, id, k => _diskFolders.GetValueOrDefault(k), _gpuCard), from);

    void OpenPrep(Func<Targeted?> make, FrameworkElement? from)
    {
        if (!_guard.Idle) { Say($"Ce test attendra : {_guard.Why.ToLowerInvariant()}."); return; }
        if (make() is not { } t) { Say("Ce test n'est pas possible sur ce PC pour l'instant : le composant visé n'est pas testable."); return; }
        var tab = Tabs.SelectedItem as TabItem;
        double now = DiagnosisView.VerticalOffset, past = PastScroll.VerticalOffset, guide = GuidesScroll.VerticalOffset;
        _prepReturn = () =>
        {
            if (tab != null) tab.IsSelected = true;
            Dispatcher.BeginInvoke(() => { DiagnosisView.ScrollToVerticalOffset(now); PastScroll.ScrollToVerticalOffset(past); GuidesScroll.ScrollToVerticalOffset(guide); from?.Focus(); }, System.Windows.Threading.DispatcherPriority.Loaded);
        };
        CloseUpdateView(back: false);
        _prep = t;
        PrepTitle.Text = t.Title;
        PrepWhy.Text = t.Unavailable;
        PrepWhy.Visibility = t.Unavailable == "" ? Visibility.Collapsed : Visibility.Visible;
        PrepFacts.Children.Clear();
        foreach (var f in t.Facts) PrepFacts.Children.Add(Ui.Text("• " + f, 6));
        PrepStart.Content = t.Unavailable == "" ? "Lancer ce test" : "Consulter l'état sans rien écrire";
        Options.IsEnabled = HistoryTab.IsEnabled = GuidesTab.IsEnabled = false;
        DiagnosisView.Visibility = Visibility.Collapsed;
        PrepView.Visibility = Visibility.Visible;
        NowTab.IsSelected = true;
        UpdateTotal();
        Dispatcher.BeginInvoke(PrepBack.Focus, System.Windows.Threading.DispatcherPriority.Loaded); // Entrée ne lance rien par mégarde
    }

    void ClosePrep(bool back = true)
    {
        if (_prep == null) return;
        _prep = null;
        Options.IsEnabled = HistoryTab.IsEnabled = GuidesTab.IsEnabled = true;
        PrepView.Visibility = Visibility.Collapsed;
        DiagnosisView.Visibility = Visibility.Visible;
        UpdateTotal();
        if (back) _prepReturn?.Invoke();
        _prepReturn = null;
    }

    void PrepBack_Click(object sender, RoutedEventArgs e) => ClosePrep();
    async void PrepStart_Click(object sender, RoutedEventArgs e) { if (_prep is { } t) await RunTests([.. t.Tests]); }
}
