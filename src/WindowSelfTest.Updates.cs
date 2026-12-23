// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Saumon.Core;
using Saumon.Core.Updates;

namespace Saumon;

/// Mises à jour dans la vraie fenêtre : GitHub simulé, installation jetable, processus factices. Aucun fichier n'est remplacé ici.
public static partial class WindowSelfTest
{
    public static void RunUpdates(Action<string, bool> check) => Isolated(check, "Fenêtre, mises à jour : ", Consent, Banners, ByHand, Yields, Leaves, After, Sizes);

    static (UpdateSelfTest.Site S, Host H) Place(Func<string> data)
    {
        string dir = data();
        return (new UpdateSelfTest.Site(dir), new Host(dir, _ => Short()));
    }

    static MainWindow OpenWith(Host host, UpdateService u, Func<Confirm, bool>? confirm = null, string? after = null, double width = 1180, double height = 800)
    {
        var w = new MainWindow(host, _ => Answer.Yes, confirm ?? (_ => false), u, after) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowInTaskbar = false, ShowActivated = false };
        w.Show();
        w.Width = width; w.Height = height;
        Until(() => w.ResetButton.IsEnabled);
        Until(() => u.Phase != UpdatePhase.Checking && w.IsLoaded);
        Pump();
        return w;
    }

    static Button? CardButton(MainWindow w, string id) => Ui.Find<Button>(w.UpdateCard).FirstOrDefault(b => Id(b) == id);
    static void Press(MainWindow w, string id) { Click(CardButton(w, id)!); Pump(); }
    static void Escape(MainWindow w) => w.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w)!, 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
    static bool Done(UpdateService u) => Until(() => !u.Working);

    static void Consent(Action<string, bool> C, Func<string> data)
    {
        var (s, h) = Place(data);
        s.New();
        var w = OpenWith(h, s.Service());
        C("premier lancement : question non bloquante, aucune demande à GitHub", Shown(w.UpdateCard) && w.UpdateCardText.Text.Contains("Rechercher automatiquement") && w.StartButton.IsEnabled && s.Net.Asked.Count == 0);
        C("la question dit ce que GitHub reçoit et ce qui n'est pas envoyé", w.UpdateCardNote.Text.Contains("adresse IP") && w.UpdateCardNote.Text.Contains("Aucun rapport"));
        C("version installée visible à côté de l'entrée « Mises à jour »", w.UpdateEntryText.Text == "Version 0.2.1 · mises à jour jamais vérifiées" && Shown(w.UpdateButton));
        Press(w, "UpdateMore");
        C("« En savoir plus » : détails dépliés sur place, sans réponse donnée ni demande envoyée", Shown(w.UpdateCardMore) && w.UpdateCardMore.Text.Contains("sans votre accord") && w.UpdateCardNote.Text.StartsWith("Facultatif", StringComparison.Ordinal) && Shown(w.UpdateCard) && s.Net.Asked.Count == 0);
        Press(w, "UpdateNo");
        C("« Non merci » : la question disparaît, toujours aucune demande", !Shown(w.UpdateCard) && s.Net.Asked.Count == 0);
        Close(w);
        w = OpenWith(h, s.Service());
        C("redémarrage : question non reposée, aucune demande", !Shown(w.UpdateCard) && s.Net.Asked.Count == 0);
        Close(w);
        File.Delete(Path.Combine(s.Data, "mises-a-jour.json"));
        w = OpenWith(h, s.Service());
        Press(w, "UpdateYes");
        Until(() => w.UpdateCardText.Text.Contains("disponible"));
        C("« Activer » : une recherche, puis une annonce discrète avec la taille", s.Net.Asked.Count == 1 && w.UpdateCardText.Text == "Version 0.2.2 disponible · 1 Mo" && Banner(w) == "");
        Close(w);
        w = OpenWith(h, s.Service());
        C("redémarrage le même jour : annonce rappelée sans nouvelle demande", s.Net.Asked.Count == 1 && w.UpdateCardText.Text.StartsWith("Version 0.2.2", StringComparison.Ordinal));
        Close(w);
        s.Clock.Now += TimeSpan.FromDays(2);
        s.Net.Odd = (_, _) => throw new System.Net.Http.HttpRequestException(System.Net.Http.HttpRequestError.ConnectionError);
        w = OpenWith(h, s.Service());
        Until(() => s.Net.Asked.Count == 2 && w.UpdateEntryText.Text.Contains("impossible"));
        C("hors ligne : échec automatique discret, jamais « à jour », tests possibles", s.Net.Asked.Count == 2 && Banner(w) == "" && w.UpdateEntryText.Text.Contains("vérification impossible") && w.StartButton.IsEnabled);
        Close(w);
        // Fenêtre sans service : celle de la recette, des captures et des rapports.
        w = Open(h, _ => Answer.No);
        C("fenêtre sans service : aucune entrée, aucune question", !Shown(w.UpdateEntry) && !Shown(w.UpdateCard));
        Close(w);
    }

    static void Banners(Action<string, bool> C, Func<string> data)
    {
        var (s, h) = Place(data);
        s.New();
        s.Net.Notes = "## Nouveautés\n- [lien](https://exemple.test) <b>gras</b> ![image](https://exemple.test/i.png)";
        using (var u0 = s.Service()) u0.SetAutomatic(true);
        var w = OpenWith(h, s.Service());
        Until(() => CardButton(w, "UpdateSee") != null);
        Press(w, "UpdateSee");
        C("« Voir les nouveautés » : versions de départ et proposée, taille, « Télécharger »", Shown(w.UpdateView) && w.UpdateNewFacts.Text.Contains("0.2.1") && w.UpdateNewFacts.Text.Contains("0.2.2") && w.UpdateNewFacts.Text.Contains("1 Mo") && Shown(w.UpdateDownload) && s.Net.Count("/assets/") == 0);
        C("notes affichées en texte simple : ni lien actif, ni image, ni balise interprétée", w.UpdateNotes.Text.Contains("<b>gras</b>") && w.UpdateNotes.Text.Contains("https://exemple.test") && !Ui.Find<Image>(w.UpdateView).Any() && w.UpdateNotes.Inlines.All(i => i is System.Windows.Documents.Run));
        Escape(w); Pump();
        C("Échap : retour à la vue précédente", !Shown(w.UpdateView) && Shown(w.DiagnosisView));
        Press(w, "UpdateSnooze");
        C("« Plus tard » : l'annonce disparaît", !Shown(w.UpdateCard));
        Close(w);
        w = OpenWith(h, s.Service());
        C("« Plus tard » mémorisé", !Shown(w.UpdateCard));
        Click(w.UpdateButton); Pump();
        Click(w.UpdateCheck); Until(() => Shown(w.UpdateNew));
        C("la recherche demandée retrouve la version reportée", w.UpdateNewTitle.Text == "Version 0.2.2");
        Click(w.UpdateIgnore); Pump();
        C("« Ignorer cette version » : retour, aucune annonce", !Shown(w.UpdateView) && !Shown(w.UpdateCard));
        s.Clock.Now += TimeSpan.FromDays(30);
        s.New("0.2.3");
        Close(w);
        w = OpenWith(h, s.Service());
        Until(() => Shown(w.UpdateCard));
        C("la version suivante est annoncée", w.UpdateCardText.Text.StartsWith("Version 0.2.3", StringComparison.Ordinal));
        Close(w);
    }

    static void ByHand(Action<string, bool> C, Func<string> data)
    {
        var (s, h) = Place(data);
        s.New("0.2.1");
        var w = OpenWith(h, s.Service());
        w.UpdateButton.Focus();
        Click(w.UpdateButton); Pump(); Pump();
        C("« Mises à jour » : vue ouverte, titre annoncé au lecteur d'écran", Shown(w.UpdateView) && Focused(w) == w.UpdateTitle && AutomationProperties.GetHeadingLevel(w.UpdateTitle) == AutomationHeadingLevel.Level1);
        C("« Jamais vérifié » et version installée", w.UpdateState.Text == "Jamais vérifié" && w.UpdateDates.Text.Contains("Version installée : 0.2.1") && w.UpdateDates.Text.Contains("jamais"));
        Click(w.UpdateCheck); Until(() => w.UpdateState.Text == "Vous êtes à jour" || w.UpdateMessage.IsVisible);
        C("« Vous êtes à jour », avec la date du contrôle réussi", w.UpdateState.Text is "Vous êtes à jour" or "Vous étiez à jour au dernier contrôle" && !w.UpdateDates.Text.Contains("jamais"));
        s.Net.Odd = (_, _) => throw new System.Net.Http.HttpRequestException(System.Net.Http.HttpRequestError.NameResolutionError);
        Click(w.UpdateCheck); Until(() => w.UpdateState.Text == "Vérification impossible");
        C("« Vérification impossible », raison précise, dernier succès toujours daté", w.UpdateMessage.IsVisible && w.UpdateMessage.Text.Contains("DNS") && w.UpdateDates.Text.Contains("Dernier essai"));
        w.UpdateAuto.IsChecked = true;
        w.UpdateAuto.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Until(() => UpdatePrefs.Load().Prefs.Automatic == true);
        C("case de recherche automatique : enregistrée", UpdatePrefs.Load().Prefs.Automatic == true);
        Click(w.UpdateBack); Pump(); Pump();
        C("« Retour » : le clavier revient sur le bouton d'entrée", Focused(w) == w.UpdateButton);
        Close(w);

        // GitHub ne donne pas l'empreinte du paquet.
        s = Place(data).S; s.New(); s.Net.Digest = _ => null;
        w = OpenWith(h, s.Service());
        Click(w.UpdateButton); Pump(); Click(w.UpdateCheck); Until(() => Shown(w.UpdateNew));
        C("sans empreinte : version annoncée, téléchargement intégré absent et expliqué, page proposée", !Shown(w.UpdateDownload) && Shown(w.UpdatePage) && w.UpdateNewWhy.Text.Contains("empreinte") && w.UpdateNewWhy.Text.Contains(".zip"));
        Close(w);
    }

    static void Yields(Action<string, bool> C, Func<string> data)
    {
        var (s, h) = Place(data);
        h.CoreCount = 2;
        s.New();
        UpdateSelfTest.Slow? body = null;
        s.Net.Body = d => body = new UpdateSelfTest.Slow(d, d.Length / 2);
        var u = s.Service();
        var w = OpenWith(h, u);
        Click(w.NoneButton);
        Choose(w, "Mémoire");
        Click(w.UpdateButton); Pump(); Click(w.UpdateCheck); Until(() => Shown(w.UpdateDownload));
        Click(w.UpdateDownload);
        Until(() => body?.Reached.Task.IsCompleted == true && w.UpdateProgress.Value > 0);
        C("téléchargement : avancement et « Annuler » visibles, tests toujours possibles", Shown(w.UpdateCancel) && w.UpdateBusyText.Text.Contains('%') && w.StartButton.IsEnabled);
        bool clean = false;
        h.Loads.Clear();
        w.StartButton.IsEnabledChanged += (_, _) => { };
        Click(w.StartButton);
        Until(() => h.Loads.Count > 0);
        clean = body!.Closed && !Directory.Exists(s.Work) && !u.Working;
        C("test lancé pendant un téléchargement : transfert fermé et fichiers supprimés avant la première charge", clean && h.Loads.Count > 0);
        C("pendant le test : mises à jour indisponibles, raison affichée", w.UpdateEntryText.Text.Contains(UpdateService.AfterTest) && !w.UpdateButton.IsEnabled && !Shown(w.UpdateCard));
        int asked = s.Net.Asked.Count;
        u.CheckAsync(); u.DownloadAsync();
        C("pendant le test : aucune recherche ni téléchargement, même appelés directement", s.Net.Asked.Count == asked && !u.Working);
        C("place réservée pour les autres fenêtres", s.Gate.TestActive && s.Gate.EnterUpdate() == null);
        body.Go.TrySetResult();
        Until(() => Idle(w));
        C("test fini : place rendue, version toujours en attente d'accord", !s.Gate.TestActive && Store.LoadResults().Count == 3 && u.Staged == null && s.IsOld);
        Until(() => !w.UpdateEntryText.Text.Contains(UpdateService.AfterTest), 5);
        C("après le test : l'entrée redevient utilisable", w.UpdateButton.IsEnabled && !w.UpdateEntryText.Text.Contains(UpdateService.AfterTest));

        // Une autre fenêtre remplace les fichiers.
        h.Loads.Clear();
        using (s.Gate.EnterUpdate())
        {
            Click(w.NoneButton); Choose(w, "Mémoire");
            Click(w.StartButton); Pump();
            C("remplacement en cours ailleurs : test refusé et expliqué, aucune charge", h.Loads.Count == 0 && Banner(w).Contains("Aucun test lancé") && w.StartButton.IsEnabled);
        }
        Close(w);
    }

    static void Leaves(Action<string, bool> C, Func<string> data)
    {
        var (s, h) = Place(data);
        s.New();
        UpdateSelfTest.Slow? body = null;
        s.Net.Body = d => body = new UpdateSelfTest.Slow(d, d.Length / 2);
        var u = s.Service();
        var w = OpenWith(h, u);
        u.CheckAsync(); Done(u);
        u.DownloadAsync(); Until(() => body?.Reached.Task.IsCompleted == true);
        Close(w);
        C("fermeture pendant un téléchargement : annulé, nettoyé, jamais installé", !w.IsVisible && body!.Closed && !Directory.Exists(s.Work) && s.Helpers == 0 && s.IsOld && s.Untouched);

        s.Net.Body = null;
        bool agree = false;
        Confirm? shown = null;
        u = s.Service();
        w = OpenWith(h, u, c => { shown = c; return agree; });
        u.CheckAsync(); Done(u); u.DownloadAsync(); Done(u); Pump();
        C("paquet vérifié : « Installer et redémarrer » ou « Plus tard »", w.UpdateCardText.Text == "Version 0.2.2 prête à installer" && CardButton(w, "UpdateCardInstall") != null && CardButton(w, "UpdateCardWait") != null);
        Press(w, "UpdateCardInstall");
        C("accord refusé : rien ne se passe ; la phase non annulable est annoncée", shown!.Details.Any(l => l.Contains("ne peut plus être annulée")) && s.Helpers == 0 && w.IsVisible && u.Phase == UpdatePhase.Ready);
        Press(w, "UpdateCardWait");
        C("« Plus tard » : l'annonce se retire, le paquet reste", !Shown(w.UpdateCard) && u.Staged != null);
        Close(w);
        C("fermeture normale : jamais une autorisation d'installer", s.Helpers == 0 && s.IsOld && s.Gate.EnterTest() is { } t && Free(t));
        u = s.Service();
        w = OpenWith(h, u, _ => agree);
        C("réouverture : le paquet prêt est proposé de nouveau", w.UpdateCardText.Text.Contains("prête à installer"));
        s.HelperAnswers = false; agree = true;
        Press(w, "UpdateCardInstall"); Until(() => u.Phase != UpdatePhase.Installing);
        C("installation impossible à démarrer : fenêtre gardée, raison affichée", w.IsVisible && Banner(w).Contains("Votre version actuelle est conservée") && w.StartButton.IsEnabled);
        s.HelperAnswers = true;
        bool closed = false; w.Closed += (_, _) => closed = true;
        Press(w, "UpdateCardInstall"); Until(() => closed);
        C("accord donné : l'auxiliaire est lancé, puis la fenêtre se ferme", closed && s.Helpers == 2);
        u.Dispose();
        static bool Free(IDisposable d) { d.Dispose(); return true; }
    }

    static void After(Action<string, bool> C, Func<string> data)
    {
        var (s, h) = Place(data);
        var p = s.New();
        var tx = s.Engaged(p);
        tx.Replace(); tx.Move(Stage.Relaunched);
        var w = OpenWith(h, s.Service(local: "0.2.2", open: false), after: tx.Journal.Id);
        Until(() => Banner(w).Contains("installée"));
        C("après l'installation : la fenêtre confirme une fois utilisable et le dit", Banner(w).Contains("Version 0.2.2 installée") && Banner(w).StartsWith("● Information", StringComparison.Ordinal));
        Until(() => !Directory.Exists(s.Work), 5);
        C("après l'installation : anciens résultats lisibles, dossier de travail supprimé", Store.CountResults() == 2 && !Directory.Exists(s.Work) && s.Untouched && s.IsNew(p));
        Close(w);

        (s, h) = Place(data);
        tx = s.Engaged(s.New()); tx.Move(Stage.Restored, "La version 0.2.2 s'est fermée avant d'être prête.", true);
        w = OpenWith(h, s.Service(open: false), after: tx.Journal.Id); // rouverte par l'auxiliaire : son nettoyage ne doit pas brouiller le message
        C("après un retour : expliqué, sans accuser le matériel ni un journal illisible", Banner(w).Contains("La version 0.2.1 a été rétablie") && Banner(w).Contains("Cela ne dit rien de votre matériel") && !Banner(w).Contains("illisible"));
        Close(w);

        (s, h) = Place(data);
        tx = s.Engaged(s.New()); tx.Replace(); tx.Move(Stage.Blocked, "Retour impossible.");
        bool agree = false;
        w = OpenWith(h, s.Service(open: false), _ => agree);
        C("mise à jour bloquée : alerte, emplacement exact de la sauvegarde", Banner(w).StartsWith("▲ Alerte", StringComparison.Ordinal) && Banner(w).Contains(tx.BackupExe));
        Click(w.UpdateButton); Pump(); Click(w.UpdateDiscard); Pump();
        C("sauvegarde gardée tant que sa suppression n'est pas confirmée", File.Exists(tx.BackupExe));
        agree = true; Click(w.UpdateDiscard); Pump();
        C("suppression confirmée : dossier de travail rangé, le reste intact", !Directory.Exists(s.Work) && s.Untouched);
        Close(w);
    }

    static void Sizes(Action<string, bool> C, Func<string> data)
    {
        var (s, h) = Place(data);
        s.New();
        s.Net.Notes = string.Join("\n", Enumerable.Range(1, 60).Select(i => $"- Nouveauté {i} avec une explication assez longue pour passer à la ligne sur un petit écran"));
        // 1 366 × 768 à 150 % et 1 280 × 720 à 200 %, barre des tâches déduite.
        foreach (var (width, height, name) in new[] { (911.0, 464.0, "150 %"), (640.0, 330.0, "200 %") })
        {
            var u = s.Service();
            var w = OpenWith(h, u, width: width, height: height);
            w.MinWidth = Math.Min(w.MinWidth, width); w.MinHeight = Math.Min(w.MinHeight, height); w.Width = width; w.Height = height;
            Pump();
            if (w.Compact) w.PrepareTab.IsSelected = true;
            Pump();
            w.UpdateButton.BringIntoView(); Pump();
            bool entry = Shown(w.UpdateButton);
            Click(w.UpdateButton); Pump(); Click(w.UpdateCheck); Until(() => Shown(w.UpdateNew)); Pump();
            bool reach = true;
            foreach (var b in new[] { w.UpdateCheck, w.UpdateDownload, w.UpdateIgnore }) { b.BringIntoView(); Pump(); reach &= Inside(w, b); }
            C($"petit écran à {name} : entrée, boutons et retour atteignables, aucun texte coupé en largeur", entry && reach && Inside(w, w.UpdateBack) && w.UpdateScroll.ScrollableWidth == 0 && w.UpdateNotes.ActualWidth <= w.UpdateScroll.ViewportWidth);
            C($"petit écran à {name} : chaque commande a un nom et se rejoint au clavier", Ui.Find<Button>(w.UpdateView).Where(Shown).All(b => b.Focusable && b.IsTabStop && (Name(b) != "" || b.Content is string { Length: > 0 })) && Name(w.UpdateAuto) != "" && Name(w.UpdateProgress) != "");
            Click(w.UpdateBack); Pump(); Pump();
            C($"petit écran à {name} : retour au bouton d'entrée, dans son onglet", Focused(w) == w.UpdateButton);
            Close(w);
        }
    }
}
