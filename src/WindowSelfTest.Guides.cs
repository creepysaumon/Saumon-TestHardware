// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Windows.Controls;
using Saumon.Core;

namespace Saumon;

/// Onglet « Guides » dans la vraie fenêtre : rien ne se lance sans un second clic, les choix sont gardés, le clavier ne se perd pas.
public static partial class WindowSelfTest
{
    /// U01 : le même écart, vu depuis « Maintenant », « Historique », le rapport, le nom lu à voix haute et la vue compacte.
    static void Graded(Action<string, bool> C, Func<string> data)
    {
        string dir = data();
        var fault = new CpuFault { Core = 1, Located = true, Where = "Cœur 1", Same = "réussi 3 fois", Witness = "réussi 3 fois", Expected = "1", Obtained = "2" };
        var host = new Host(dir, _ => new() { Raw = new Workers.Msg { T = "error", Component = "cpu", Text = "Cœur 1 : attendu 1, obtenu 2", Core = 1, Fault = fault }.ToJson(), DoneAt = DateTime.UtcNow.AddSeconds(0.5) });
        var w = Open(host, _ => Answer.Yes);
        Choose(w, "Processeur");
        Click(w.StartButton);
        Until(() => w.StopButton.IsVisible);
        C("U01 : durée et arrêt visibles pendant le test", w.StopButton.IsVisible && w.StopButton.IsEnabled && w.TotalTime.IsVisible);
        Until(() => host.Loads.Count > 0 && Idle(w));
        w.NowTab.IsSelected = true; Pump();
        string now = Texts(w.Cards), spokenNow = string.Join("|", Ui.Find<System.Windows.Controls.Border>(w.Cards).Select(Name).Where(n => n.StartsWith("Processeur", StringComparison.Ordinal)));
        w.HistoryTab.IsSelected = true; Pump();
        string past = Texts(w.PastCards), spokenPast = string.Join("|", Ui.Find<System.Windows.Controls.Border>(w.PastCards).Select(Name).Where(n => n.StartsWith("Processeur", StringComparison.Ordinal)));
        string report = System.Net.WebUtility.HtmlDecode(w.Compose(true));
        w.Width = 620; w.Height = 560; Pump(); Pump();
        w.NowTab.IsSelected = true; Pump();
        string compact = Texts(w.Cards);
        bool Said(string t) => t.Contains(Proofs.Once, StringComparison.OrdinalIgnoreCase) && !t.Contains(Correlation.Reproduced, StringComparison.OrdinalIgnoreCase);
        C("U01 : écart unique, même degré de preuve dans Maintenant, Historique, le rapport et la vue compacte, jamais « reproduit »", new[] { now, past, report, compact }.All(Said) && w.Compact);
        C("U01 : même verdict lu à voix haute dans les deux onglets", spokenNow != "" && spokenNow.Split('|')[0] == spokenPast.Split('|')[0]);
        C("U01 : vue compacte, durée et lancement toujours atteignables", w.StartButton.IsVisible && w.TotalTime.IsVisible);
        Close(w);
    }

    static void Guided(Action<string, bool> C, Func<string> data)
    {
        string dir = data();
        var host = new Host(dir, _ => Short());
        var w = Open(host, _ => Answer.Yes);
        ComboBox Guide(string id) => Ui.Find<ComboBox>(w.GuidesPanel).First(c => Id(c) == id);
        Expander Part(string id) => Ui.Find<Expander>(w.GuidesPanel).First(x => Id(x) == "Guide-" + id);
        w.GuidesTab.IsSelected = true;
        Pump();
        C("guides : fiche ouverte, les autres repliés, rien de lancé", Part("reception").IsExpanded && !Part("isoler").IsExpanded && Texts(w.GuidesPanel).Contains("Ce que vous seul pouvez vérifier") && host.Loads.Count == 0);
        C("guides : chaque liste et chaque bouton a un nom pour un lecteur d'écran", Ui.Find<ComboBox>(w.GuidesPanel).All(c => Name(c) != "") && Ui.Find<Button>(w.GuidesPanel).Where(b => b.IsVisible && b.TemplatedParent == null).All(b => Name(b) != ""));

        Guide("Controle-1").SelectedIndex = 2;
        Pump();
        C("vérification à l'œil : enregistrée, gardée à l'écran, le clavier reste sur la même liste", Store.LoadNotes() is [{ Kind: NoteEntry.Check, Outcome: NoteEntry.Bad }] && Guide("Controle-1").SelectedIndex == 2 && Focused(w) is ComboBox c1 && Id(c1) == "Controle-1");
        C("fiche : la réponse y est, dite constatée par vous", w.Sheet().Humans[0] is { Mark: "bad", By: ReceptionSheet.ByYou });

        Click(Ui.Find<Button>(w.GuidesPanel).First(b => Id(b) == "Reception-Quick"));
        Pump();
        C("« Choisir ces tests » : essais séparés cochés, charge combinée non, rien de lancé", w.Quick.IsChecked == true && Ticked(w).Contains("Test-cpu") && Ticked(w).Contains("Test-ram") && !Ticked(w).Contains("Test-power") && host.Loads.Count == 0);

        w.GuidesTab.IsSelected = true;
        Part("isoler").IsExpanded = true;
        Pump();
        Guide("Symptome").SelectedIndex = 1;
        Pump();
        C("isoler : étapes et prochain essai affichés", w.Isolating is { Next.Id: "cpu" } && Texts(w.GuidesPanel).Contains("Prochain essai : processeur seul"));
        var before = Ticked(w);
        Click(Ui.Find<Button>(w.GuidesPanel).First(b => Id(b) == "Isoler-preparer"));
        Pump();
        C("isoler : essai présenté avant tout lancement, guides hors d'atteinte pendant ce temps", w.PrepView.IsVisible && Texts(w.PrepFacts).Contains("aucun autre ne s'enchaîne") && host.Loads.Count == 0 && !w.GuidesTab.IsEnabled);
        Click(w.PrepBack);
        Pump();
        C("isoler : « Retour » ramène au guide, sélection intacte", w.GuidesTab.IsSelected && w.GuidesTab.IsEnabled && Ticked(w).SequenceEqual(before));
        Click(Ui.Find<Button>(w.GuidesPanel).First(b => Id(b) == "Isoler-preparer"));
        Click(w.PrepStart);
        Until(() => host.Loads.Count > 0 && Idle(w));
        C("isoler : un seul essai lancé, aucun autre à la suite", host.Loads.SequenceEqual(["cpu"]));

        w.GuidesTab.IsSelected = true;
        Part("barrettes").IsExpanded = true;
        Pump();
        Click(Ui.Find<Button>(w.GuidesPanel).First(b => Id(b) == "Externe-aucune"));
        Pump();
        C("test fait ailleurs : noté, visible, sans minute", Texts(w.GuidesPanel).Contains("Noté par vous, non vérifié par l'application"));
        Click(Named(w.GuidesPanel, "Retirer la note"));
        Pump();
        C("note retirée : les autres restent", Store.LoadNotes() is [{ Kind: NoteEntry.Check }]);
        Part("comparer").IsExpanded = true;
        Pump();
        C("comparer : une seule campagne, dit sans erreur", Texts(w.GuidesPanel).Contains("au moins deux campagnes"));
        Close(w);
    }
}
