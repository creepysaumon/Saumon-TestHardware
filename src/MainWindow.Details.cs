// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Windows;
using System.Windows.Controls;
using Saumon.Core;
using Saumon.Workers;

namespace Saumon;

/// Preuves détaillées d'un test et rejeux ciblés.
public partial class MainWindow
{
    /// Incidents avec leur rejeu, puis détail par phase, famille et cœur.
    StackPanel? CpuDetail(TestResult r)
    {
        var faults = r.Errors.Where(e => e.Fault != null).Select(e => e.Fault!).ToList();
        if (faults.Count == 0 && r.Cpu == null) return null;
        var p = new StackPanel();
        TextBlock Text(string t, double top = 4) => Ui.Text(t, top);
        foreach (var f in faults.Take(3))
        {
            foreach (var (l, i) in CpuText.Incident(f).Select((l, i) => (l, i))) p.Children.Add(Text(l, i == 0 ? 12 : 2));
            if (f.Arguments.Length == 0) continue;
            var row = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            var replay = new Button { Content = "Refaire ce calcul (12 s)", Margin = new Thickness(0, 0, 8, 4) };
            replay.Click += async (_, _) => await Replay(f, replay);
            var copy = new Button { Content = "Copier la commande", Margin = new Thickness(0, 0, 8, 4) };
            copy.Click += (_, _) => { try { Clipboard.SetText(f.Command); copy.Content = "Commande copiée"; } catch (System.Runtime.InteropServices.COMException) { copy.Content = "Presse-papiers occupé, réessayez"; } };
            row.Children.Add(replay); row.Children.Add(copy);
            p.Children.Add(row);
        }
        if (faults.Count > 3) p.Children.Add(Text($"{faults.Count - 3} autres écarts sont détaillés dans le rapport."));
        if (r.Cpu is { } s)
        {
            var d = new StackPanel();
            foreach (var x in s.Phases) d.Children.Add(Text($"{x.Name} : {x.State}" + (x.Blocks > 0 ? $", {CpuText.Number(x.Blocks)} blocs en {x.Actual:F0} s" : "") + (x.Faults > 0 ? $", {CpuText.Number(x.Faults)} écarts" : "")));
            d.Children.Add(Text("Familles de calculs", 12));
            foreach (var x in s.Families) d.Children.Add(Text($"{x.Name} : {x.State}" + (x.Blocks > 0 ? $", {CpuText.Number(x.Blocks)} blocs ({x.Paths})" : "")));
            d.Children.Add(Text("Blocs vérifiés par cœur", 12));
            foreach (var x in s.Cores) d.Children.Add(Text($"{x.Label} : {x.State}, {CpuText.Number(x.Solo)} seul, {CpuText.Number(x.Together)} en charge commune, {CpuText.Number(x.Return)} après la charge" + (x.Faults > 0 ? $", {CpuText.Number(x.Faults)} écarts" : ""), 2));
            p.Children.Add(new Expander { Header = "Détail par phase, famille et cœur", Content = d, Margin = new Thickness(0, 10, 0, 0) });
        }
        return p;
    }

    /// Toutes les preuves d'un même essai : celles d'un composant n'en cachent aucune autre.
    static UIElement? Details(params StackPanel?[] all)
    {
        var l = all.OfType<StackPanel>().ToList();
        if (l.Count < 2) return l.FirstOrDefault();
        var p = new StackPanel();
        foreach (var x in l) p.Children.Add(x);
        return p;
    }

    /// Écarts de mémoire et zone vraiment vérifiée, étape par étape. Aucun bouton de rejeu : une nouvelle allocation ne viserait pas les mêmes cellules.
    static StackPanel? RamDetail(TestResult r)
    {
        var faults = r.Errors.Where(e => e.Ram != null).Select(e => e.Ram!).ToList();
        if (faults.Count == 0 && r.Ram == null) return null;
        var p = new StackPanel();
        foreach (var f in faults.Take(3))
            foreach (var (l, i) in RamText.Incident(f).Select((l, i) => (l, i))) p.Children.Add(Ui.Text(l, i == 0 ? 12 : 2));
        if (faults.Count > 3) p.Children.Add(Ui.Text($"{faults.Count - 3} autres écarts sont détaillés dans le rapport.", 4));
        if (r.Ram is not { Slots.Count: > 0 } s) return p;
        var d = new StackPanel();
        foreach (var x in s.Slots) d.Children.Add(Ui.Text($"{x.Label} : {DiskSummary.Size(x.Done * s.SegmentBytes)} sur {DiskSummary.Size(x.Planned * s.SegmentBytes)}" + (x.Faults > 0 ? $", {x.Faults} écarts" : ""), 2));
        d.Children.Add(Ui.Text("Mémoire comparée par cœur", 12));
        foreach (var x in s.Readers) d.Children.Add(Ui.Text($"{x.Label} : {DiskSummary.Size(x.Segments * s.SegmentBytes)}{(x.Verified ? "" : ", placement non vérifié")}" + (x.Faults > 0 ? $", {x.Faults} écarts" : ""), 2));
        p.Children.Add(new Expander { Header = "Détail par étape et par cœur", Content = d, Margin = new Thickness(0, 10, 0, 0) });
        return p;
    }

    /// Écarts d'une carte graphique : preuve lisible, puis rejeu de 20 s et commande à copier. Puis détail des phases et familles.
    StackPanel? GpuDetail(TestResult r)
    {
        var faults = r.Errors.Where(e => e.Gpu != null).Select(e => e.Gpu!).ToList();
        if (faults.Count == 0 && r.Gpus is not { Count: > 0 }) return null;
        var p = new StackPanel();
        TextBlock Text(string t, double top = 4) => Ui.Text(t, top);
        foreach (var f in faults.Take(3))
        {
            foreach (var (l, i) in GpuText.Incident(f).Select((l, i) => (l, i))) p.Children.Add(Text(l, i == 0 ? 12 : 2));
            if (f.Replay.Length == 0) { p.Children.Add(Text("Données insuffisantes pour rejouer ce cas.", 2)); continue; }
            var row = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            var replay = new Button { Content = $"{Proofs.GpuReplay(f)} (20 s)", Margin = new Thickness(0, 0, 8, 4) };
            replay.Click += async (_, _) => await ReplayGpu(f, replay);
            var copy = new Button { Content = "Copier la commande", Margin = new Thickness(0, 0, 8, 4) };
            copy.Click += (_, _) => { try { Clipboard.SetText(f.Command); copy.Content = "Commande copiée"; } catch (System.Runtime.InteropServices.COMException) { copy.Content = "Presse-papiers occupé, réessayez"; } };
            row.Children.Add(replay); row.Children.Add(copy);
            p.Children.Add(row);
        }
        if (faults.Count > 3) p.Children.Add(Text($"{faults.Count - 3} autres preuves sont détaillées dans le rapport."));
        if (r.Gpus is { Count: > 0 } all)
        {
            var d = new StackPanel();
            foreach (var s in all)
            {
                foreach (var x in s.Phases) d.Children.Add(Text($"{x.Name} : {x.State}" + (x.Detail != "" ? $" ({x.Detail})" : "") + $", {GpuText.Exact(x.Actual)} sur {GpuText.Exact(x.Planned)}" + (x.Faults > 0 ? $", {GpuText.Number(x.Faults)} écarts" : "")));
                d.Children.Add(Text("Familles de contrôle", 12));
                foreach (var x in s.Families) d.Children.Add(Text($"{x.Name} : {x.State}" + (x.Blocks > 0 ? $", {GpuText.Number(x.Blocks)} lots" : ""), 2));
            }
            p.Children.Add(new Expander { Header = "Détail par phase et par famille", Content = d, Margin = new Thickness(0, 10, 0, 0) });
        }
        return p;
    }

    /// Le rejeu reprend la même carte dans une nouvelle allocation ; il n'entre ni dans l'historique, ni dans le diagnostic.
    /// Écart de données d'un disque : détail et « Refaire ce motif » sur un fichier neuf, avec un nouveau consentement.
    StackPanel? DiskDetail(TestResult r)
    {
        var faults = r.Errors.Where(Proofs.Data).Select(e => e.Disk!).ToList();
        var disk = _sys?.Disks.FirstOrDefault(d => d.Key == r.Key);
        if (disk != null && r.Disk?.End == DiskSummary.Denied && disk.Testable) return FolderChoice(disk);
        if (faults.Count == 0 || disk == null) return null;
        var p = new StackPanel();
        foreach (var f in faults.Take(3))
        {
            p.Children.Add(Ui.Text(DiskText.Fault(f), 12));
            p.Children.Add(Ui.Text("Seulement après avoir sauvegardé vos fichiers importants : refaire ce motif montre si l'écart revient. Une nouvelle autorisation d'écriture vous sera demandée.", 6, "Muted"));
            var replay = new Button { Content = "Refaire ce motif (fichier neuf, 30 s)", Margin = new Thickness(0, 6, 8, 4), HorizontalAlignment = HorizontalAlignment.Left };
            replay.Click += async (_, _) =>
            {
                if (!_guard.Idle) return;
                var (consent, why) = WriteApproval.DecideReplay(f, disk, _diskFolders.GetValueOrDefault(disk.Key, ""), _results, SinceFor(disk.Key), _host, _ask);
                if (why != null) Say($"Rejeu refusé : {why}. Rien n'a été écrit.");
                if (consent == null) { if (why == null) Say("Rejeu non lancé : rien n'a été écrit."); return; }
                _guard.Replay = true;
                using var place = await TakePlaceAsync();
                if (place == null) { _guard.Replay = false; UpdateTotal(); return; }
                replay.IsEnabled = false;
                replay.Content = "Rejeu en cours…";
                try { Say(await TestRunner.ReplayAsync(f, disk, consent, _host)); }
                catch (System.ComponentModel.Win32Exception ex) { Say($"Le rejeu n'a pas pu démarrer : {ex.Message}"); }
                finally { _guard.Replay = false; replay.IsEnabled = true; replay.Content = "Refaire ce motif (fichier neuf, 30 s)"; UpdateTotal(); }
            };
            p.Children.Add(replay);
        }
        return p;
    }

    /// Racine du disque refusée par Windows : proposer un dossier accessible du même disque, contrôlé comme la racine. Jamais un autre disque, jamais de demande de droits.
    StackPanel FolderChoice(DiskInfo disk)
    {
        var p = new StackPanel();
        p.Children.Add(new TextBlock { Text = $"Windows refuse la création du fichier d'essai à la racine de {disk.TestPath}. Rien n'a été écrit. Vous pouvez choisir un dossier de ce même disque où vous avez le droit d'écrire.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) });
        var row = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        void Use(string folder)
        {
            if (DiskSession.CheckFolder(disk.TestPath, folder) is { } why) { Say($"Dossier non retenu : {why}."); return; }
            _diskFolders[disk.Key] = folder;
            RefreshPlan();
            Say($"Les prochains essais sur {disk.TestPath} utiliseront un fichier temporaire neuf dans {folder}. Relancez le test quand vous le souhaitez.");
        }
        string temp = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(System.IO.Path.GetTempPath()));
        if (DiskSession.CheckFolder(disk.TestPath, temp) == null)
        {
            var mine = new Button { Content = "Utiliser mon dossier temporaire", ToolTip = temp, Margin = new Thickness(0, 0, 8, 4) };
            mine.Click += (_, _) => Use(temp);
            row.Children.Add(mine);
        }
        var pick = new Button { Content = "Choisir un dossier de ce disque…", Margin = new Thickness(0, 0, 8, 4) };
        pick.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = $"Dossier accessible sur {disk.TestPath}", InitialDirectory = disk.TestPath };
            if (dlg.ShowDialog(this) == true) Use(System.IO.Path.TrimEndingDirectorySeparator(dlg.FolderName));
        };
        row.Children.Add(pick);
        p.Children.Add(row);
        return p;
    }

    async Task ReplayGpu(GpuFault f, Button button)
    {
        if (!_guard.Idle || !_confirm(new("Refaire un cas", "Refaire ce cas pendant 20 secondes sur la même carte ?", [GpuText.Incident(f).First(), "Une carte instable peut faire planter le pilote : enregistrez votre travail.", "Une nouvelle allocation ne garantit pas les mêmes cellules.", "Aucun fichier n'est écrit. Le résultat ne change pas le diagnostic."], "Refaire ce cas"))) return;
        var label = button.Content;
        _guard.Replay = true;
        using var place = await TakePlaceAsync();
        if (place == null) { _guard.Replay = false; UpdateTotal(); return; }
        button.IsEnabled = false;
        UpdateTotal();
        button.Content = "Rejeu en cours…";
        try { Say(await TestRunner.ReplayAsync(f)); }
        catch (System.ComponentModel.Win32Exception ex) { Say($"Le rejeu n'a pas pu démarrer : {ex.Message}"); }
        finally { _guard.Replay = false; button.Content = label; button.IsEnabled = true; UpdateTotal(); }
    }

    /// Le rejeu charge un seul cœur et n'entre ni dans l'historique, ni dans le diagnostic.
    async Task Replay(CpuFault f, Button button)
    {
        if (!_guard.Idle || !_confirm(new("Refaire un calcul", "Refaire ce calcul pendant 12 secondes sur la même cible ?", [f.Where, "Le PC peut planter si ce cœur est instable : enregistrez votre travail.", "Aucun fichier n'est écrit. Le résultat ne change pas le diagnostic."], "Refaire ce calcul"))) return;
        var label = button.Content;
        _guard.Replay = true;
        using var place = await TakePlaceAsync();
        if (place == null) { _guard.Replay = false; UpdateTotal(); return; }
        button.IsEnabled = false;
        UpdateTotal();
        button.Content = "Calcul en cours…";
        try { Say(await TestRunner.ReplayAsync(f)); }
        catch (System.ComponentModel.Win32Exception ex) { Say($"Le rejeu n'a pas pu démarrer : {ex.Message}"); }
        finally { _guard.Replay = false; button.Content = label; button.IsEnabled = true; UpdateTotal(); }
    }

}
