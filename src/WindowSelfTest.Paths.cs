// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Saumon.Core;

namespace Saumon;

/// Parcours de l'utilisateur dans la vraie fenêtre : préparation, refus, tailles d'écran, clavier, contraste, historique. Supports et processus simulés.
public static partial class WindowSelfTest
{
    public static void RunPaths(Action<string, bool> check, Action<string> note) =>
        Isolated(check, "Parcours : ", Shortcut, Values, Reference, Transitions, Writing, Resized, Followed, Prepared, FirstOpen, OneDisk, BigMachine, Screens, Running, Tools, PastActions, Contrast, (c, d) => Demos(c, d), (c, d) => Loaded(c, d, note));

    static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    static List<string> Ticked(MainWindow w) => Ui.Find<CheckBox>(w.TestList).Where(b => b.IsChecked == true).Select(Id).ToList();
    static CheckBox Box(MainWindow w, string id) => Ui.Find<CheckBox>(w.TestList).First(b => Id(b) == id);
    static string Row(MainWindow w, string id) => Texts((DependencyObject)Box(w, id).Content);
    static Button Named(DependencyObject root, string start) => Ui.Find<Button>(root).First(b => Name(b).StartsWith(start, StringComparison.Ordinal));
    static ComboBox Pick(MainWindow w, string id) => Ui.Find<ComboBox>(w.TestList).First(c => Id(c) == id);
    static IInputElement? Focused(MainWindow w) => FocusManager.GetFocusedElement(w);
    static bool Shown(FrameworkElement e) => e.IsVisible && e.ActualWidth > 0;

    /// Entièrement dans la fenêtre, donc cliquable sans défiler.
    static bool Inside(MainWindow w, FrameworkElement e)
    {
        if (!Shown(e)) return false;
        var root = (FrameworkElement)w.Content;
        var r = e.TransformToAncestor(root).TransformBounds(new Rect(e.RenderSize));
        return r.Left >= -0.5 && r.Top >= -0.5 && r.Right <= root.ActualWidth + 0.5 && r.Bottom <= root.ActualHeight + 0.5;
    }

    /// Conseil ciblé : la cible exacte est montrée, rien n'est autorisé ni changé avant l'accord, et chaque refus est expliqué.
    static void Prepared(Action<string, bool> C, Func<string> data)
    {
        string dir = data(), run = Guid.NewGuid().ToString("N")[..6];
        var disks = Twins(run);
        var host = new Host(dir, _ => Short(), disks) { Log = Trouble };
        var answer = Answer.No;
        var asked = new List<Ask>();
        var w = Open(host, a => { asked.Add(a); return a.Kind == AskKind.Write ? answer : Answer.Yes; });
        Click(w.NoneButton);
        Box(w, "Test-ram").IsChecked = true;
        var before = Ticked(w);
        w.HistoryTab.IsSelected = true;
        Pump();
        w.PastScroll.ScrollToVerticalOffset(300);
        Pump();
        double at = w.PastScroll.VerticalOffset;
        var tip = Named(w.PastCards, "Préparer le test d'intégrité de ce disque · 12 min");
        Click(tip);
        Pump();
        string facts = w.PrepTitle.Text + "\n" + Texts(w.PrepFacts);
        C("préparation : disque exact (nom, lettre, numéro, taille), opération, durée, écritures et sauvegarde annoncés avant tout lancement", Shown(w.PrepView) && facts.Contains("SSD jumeau (U:)") && facts.Contains("disque n° 2") && facts.Contains("1100 Go")
            && facts.Contains("fichier temporaire neuf") && facts.Contains("12 min") && facts.Contains("Gio") && facts.Contains("sauvegardez") && !facts.Contains("T:"));
        C("préparation : aucun droit donné, rien de lancé, la sélection n'a pas bougé, un seul bouton de lancement visible", asked.Count == 0 && host.Launched.Count + host.Loads.Count == 0 && Ticked(w).SequenceEqual(before) && !w.StartButton.IsVisible && !w.Options.IsEnabled);
        bool onBack = Focused(w) == w.PrepBack;
        Click(w.PrepBack);
        Pump();
        C("« Retour » : même onglet, même position, même sélection, réglages rendus", w.HistoryTab.IsSelected && Math.Abs(w.PastScroll.VerticalOffset - at) < 1 && Ticked(w).SequenceEqual(before) && w.Options.IsEnabled && !w.PrepView.IsVisible && w.StartButton.IsVisible);
        C("focus : sur « Retour » pendant la préparation, puis de nouveau sur le conseil d'où l'on vient", onBack && Focused(w) == tip);
        Click(tip);
        Pump();
        w.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w)!, 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        C("Échap dans la préparation : revient en arrière, ne lance rien", !w.PrepView.IsVisible && asked.Count == 0);
        Click(tip);
        Click(w.PrepStart);
        Pump();
        C("« Non » à la seule écriture demandée : « Aucun test lancé », avec la raison ; la préparation reste ouverte", Banner(w).Contains("Aucun test lancé : sans votre accord pour écrire") && w.PrepView.IsVisible && host.Launched.Count == 0 && host.Sent == 0 && Store.LoadResults().Count == 0);
        answer = Answer.Cancel;
        Click(w.PrepStart);
        Pump();
        C("« Annuler » : campagne abandonnée, dit, rien d'écrit", Banner(w).Contains("Aucun test lancé : vous avez annulé") && host.Launched.Count == 0 && host.Sent == 0);
        var write = asked.First(a => a.Kind == AskKind.Write);
        C("question d'écriture : disque physique reconnaissable, volume, durée, limite réelle et réserve", write.Text.Contains("SSD jumeau") && write.Text.Contains("disque n° 2") && write.Text.Contains(@"U:\") && write.Text.Contains("12 min") && write.Text.Contains("au plus 2 Gio") && write.Text.Contains("5 Gio laissés libres"));
        Close(w);

        // Disque en mauvais état : raison dite, consultation proposée explicitement, jamais lancée à la place en silence.
        dir = data();
        var sick = Twins("k" + run);
        sick[1] = new(2, "J2k" + run, 'U') { Info = sick[1].Info with { Nvme = new(4, 40, 100, 10, 0, 0, 0, 0) }, Id = sick[1].Id };
        host = new Host(dir, _ => Short(), sick) { Log = Trouble };
        w = Open(host, a => { asked.Add(a); return Answer.Yes; });
        asked.Clear();
        w.HistoryTab.IsSelected = true;
        Pump();
        tip = Named(w.PastCards, "Consulter l'état de ce disque");
        Click(tip);
        Pump();
        C("test d'intégrité impossible : la raison est donnée et la consultation proposée comme telle", w.PrepWhy.IsVisible && w.PrepWhy.Text.Contains("n'est pas possible sur ce disque") && Label(w.PrepStart) == "Consulter l'état sans rien écrire" && Texts(w.PrepFacts).Contains("Ce n'est pas un test d'intégrité"));
        Click(w.PrepStart);
        Until(() => Store.LoadResults().Count > 0 && Idle(w));
        C("consultation proposée puis acceptée : aucune question d'écriture, aucun processus, résultat enregistré comme consultation", asked.Count == 0 && host.Launched.Count == 0 && Store.LoadResults() is [{ Status: TestStatus.Inventory }]);
        Close(w);
    }

    static void FirstOpen(Action<string, bool> C, Func<string> data)
    {
        string dir = data();
        var blind = new GpuDevice { Id = "", Name = "Carte sans OpenCL", Available = false, Reason = "Windows la voit, OpenCL non. Réinstallez son pilote." };
        var w = Open(new Host(dir, _ => Short(), new DiskSelfTest.SimDisk(1, "P1", 'T')) { Log = _ => new() { Readable = false, ProgramsReadable = false }, Gpus = ([blind], "OpenCL ne voit aucune carte.") }, _ => Answer.Yes);
        C("premier lancement, journal illisible : dit, sans conclure à l'absence d'incident, et les tests restent possibles", w.SubHeadline.Text.Contains("journal de Windows est illisible") && w.SubHeadline.Text.Contains("absence d'information") && !w.SubHeadline.Text.Contains("Aucun incident") && w.StartButton.IsEnabled);
        C("carte sans OpenCL : raison visible, autres tests possibles", Texts(w.TestList).Contains("Réinstallez son pilote") && Texts(w.TestList).Contains("Les autres tests restent possibles"));
        C("résumé près du bouton : nombre, durée, écritures et charge combinée", Name(w.TotalTime).Contains("environ") && Recap(w).Contains("Durée totale estimée") && Recap(w).Contains("Aucun fichier de test écrit") && Recap(w).Contains("Charge combinée"));
        // Rien ne désigne un emplacement qui change avec la taille de la fenêtre, et chaque commande a un nom et un repère.
        C("aucun texte ne parle de « gauche » ou de « droite »", !System.Text.RegularExpressions.Regex.IsMatch(Texts((DependencyObject)w.Content), @"à (gauche|droite)"));
        w.HistoryTab.IsSelected = true;
        Pump();
        var controls = Ui.Find<Control>((DependencyObject)w.Content).Where(c => c is Button or CheckBox or RadioButton or ComboBox).ToList();
        C($"chaque commande a un nom pour un lecteur d'écran ({controls.Count})", controls.All(c => (Name(c) is { Length: > 0 } n ? n : c is Button b ? Label(b) : "") != ""));
        var ids = controls.Where(c => c is CheckBox or ComboBox).Select(c => Id(c)).ToList();
        C("cases et listes : repères présents, uniques, sans numéro de série", ids.All(i => i != "") && ids.Distinct().Count() == ids.Count && !ids.Any(i => i.Contains("P1")));
        Close(w);
    }

    static void OneDisk(Action<string, bool> C, Func<string> data)
    {
        string dir = data();
        var asked = new List<Ask>();
        var host = new Host(dir, _ => Short(), Twins("o" + Guid.NewGuid().ToString("N")[..4]));
        var w = Open(host, a => { asked.Add(a); return Answer.Yes; });
        Click(w.NoneButton);
        C("rien de choisi : lancement bloqué, et la façon de le débloquer est écrite", !w.StartButton.IsEnabled && Recap(w).Contains("Cochez au moins un composant"));
        Click(Named(w.Cards, "Ne choisir que ce test : Disque SSD jumeau (U:)"));
        C("« Choisir ce test seul » : un seul disque coché, rien de lancé", Ticked(w) is ["Test-disque-2"] && host.Launched.Count == 0 && asked.Count == 0 && w.StartButton.IsEnabled);
        C("consultation d'un disque : « 5 s », « Aucun fichier de test écrit », bouton qui parle de lecture", Texts(w.TotalTime) == "5 s" && Recap(w).Contains("Aucun fichier de test écrit") && Label(w.StartButton) == "Lancer la lecture");
        Click(w.StartButton);
        Until(() => Store.LoadResults().Count > 0 && Idle(w));
        C("elle se fait sans question, sans processus et sur ce disque seulement", asked.Count == 0 && host.Launched.Count + host.Loads.Count == 0 && Store.LoadResults() is [{ Status: TestStatus.Inventory } r] && r.Key.StartsWith("disk:", StringComparison.Ordinal) && r.Name.Contains("U:"));
        C("focus : sur le résultat à la fin", Focused(w) == w.Headline);
        C("après elle : jamais présentée comme un test réussi", Texts(w.NowSummary).Contains("1 consultation sans test") && !Texts(w.NowSummary).Contains("test terminé sans erreur"));
        Close(w);
    }

    static GpuDevice Gpu(string id, string name) => new() { Id = id, Name = name, Available = true, Reliable = true, Kind = "dédiée", OpenCl = "OpenCL 3.0", GlobalBytes = 8L << 30, MaxAllocBytes = 2L << 30, ComputeUnits = 8 };

    static void BigMachine(Action<string, bool> C, Func<string> data)
    {
        string dir = data(), run = Guid.NewGuid().ToString("N")[..4];
        var disks = "TUVW".Select((l, i) => new DiskSelfTest.SimDisk(i + 1, $"M{i}{run}", l)).ToArray();
        var host = new Host(dir, _ => Short(), disks) { CoreCount = 96, Gpus = ([Gpu("a1", "Carte A"), Gpu("b2", "Carte B")], "") };
        var w = Open(host, _ => Answer.Yes);
        C("deux cartes : durée par carte et total affichés", Texts(w.TestList).Contains("2 cartes × 8 min par carte = 16 min en tout"));
        C("quatre disques : un seul réglage de durée, caché tant qu'aucun n'est testé sur fichier", Ui.Find<ComboBox>(w.TestList).Count(c => Id(c) == "Duree-disque") == 1 && !Shown(Pick(w, "Duree-disque")));
        Pick(w, "Mode-disque-1").SelectedIndex = 1;
        Pick(w, "Mode-disque-3").SelectedIndex = 1;
        Pump();
        C("deux disques sur quatre en test sur fichier : le mode est propre à chaque disque, la durée visible une fois", Shown(Pick(w, "Duree-disque")) && Row(w, "Test-disque-1").Contains("3 min") && Row(w, "Test-disque-2").Contains("5 s") && Row(w, "Test-disque-3").Contains("3 min") && Recap(w).Contains("2 disques (T:, V:)") && Texts(w.WriteList).Contains($"SSD M0{run} (T:)") && Texts(w.WriteList).Contains($"SSD M2{run} (V:)"));
        // Un changement de profil met les textes à jour sans reconstruire la liste.
        var ram = Box(w, "Test-ram");
        ram.IsChecked = false;
        Pick(w, "Duree-gpu").SelectedIndex = 1;
        w.PrepareScroll.ScrollToVerticalOffset(400);
        Pump();
        double at = w.PrepareScroll.VerticalOffset;
        var gpu = Pick(w, "Duree-gpu");
        var sw = Stopwatch.StartNew();
        w.Deep.IsChecked = true;
        Pump();
        sw.Stop();
        C($"profil changé en {sw.ElapsedMilliseconds} ms : mêmes contrôles, même position, mêmes choix", ReferenceEquals(gpu, Pick(w, "Duree-gpu")) && gpu.SelectedIndex == 1 && ram.IsChecked == false && Math.Abs(w.PrepareScroll.VerticalOffset - at) < 40 && Pick(w, "Mode-disque-3").SelectedIndex == 1 && sw.ElapsedMilliseconds < 1000);
        C("durée choisie à la main : rappelée, avec un retour au profil en un clic", w.OverridePanel.Visibility == Visibility.Visible && Texts(w.OverrideText).Contains("chaque carte graphique 60 s") && Row(w, "Test-disque-1").Contains("12 min"));
        Click(w.OverrideButton);
        C("« Revenir aux durées du profil » : tout suit de nouveau le profil", w.OverridePanel.Visibility == Visibility.Collapsed && Texts(w.TestList).Contains("2 cartes × 30 min"));
        Click(w.AllButton);
        string total = Recap(w);
        Pick(w, "Duree-carte-mere").SelectedIndex = 1;
        C("parcours carte mère : préparation du fichier comprise, dite une seule fois avec sa limite", !total.Contains("préparer le fichier") && Recap(w).Split("préparer le fichier").Length == 2 && Recap(w).Contains("dont environ") && Recap(w).Contains("3 min au plus"));
        w.RunDetails.IsExpanded = true;
        C("96 cœurs : tous présents, dans une zone qui défile", w.CoreGrid.Children.Count == 96 && w.CoreGrid.Children.OfType<Border>().All(b => Name(b.Child).Contains("en attente")));
        Close(w);
    }

    /// Tailles en unités WPF : déjà corrigées de la mise à l'échelle. L'écran réel, Narrateur et le changement d'écran restent à essayer par une personne.
    static void Screens(Action<string, bool> C, Func<string> data)
    {
        string dir = data();
        var w = Open(new Host(dir, _ => Short(), new DiskSelfTest.SimDisk(1, "S1", 'T')) { Log = Trouble }, _ => Answer.Yes);
        // Largeur et hauteur moins une barre des tâches de 48 : 1 366 × 768 à 100 % et 150 %, 1 920 × 1 080 à 125 %, 3 840 × 2 160 à 200 %, puis très petit.
        foreach (var (name, width, height, compact) in new[] { ("1366×768 à 100 %", 1366d, 720d, false), ("1366×768 à 150 %", 911, 464, true), ("1920×1080 à 125 %", 1536, 816, false), ("3840×2160 à 200 %", 1920, 1032, false), ("fenêtre minimale", 480, 380, true) })
        {
            w.Width = width; w.Height = height;
            w.NowTab.IsSelected = true;
            Until(() => Math.Abs(w.ActualWidth - width) < 1 && Math.Abs(w.ActualHeight - height) < 1, 3);
            Pump();
            C($"{name} : {(compact ? "disposition compacte" : "deux colonnes")}, titre, résumé et lancement visibles sans défiler", w.Compact == compact && Inside(w, w.StartButton) && Inside(w, w.TotalTime) && Inside(w, w.Headline));
        }
        Box(w, "Test-ram").IsChecked = false;
        w.PrepareTab.IsSelected = true;
        Pump();
        C("disposition compacte : la préparation est un onglet, avec les mêmes choix", w.PrepareScroll.IsVisible && Box(w, "Test-ram").IsChecked == false);
        w.Width = 1180; w.Height = 800;
        Until(() => !w.Compact, 3);
        Pump();
        C("retour en grand : deux colonnes, choix gardés, aucun onglet vide sélectionné", !w.Compact && w.NowTab.IsSelected && w.PrepareScroll.IsVisible && Box(w, "Test-ram").IsChecked == false);
        Close(w);

        w = new MainWindow(new Host(dir, _ => Short())) { ShowActivated = false };
        w.Fit(new Size(911, 464));
        C("ouverture sur un petit écran : la fenêtre tient dans la zone de travail", w.Width <= 911 && w.Height <= 464);
        w.Close();

        // Boîtes de confirmation : sur le même petit écran, boutons toujours atteignables, « Annuler » par défaut.
        var owner = Open(new Host(data(), _ => Short()), _ => Answer.Yes);
        var c = ConfirmWindow.Build(owner, new("Titre", new string('x', 300), [.. Enumerable.Range(0, 30).Select(i => $"Conséquence {i} : " + new string('y', 80))], "Supprimer définitivement"), new Rect(0, 0, 911, 464));
        c.WindowStartupLocation = WindowStartupLocation.Manual; c.Left = c.Top = -20000; c.ShowActivated = false;
        c.Show();
        Pump();
        var buttons = Ui.Find<Button>(c).ToList();
        var cancel = buttons.Single(b => Id(b) == "ConfirmCancel");
        var go = buttons.Single(b => Id(b) == "ConfirmGo");
        var root = (FrameworkElement)c.Content;
        C("confirmation très longue sur petit écran : elle tient, les deux boutons restent visibles", c.ActualHeight <= 464 && buttons.All(b => b.TransformToAncestor(root).TransformBounds(new Rect(b.RenderSize)).Bottom <= root.ActualHeight + 0.5));
        C("confirmation : Entrée et Échap annulent, l'action a un nom explicite et n'est jamais le défaut", cancel.IsDefault && cancel.IsCancel && !go.IsDefault && !go.IsCancel && Name(go) == "Supprimer définitivement : confirmer");
        c.Close();
        Close(owner);
    }

    static void Running(Action<string, bool> C, Func<string> data)
    {
        string dir = data();
        var host = new Host(dir, _ => new());
        var w = Open(host, _ => Answer.Yes);
        w.Quick.IsChecked = true;
        Choose(w, "Processeur", "Mémoire");
        Click(w.StartButton);
        Until(() => Texts(w.RunStep).Contains("factice"));
        C("pendant un test : composant, rang, étape, suite et « Arrêter »", w.RunTitle.Text == "Processeur" && w.RunTime.Text.Contains("Test 1 sur 2") && w.RunTime.Text.Contains("restantes") && w.RunNext.Text == "Ensuite : Mémoire vive" && Inside(w, w.StopButton) && w.StopButton.IsEnabled && Focused(w) == w.StopButton);
        C("réglages et historique hors d'atteinte pendant le test", !w.Options.IsEnabled && !w.HistoryTab.IsEnabled);
        // Journal : remonter suspend le suivi ; les nouvelles lignes sont comptées, pas imposées.
        var add = typeof(MainWindow).GetMethod("AddLog", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        for (int i = 0; i < 60; i++) add.Invoke(w, ["ligne " + i]);
        Pump();
        w.Log.ScrollIntoView(w.Log.Items[0]);
        Until(() => w.LiveButton.IsVisible, 3);
        bool paused = w.LiveButton.IsVisible;
        add.Invoke(w, ["nouvelle A"]); add.Invoke(w, ["nouvelle B"]);
        Pump();
        C("journal relu plus haut : le suivi s'arrête et les nouvelles lignes sont signalées", paused && Label(w.LiveButton) == "Revenir au direct · 2 nouvelles lignes");
        Click(w.LiveButton);
        Pump();
        C("« Revenir au direct » : retour à la dernière ligne", !w.LiveButton.IsVisible);
        // Durée prévue dépassée : jamais une conclusion.
        typeof(MainWindow).GetField("_current", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(w, new TestDef("cpu", "cpu", "Processeur", "", -60, [("cpu", "")]));
        typeof(MainWindow).GetMethod("UpdateClock", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(w, null);
        C("durée prévue atteinte : fin en cours, résultat annoncé comme inconnu, plus de barre d'avancement", w.RunTime.Text.Contains("durée prévue atteinte") && w.RunTime.Text.Contains("pas encore connu") && !w.RunProgress.IsVisible);
        Click(w.StopButton);
        C("arrêt demandé : dit aussitôt, une seule demande possible", w.RunTime.Text.Contains("Arrêt demandé") && !w.StopButton.IsEnabled);
        bool closed = false;
        w.Closed += (_, _) => closed = true;
        w.Close();
        C("fermeture pendant l'arrêt : annoncée, attendue, puis la fenêtre se ferme", !closed && w.RunTime.Text.Contains("se fermera ensuite") && Until(() => closed, 10));

        // Arrêt volontaire : distingué d'une coupure, et l'état final se lit en tête.
        w = Open(new Host(data(), _ => new()), _ => Answer.Yes);
        Choose(w, "Processeur", "Mémoire");
        Click(w.StartButton);
        Until(() => Texts(w.RunStep).Contains("factice"));
        Click(w.StopButton);
        Until(() => Idle(w));
        C("après un arrêt volontaire : couverture réelle affichée, aucune conclusion de réussite", w.SubHeadline.Text.Contains("0 sur 2 tests choisis") && w.SubHeadline.Text.Contains("arrêté à votre demande") && Texts(w.NowSummary).Contains("arrêté à votre demande"));
        Close(w);
    }

    /// Outils de Windows : but et effet dits avant, refus compris après. Une information n'efface pas une alerte.
    static void Tools(Action<string, bool> C, Func<string> data)
    {
        string dir = data();
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Store.Dir).FullName, "resultats.json"), "{ illisible");
        var host = new ToolHost(dir, new DiskSelfTest.SimDisk(2, "Z1", 'U')) { Log = Trouble };
        var asked = new List<Confirm>();
        bool yes = false;
        var w = Open(host, _ => Answer.Yes, c => { asked.Add(c); return yes; });
        C("historique illisible : alerte visible à l'ouverture", Banner(w).Contains("L'historique des tests est illisible"));
        w.HistoryTab.IsSelected = true;
        Pump();
        var chk = Ui.Find<Button>(w.PastCards).First(b => Label(b) == "Vérifier U:");
        Click(chk);
        C($"« {Label(chk)} » : but, portée et effet dits avant ; « Annuler » ne lance rien", asked is [{ Message.Length: > 60 }] && asked[0].Details.Any(d => d.Contains("autorisation")) && host.Tried == 0);
        yes = true;
        Click(chk);
        Pump();
        C("autorisation de Windows refusée : dit clairement, l'alerte plus grave reste en tête", host.Tried == 1 && Banner(w).Contains("autorisation refusée, rien n'a été lancé") && Banner(w).StartsWith("▲ Alerte. L'historique des tests est illisible", StringComparison.Ordinal));
        Click(Named(w.Notices, "Fermer ce message : information"));
        C("fermer une information laisse l'alerte", Banner(w).Contains("illisible") && !Banner(w).Contains("autorisation refusée"));
        Choose(w, "Mémoire");
        Click(w.StartButton);
        Until(() => !w.StartButton.IsVisible);
        C("lancer un test ne fait pas disparaître l'alerte", Banner(w).Contains("L'historique des tests est illisible"));
        Until(() => Idle(w));
        Close(w);
    }

    sealed class ToolHost(string dir, params DiskSelfTest.SimDisk[] disks) : Host(dir, _ => Short(), disks)
    {
        public int Tried;
        public override Process? Open(ProcessStartInfo what) { Tried++; throw new Win32Exception(1223); }
    }

    static void PastActions(Action<string, bool> C, Func<string> data)
    {
        string dir = data();
        Store.SaveResults([new() { Id = "ram", Key = "ram", Title = "Mémoire vive", Status = TestStatus.Ok, Start = DateTime.Now.AddDays(-2), Seconds = 60, Planned = 60 }, new() { Id = "cpu", Key = "cpu", Title = "Processeur", Status = TestStatus.Ok, Start = DateTime.Now.AddDays(-1), Seconds = 60, Planned = 60 }]);
        var asked = new List<Confirm>();
        bool yes = false;
        var w = Open(new Host(dir, _ => Short(), new DiskSelfTest.SimDisk(2, "Y1", 'U')) { Log = Trouble }, _ => Answer.Yes, c => { asked.Add(c); return yes; });
        w.HistoryTab.IsSelected = true;
        Pump();
        C("historique : les faits passés portent leur date et leur portée", Texts(w.PastSummary).Contains($"Relevé le {DateTime.Now.AddDays(-1):dd/MM/yyyy}") && Texts(w.PastSummary).Contains("2 tests conservés"));
        C("réinitialiser, exporter et supprimer : trois zones, effet écrit à côté, suppression en dernier", w.ResetNote.Text.Contains("Annulable") && w.ReportNote.Text.Contains("jamais envoyée") && w.ClearNote.Text.Contains("2 résultats de test") && w.ClearNote.Text.Contains("sans retour possible")
            && w.ClearPanel.TranslatePoint(new(), w.PastCards).Y > 0 && w.ResetButton.TranslatePoint(new(), w.PastCards).Y < 0);
        Click(w.ResetButton);
        C("réinitialisation annulée : rien ne change", asked.Count == 1 && w.PeriodPanel.Visibility == Visibility.Collapsed);
        yes = true;
        Click(w.ResetButton);
        Until(() => w.PeriodPanel.Visibility == Visibility.Visible);
        C("réinitialisation confirmée : période affichée, annulation juste à côté, tests conservés", w.PeriodText.Text.Contains("Nouvelle période depuis le") && Shown(w.UndoButton) && Store.LoadResults().Count == 2);
        Click(w.UndoButton);
        Until(() => w.PeriodPanel.Visibility == Visibility.Collapsed);
        C("annulation : la période d'avant revient", w.PeriodPanel.Visibility == Visibility.Collapsed && Texts(w.PastSummary).Contains("Relevé le"));
        asked.Clear();
        Click(Named(w.PastCards, "Déclarer une réparation : Disque"));
        Until(() => Store.LoadRepairs().Count == 1);
        Pump();
        C("réparation : date retenue et retour en arrière expliqués avant, puis annulable depuis l'historique", asked is [{ } r] && r.Details.Any(d => d.Contains("Date retenue")) && r.Details.Any(d => d.Contains("Annuler cette réparation")) && Until(() => Ui.Find<Button>(w.PastCards).Any(b => Label(b) == "Annuler cette réparation"), 5));
        Click(Ui.Find<Button>(w.PastCards).First(b => Label(b) == "Annuler cette réparation"));
        Until(() => Store.LoadRepairs().Count == 0);
        Pump();
        yes = false; asked.Clear();
        Click(Ui.Find<Button>(w.PastCards).First(b => Label(b) == "Supprimer…"));
        C("supprimer un seul test : confirmation demandée, « Annuler » garde tout", asked.Count == 1 && Store.LoadResults().Count == 2);
        Click(w.ClearButton);
        C("suppression définitive : nombre et permanence dits, « Annuler » garde tout", asked.Count == 2 && asked[1].Details[0].Contains("2 résultats de test seront supprimés définitivement") && Store.LoadResults().Count == 2);
        yes = true;
        Click(w.ClearButton);
        Until(() => Store.LoadResults().Count == 0);
        Until(() => w.ClearPanel.Visibility == Visibility.Collapsed, 5);
        C("suppression confirmée : tests effacés, la zone disparaît quand il n'y a plus rien", Store.LoadResults().Count == 0 && w.ClearPanel.Visibility == Visibility.Collapsed);
        Close(w);
    }

    static double Lum(Color c)
    {
        static double F(byte v) { double x = v / 255.0; return x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
        return 0.2126 * F(c.R) + 0.7152 * F(c.G) + 0.0722 * F(c.B);
    }
    static double Ratio(Color a, Color b) { double x = Lum(a), y = Lum(b); return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05); }

    static void Contrast(Action<string, bool> C, Func<string> data)
    {
        var r = System.Windows.Application.Current.Resources;
        Color Of(string key) => ((SolidColorBrush)r[key]).Color;
        (string Ink, string On)[] pairs = [.. new[] { "Ink", "Muted", "Accent", "Faulty", "Suspect", "Watch", "Clean" }.SelectMany(i => new[] { (i, "Bg"), (i, "Panel") }), ("OnAccent", "Accent"), ("OnAccent", "AccentHover"), ("AlertInk", "AlertBg"), ("CoreOkInk", "CoreOk"), ("CoreErrorInk", "CoreError"), ("Muted", "CoreIdle"), ("Accent", "Line")];
        var weak = pairs.Where(p => Ratio(Of(p.Ink), Of(p.On)) < (p.On == "Line" ? 3 : 4.5)).ToList();
        C($"contraste calculé : 4,5 au moins pour chaque texte ({pairs.Length} couples, le plus faible à {pairs.Where(p => p.On != "Line").Min(p => Ratio(Of(p.Ink), Of(p.On))):0.0})" + string.Concat(weak.Select(p => $" [{p.Ink} sur {p.On}]")), weak.Count == 0);
        var own = Of("Bg");
        Theme.Apply(r, true);
        bool high = Of("Bg") == SystemColors.WindowColor && Of("Ink") == SystemColors.WindowTextColor && Of("Accent") == SystemColors.HighlightColor && Of("OnAccent") == SystemColors.HighlightTextColor;
        Theme.Apply(r, false);
        C("contraste élevé de Windows : ses couleurs remplacent celles de l'application, puis reviennent", high && Of("Bg") == own);
    }

    /// Démonstrations dans la vraie fenêtre : fait, précaution, limites. Données fictives.
    static void Demos(Action<string, bool> C, Func<string> data)
    {
        MainWindow Show(string page)
        {
            string dir = data();
            var c = DemoReports.Cases(DateTime.Now).First(x => x.Name.StartsWith(page, StringComparison.Ordinal));
            Store.SaveResults(c.Results);
            if (c.Period.File.Resets.Count > 0) Store.SavePeriod(c.Period.File);
            var w = new MainWindow(new DemoHost(c, dir), _ => Answer.No, _ => false) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowInTaskbar = false, ShowActivated = false };
            w.Show();
            Until(() => w.ResetButton.IsEnabled);
            w.HistoryTab.IsSelected = true;
            Pump();
            return w;
        }
        foreach (var (page, fact, first, also) in new[]
        {
            ("2-", "Un risque est signalé sur le disque D:", "sauvegardez", "Le PC s'est arrêté pendant le test"), ("3-", "disque", "sauvegardez", "Processeur"), ("5b", "la donnée relue diffère", "Sauvegardez vos fichiers importants avant de solliciter", ""),
            ("8", "Le disque C: a cessé de répondre. La cause reste à vérifier.", "sauvegardez vos fichiers importants avant de relancer des tests", "graphique"), ("9", "ont planté", "Mettez à jour", ""),
        })
        {
            var w = Show(page);
            string top = Texts(w.PastSummary);
            string where = Texts((DependencyObject)Ui.Find<TextBlock>(w.PastSummary).First(t => Id(t) == "PastFirst"));
            C($"démonstration {page.TrimEnd('-')} : « {w.PastFact.Text} »", w.PastFact.Text.Contains(fact, StringComparison.OrdinalIgnoreCase) && where.Contains(first, StringComparison.OrdinalIgnoreCase) && top.Contains(also, StringComparison.OrdinalIgnoreCase)
                && new[] { "Exécution", "Couverture", "Preuve", "Portée" }.All(top.Contains) && !System.Text.RegularExpressions.Regex.IsMatch(top, @"score|\d %"));
            string html = System.Net.WebUtility.HtmlDecode(w.Compose(true));
            C($"démonstration {page.TrimEnd('-')} : même fait et même priorité dans le rapport", html.Contains(w.PastFact.Text) && html.Contains(where.TrimStart('➜', ' ')) && html.IndexOf(w.PastFact.Text, StringComparison.Ordinal) < html.IndexOf("Couverture", StringComparison.Ordinal));
            if (page == "8")
            {
                C("gel en jeu : dès l'ouverture, les incidents passent avant une nouvelle charge", w.Kicker.Visibility == Visibility.Visible && w.Headline.Text.Contains("disque C:") && w.SubHeadline.Text.Contains("sauvegardez") && w.LookButton.Visibility == Visibility.Visible && w.StartButton.ReadLocalValue(FrameworkElement.StyleProperty) == DependencyProperty.UnsetValue);
                Click(Named(w.PastSummary, "Voir les incidents"));
                Pump();
                C("gel en jeu : incidents et preuves à deux actions du résumé", w.PastScroll.VerticalOffset > 0 && Ui.Find<Expander>(w.PastCards).Any(e => e.Header as string == "Voir les preuves"));
            }
            Close(w);
        }
        var after = Show("1b");
        C("démonstration 1b : l'exception des alertes logicielles est écrite, l'annulation est à côté de la période", Texts(after.PastSummary).Contains("Les alertes de pilotes et de logiciels restent comptées") && Shown(after.UndoButton));
        Close(after);
    }

    /// 200 tests enregistrés : ouverture de l'onglet et rapports. Les temps mesurés ici dépendent de ce PC.
    static void Loaded(Action<string, bool> C, Func<string> data, Action<string> note)
    {
        string dir = data();
        Store.SaveResults([.. Enumerable.Range(0, 200).Select(i => new TestResult
        {
            Id = i % 2 == 0 ? "ram" : "cpu", Key = i % 2 == 0 ? "ram" : "cpu", Title = i % 2 == 0 ? "Mémoire vive" : "Processeur", Status = i % 9 == 0 ? TestStatus.Errors : TestStatus.Ok, Start = DateTime.Now.AddDays(-50).AddHours(i * 5), Seconds = 700, Planned = 720,
            Notes = [.. Enumerable.Range(0, 6).Select(n => $"Note {n} du test {i} : texte assez long pour occuper une ligne entière de la fenêtre.")],
            Errors = i % 9 == 0 ? [new(i % 2 == 0 ? "ram" : "cpu", $"Écart relevé n° {i}")] : [],
        })]);
        var w = Open(new Host(dir, _ => Short(), new DiskSelfTest.SimDisk(2, "L1", 'U')) { Log = Trouble }, _ => Answer.Yes);
        var sw = Stopwatch.StartNew();
        w.HistoryTab.IsSelected = true;
        Pump();
        long tab = sw.ElapsedMilliseconds;
        int rows = Ui.Find<Button>(w.PastCards).Count(b => Label(b) == "Supprimer…");
        var more = Ui.Find<Button>(w.PastCards).Single(b => Id(b) == "PastMore");
        C($"200 tests : {rows} lignes d'emblée, le reste annoncé et à la demande", rows == MainWindow.FirstRows && Label(more) == "Afficher 50 éléments plus anciens (170 restants)");
        long all = 0;
        int clicks = 0;
        while (Ui.Find<Button>(w.PastCards).FirstOrDefault(b => Id(b) == "PastMore") is { } next && clicks++ < 10)
        {
            sw.Restart();
            Click(next);
            Pump();
            all = Math.Max(all, sw.ElapsedMilliseconds);
        }
        C("les plus anciens s'affichent tous", Ui.Find<Button>(w.PastCards).Count(b => Label(b) == "Supprimer…") == 200);
        sw.Restart();
        string full = System.Net.WebUtility.HtmlDecode(w.Compose(true));
        long report = sw.ElapsedMilliseconds;
        string now = System.Net.WebUtility.HtmlDecode(w.Compose(false));
        C("deux rapports, deux portées : la session ne reprend pas les anciens tests, le complet les compte tous", full.Contains("200 tests conservés") && !now.Contains("200 tests") && now.Contains("Session en cours") && !full.Contains(Environment.UserName + "\\"));
        note($"200 tests : onglet en {tab} ms, 50 lignes de plus en {all} ms au pire, rapport complet en {report} ms.");
        C("aucune attente longue : onglet, suite et rapport en moins de 2 s", tab < 2000 && all < 2000 && report < 2000);
        Close(w);
    }
}
