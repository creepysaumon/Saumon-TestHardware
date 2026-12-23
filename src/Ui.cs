// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Saumon.Core;

namespace Saumon;

/// Couleurs de Windows quand le contraste élevé est actif : l'application n'impose alors aucune des siennes.
public static class Theme
{
    static readonly Dictionary<string, object> Own = [];

    public static void Apply(ResourceDictionary r, bool highContrast)
    {
        (string Key, Func<Color> System)[] map =
        [
            ("Bg", () => SystemColors.WindowColor), ("Panel", () => SystemColors.WindowColor), ("AlertBg", () => SystemColors.WindowColor), ("CoreIdle", () => SystemColors.WindowColor), ("CoreOk", () => SystemColors.WindowColor),
            ("Ink", () => SystemColors.WindowTextColor), ("Muted", () => SystemColors.WindowTextColor), ("Line", () => SystemColors.WindowTextColor), ("AlertInk", () => SystemColors.WindowTextColor), ("CoreOkInk", () => SystemColors.WindowTextColor),
            ("Faulty", () => SystemColors.WindowTextColor), ("Suspect", () => SystemColors.WindowTextColor), ("Watch", () => SystemColors.WindowTextColor), ("Clean", () => SystemColors.WindowTextColor),
            ("Accent", () => SystemColors.HighlightColor), ("AccentHover", () => SystemColors.HighlightColor), ("CoreError", () => SystemColors.HighlightColor),
            ("OnAccent", () => SystemColors.HighlightTextColor), ("CoreErrorInk", () => SystemColors.HighlightTextColor),
        ];
        foreach (var (key, system) in map)
        {
            Own.TryAdd(key, r[key]);
            r[key] = highContrast ? new SolidColorBrush(system()) : Own[key];
        }
    }
}

/// Petites briques communes aux écrans : mêmes tailles, mêmes états, mêmes noms pour un lecteur d'écran.
static class Ui
{
    public static TextBlock Text(string t, double top = 4, string brush = "Ink", bool bold = false)
    {
        var b = new TextBlock { Text = t, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, 0), FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
        b.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return b;
    }

    public static TextBlock Note(string t) => Styled(t, "Note");
    public static TextBlock Section(string t)
    {
        var b = Styled(t, "Section");
        AutomationProperties.SetHeadingLevel(b, AutomationHeadingLevel.Level2);
        return b;
    }
    static TextBlock Styled(string t, string style) { var b = new TextBlock { Text = t }; b.SetResourceReference(FrameworkElement.StyleProperty, style); return b; }

    public static Border Card(UIElement body) { var b = new Border { Child = body }; b.SetResourceReference(FrameworkElement.StyleProperty, "Card"); return b; }

    public static Button Button(string text, string name, string id, Action click)
    {
        var b = new Button { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, Margin = new Thickness(0, 0, 8, 4), HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(b, name);
        AutomationProperties.SetAutomationId(b, id);
        b.Click += (_, _) => click();
        return b;
    }

    /// Texte long : la première partie suffit à décider, la suite reste à un clic.
    public static UIElement Long(string t, double top, string brush)
    {
        int cut = t.Length <= 260 ? -1 : t.IndexOf(". ", 90, StringComparison.Ordinal);
        if (cut < 0 || cut > 260 || t.Length - cut < 80) return Text(t, top, brush);
        var p = new StackPanel();
        p.Children.Add(Text(t[..(cut + 1)], top, brush));
        p.Children.Add(new Expander { Header = "Lire la preuve complète", Content = Text(t[(cut + 2)..], 4, brush), Margin = new Thickness(0, 6, 0, 0) });
        return p;
    }

    /// Un mot et un signe accompagnent toujours la couleur.
    public static string Sign(Verdict v) => v switch { Verdict.Faulty => "✕", Verdict.Suspect => "▲", Verdict.Watch => "◆", Verdict.Clean => "✓", _ => "○" };
    public static string Brush(Verdict v) => v == Verdict.Untested ? "Muted" : v.ToString();
    public static Verdict Of(TestStatus s) => s switch
    {
        TestStatus.Ok => Verdict.Clean, TestStatus.Errors => Verdict.Faulty, TestStatus.Crashed or TestStatus.PcCrash => Verdict.Suspect, TestStatus.AppCrash => Verdict.Watch, _ => Verdict.Untested,
    };

    public static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var o in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (o is T t) yield return t;
            foreach (var x in Find<T>(o)) yield return x;
        }
    }
}
