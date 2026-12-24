// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Saumon.Core;
using Saumon.Workers;

namespace Saumon;

/// Machine fictive derrière la vraie fenêtre : aucun composant lu, aucun journal lu, aucun moteur réel, aucun disque ouvert.
internal sealed class DemoHost(DemoReports.Case c, string dir) : RunnerHost
{
    /// Cartes vues par OpenCL : celles de la situation si elle les donne, deux cartes fictives sinon.
    public List<GpuDevice> Cards { get; init; } = c.Sys.GpuCards ?? [Card("u1111aaaa", "Carte graphique fictive A"), Card("u2222bbbb", "Carte graphique fictive B")];
    /// Autre nombre de cœurs que celui de la situation ; null : le sien.
    public int? CoreCount { get; init; }
    public double SecondsPerTest { get; init; } = 3600;

    public static GpuDevice Card(string id, string name, bool integrated = false) => new() { Id = id, Name = name, Vendor = "Fictif", Driver = "1.0", OpenCl = "OpenCL 3.0", ComputeUnits = 32, GlobalBytes = 16L << 30, MaxAllocBytes = 4L << 30, Shared = integrated, Kind = integrated ? "intégrée" : "dédiée", Reliable = true, Available = true };

    public override SystemInfo ReadSystem()
    {
        if (CoreCount is { } n) DemoReports.Processor(c.Sys, n);
        // Chaque carte a sa place dans les liaisons ; relire l'inventaire n'en ajoute pas d'autre.
        for (int i = c.Sys.Devices.Count(d => d.Class == "Display"); i < Cards.Count; i++) c.Sys.Devices.Add(new($@"PCI\VEN_1234&DEV_002{i}\4&2{i}", c.Sys.Devices.FirstOrDefault()?.Id, "Display", Cards[i].Name));
        return c.Sys;
    }
    public override Task<(List<GpuDevice> Cards, string Note)> CardsAsync() => Task.FromResult((Cards, Cards.Count == 0 ? "OpenCL ne voit aucune carte graphique." : ""));
    public override EventHistory History(DateTime since, List<DiskInfo> disks) { var h = EventHistory.Classify(c.Raw, disks); h.Since = c.At.AddDays(-60); return h; }
    public override EventHistory Events(DateTime since, List<DiskInfo> disks) => new();
    public override Native.NvmeHealth? Health(DiskInfo d) => d.Nvme;
    public override Native.DiskId? DiskOfVolume(string root) => null;
    public override Native.DiskId? DiskOfPhysical(int number) => null;
    public override string? VolumeTag(string root) => null;
    public override long? Free(string root) => 200L << 30;
    public override long Reserve(string root) => 5L << 30;
    public override bool Present(string root) => true;
    public override List<DevNode> Devices() => c.Sys.Devices;
    public override string BoardLine() => "Carte mère fictive";
    public override DiskSession.CleanReport CleanLeftovers() => new(0, []);
    public override int JournalDelayMs => 0;
    public override double StopSeconds => 1;
    public override (string File, IReadOnlyList<string> Args) Command(IReadOnlyList<string> args)
    {
        string file = Path.Combine(dir, $"charge-{Guid.NewGuid():N}.json");
        File.WriteAllText(file, JsonSerializer.Serialize(new FakeSpec { Script = new FakeScript { DoneAt = DateTime.UtcNow.AddSeconds(SecondsPerTest) } }));
        return (Environment.ProcessPath!, ["--faux-worker", file, args[1], .. args.Skip(2)]);
    }
}

/// Images de la vraie fenêtre sur données fictives : « Saumon-TestHardware.exe --captures dossier ».
/// La fenêtre est dessinée hors de l'écran. L'échelle est celle du rendu, pas celle d'un écran réel.
public static class WindowShots
{
    internal static void Wait(Func<bool> done, double seconds = 20)
    {
        var sw = Stopwatch.StartNew();
        while (!done() && sw.Elapsed.TotalSeconds < seconds)
        {
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Thread.Sleep(5);
        }
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    }

    static FieldInfo Field(string name) => typeof(MainWindow).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!;
    static T Get<T>(MainWindow w, string name) => (T)Field(name).GetValue(w)!;

    /// L'application aurait été ouverte avant ces tests : ils appartiennent à l'onglet « Maintenant ».
    internal static void SessionFrom(MainWindow w, DateTime local)
    {
        Field("_session").SetValue(w, Get<Session>(w, "_session") with { StartUtc = local.ToUniversalTime() });
        var t = (Task)typeof(MainWindow).GetMethod("Diagnose", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(w, null)!;
        Wait(() => t.IsCompleted);
    }

    static MainWindow Open(DemoReports.Case c, string dir, double width, double height, int? cores = null)
    {
        Environment.SetEnvironmentVariable("SAUMON_DATA", Path.Combine(dir, "donnees-" + Guid.NewGuid().ToString("N")[..8]));
        Store.SaveResults(c.Results);
        if (c.Period.File.Resets.Count > 0) Store.SavePeriod(c.Period.File);
        var w = new MainWindow(new DemoHost(c, dir) { CoreCount = cores }, a => a.Kind == AskKind.Write ? Answer.No : Answer.Yes)
        { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowInTaskbar = false, ShowActivated = false };
        w.Show();
        w.Width = width; w.Height = height;
        Wait(() => w.ResetButton.IsEnabled);
        return w;
    }

    /// Ce qui dépasse de l'écran simulé est coupé, comme sur un vrai écran.
    static void Save(Window w, string file, double width, double height, double scale)
    {
        Wait(() => false, 0.15);
        var root = (FrameworkElement)w.Content;
        double x = Math.Min(width, root.ActualWidth), y = Math.Min(height, root.ActualHeight);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(w.Background is SolidColorBrush b ? b : Brushes.Black, null, new Rect(0, 0, x, y));
            dc.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, x, y) }, null, new Rect(0, 0, x, y));
        }
        var image = new RenderTargetBitmap((int)(x * scale), (int)(y * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        image.Render(visual);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using var f = File.Create(file);
        png.Save(f);
    }

    static void Close(MainWindow w) { bool closed = false; w.Closed += (_, _) => closed = true; w.Close(); Wait(() => closed); }

    public static int Write(string dir)
    {
        Directory.CreateDirectory(dir);
        string root = Path.Combine(Path.GetTempPath(), "saumon-captures-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        string? saved = Environment.GetEnvironmentVariable("SAUMON_DATA");
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext()); // comme sous Application.Run : la suite d'un « await » reste sur ce fil
        var now = DateTime.Now;
        // Fenêtre habituelle, puis écran 1 366 × 768 à 150 % moins la barre des tâches, puis 3 840 × 2 160 à 200 %.
        (string Tag, double W, double H, double Scale)[] sizes = [("normal", 1180, 800, 1), ("petit-150", 911, 464, 1.5), ("grand-200", 1920, 1032, 2)];
        void Shot(string name, string page, Action<MainWindow>? act = null, string tags = "normal,petit-150", int? cores = null)
        {
            foreach (var s in sizes.Where(s => tags.Contains(s.Tag)))
            {
                var c = DemoReports.Cases(now).First(x => x.Name.StartsWith(page, StringComparison.Ordinal));
                if (name.Contains("accueil")) c = c with { Raw = [], Results = [] };
                var w = Open(c, root, s.W, s.H, cores);
                act?.Invoke(w);
                Save(w, Path.Combine(dir, $"{name}-{s.Tag}.png"), s.W, s.H, s.Scale);
                Close(w);
            }
        }
        void Past(MainWindow w) { w.HistoryTab.IsSelected = true; }
        try
        {
            Shot("1-accueil", "4", tags: "normal,petit-150,grand-200");
            Shot("2-gel-en-jeu-historique", "8", Past);
            Shot("3-donnee-fausse", "5b", w => SessionFrom(w, now.AddHours(-2)));
            Shot("4-apres-reinitialisation", "1b", Past);
            Shot("5-test-en-cours", "4-", w =>
            {
                w.StartButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Wait(() => w.RunStep.Text != "", 15);
                Wait(() => false, 1.5);
            });
            Shot("20-guides-reception", "10", w => { w.GuidesTab.IsSelected = true; Wait(() => false, 0.8); });
            Shot("21-guides-isoler", "8", w =>
            {
                w.GuidesTab.IsSelected = true;
                Wait(() => false, 0.1);
                var parts = Ui.Find<System.Windows.Controls.Expander>(w.GuidesPanel).ToList();
                parts[0].IsExpanded = false;
                parts[1].IsExpanded = true;
                Wait(() => false, 0.8);
                Ui.Find<System.Windows.Controls.ComboBox>(w.GuidesPanel).First(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "Symptome").SelectedIndex = 1;
                Wait(() => false, 0.1);
            });
            Reference(dir, root);
            Extra(Shot);
            foreach (var z in sizes) Updates(dir, root, z);
            // Deux messages à la fois après une coupure, puis une confirmation longue, sur le petit écran.
            Store.Fault = (_, file) => { if (Path.GetFileName(file) == "resultats.json") throw new IOException("Espace insuffisant sur le disque."); };
            Environment.SetEnvironmentVariable("SAUMON_DATA", Path.Combine(root, "coupure"));
            Store.SaveRunning(new RunningTest { Run = "coupe", Id = "ram", Key = "ram", Title = "Mémoire vive", Step = "Lectures", Start = now.AddMinutes(-3) });
            var cut = new MainWindow(new DemoHost(DemoReports.Cases(now)[0] with { Raw = [], Results = [] }, root), _ => Answer.No) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowInTaskbar = false, ShowActivated = false, Width = 911, Height = 464 };
            cut.Show();
            Wait(() => cut.ResetButton.IsEnabled);
            Save(cut, Path.Combine(dir, "11-reprise-et-messages-petit-150.png"), 911, 464, 1.5);
            var ask = ConfirmWindow.Build(cut, new("Supprimer les tests et réparations", "Supprimer définitivement tous les tests et les réparations déclarées ?", ["12 résultats de test seront supprimés définitivement, y compris les preuves détaillées.", "Aucune réparation déclarée.", "L'historique de Windows n'est pas effacé et reste pris en compte."], "Supprimer définitivement", "Pour repartir de zéro sans rien supprimer, utilisez plutôt « Réinitialiser toutes les alertes matérielles »."), new Rect(0, 0, 911, 464));
            ask.WindowStartupLocation = WindowStartupLocation.Manual; ask.Left = ask.Top = -20000; ask.ShowActivated = false;
            ask.Show();
            Save(ask, Path.Combine(dir, "12-confirmation-petit-150.png"), 911, 464, 1.5);
            ask.Close();
            Close(cut);
            Store.Fault = null;
        }
        finally
        {
            Environment.SetEnvironmentVariable("SAUMON_DATA", saved);
            try { Directory.Delete(root, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return 0;
    }

    /// Mises à jour : question, annonce, vue détaillée et paquet prêt. GitHub simulé, installation jetable.
    static void Updates(string dir, string root, (string Tag, double W, double H, double Scale) z)
    {
        void Shot(string name, bool? auto, Action<MainWindow, Core.Updates.UpdateService>? act)
        {
            string home = Directory.CreateDirectory(Path.Combine(root, "maj-" + Guid.NewGuid().ToString("N")[..8])).FullName;
            var s = new UpdateSelfTest.Site(home);
            s.New();
            s.Net.Notes = "## Nouveautés\n- Les mises à jour se font depuis l'application, avec votre accord.\n- Le retour à l'ancienne version est automatique si la nouvelle ne démarre pas.\n\n## Corrections\n- Exemple de note de version, sur données fictives.";
            if (act != null && name.Contains("prete") == false) s.Net.Size = 54_908_188;
            var u = s.Service();
            if (auto is { } a) u.SetAutomatic(a);
            var w = new MainWindow(new DemoHost(DemoReports.Cases(DateTime.Now)[0] with { Raw = [], Results = [] }, home), _ => Answer.No, _ => false, u)
            { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowInTaskbar = false, ShowActivated = false };
            w.Show();
            w.Width = z.W; w.Height = z.H;
            Wait(() => w.ResetButton.IsEnabled && !u.Working);
            act?.Invoke(w, u);
            Save(w, Path.Combine(dir, $"{name}-{z.Tag}.png"), z.W, z.H, z.Scale);
            Close(w);
        }
        void See(MainWindow w, Core.Updates.UpdateService u) { u.CheckAsync(); Wait(() => !u.Working); w.OpenUpdateView(w.UpdateButton); Wait(() => false, 0.2); }
        Shot("13-maj-question", null, null);
        Shot("14-maj-annonce", false, (_, u) => { u.CheckAsync(); Wait(() => !u.Working); });
        Shot("15-maj-nouveautes", true, See);
        Shot("16-maj-prete", true, (w, u) => { See(w, u); u.DownloadAsync(); Wait(() => !u.Working); });
    }


    /// Lisibilité de la préparation : mêmes données que la situation signalée sur la 0.2.2, en grand, en habituel et au plus petit.
    static void Reference(string dir, string root)
    {
        static void Press(Button b) => b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        static void Write(MainWindow w, params int[] disks)
        {
            foreach (int i in disks) Ui.Find<ComboBox>(w.TestList).First(c => System.Windows.Automation.AutomationProperties.GetAutomationId(c) == $"Mode-disque-{i}").SelectedIndex = 1;
            Wait(() => false, 0.1);
        }
        void Shot(string name, bool question, Action<MainWindow>? act, params (string Tag, double W, double H, double Scale)[] sizes)
        {
            foreach (var z in sizes)
            {
                string home = Directory.CreateDirectory(Path.Combine(root, "ref-" + Guid.NewGuid().ToString("N")[..8])).FullName;
                Core.Updates.UpdateService? u = question ? new UpdateSelfTest.Site(home).Service() : null; // GitHub simulé
                Environment.SetEnvironmentVariable("SAUMON_DATA", Path.Combine(home, "vide"));
                var w = new MainWindow(new DemoHost(DemoReports.Reference(DateTime.Now), home) { Cards = DemoReports.ReferenceCards }, _ => Answer.Yes, _ => false, u)
                { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowInTaskbar = false, ShowActivated = false };
                w.Show();
                w.Width = z.W; w.Height = z.H;
                Wait(() => w.ResetButton.IsEnabled && u?.Working != true);
                Ui.Find<CheckBox>(w.TestList).First(c => System.Windows.Automation.AutomationProperties.GetAutomationId(c) == "Test-board").IsChecked = false;
                act?.Invoke(w);
                Save(w, Path.Combine(dir, $"{name}-{z.Tag}.png"), z.W, z.H, z.Scale);
                Close(w);
            }
        }
        (string, double, double, double) large = ("grand", 1900, 1000, 1), usual = ("normal", 1180, 800, 1), laptop = ("1366", 1366, 768, 1), small = ("minimal", 480, 380, 2);
        Shot("17-reference", true, null, large, usual, laptop, small);
        Shot("17-reference-bas", true, w => w.PrepareScroll.ScrollToBottom(), large, usual);
        Shot("17-reference-preparer", true, w => w.PrepareTab.IsSelected = true, small);
        Shot("18-ecriture-un-disque", false, w => { Write(w, 2); if (w.Compact) w.PrepareTab.IsSelected = true; w.PrepareScroll.ScrollToVerticalOffset(520); }, usual, small);
        Shot("18-ecriture-deux-disques", false, w => { Write(w, 1, 2); if (w.Compact) w.PrepareTab.IsSelected = true; w.PrepareScroll.ScrollToVerticalOffset(520); }, usual, small);
        Shot("19-reference-en-cours", false, w => { Press(w.StartButton); Wait(() => w.RunStep.Text != "", 15); Wait(() => false, 1.5); }, usual, small);
    }

    /// États propres à cette version.
    static void Extra(Action<string, string, Action<MainWindow>?, string, int?> shot)
    {
        const string both = "normal,petit-150";
        static void Press(Button b) => b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        static void Tip(MainWindow w, string start)
        {
            w.HistoryTab.IsSelected = true;
            Wait(() => false, 0.1);
            Press(Ui.Find<Button>(w.PastCards).First(b => System.Windows.Automation.AutomationProperties.GetName(b).StartsWith(start, StringComparison.Ordinal)));
        }
        shot("6-test-prepare", "8", w => Tip(w, "Préparer le test d'intégrité"), both, 8);
        shot("7-ouverture-apres-gel", "8", null, both, 8);
        shot("8-preparer-compact", "8", w => { if (w.Compact) w.PrepareTab.IsSelected = true; Ui.Find<ComboBox>(w.TestList).Last(c => System.Windows.Automation.AutomationProperties.GetName(c).StartsWith("Que faire", StringComparison.Ordinal)).SelectedIndex = 1; Wait(() => false, 0.1); w.PrepareScroll.ScrollToVerticalOffset(260); }, both, 8);
        shot("9-alertes-et-historique", "9", w => { w.HistoryTab.IsSelected = true; w.PastScroll.ScrollToBottom(); }, both, 8);
        shot("10-beaucoup-de-coeurs", "4-", w =>
        {
            Press(w.StartButton);
            Wait(() => w.RunStep.Text != "", 15);
            Wait(() => false, 1.5);
        }, "normal", 96);
    }
}
