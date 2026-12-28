// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Saumon.Core;

namespace Saumon;

/// La vraie fenêtre, hors de l'écran, conduite par ses propres boutons : supports simulés, processus factices, aucun moteur réel, journal de Windows jamais lu.
public static partial class WindowSelfTest
{
    const int No = 7, Cancel = 2;

    class Host(string dir, Func<string, FakeScript> script, params DiskSelfTest.SimDisk[] disks) : DiskSelfTest.SimHost(dir, disks)
    {
        readonly string _dir = dir;
        readonly DiskSelfTest.SimDisk[] _disks = disks;
        public readonly List<string> Loads = [];
        public Func<List<DiskInfo>, EventHistory> Log = _ => new();
        public (List<GpuDevice> Cards, string Note) Gpus = ([], "Recette : aucune carte.");
        public int CoreCount;
        public override (string File, IReadOnlyList<string> Args) Command(IReadOnlyList<string> args)
        {
            if (args[1] == "disk") return base.Command(args);
            Loads.Add(args[1]);
            string file = Path.Combine(_dir, $"charge-{Guid.NewGuid():N}.json");
            File.WriteAllText(file, JsonSerializer.Serialize(new FakeSpec { Script = script(args[1]) }));
            return (Environment.ProcessPath!, ["--faux-worker", file, args[1], .. args.Skip(2)]);
        }
        public override double StopSeconds => 1;
        public override SystemInfo ReadSystem() => new() { Cpu = "Processeur simulé", Ram = "Mémoire simulée", Disks = [.. _disks.Select(d => d.Info)], Cores = [.. Enumerable.Range(0, CoreCount).Select(i => new CoreInfo(i, 0, (ushort)(i / 64), 1UL << i % 64))] };
        public override Task<(List<GpuDevice> Cards, string Note)> CardsAsync() => Task.FromResult(Gpus);
        public override EventHistory History(DateTime since, List<DiskInfo> d) => Log(d);
        public override Saumon.Workers.DiskSession.CleanReport CleanLeftovers() => new(0, []);
    }

    /// Laisse vivre la fenêtre jusqu'à la condition, ou renonce.
    static bool Until(Func<bool> done, double seconds = 20)
    {
        var sw = Stopwatch.StartNew();
        while (!done())
        {
            if (sw.Elapsed.TotalSeconds > seconds) return false;
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Thread.Sleep(5);
        }
        return true;
    }

    static MainWindow Open(Host host, Func<Ask, Answer>? ask, Func<Confirm, bool>? confirm = null)
    {
        var w = new MainWindow(host, ask, confirm) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowInTaskbar = false, ShowActivated = false };
        w.Show();
        Until(() => w.ResetButton.IsEnabled);
        return w;
    }

    static void Click(Button b) => b.Dispatcher.Invoke(() => b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)));
    /// Messages affichés, repérés par leur rôle, quel que soit leur emplacement.
    static string Banner(MainWindow w) => w.NoticeScroll.Visibility == Visibility.Visible ? string.Join("\n", Ui.Find<TextBlock>(w.Notices).Where(t => Id(t).StartsWith("Notice-", StringComparison.Ordinal)).Select(t => t.Text)) : "";
    static string Id(DependencyObject o) => System.Windows.Automation.AutomationProperties.GetAutomationId(o);
    static string Name(DependencyObject o) => System.Windows.Automation.AutomationProperties.GetName(o);
    static void Choose(MainWindow w, params string[] titles) { foreach (var b in Ui.Find<CheckBox>(w.TestList).ToList()) b.IsChecked = titles.Any(t => Name(b).StartsWith(t, StringComparison.Ordinal)); }
    static ComboBox Combo(MainWindow w, string name) => Ui.Find<ComboBox>(w.TestList).First(c => Name(c).StartsWith(name, StringComparison.Ordinal));
    static bool Idle(MainWindow w) => w.StartButton.Visibility == Visibility.Visible && w.ResetButton.IsEnabled;
    /// Espaces insécables ramenées à des espaces : elles tiennent un nombre et son unité ensemble, sans changer ce qui est dit.
    static string Texts(DependencyObject o) => o is TextBlock t ? t.Text.Replace('\u00A0', ' ') : string.Join("\n", LogicalTreeHelper.GetChildren(o).OfType<DependencyObject>().Select(Texts));

    public static void Run(Action<string, bool> check) => Isolated(check, "Fenêtre : ", Recovery, Crashes, CpuCover, Closing, Writes, Guided, Received, Graded, Exports);
    public static void RunSaves(Action<string, bool> check) => Isolated(check, "Sauvegarde refusée : ", RefusedRepair, RefusedRemoval, RefusedNotes, RefusedClear, TornFiles, LockedHistory);

    /// Données privées et neuves pour chaque cas, effacées à la fin ; celles de l'utilisateur ne sont jamais ouvertes.
    static void Isolated(Action<string, bool> check, string prefix, params Action<Action<string, bool>, Func<string>>[] cases)
    {
        void C(string name, bool ok) => check(prefix + name, ok);
        string? saved = Environment.GetEnvironmentVariable("SAUMON_DATA");
        string root = Path.Combine(Path.GetTempPath(), "saumon-fenetre-" + Guid.NewGuid().ToString("N")[..8]);
        int n = 0;
        string Data()
        {
            string d = Directory.CreateDirectory(Path.Combine(root, $"cas-{++n}")).FullName;
            Environment.SetEnvironmentVariable("SAUMON_DATA", Path.Combine(d, "donnees"));
            return d;
        }
        Application();
        try
        {
            foreach (var run in cases) run(C, Data);
        }
        finally
        {
            Store.Fault = null;
            Environment.SetEnvironmentVariable("SAUMON_DATA", saved);
            try { Directory.Delete(root, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// Une seule application par processus : les deux parties de la recette la partagent.
    static void Application()
    {
        if (System.Windows.Application.Current != null) return;
        new App { ShutdownMode = ShutdownMode.OnExplicitShutdown }.InitializeComponent();
    }

    static FakeScript Short() => new() { DoneAt = DateTime.UtcNow.AddSeconds(0.4) };
    static void Close(MainWindow w) { bool closed = false; w.Closed += (_, _) => closed = true; w.Close(); Until(() => closed); }

    static void Recovery(Action<string, bool> C, Func<string> data)
    {
        string dir = data(), marker = Path.Combine(Store.Dir, "en-cours.json");
        Store.SaveRunning(new RunningTest { Run = "coupe", Id = "ram", Key = "ram", Title = "Mémoire vive", Step = "Lectures", Start = DateTime.Now.AddMinutes(-3) });
        Store.Fault = (op, file) => { if (Path.GetFileName(file) == "resultats.json") throw new IOException("Espace insuffisant sur le disque."); };
        var host = new Host(dir, _ => Short());
        var w = Open(host, _ => Answer.Yes);
        C("trace retrouvée mais historique non enregistrable : prévenu, aucun message de succès", Banner(w).Contains("s'est arrêtée pendant le test") && Banner(w).Contains("n'a pas encore pu être enregistrée") && !Banner(w).Contains("La trace est gardée dans l'historique"));
        Choose(w, "Mémoire");
        Click(w.StartButton);
        Until(() => Idle(w));
        C("lancer un test dans cet état : refusé, dit, trace intacte, aucun processus", Banner(w).Contains("Campagne non lancée") && host.Loads.Count == 0 && File.Exists(marker));
        Store.Fault = null;
        Click(w.StartButton);
        Until(() => host.Loads.Count == 1 && Idle(w));
        C("accès rendu : la trace est rangée, puis le test se lance", Store.LoadResults() is [{ Status: TestStatus.AppCrash, Run: "coupe" }, { Id: "ram" }] && !File.Exists(marker));
        Close(w);
        var again = Open(new Host(dir, _ => Short()), _ => Answer.Yes);
        C("réouverture : rien de nouveau, aucun message", Banner(again) == "" && Store.LoadResults().Count == 2);
        Close(again);
    }

    static void Crashes(Action<string, bool> C, Func<string> data)
    {
        string dir = data();
        var host = new Host(dir, k => new() { ExitAt = DateTime.UtcNow.AddSeconds(0.5), StdErr = @"Fatal error in C:\Users\prenom.nom\x" });
        var w = Open(host, _ => Answer.Yes);
        Choose(w, "Mémoire", "Processeur");
        Click(w.StartButton);
        Until(() => host.Loads.Count > 0 && Idle(w));
        var results = Store.LoadResults();
        C("processus de test qui plante : la fenêtre reste ouverte, la suite n'est pas lancée et la raison est affichée", results is [{ Status: TestStatus.Crashed }] && Banner(w).Contains("Campagne arrêtée par sécurité"));
        // Même verdict dans les deux onglets, dans le résumé de --report et dans la page HTML.
        var (d, html, text) = SelfTest.Compose(host.ReadSystem(), new EventHistory(), results, [], Period.Empty);
        C("mêmes conclusions dans l'historique, le résumé et la page du rapport", w.PastHeadline.Text.EndsWith(d.Headline[1..], StringComparison.Ordinal) && text.StartsWith(d.Headline, StringComparison.Ordinal) && html.Contains(System.Net.WebUtility.HtmlEncode(d.Headline))
            && d.Components.Where(c => c.Evidence.Count > 0).All(c => Texts(w.Cards).Contains(c.Title) && html.Contains(System.Net.WebUtility.HtmlEncode(c.VerdictText))));
        C("rapport : nom du compte masqué, même venu de la trace d'un plantage", html.Contains("Fatal error") && !html.Contains("prenom.nom"));
        Close(w);
    }

    /// Cumul, plus longue session et couverture du processeur : la fiche affichée et le rapport disent la même chose.
    static void CpuCover(Action<string, bool> C, Func<string> data)
    {
        string dir = data();
        var sum = CpuSelfTest.Sample(120);
        Store.SaveResults([.. Enumerable.Range(0, 30).Select(i => new TestResult { Run = "p" + i, Id = "cpu", Key = "cpu", Title = "Processeur", Profile = "Rapide · 2 min", Status = TestStatus.Ok, Start = DateTime.Now.AddHours(i - 40), Seconds = 121, Credit = 120, Cpu = sum })]);
        var w = Open(new Host(dir, _ => Short()), _ => Answer.Yes);
        string page = System.Net.WebUtility.HtmlDecode(w.Compose(true));
        var fold = Ui.Find<Expander>(w.PastCards).FirstOrDefault(e => e.Header as string == "Voir ce qui a été couvert");
        if (fold != null) fold.IsExpanded = true;
        var lines = (fold?.Content as Panel)?.Children.OfType<TextBlock>().Select(t => t.Text).ToList() ?? [];
        string shown = Texts(w.PastCards);
        C("processeur : cumul et plus longue session distincts sur la fiche et dans le rapport", new[] { shown, page }.All(t => t.Contains("60 min validées au total en 30 tests, plus longue session complète 2 min") && !t.Contains("Profil approfondi réussi")));
        C("processeur : couverture identique à l'écran et dans le rapport", lines.Count >= 3 && lines.All(page.Contains));
        Close(w);

        // Journal illisible pendant le test, puis lisible à la réouverture : le résultat garde ce qu'il savait.
        dir = data();
        Store.SaveResults([new TestResult { Run = "j", Id = "cpu", Key = "cpu", Title = "Processeur", Profile = "Rapide · 2 min", Status = TestStatus.Ok, Start = DateTime.Now.AddHours(-2), Seconds = 121, Credit = 120, Cpu = sum, WindowsReadable = false, Notes = ["Journal de Windows illisible : note du test"] }]);
        w = Open(new Host(dir, _ => Short()), _ => Answer.Yes);
        page = System.Net.WebUtility.HtmlDecode(w.Compose(true));
        foreach (var e in Ui.Find<Expander>(w.PastCards).ToList()) e.IsExpanded = true;
        shown = Texts(w.PastCards);
        C("journal illisible et température absente : mêmes constats sur la ligne du test et dans le rapport", new[] { shown, page }.All(t => t.Contains("Calculs réussis · incidents Windows non vérifiables") && t.Contains("Incidents Windows : non vérifiables") && t.Contains(CpuText.NoTemperature)));
        Close(w);
    }

    static void Closing(Action<string, bool> C, Func<string> data)
    {
        foreach (bool deaf in new[] { false, true })
        {
            string dir = data();
            var host = new Host(dir, _ => new() { IgnoreStop = deaf });
            var w = Open(host, _ => Answer.Yes);
            bool closed = false;
            w.Closed += (_, _) => closed = true;
            Choose(w, "Mémoire");
            Click(w.StartButton);
            Until(() => Texts(w.RunStep).Contains("factice"));
            var sw = Stopwatch.StartNew();
            w.Close();
            C($"fermeture pendant un test{(deaf ? ", processus sourd" : "")} : l'arrêt est attendu, puis la fenêtre se ferme seule", !closed && Until(() => closed, 10));
            C($"fermeture pendant un test{(deaf ? ", processus sourd" : "")} : résultat gardé une fois, aucune trace en attente, aucun faux plantage à la réouverture ({sw.Elapsed.TotalSeconds:0.0} s)",
                Store.LoadResults() is [{ Status: TestStatus.Stopped, Errors.Count: 0 }] one && Store.RecoverInterrupted(one).Added == null && !File.Exists(Path.Combine(Store.Dir, "en-cours.json")));
        }
    }

    static void Writes(Action<string, bool> C, Func<string> data)
    {
        string dir = data(), run = Guid.NewGuid().ToString("N")[..6];
        var disk = new DiskSelfTest.SimDisk(1, "F" + run, 'T');
        var host = new Host(dir, _ => Short(), disk);
        var asked = new List<Ask>();
        var answer = Answer.No;
        var w = Open(host, a => { asked.Add(a); return a.Kind == AskKind.Write ? answer : Answer.Yes; });
        void Pick(MainWindow win)
        {
            Combo(win, "Que faire avec le disque").SelectedIndex = 1;
            Until(() => Ui.Find<ComboBox>(win.TestList).Any(c => Name(c).StartsWith("Durée de chaque test de disque", StringComparison.Ordinal)));
            Combo(win, "Durée du parcours carte mère").SelectedIndex = 1;
            Until(() => Combo(win, "Durée du parcours carte mère").SelectedIndex == 1 && win.TestList.IsLoaded, 1);
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Choose(win, "Disque", "Carte mère");
        }
        Pick(w);
        Click(w.StartButton);
        Until(() => Store.LoadResults().Count > 0 && Idle(w), 60);
        C("« Non » à l'écriture : aucun octet, aucun processus disque, le parcours carte mère se fait sans le SSD", asked.Count(a => a.Kind == AskKind.Write) == 1 && host.Sent == 0 && host.Launched.All(l => l.Kind != "disk")
            && Store.LoadResults() is [{ Id: "board", Board: { } b }] && b.Paths.Any(p => p.Name.StartsWith("SSD", StringComparison.Ordinal) && p.State == "non exercé"));
        answer = Answer.Yes;
        asked.Clear();
        Click(w.StartButton);
        Until(() => Store.LoadResults().Count >= 3 && Idle(w), 60);
        long cap = asked.Where(a => a.Kind == AskKind.Write).Sum(a => a.Cap);
        C($"« Oui » : une question, {DiskSummary.Exact(cap)} annoncés, {DiskSummary.Exact(host.Sent)} soumis en tout", asked.Count(a => a.Kind == AskKind.Write) == 1 && cap == 2L << 30 && host.Sent > 0 && host.Sent <= cap);
        Close(w);

        // Vraies boîtes de dialogue de Windows, moteur toujours factice : « Non » est le bouton par défaut, « Annuler » ne lance rien.
        dir = data();
        var real = new Host(dir, _ => Short(), new DiskSelfTest.SimDisk(1, "G" + run, 'T'));
        var win2 = Open(real, null);
        Pick(win2);
        var seen = new List<int>();
        bool stop = false;
        var presser = new Thread(() =>
        {
            // Première question (départ) acceptée si elle existe ; question d'écriture : bouton par défaut relevé, puis « Annuler ».
            nint last = 0;
            while (!Volatile.Read(ref stop))
            {
                var (h, def) = Native.Dialog();
                if (h != 0 && h != last) { last = h; lock (seen) seen.Add(def); Native.Answer(h, def == No ? Cancel : 1); }
                Thread.Sleep(20);
            }
        }) { IsBackground = true };
        presser.Start();
        Click(win2.StartButton);
        Volatile.Write(ref stop, true);
        presser.Join();
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        C("vraie question d'écriture : « Non » par défaut ; « Annuler » ne lance aucun test", seen.Count > 0 && seen[^1] == No && Store.LoadResults().Count == 0 && real.Launched.Count == 0 && real.Loads.Count == 0);
        Close(win2);
    }
}
