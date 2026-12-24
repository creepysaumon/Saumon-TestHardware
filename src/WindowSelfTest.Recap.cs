// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Saumon.Core;

namespace Saumon;

/// Lisibilité de la préparation : valeurs du récapitulatif, puis place réellement occupée après la mise en page. Machine fictive, aucune charge.
public static partial class WindowSelfTest
{
    /// Lignes visibles du récapitulatif, dans l'ordre de lecture.
    static string Recap(MainWindow w) => string.Join("\n", Ui.Find<TextBlock>(w.Recap).Where(t => t.IsVisible).Select(Texts));

    static MainWindow OpenReference(string dir, Func<Ask, Answer>? ask = null, DemoReports.Case? c = null, Core.Updates.UpdateService? updates = null)
    {
        var w = new MainWindow(new DemoHost(c ?? DemoReports.Reference(DateTime.Now), dir) { Cards = DemoReports.ReferenceCards }, ask ?? (_ => Answer.Yes), _ => false, updates)
        { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowInTaskbar = false, ShowActivated = false };
        w.Show();
        Until(() => w.ResetButton.IsEnabled);
        Box(w, "Test-board").IsChecked = false;
        Pump();
        return w;
    }

    static void Resize(MainWindow w, double width, double height)
    {
        w.Width = width; w.Height = height;
        Until(() => Math.Abs(w.ActualWidth - width) < 1 && Math.Abs(w.ActualHeight - height) < 1, 3);
        Pump();
    }

    static Rect Place(MainWindow w, FrameworkElement e) => e.TransformToAncestor((FrameworkElement)w.Content).TransformBounds(new Rect(e.RenderSize));

    /// Ce qui empêche de lire la barre, mesuré après la mise en page ; vide si tout est lisible. Une visibilité ne prouve rien à elle seule.
    static string Unreadable(MainWindow w)
    {
        var bad = new List<string>();
        var button = w.StopButton.IsVisible ? w.StopButton : w.StartButton;
        var lines = Ui.Find<TextBlock>(w.Recap).Where(t => t.IsVisible && !w.WriteScroll.IsAncestorOf(t) && t.Parent is not ButtonBase).Cast<FrameworkElement>().ToList();
        if (w.WriteButton.IsVisible) lines.Add(w.WriteButton);
        if (button.IsVisible && !Inside(w, button)) bad.Add("bouton hors de la fenêtre");
        foreach (var e in lines)
        {
            string name = e is TextBlock { Text: var t } ? t : "détail";
            if (!Inside(w, e)) bad.Add($"« {name} » hors de la fenêtre");
            if (LayoutInformation.GetLayoutClip(e) != null) bad.Add($"« {name} » coupé");
            if (button.IsVisible && Overlap(Place(w, e), Place(w, button))) bad.Add($"« {name} » sous le bouton");
            if (w.PrepareScroll.IsVisible && Overlap(Place(w, e), Place(w, w.PrepareScroll))) bad.Add($"« {name} » sur les réglages");
        }
        for (int i = 0; i < lines.Count; i++) for (int j = i + 1; j < lines.Count; j++) if (Overlap(Place(w, lines[i]), Place(w, lines[j]))) bad.Add($"lignes {i + 1} et {j + 1} superposées");
        // Une seule ligne pour la valeur : un nombre n'est jamais séparé de son unité.
        if (w.TotalTime.IsVisible && w.TotalTime.ActualHeight > w.TotalTime.FontSize * 1.8) bad.Add("durée sur deux lignes");
        return string.Join(", ", bad);

        static bool Overlap(Rect a, Rect b) { a.Intersect(b); return !a.IsEmpty && a.Width > 1 && a.Height > 1; }
    }

    /// Un seul calcul du plan : pluriels, unités, plafonds et nuances, sans fenêtre.
    static void Values(Action<string, bool> C, Func<string> data)
    {
        var sys = DemoReports.Reference(DateTime.Now).Sys;
        sys.GpuCards = DemoReports.ReferenceCards;
        PlanSummary Of(Func<TestDef, bool> which, Depth d = Depth.Standard, int? cpu = null, int board = 0, params int[] write)
            => PlanSummary.Of([.. TestDef.Plan(sys, d, cpu, diskLevels: write.ToDictionary(i => sys.Disks[i].Key, _ => DiskLevel.File), boardSeconds: board).Where(which)], sys.Disks);
        bool Disk(TestDef t) => t.Key.StartsWith("disk:", StringComparison.Ordinal);

        var p = Of(t => t.Id != "board");
        C($"référence : {p.Time}, {p.Counts}", p is { Tests: 5, Reads: 3, Writes.Count: 0, Time: "46\u00A0min", Counts: "5 tests et 3 consultations", Written: "Aucun fichier de test écrit", Load: "Charge combinée · processeur, mémoire et carte graphique", Extra: "" });
        C("rien de choisi : aucune durée, aucun nombre", Of(_ => false) is { Empty: true, Spoken: "Aucun test sélectionné" });
        C("une consultation : 5 s, jamais « 0 min », au singulier", Of(t => t.Key == sys.Disks[1].Key) is { Time: "5\u00A0s", Counts: "1 consultation", Load: "" });
        C("plusieurs consultations : 5 s en tout, pas 5 s chacune", Of(Disk) is { Time: "5\u00A0s", Counts: "3 consultations" });
        C("un seul test : pas de charge combinée annoncée", Of(t => t.Id == "cpu") is { Time: "12\u00A0min", Counts: "1 test", Load: "" });
        C("plus d'une heure : heures et minutes, chaque nombre avec son unité", Of(t => t.Id != "board", cpu: 3600).Time == "1\u00A0h\u00A034\u00A0min" && Of(t => t.Id != "board", Depth.Deep).Time == "4\u00A0h" && PlanText.Length(3900) == "1 h 05 min");
        var one = Of(t => t.Id != "board", write: 1);
        C($"écriture sur un disque : « {one.Written} »", PlanText.Tie("Écriture de test sur KINGSTON SNVS2000G (D:), au plus 8 Gio, après votre accord") == one.Written && one is { Tests: 6, Reads: 2 });
        var two = Of(_ => true, board: 120, write: [0, 1]);
        C($"deux disques et la carte mère : « {two.Written} », préparation comprise, avec sa limite", two.Written.Contains("2 disques (C:, D:)") && two.Written.Contains("16\u00A0Gio en tout") && two.Writes.Count == 2 && two.Extra.Contains("dont environ 30\u00A0s") && two.Extra.Contains("3\u00A0min au plus") && two.Load.Contains("carte graphique ; chemins de la carte mère"));
        C("parcours carte mère seul : le disque de préparation est annoncé, avec son propre plafond", Of(t => t.Id == "board", board: 120, write: 1) is { Writes: [{ Cap: 2L << 30 }] });
    }

    static void Reference(Action<string, bool> C, Func<string> data)
    {
        string dir = data();
        var site = new UpdateSelfTest.Site(dir);
        Environment.SetEnvironmentVariable("SAUMON_DATA", Path.Combine(dir, "vide"));
        var w = OpenReference(dir, updates: site.Service());
        // Dimensions de fenêtre en unités WPF. Entre parenthèses : l'écran et l'échelle de Windows qui y conduisent, barre des tâches déduite.
        foreach (var (name, width, height) in new[]
        {
            ("grande fenêtre", 1900d, 1000d), ("fenêtre habituelle", 1180, 800), ("1366×768", 1366, 768), ("1366×720 (1366×768 à 100 %)", 1366, 720), ("1280×672 (1920×1080 à 150 %)", 1280, 672), ("1920×1032 (3840×2160 à 200 %)", 1920, 1032),
            ("juste au-dessus des seuils", 900, 600), ("largeur juste dessous", 899, 700), ("hauteur juste dessous", 1180, 599), ("911×464 (1366×768 à 150 %)", 911, 464), ("960×492 (1920×1080 à 200 %)", 960, 492), ("fenêtre minimale", 480, 380),
        })
        {
            Resize(w, width, height);
            if (w.Compact) w.PrepareTab.IsSelected = true;
            Pump();
            w.PrepareScroll.ScrollToTop(); Pump();
            string top = Unreadable(w), said = Recap(w);
            w.PrepareScroll.ScrollToBottom(); Pump();
            string bottom = Unreadable(w);
            var side = w.SideColumn.ActualWidth;
            C($"{name} : « 46 min » entier et lisible en haut comme en bas des réglages{(w.Compact ? "" : $" (colonne de {side:0})")}{(top + bottom == "" ? "" : $" [{top} ; {bottom}]")}",
                top == "" && bottom == "" && Texts(w.TotalTime) == "46 min" && said.Contains("5 tests et 3 consultations") && said.Contains("Aucun fichier de test écrit") && Recap(w) == said && w.PrepareScroll.ActualHeight >= 100
                && w.Compact == (width < 900 || height < 600) && (w.Compact || side is >= 360 and <= 420));
            w.NowTab.IsSelected = true;
            Pump();
            C($"{name} : le fait matériel et la première précaution se lisent sans défiler", Inside(w, w.Kicker) && Inside(w, w.Headline) && Inside(w, w.SubHeadline) && w.Headline.Text.Contains("problème d'écriture sur le disque D: (KINGSTON SNVS2000G)") && w.SubHeadline.Text.Contains("sauvegardez vos fichiers importants")
                && Place(w, w.SubHeadline).Bottom <= (w.Compact ? Place(w, w.CompactFoot).Top : double.MaxValue) && !w.Headline.Text.Contains("défectueu"));
        }
        Resize(w, 1180, 800);
        double narrow = w.SideColumn.ActualWidth;
        Resize(w, 1270, 800);
        double middle = w.SideColumn.ActualWidth;
        Resize(w, 1900, 1000);
        C($"colonne : {narrow:0}, puis {middle:0}, puis {w.SideColumn.ActualWidth:0}, sans changer de disposition", narrow == 360 && middle > 360 && middle < 420 && w.SideColumn.ActualWidth == 420);
        C("durée : la plus grande valeur de la barre, nom accessible complet", w.TotalTime.FontSize is >= 20 and <= 22 && Ui.Find<TextBlock>(w.Recap).All(t => t == w.TotalTime || t.FontSize <= 15) && Name(w.TotalTime) == "Durée totale estimée : environ 46\u00A0min" && System.Windows.Automation.AutomationProperties.GetHelpText(w.StartButton).Contains("46\u00A0min. 5 tests et 3 consultations. Aucun fichier de test écrit"));
        C("alerte et question de mise à jour ensemble : l'alerte d'abord, chaque action atteignable", Shown(w.UpdateCard) && Place(w, w.UpdateCard).Top > Place(w, w.LookButton).Bottom && new[] { w.LookButton, w.StartButton, CardButton(w, "UpdateYes")!, CardButton(w, "UpdateNo")! }.All(b => Inside(w, b)));
        C("« Voir les faits déjà relevés » garde l'avantage sur « Lancer les tests »", w.LookButton.Background is System.Windows.Media.SolidColorBrush { Color: var hot } && hot == ((System.Windows.Media.SolidColorBrush)w.FindResource("Accent")).Color && w.StartButton.ReadLocalValue(FrameworkElement.StyleProperty) == DependencyProperty.UnsetValue && w.StartButton.IsEnabled);
        var picks = Ui.Find<Button>(w.Cards).Where(b => Label(b) == "Choisir ce test seul").ToList();
        double far = picks.Max(b => Place(w, b).Left - Place(w, (FrameworkElement)((DockPanel)b.Parent).Children[1]).Left);
        C($"grand écran : chaque bouton à {far:0} unités au plus du début du nom, et il nomme sa cible", picks.Count == 8 && far < 720 && picks.All(b => Name(b).StartsWith("Ne choisir que ce test : ", StringComparison.Ordinal) && Name(b).Length > 30));
        var mark = (Border)w.NowTab.Template.FindName("Mark", w.NowTab);
        var other = (Border)w.HistoryTab.Template.FindName("Mark", w.HistoryTab);
        C("onglet choisi : un trait en plus de la couleur du texte", ((System.Windows.Media.SolidColorBrush)mark.Background).Color.A == 255 && ((System.Windows.Media.SolidColorBrush)other.Background).Color.A == 0 && w.Headline.FontWeight == FontWeights.SemiBold && w.PastSub.FontWeight == FontWeights.Normal);
        Close(w);
    }

    /// Chaque changement se lit aussitôt : aucune attente entre l'action et la vérification.
    static void Transitions(Action<string, bool> C, Func<string> data)
    {
        string dir = data();
        var w = OpenReference(dir);
        string T() => Texts(w.TotalTime);
        Click(w.NoneButton);
        C("rien de choisi : « Aucun test sélectionné », aucune ancienne durée, lancement bloqué", Recap(w).StartsWith("Aucun test sélectionné\nCochez", StringComparison.Ordinal) && !Shown(w.TotalTime) && T() == "" && Name(w.TotalTime) == "" && !w.StartButton.IsEnabled);
        Box(w, "Test-disque-2").IsChecked = true;
        C("une consultation : 5 s, au singulier", T() == "5 s" && w.TotalTime.Visibility == Visibility.Visible && Texts(w.TotalCount) == "1 consultation" && Label(w.StartButton) == "Lancer la lecture" && w.StartButton.IsEnabled);
        Box(w, "Test-disque-1").IsChecked = true;
        C("deux consultations : 5 s, au pluriel", T() == "5 s" && Texts(w.TotalCount) == "2 consultations");
        Box(w, "Test-cpu").IsChecked = true;
        C("un test ajouté : 12 min, « 1 test et 2 consultations »", T() == "12 min" && Texts(w.TotalCount) == "1 test et 2 consultations" && Label(w.StartButton) == "Lancer les tests");
        Click(w.AllButton); Box(w, "Test-board").IsChecked = false;
        Pick(w, "Duree-cpu").SelectedIndex = Pick(w, "Duree-cpu").Items.Count - 1;
        C("durée du processeur portée à une heure : « 1 h 34 min », les autres choix ne bougent pas", T() == "1 h 34 min" && Row(w, "Test-ram").Contains("12 min") && Box(w, "Test-board").IsChecked == false);
        w.Quick.IsChecked = true;
        C("profil rapide : la durée choisie à la main est gardée dans le total", T() == "1 h 04 min");
        Click(w.OverrideButton);
        C("retour aux durées du profil", T() == "6 min");
        w.Standard.IsChecked = true;
        Pick(w, "Carte").SelectedIndex = 1;
        C("une seule carte graphique : son test seul compte", T() == "38 min" && Texts(w.TotalCount) == "4 tests et 3 consultations");
        Pick(w, "Duree-gpu").SelectedIndex = 1;
        C("durée par carte : 60 s", T() == "31 min");
        Pick(w, "Carte").SelectedIndex = 0; Pick(w, "Duree-gpu").SelectedIndex = 0;
        C("toutes les cartes, durée du profil : retour à 46 min", T() == "46 min");
        Click(Named(w.Cards, "Ne choisir que ce test : Disque KINGSTON"));
        C("« Choisir ce test seul » : récapitulatif à jour, rien de lancé", T() == "5 s" && Ticked(w) is ["Test-disque-2"] && !w.StopButton.IsVisible);
        Close(w);
    }

    static void Writing(Action<string, bool> C, Func<string> data)
    {
        string dir = data();
        var asked = new List<Ask>();
        var c = DemoReports.Reference(DateTime.Now);
        c.Sys.Disks[2] = c.Sys.Disks[2] with { Model = "WD_BLACK SN850X HS 2000GB édition longue référence WDS200T2XHE-00BCA0" };
        var w = OpenReference(dir, a => { asked.Add(a); return Answer.Cancel; }, c);
        int Rank(UIElement e) => w.Recap.Children.IndexOf(e);
        C("lecture seule : « Aucun fichier de test écrit », pas de détail", Texts(w.TotalWrites) == "Aucun fichier de test écrit" && !Shown(w.WriteDetail) && Rank(w.TotalCount) < Rank(w.TotalWrites));
        foreach (var (width, height) in new[] { (1180d, 800d), (480, 380), (900, 600) })
        {
            string at = $"{width:0}×{height:0}";
            Resize(w, width, height);
            Pick(w, "Mode-disque-2").SelectedIndex = 1;
            string now = Recap(w);
            Pump();
            string bad = Unreadable(w);
            C($"{at}, écriture sur D: : cible, plafond et accord juste après la durée{(bad == "" ? "" : $" [{bad}]")}", bad == "" && now.StartsWith("Durée totale estimée\n49 min\nÉcriture de test sur KINGSTON SNVS2000G (D:), au plus 8 Gio, après votre accord", StringComparison.Ordinal) && !now.Contains("Aucun fichier") && w.TotalWrites.FontWeight == FontWeights.SemiBold);
            Pick(w, "Mode-disque-2").SelectedIndex = 0; Pick(w, "Mode-disque-3").SelectedIndex = 1;
            Pump();
            bad = Unreadable(w);
            C($"{at}, disque à longue référence : le récapitulatif tient{(bad == "" ? "" : $" [{bad}]")}", bad == "" && Recap(w).Contains("WDS200T2XHE") && w.PrepareScroll.ScrollableWidth == 0);
            Pick(w, "Mode-disque-2").SelectedIndex = 1;
            Pump();
            Click(w.WriteButton);
            Pump();
            bad = Unreadable(w);
            C($"{at}, deux disques : total, puis détail de chacun en un geste{(bad == "" ? "" : $" [{bad}]")}", bad == "" && Recap(w).Contains("2 disques (D:, E:), au plus 16 Gio en tout, après votre accord pour chacun") && Inside(w, w.WriteScroll) && w.WriteButton.Focusable && Name(w.WriteButton).Contains("Masquer")
                && Texts(w.WriteList).Contains(@"KINGSTON SNVS2000G (D:), disque n° 1 : au plus 8 Gio dans D:\") && Texts(w.WriteList).Contains("disque n° 2") && Row(w, "Test-disque-2").Contains("8 Gio") && Row(w, "Test-disque-1").Contains("5 s"));
            C($"{at}, détail ouvert : le contenu principal reste consultable ({w.Tabs.ActualHeight:0})", w.Tabs.ActualHeight >= 100);
            Click(w.WriteButton);
            Pick(w, "Mode-disque-2").SelectedIndex = 0; Pick(w, "Mode-disque-3").SelectedIndex = 0;
            Pump();
            C($"{at}, retour en lecture seule : plus aucune trace d'écriture, ordre rétabli", Recap(w).Contains("Aucun fichier de test écrit") && !Recap(w).Contains("Gio") && Texts(w.TotalTime) == "46 min" && !Shown(w.WriteDetail) && Rank(w.TotalCount) < Rank(w.TotalWrites));
        }
        C("changer de mode ne demande ni ne donne aucune autorisation", asked.Count == 0 && !w.StopButton.IsVisible);
        Close(w);
    }

    static void Resized(Action<string, bool> C, Func<string> data)
    {
        string dir = data();
        var w = OpenReference(dir);
        Box(w, "Test-ram").IsChecked = false;
        Pick(w, "Duree-gpu").SelectedIndex = 1;
        var box = Box(w, "Test-disque-1");
        box.BringIntoView(); Pump();
        box.Focus(); Pump();
        double at = w.PrepareScroll.VerticalOffset;
        string before = Recap(w), ticked = string.Join(",", Ticked(w));
        bool same = true, one = true;
        string bad = "";
        foreach (var (width, height) in new[] { (899d, 800d), (480, 380), (900, 600), (1180, 599), (1180, 800) })
        {
            Resize(w, width, height);
            Pump();
            same &= Texts(w.TotalTime) == before.Split('\n')[1] && string.Join(",", Ticked(w)) == ticked && Pick(w, "Duree-gpu").SelectedIndex == 1 && w.PrepareScroll.IsVisible;
            one &= (w.SideFoot.Child == null) != (w.CompactFoot.Child == null) && Ui.Find<Button>((DependencyObject)w.Content).Count(b => b.IsVisible && Label(b) == "Lancer les tests") == 1;
            bad += Unreadable(w);
        }
        C($"aller-retour de taille pendant la préparation : mêmes choix, réglages toujours affichés, aucune ligne coupée{(bad == "" ? "" : $" [{bad}]")}", same && bad == "");
        C("une seule barre à la fois, un seul bouton de lancement", one);
        C($"focus et défilement gardés (de {at:0} à {w.PrepareScroll.VerticalOffset:0})", Focused(w) == box && at > 0 && Math.Abs(w.PrepareScroll.VerticalOffset - at) < 60 && Recap(w) == before);
        Close(w);
    }

    /// Du choix à l'historique : durée prévue, temps restant de la session et temps de l'étape restent trois choses différentes.
    static void Followed(Action<string, bool> C, Func<string> data)
    {
        string dir = data();
        var w = OpenReference(dir);
        string before = Recap(w);
        Click(w.StartButton);
        Until(() => Texts(w.RunStep).Contains("factice"));
        Pump();
        C("pendant la session : « Durée prévue 46 min », sans être confondue avec le temps restant", Recap(w).StartsWith("Durée prévue\n46 min\n5 tests et 3 consultations\nAucun fichier de test écrit", StringComparison.Ordinal) && Name(w.TotalTime).StartsWith("Durée prévue", StringComparison.Ordinal));
        C($"« {Texts(w.RunTime).ReplaceLineEndings(" / ")} »", Texts(w.RunTime).Contains("restantes pour ce test\nSession entière : environ") && w.RunTime.Text.Contains("Test 1 sur 8"));
        bool reach = Unreadable(w) == "" && Inside(w, w.StopButton);
        foreach (var (width, height) in new[] { (480d, 380d), (1900, 1000), (899, 599), (1180, 800) }) { Resize(w, width, height); reach &= Unreadable(w) == "" && Inside(w, w.StopButton) && Texts(w.TotalLabel) == "Durée prévue" && w.NowTab.IsSelected; }
        C("arrêt atteignable à chaque taille, la barre décrit toujours la campagne", reach);
        Click(w.StopButton);
        Until(() => Idle(w));
        Pump();
        C("retour au repos : le récapitulatif de la sélection revient", Recap(w) == before && !w.StopButton.IsVisible && Focused(w) == w.Headline);
        w.HistoryTab.IsSelected = true;
        Pump();
        C("puis l'historique : consultable, la barre ne bouge pas", w.PastFact.IsVisible && Recap(w) == before && Unreadable(w) == "");
        Close(w);

        // Écriture refusée ou acceptée : la barre dit ce qui se fait vraiment. La mémoire tourne d'abord, le disque attend son tour.
        foreach (var answer in new[] { Answer.No, Answer.Yes })
        {
            dir = data();
            var host = new Host(dir, _ => new(), new DiskSelfTest.SimDisk(1, "R" + Guid.NewGuid().ToString("N")[..5], 'T'));
            w = Open(host, a => a.Kind == AskKind.Write ? answer : Answer.Yes);
            Pick(w, "Mode-disque-1").SelectedIndex = 1;
            Choose(w, "Mémoire", "Disque");
            bool asks = Recap(w).Contains("après votre accord");
            Click(w.StartButton);
            Until(() => Texts(w.RunStep).Contains("factice"));
            string now = Recap(w);
            C($"« {(answer == Answer.No ? "Non" : "Oui")} » à l'écriture : la barre dit {(answer == Answer.No ? "« Aucun fichier de test écrit »" : "l'écriture autorisée")}, le compte suit", asks && (answer == Answer.No ? now.Contains("Aucun fichier de test écrit") && now.Contains("1 test\n") : now.Contains("Gio, autorisée") && now.Contains("2 tests")));
            Click(w.StopButton);
            Until(() => Idle(w));
            Close(w);
        }

        // Test ciblé : la barre décrit ce test-là, puis rend la sélection.
        dir = data();
        w = OpenReference(dir);
        before = Recap(w);
        w.HistoryTab.IsSelected = true;
        Pump();
        Click(Named(w.PastCards, "Préparer le test d'intégrité de ce disque"));
        Pump();
        C("test ciblé en préparation : sa durée et son écriture, pas celles de la sélection", Recap(w).StartsWith("Durée totale estimée\n12 min\nÉcriture de test sur KINGSTON SNVS2000G (D:), au plus 24 Gio", StringComparison.Ordinal) && Recap(w).Contains("Votre sélection revient"));
        Click(w.PrepBack);
        Pump();
        C("« Retour » : le récapitulatif de la sélection revient", Recap(w) == before);
        Close(w);
    }
}
