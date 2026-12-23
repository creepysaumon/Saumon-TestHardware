// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Windows;
using System.Windows.Controls;

namespace Saumon;

/// Confirmation avec « Annuler » par défaut (Entrée et Échap annulent) et un bouton d'action nommé.
/// Le contenu défile si l'écran est petit ou agrandi à 150 %.
public static class ConfirmWindow
{
    public static bool Ask(Window owner, string title, string message, IReadOnlyList<string> details, string action, string? note = null)
    {
        var area = SystemParameters.WorkArea;
        var w = new Window
        {
            Title = title, Owner = owner, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.Height, Width = Math.Min(580, area.Width - 40), MaxHeight = area.Height - 40,
            Background = owner.Background, Foreground = owner.Foreground, FontSize = owner.FontSize,
        };
        var panel = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        TextBlock Text(string t, double top, bool muted = false) => new()
        { Text = t, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, 0), Foreground = muted ? (System.Windows.Media.Brush)owner.FindResource("Muted") : owner.Foreground };
        panel.Children.Add(Text(message, 0));
        foreach (var d in details) panel.Children.Add(Text("• " + d, 6));
        if (note != null) panel.Children.Add(Text(note, 12, true));

        var cancel = new Button { Content = "Annuler", IsCancel = true, IsDefault = true, MinWidth = 120, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(14, 6, 14, 6) };
        var go = new Button { Content = action, MinWidth = 120, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(14, 6, 14, 6) };
        System.Windows.Automation.AutomationProperties.SetName(go, $"{action} : confirmer");
        go.Click += (_, _) => w.DialogResult = true;
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        buttons.Children.Add(go);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        w.Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = panel };
        w.Loaded += (_, _) => cancel.Focus();
        return w.ShowDialog() == true;
    }
}
