// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Saumon.Core.Reports;

namespace Saumon;

/// Rapport demandé : Direct saute le choix des formats et prend les deux. Name : nom proposé pour un fichier seul, sans extension.
public sealed record ExportAsk(string Title, string Scope, string Name, bool Direct = false);
/// Path : dossier où créer celui du rapport pour les deux formats, fichier choisi pour un seul.
public sealed record ExportChoice(ReportFormats Formats, string Path);

/// Choix du format, puis d'un seul emplacement. Les deux formats sont proposés d'emblée ; Échap annule.
public static class ExportWindow
{
    internal static readonly (ReportFormats Formats, string Label, string Note)[] Choices =
    [
        (ReportFormats.Both, "Page web et JSON (conseillé)", "Dans un nouveau dossier : la page se lit dans un navigateur, le JSON se donne à un outil ou à une IA. Même identifiant, mêmes faits."),
        (ReportFormats.Html, "Page web seule", "Un fichier .html, lisible sans connexion et imprimable."),
        (ReportFormats.Json, "JSON seul", "Un fichier .json complet, pour un outil ou une IA."),
    ];

    public static ExportChoice? Ask(Window owner, ExportAsk ask)
    {
        var formats = ReportFormats.Both;
        if (!ask.Direct)
        {
            var w = Build(owner, ask, SystemParameters.WorkArea);
            if (w.ShowDialog() != true) return null;
            formats = Chosen(w);
        }
        string start = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (formats == ReportFormats.Both)
        {
            var folder = new Microsoft.Win32.OpenFolderDialog { Title = "Où créer le dossier du rapport ?", InitialDirectory = start };
            return folder.ShowDialog(owner) == true ? new(formats, folder.FolderName) : null;
        }
        // Windows demande lui-même la confirmation avant de remplacer un fichier.
        var file = new Microsoft.Win32.SaveFileDialog { FileName = ask.Name, AddExtension = true, DefaultExt = formats == ReportFormats.Json ? ".json" : ".html", Filter = formats == ReportFormats.Json ? "JSON|*.json" : "Page web|*.html" };
        return file.ShowDialog(owner) == true ? new(formats, file.FileName) : null;
    }

    internal static ReportFormats Chosen(Window w) => Ui.Find<RadioButton>(w).FirstOrDefault(r => r.IsChecked == true)?.Tag is ReportFormats f ? f : ReportFormats.Both;

    internal static Window Build(Window owner, ExportAsk ask, Rect area)
    {
        var w = new Window
        {
            Title = ask.Title, Owner = owner, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.Height, Width = Math.Min(580, area.Width - 20), MaxHeight = area.Height - 20, FontSize = owner.FontSize,
        };
        w.SetResourceReference(Control.BackgroundProperty, "Bg");
        w.SetResourceReference(Control.ForegroundProperty, "Ink");
        var panel = new StackPanel { Margin = new Thickness(22, 18, 22, 0) };
        panel.Children.Add(Ui.Text(ask.Scope, 0));
        foreach (var (formats, label, note) in Choices)
        {
            var body = new StackPanel();
            body.Children.Add(Ui.Text(label, 0, bold: true));
            body.Children.Add(Ui.Text(note, 2, "Muted"));
            var choice = new RadioButton { Content = body, Tag = formats, GroupName = "Export", IsChecked = formats == ReportFormats.Both, Margin = new Thickness(0, 12, 0, 0) };
            AutomationProperties.SetName(choice, label);
            AutomationProperties.SetHelpText(choice, note);
            AutomationProperties.SetAutomationId(choice, "Export" + formats);
            panel.Children.Add(choice);
        }
        panel.Children.Add(Ui.Text("Rien n'est envoyé. Les numéros de série, votre nom, celui du PC et vos dossiers sont masqués. Relisez tout de même le rapport avant de le partager.", 14, "Muted"));

        TextBlock Label(string t) => new() { Text = t, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
        var go = new Button { Content = Label("Choisir l'emplacement…"), IsDefault = true, MinWidth = 120, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(14, 6, 14, 6) };
        var cancel = new Button { Content = Label("Annuler"), IsCancel = true, MinWidth = 120, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(14, 6, 14, 6) };
        go.SetResourceReference(FrameworkElement.StyleProperty, "Primary");
        AutomationProperties.SetName(go, "Choisir l'emplacement et enregistrer");
        AutomationProperties.SetAutomationId(go, "ExportGo");
        AutomationProperties.SetName(cancel, "Annuler");
        AutomationProperties.SetAutomationId(cancel, "ExportCancel");
        go.Click += (_, _) => w.DialogResult = true;
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(22, 14, 22, 18) };
        buttons.Children.Add(go);
        buttons.Children.Add(cancel);
        var dock = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Bottom);
        dock.Children.Add(buttons);
        dock.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = panel });
        w.Content = dock;
        w.Loaded += (_, _) => Ui.Find<RadioButton>(w).First().Focus();
        return w;
    }
}
