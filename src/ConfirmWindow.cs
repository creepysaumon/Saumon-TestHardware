// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Saumon;

/// Question posée avant une action qui efface, archive, charge le PC ou agit hors de l'application.
public sealed record Confirm(string Title, string Message, IReadOnlyList<string> Details, string Action, string? Note = null);

/// Confirmation avec « Annuler » par défaut (Entrée et Échap annulent) et un bouton d'action nommé.
/// Le contenu défile si l'écran est petit ou agrandi ; les boutons restent toujours visibles.
public static class ConfirmWindow
{
    public static bool Ask(Window owner, Confirm c)
    {
        var w = Build(owner, c, SystemParameters.WorkArea);
        return w.ShowDialog() == true;
    }

    internal static Window Build(Window owner, Confirm c, Rect area)
    {
        var w = new Window
        {
            Title = c.Title, Owner = owner, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.Height, Width = Math.Min(580, area.Width - 20), MaxHeight = area.Height - 20, FontSize = owner.FontSize,
        };
        w.SetResourceReference(Control.BackgroundProperty, "Bg");
        w.SetResourceReference(Control.ForegroundProperty, "Ink");
        var panel = new StackPanel { Margin = new Thickness(22, 18, 22, 0) };
        panel.Children.Add(Ui.Text(c.Message, 0));
        foreach (var d in c.Details) panel.Children.Add(Ui.Text("• " + d, 6));
        if (c.Note != null) panel.Children.Add(Ui.Text(c.Note, 12, "Muted"));

        TextBlock Label(string t) => new() { Text = t, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
        var cancel = new Button { Content = Label("Annuler"), IsCancel = true, IsDefault = true, MinWidth = 120, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(14, 6, 14, 6) };
        var go = new Button { Content = Label(c.Action), MinWidth = 120, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(14, 6, 14, 6) };
        AutomationProperties.SetName(cancel, "Annuler");
        AutomationProperties.SetAutomationId(cancel, "ConfirmCancel");
        AutomationProperties.SetName(go, $"{c.Action} : confirmer");
        AutomationProperties.SetAutomationId(go, "ConfirmGo");
        go.Click += (_, _) => w.DialogResult = true;
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(22, 14, 22, 18) };
        buttons.Children.Add(go);
        buttons.Children.Add(cancel);
        var dock = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Bottom);
        dock.Children.Add(buttons);
        dock.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = panel });
        w.Content = dock;
        w.Loaded += (_, _) => cancel.Focus();
        return w;
    }
}
