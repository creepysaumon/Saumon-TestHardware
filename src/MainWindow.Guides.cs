// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Saumon.Core;

namespace Saumon;

/// Onglet « Guides » : vérifier une machine d'occasion, isoler l'origine d'un problème, comparer avant et après, départager deux barrettes.
/// Tout part des résultats déjà enregistrés. Aucun guide ne lance un test : il en prépare un, que l'utilisateur lance ou non.
public partial class MainWindow
{
    List<NoteEntry>? _notes;
    List<NoteEntry> Notes => _notes ??= Store.LoadNotes();
    Symptom? _symptom;
    string? _symptomDisk;
    DateTime? _was, _then;
    readonly List<(Expander Box, StackPanel Body, Action<StackPanel> Fill)> _guideParts = [];

    void ShowGuides()
    {
        if (_sys == null || _diag == null) return;
        double at = GuidesScroll.VerticalOffset;
        // Déjà affichés : seul le contenu des guides ouverts change, sans rejouer leur ouverture à chaque choix.
        if (_guideParts.Count > 0)
        {
            foreach (var (x, body, fill) in _guideParts) { body.Children.Clear(); if (x.IsExpanded) fill(body); }
            GuidesScroll.ScrollToVerticalOffset(at);
            return;
        }
        var title = Ui.Text("Guides pas à pas", 0, bold: true);
        title.SetResourceReference(StyleProperty, "Title");
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level1);
        GuidesPanel.Children.Add(title);
        GuidesPanel.Children.Add(Ui.Note("Ces guides se servent de vos résultats. Rien ne se lance tout seul."));
        Guide("reception", "Vérifier une machine d'occasion", ReceptionGuide);
        Guide("isoler", "Isoler l'origine d'un problème", IsolationGuide);
        Guide("comparer", "Comparer avant et après une réparation", CompareGuide);
        Guide("barrettes", "Départager deux barrettes de mémoire", ModuleGuide);
        GuidesScroll.ScrollToVerticalOffset(at);
    }

    /// Un guide replié ne coûte rien : son contenu n'est construit qu'à l'ouverture.
    void Guide(string id, string title, Action<StackPanel> fill)
    {
        var body = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        var x = new Expander { Header = title, Content = body, IsExpanded = id == "reception" };
        AutomationProperties.SetAutomationId(x, "Guide-" + id);
        AutomationProperties.SetName(x, title);
        x.Expanded += (_, _) => { if (body.Children.Count == 0) fill(body); };
        x.Collapsed += (_, _) => body.Children.Clear();
        if (x.IsExpanded) fill(body);
        _guideParts.Add((x, body, fill));
        GuidesPanel.Children.Add(Ui.Card(x));
    }

    /// Liste déroulante d'un guide : le choix redessine l'onglet, et le clavier reste au même endroit.
    ComboBox Pick(string name, string id, IEnumerable<string> labels, int selected, Action<int> changed)
    {
        var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 240, MaxWidth = 460, Margin = new Thickness(0, 6, 0, 4) };
        AutomationProperties.SetName(box, name);
        AutomationProperties.SetAutomationId(box, id);
        foreach (var l in labels) box.Items.Add(l);
        box.SelectedIndex = selected;
        box.SelectionChanged += (_, _) => { changed(box.SelectedIndex); Refocus(id); };
        return box;
    }

    void Refocus(string id)
    {
        ShowGuides();
        Dispatcher.BeginInvoke(() => Ui.Find<Control>(GuidesPanel).FirstOrDefault(c => AutomationProperties.GetAutomationId(c) == id)?.Focus(), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    void Note(NoteEntry n, string focus) => KeepNotes(() => [.. Notes, n], $"La note « {n.Subject} »", focus);
    void Forget(NoteEntry n, string focus) => KeepNotes(() => [.. Notes.Where(x => x.Id != n.Id)], $"La suppression de la note « {n.Subject} »", focus);

    /// Les fiches et les guides ne lisent que des notes enregistrées ; next part de l'état du moment, aussi quand on réessaie plus tard.
    void KeepNotes(Func<List<NoteEntry>> next, string what, string focus)
    {
        var notes = next();
        if (Kept(Store.SaveNotes(notes), "carnet-" + focus, what, () => KeepNotes(next, what, focus))) _notes = notes;
        Refocus(focus);
    }

    // ---- Machine d'occasion

    internal ReceptionSheet Sheet() => ReceptionSheet.Of(_sys!, _diag!, _results, Notes, missing: _missing);

    void ReceptionGuide(StackPanel p)
    {
        var s = Sheet();
        p.Children.Add(Ui.Text(s.Headline, 0, bold: true));
        foreach (var a in s.Alerts) p.Children.Add(Ui.Text("▲ " + a, 6, "Suspect"));
        p.Children.Add(Ui.Section("1. Choisir le temps à y passer"));
        p.Children.Add(Ui.Note("Chaque pièce est testée seule. Aucun fichier n'est écrit sur les disques. La charge de tout le PC à la fois vient ensuite, si les essais séparés passent."));
        foreach (var (depth, name, text, tests) in ReceptionSheet.Levels(_sys!, _timing))
        {
            p.Children.Add(Ui.Text(text, 8));
            var pick = Ui.Button("Choisir ces tests", $"Choisir ces tests : {name}", "Reception-" + depth, () => Choose(depth, tests));
            pick.Margin = new Thickness(0, 6, 0, 6);
            p.Children.Add(pick);
        }
        p.Children.Add(Ui.Section("2. Ce que les tests ont vérifié"));
        foreach (var r in s.Rows) p.Children.Add(Ui.Text($"{(r.Mark == "bad" ? "▲" : r.Mark == "ok" ? "✓" : "○")} {r.Element} : {r.Work}. {r.Conclusion}", 6, r.Mark == "bad" ? "Suspect" : "Ink"));
        p.Children.Add(Ui.Section("3. Ce que vous seul pouvez vérifier"));
        for (int i = 0; i < HumanChecks.All.Length; i++)
        {
            var (name, how) = HumanChecks.All[i];
            string id = $"Controle-{i + 1}";
            string[] states = ["Pas encore vérifié", "Aucun problème constaté", "Problème constaté", "Absent de cette machine"], values = ["", NoteEntry.Good, NoteEntry.Bad, NoteEntry.Absent];
            p.Children.Add(Ui.Text(name, 10, bold: true));
            p.Children.Add(Ui.Note(how));
            p.Children.Add(Pick(name, id, states, Math.Max(0, Array.IndexOf(values, HumanChecks.Last(Notes, name)?.Outcome ?? "")), k =>
                KeepNotes(() => [.. Notes.Where(n => n.Kind != NoteEntry.Check || n.Subject != name), .. k > 0 ? new NoteEntry[] { new() { Kind = NoteEntry.Check, Subject = name, Outcome = values[k] } } : []],
                    $"La vérification « {name} »", id)));
        }
        p.Children.Add(Ui.Section("4. Garder la fiche"));
        p.Children.Add(Ui.Note("Une page web enregistrée sur ce PC, jamais envoyée, sans numéro de série ni nom de compte. Ce n'est ni une note ni une garantie."));
        p.Children.Add(Ui.Button("Enregistrer la fiche de réception", "Enregistrer la fiche de réception", "Reception-exporter", () => SavePage("Fiche de réception", () => Sheet().Html())));
    }

    /// Coche ces tests à gauche avec ce profil. Rien n'est lancé.
    void Choose(Depth depth, List<TestDef> tests)
    {
        if (!_guard.Idle) { Say($"Ce choix attendra : {_guard.Why.ToLowerInvariant()}."); return; }
        Checked(depth)!.IsChecked = true;
        foreach (var (id, row) in _rows) row.Box.IsChecked = tests.Any(t => t.Id == id);
        Say("Tests choisis. Vérifiez la liste et la durée, puis lancez-les quand vous voulez.");
        StartButton.Focus();
    }

    void SavePage(string name, Func<string> html)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog { FileName = $"{name} {DateTime.Now:yyyy-MM-dd HH-mm}.html", Filter = "Page web|*.html" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllText(dlg.FileName, html());
            _host.Open(new ProcessStartInfo(dlg.FileName) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { Say($"La page n'a pas pu être enregistrée ou ouverte : {ex.Message} Choisissez un autre dossier, par exemple Documents."); }
    }

    // ---- Isoler l'origine

    internal IsolationPlan? Isolating => _symptom is { } s ? Isolation.For(s, _diag!, _results, _sys!, _gpuCard, _symptomDisk) : null;

    void IsolationGuide(StackPanel p)
    {
        var all = Enum.GetValues<Symptom>();
        p.Children.Add(Ui.Note("Dites ce que vous avez vu. Le guide propose un seul essai à la fois : celui qui aide le plus à choisir entre deux explications."));
        p.Children.Add(Pick("Ce que vous avez vu", "Symptome", all.Select(Isolation.Label).Prepend("Choisissez ce que vous avez vu"), _symptom is { } s0 ? Array.IndexOf(all, s0) + 1 : 0, i => _symptom = i <= 0 ? null : all[i - 1]));
        if (_symptom == Symptom.SlowDisk)
            p.Children.Add(Pick("Disque concerné", "Symptome-disque", _sys!.Disks.Select(d => d.Title).Prepend("Choisissez le disque"), _sys.Disks.FindIndex(d => d.Key == _symptomDisk) + 1, i => _symptomDisk = i <= 0 ? null : _sys.Disks[i - 1].Key));
        if (Isolating is not { } plan) return;
        foreach (var f in plan.Facts) p.Children.Add(Ui.Text(f, 6));
        p.Children.Add(Ui.Section("Étapes"));
        int n = 1;
        foreach (var x in plan.Steps)
        {
            p.Children.Add(Ui.Text($"{n++}. {x.Name} : {x.StateText}.", 6, x.State is StepState.Fault or StepState.Incident ? "Suspect" : "Ink", x == plan.Next));
            if (x.Id == Isolation.Read)
            {
                var seen = _diag!.Cascades.OrderByDescending(i => i.Start).Take(3).ToList();
                foreach (var i in seen) p.Children.Add(Ui.Note($"• Le {i.Start.ToLocalTime():dd/MM à HH:mm} : {IncidentText.What(i)}"));
                if (seen.Count == 0) p.Children.Add(Ui.Note("• Aucun incident relevé." + (_diag.Coverage == "" ? "" : " " + _diag.Coverage)));
            }
            if (x.Id == Isolation.Inventory)
                foreach (var c in _results.Select(r => r.Machine).LastOrDefault(m => m != null) is { } last ? Comparison.Parts(last, MachineContext.Of(_sys!)).All.DefaultIfEmpty("Aucun changement relevé depuis le dernier essai") : ["Aucun relevé précédent à comparer"])
                    p.Children.Add(Ui.Note("• " + c));
        }
        if (plan.Conclusion != "") { p.Children.Add(Ui.Section("Ce qu'on peut en dire")); p.Children.Add(Ui.Text(plan.Conclusion, 0)); }
        if (plan.Next is not { } next) return;
        p.Children.Add(Ui.Section($"Prochain essai : {char.ToLowerInvariant(next.Name[0])}{next.Name[1..]}"));
        p.Children.Add(Ui.Text(char.ToUpperInvariant(plan.Why[0]) + plan.Why[1..], 0));
        p.Children.Add(Ui.Note(PlanText.Tie($"Si vous faisiez toutes les étapes restantes : au plus {PlanText.Length(plan.Remaining)} de charge en tout. Vous pouvez vous arrêter après chacune.")));
        Button? go = null;
        go = Ui.Button("Préparer cet essai", $"Préparer cet essai : {next.Name}", "Isoler-preparer", () => OpenPrep(() => Isolation.Prepare(_sys!, next.Id, _gpuCard, k => _diskFolders.GetValueOrDefault(k)), go));
        p.Children.Add(go);
    }

    // ---- Comparer deux campagnes

    void CompareGuide(StackPanel p)
    {
        var all = Comparison.Campaigns(_results).Take(60).ToList();
        p.Children.Add(Ui.Note("Lancez les mêmes tests avant et après, en ne changeant qu'une chose à la fois : pilote, réglage, emplacement ou pièce."));
        if (all.Count < 2) { p.Children.Add(Ui.Text("Il faut au moins deux campagnes de tests pour comparer.", 6)); return; }
        int After() => all.FindIndex(c => c.At == _then) is >= 0 and var i ? i : 0;
        int Before() => all.FindIndex(c => c.At == _was) is >= 0 and var i ? i : 1;
        var names = all.Select(c => c.Title).ToList();
        p.Children.Add(Ui.Text("Avant", 6, bold: true));
        p.Children.Add(Pick("Campagne d'avant", "Comparer-avant", names, Before(), i => _was = all[i].At));
        p.Children.Add(Ui.Text("Après", 6, bold: true));
        p.Children.Add(Pick("Campagne d'après", "Comparer-apres", names, After(), i => _then = all[i].At));
        if (all[Before()].At >= all[After()].At) { p.Children.Add(Ui.Text("Choisissez une campagne « avant » plus ancienne que la campagne « après ».", 6, "Suspect")); return; }
        var c = Comparison.Of(all[Before()], all[After()]);
        p.Children.Add(Ui.Section("Ce qu'on peut en dire"));
        p.Children.Add(Ui.Text(c.Conclusion, 0));
        void List(string title, IReadOnlyList<string> l, string none) { p.Children.Add(Ui.Section(title)); foreach (var x in l.DefaultIfEmpty(none)) p.Children.Add(Ui.Text("• " + x, 4)); }
        List("Résultats", c.Results, "Aucun");
        List("Ce qui a changé dans le PC", c.Changed, "Aucun changement relevé");
        if (c.Unknown.Count > 0) List("Ce qu'on ne sait pas", c.Unknown, "");
        if (c.Protocol.Count > 0) List("Différences entre les essais", c.Protocol, "");
        List("Ce qui est resté pareil", c.Same, "Rien de certain");
    }

    // ---- Barrettes et tests faits ailleurs

    void ModuleGuide(StackPanel p)
    {
        p.Children.Add(Ui.Text(ModuleTrial.Safety, 0, "Suspect"));
        var (finding, next) = ModuleTrial.Conclude(Notes);
        p.Children.Add(Ui.Section("Ce qu'on peut en dire"));
        p.Children.Add(Ui.Text(finding, 0));
        if (next != "") p.Children.Add(Ui.Text(next, 6));
        void Entry(string title, string id, string kind, string[] subjects, int first)
        {
            p.Children.Add(Ui.Section(title));
            // Ce choix ne sert qu'à la note suivante : rien à redessiner.
            var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 240, MaxWidth = 460, Margin = new Thickness(0, 6, 0, 6) };
            AutomationProperties.SetName(box, title);
            AutomationProperties.SetAutomationId(box, id);
            foreach (var x in subjects) box.Items.Add(x);
            box.SelectedIndex = first;
            p.Children.Add(box);
            var line = new WrapPanel();
            line.Children.Add(Ui.Button("Noter : erreurs", $"{title} : noter des erreurs", id + "-erreurs", () => Note(new() { Kind = kind, Subject = subjects[box.SelectedIndex], Outcome = NoteEntry.Bad }, id)));
            line.Children.Add(Ui.Button("Noter : aucune erreur", $"{title} : noter aucune erreur", id + "-aucune", () => Note(new() { Kind = kind, Subject = subjects[box.SelectedIndex], Outcome = NoteEntry.Good }, id)));
            p.Children.Add(line);
            foreach (var n in Notes.Where(n => n.Kind == kind).OrderBy(n => n.At).ToList())
            {
                p.Children.Add(Ui.Text("• " + (kind == NoteEntry.External ? ExternalTests.Line(n) : $"{n.Subject}, le {n.At:dd/MM/yyyy à HH:mm} : {(n.Outcome == NoteEntry.Bad ? "erreurs" : "aucune erreur")}"), 4));
                p.Children.Add(Ui.Button("Retirer cette note", $"Retirer la note : {n.Subject}, {n.At:dd/MM à HH:mm}", "Retirer-" + n.Id, () => Forget(n, id)));
            }
        }
        var done = Notes.Where(n => n.Kind == NoteEntry.Module).Select(n => n.Subject).ToHashSet();
        Entry("Essai de barrettes", "Barrettes", NoteEntry.Module, ModuleTrial.Order, Math.Max(0, Array.FindIndex(ModuleTrial.Order, o => !done.Contains(o))));
        Entry("Test de mémoire fait au démarrage du PC", "Externe", NoteEntry.External, ExternalTests.Tools, 0);
    }
}
