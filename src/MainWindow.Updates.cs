// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Saumon.Core;
using Saumon.Core.Updates;

namespace Saumon;

/// Mises à jour : annonce discrète, vue détaillée et accord. Le service décide, la fenêtre montre. Un test passe toujours avant.
public partial class MainWindow
{
    /// Null : fenêtre de la recette ou des captures, sans mise à jour ni réseau.
    readonly UpdateService? _updates;
    /// Identifiant reçu de l'auxiliaire : cette fenêtre doit confirmer qu'elle est utilisable.
    readonly string? _after;
    readonly DispatcherTimer _daily = new() { Interval = TimeSpan.FromMinutes(10) };
    /// Vue ouverte : un test lancé ou fini dans une autre fenêtre change ce qui est possible.
    readonly DispatcherTimer _look = new() { Interval = TimeSpan.FromSeconds(1) };
    /// De la demande de lancement jusqu'à l'affichage du résultat.
    bool _testing;
    bool _readyLater, _closing;
    FrameworkElement? _updateFrom;

    const string Privacy = "Au plus une demande par jour, à l'ouverture ou pendant que l'application est ouverte, jamais pendant un test. GitHub reçoit une requête Internet ordinaire : votre adresse IP et la version de l'application. Aucun rapport, résultat, numéro de série ni inventaire du matériel n'est envoyé. Rien n'est téléchargé ni installé sans votre accord.";

    /// Question du premier lancement : l'essentiel d'abord, le reste à un clic.
    const string Consent = "Facultatif. Au plus une demande par jour, jamais pendant un test. GitHub reçoit votre adresse IP et la version de l'application. Aucun rapport ni résultat n'est envoyé.";
    const string ConsentMore = "Sans accord, aucune demande automatique ne part. Avec votre accord, elle part à l'ouverture ou pendant que l'application est ouverte. Aucun numéro de série ni inventaire du matériel n'est envoyé. Rien n'est téléchargé ni installé sans votre accord. Vous pouvez changer d'avis dans « Mises à jour ».";

    void SetUpUpdates()
    {
        if (_updates == null) return;
        _updates.Busy = () => _testing || _guard.Campaign || _guard.Replay ? UpdateService.AfterTest : _guard.Loading ? "Disponible dans un instant : lecture de la configuration en cours" : _guard.Saving ? "Disponible dans un instant : enregistrement en cours" : null;
        _updates.Changed += () => { if (Dispatcher.CheckAccess()) ShowUpdates(); else Dispatcher.BeginInvoke(ShowUpdates); };
        _daily.Tick += async (_, _) => await _updates.AutoAsync();
        string? before = null;
        _look.Tick += (_, _) => { if (!UpdateView.IsVisible) { _look.Stop(); return; } var now = _updates.Waiting; if (now != before) { before = now; ShowUpdates(); } };
        Closed += (_, _) => { _daily.Stop(); _look.Stop(); };
        UpdatePrivacy.Text = Privacy;
        UpdateEntry.Visibility = Visibility.Visible;
    }

    /// Fenêtre utilisable et données locales relues : bilan d'une mise à jour précédente, confirmation, puis seulement la recherche si elle est acceptée.
    async Task OpenUpdatesAsync()
    {
        if (_updates == null) return;
        var told = _updates.Open();
        if (_after != null)
        {
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle); // réellement affichée
            // Relu seulement après une confirmation : sinon ses fichiers sont peut-être déjà en cours de nettoyage.
            if (await _updates.ConfirmAsync(_after, Store.CountResults())) told = _updates.Open() ?? told;
        }
        if (told is { } t) Say(t.Text, "mise à jour", t.Alert);
        ShowUpdates();
        _daily.Start();
        await _updates.AutoAsync();
    }

    /// Avant toute charge : la mise à jour s'interrompt, ferme et supprime ses fichiers partiels, puis la place est prise. Null : essai impossible pour l'instant.
    async Task<IDisposable?> TakePlaceAsync()
    {
        if (_updates == null) return new MemoryStream(); // rien à réserver
        await _updates.YieldAsync();
        var place = _updates.EnterTest();
        if (place == null) Say("Aucun test lancé : une mise à jour de l'application est en train de se terminer. Réessayez dans quelques secondes.");
        ShowUpdates();
        return place;
    }

    // ---- Affichage : mis à jour sur place, le focus ne bouge pas.

    static string Mo(long bytes) => bytes <= 0 ? "taille inconnue" : $"{Math.Ceiling(bytes / 1e6):0} Mo";
    static void Show(UIElement e, bool on) => e.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
    /// Un texte inchangé n'est pas réécrit : un lecteur d'écran ne le répète pas.
    static bool Put(TextBlock t, string text) { if (t.Text == text) return false; t.Text = text; return true; }

    void ShowUpdates()
    {
        if (_updates is not { } u) return;
        var p = u.Prefs;
        string? wait = u.Waiting;
        bool busy = u.Phase is UpdatePhase.Checking or UpdatePhase.Downloading or UpdatePhase.Installing;
        string state = u.Phase == UpdatePhase.Checking ? "Recherche en cours…" : u.State switch
        {
            CheckState.Never => "Jamais vérifié",
            CheckState.Failed => "Vérification impossible",
            CheckState.Newer => $"Version {u.Known} disponible",
            _ => p.LastSuccess is { } ok && DateTime.UtcNow - ok < TimeSpan.FromDays(1) ? "Vous êtes à jour" : "Vous étiez à jour au dernier contrôle",
        };
        Put(UpdateEntryText, $"Version {u.Local} · " + (wait != null ? wait : u.Staged is { } s ? $"version {s} prête à installer" : u.State == CheckState.Never && u.Phase != UpdatePhase.Checking ? "mises à jour jamais vérifiées" : "mises à jour : " + state.ToLowerInvariant()));
        UpdateButton.IsEnabled = !_testing;

        // Vue détaillée
        if (Put(UpdateState, state) && UpdateView.IsVisible) Announce(UpdateState);
        Put(UpdateDates, $"Version installée : {u.Local}\nDernier contrôle réussi : {(p.LastSuccess is { } at ? $"{at.ToLocalTime():dd/MM/yyyy à HH:mm}" : "jamais")}"
            + (u.State == CheckState.Failed && p.LastAttempt is { } tried ? $"\nDernier essai : {tried.ToLocalTime():dd/MM/yyyy à HH:mm}, sans résultat" : "")
            + (u.State == CheckState.Failed && u.Known is { } known ? $"\nDernière version connue : {known}" : ""));
        string message = !u.PrefsReadable && u.Message == "" ? "Les réglages des mises à jour sont illisibles. Par prudence, la recherche automatique est désactivée. Vous pouvez la réactiver ici ; l'ancien fichier sera gardé en copie."
            : wait != null ? wait + "." : u.Message != "" ? u.Message : u.State == CheckState.Failed ? u.Failure : "";
        Show(UpdateMessage, message != "");
        if (Put(UpdateMessage, message) && message != "" && UpdateView.IsVisible) Announce(UpdateMessage);
        UpdateMessage.SetResourceReference(TextBlock.ForegroundProperty, u.Alert || !u.PrefsReadable ? "Suspect" : "Ink");
        UpdateCheck.IsEnabled = !busy && wait == null;
        UpdateAuto.IsChecked = p.Automatic == true;

        Show(UpdateBusy, busy);
        Put(UpdateBusyText, u.Phase switch
        {
            UpdatePhase.Checking => "Lecture de la dernière version publiée sur GitHub. Aucun fichier n'est téléchargé.",
            UpdatePhase.Downloading => u.Progress >= 1 ? "Vérification du fichier reçu…" : $"Téléchargement : {u.Progress * 100:0} % de {Mo(u.KnownSize)}",
            _ => "Préparation : sauvegarde de la version actuelle. L'application va se fermer puis se rouvrir. Cette étape ne peut plus être annulée.",
        });
        UpdateProgress.IsIndeterminate = u.Phase != UpdatePhase.Downloading;
        UpdateProgress.Value = u.Progress;
        Show(UpdateCancel, u.Phase is UpdatePhase.Checking or UpdatePhase.Downloading);

        bool ready = u.Phase == UpdatePhase.Ready && u.Staged != null;
        Show(UpdateReady, ready || u.Blocked);
        Show(UpdateInstall, ready); Show(UpdateWait, ready);
        UpdateInstall.IsEnabled = wait == null;
        UpdateDiscard.Content = u.Blocked ? "Tout fonctionne : supprimer les fichiers de la mise à jour…" : "Supprimer le téléchargement";
        Put(UpdateReadyText, u.Blocked ? "Une mise à jour n'a pas pu se terminer. Sa sauvegarde est conservée. Suivez la marche à suivre du message affiché en haut ; si l'application fonctionne normalement, vous pouvez supprimer ces fichiers."
            : ready ? $"L'installation de la version {u.Staged} prend quelques secondes : l'application se ferme, remplace ses fichiers et se rouvre. Le remplacement lui-même ne peut pas être annulé. Si la nouvelle version ne démarre pas, la version {u.Local} est rétablie." : "");

        var fresh = u.Found is { } f && f.Version > u.Local ? f : null;
        Show(UpdateNew, fresh != null);
        if (fresh != null)
        {
            // Le contrôle essaie réellement d'écrire dans le dossier : pas à chaque pour cent reçu.
            if (_obstacle is not { } seen || seen.For != fresh || seen.Phase != u.Phase) _obstacle = (fresh, u.Phase, u.InstallObstacle(fresh));
            string obstacle = _obstacle.Value.Why;
            Put(UpdateNewTitle, $"Version {fresh.Version}");
            Put(UpdateNewFacts, $"Version de départ : {u.Local} · version proposée : {fresh.Version} · téléchargement de {Mo(u.KnownSize)}");
            Show(UpdateNewWhy, obstacle != "" || p.Faulty == fresh.Version.ToString());
            Put(UpdateNewWhy, obstacle != "" ? $"Installation intégrée impossible : {obstacle}.\nVous pouvez l'installer vous-même : ouvrez la page de téléchargement, fermez l'application, puis décompressez le fichier .zip par-dessus l'ancienne version. Vos résultats et réglages sont à part et seront retrouvés."
                : "Cette version n'a pas démarré sur ce PC lors d'un essai précédent. L'ancienne avait été rétablie.");
            Show(UpdateDownload, obstacle == "" && !(ready && u.Staged == fresh.Version));
            Show(UpdatePage, obstacle != "");
            Show(UpdateLater, !(ready && u.Staged == fresh.Version));
            Show(UpdateIgnore, !(ready && u.Staged == fresh.Version));
            UpdateDownload.IsEnabled = !busy && wait == null;
            UpdateIgnore.Content = p.Ignored == fresh.Version.ToString() ? "Ne plus ignorer cette version" : "Ignorer cette version";
            Put(UpdateNotes, fresh.Notes == "" ? "Aucune note de version." : fresh.Notes);
        }
        ShowUpdateCard(u);
        StartButton.IsEnabled = CanStart;
    }

    (Release For, UpdatePhase Phase, string Why)? _obstacle;
    string _card = "";
    void ShowUpdateCard(UpdateService u)
    {
        string kind = _guard.Loading ? "" : u.Staged is { } s && !_readyLater ? $"prête {s}" : u.Offer is { } v && u.Staged != v ? $"offre {v}" : !_readyLater && u.PrefsReadable && u.Prefs.Automatic == null ? "accord" : "";
        Show(UpdateCard, kind != "");
        if (kind == _card) return;
        _card = kind;
        UpdateCardButtons.Children.Clear();
        void Add(string text, string id, Action click, string? name = null) => UpdateCardButtons.Children.Add(Ui.Button(text, name ?? text, id, click));
        Show(UpdateCardMore, false);
        if (kind == "") return;
        if (kind == "accord")
        {
            UpdateCardText.Text = "Rechercher automatiquement les mises à jour sur GitHub ?";
            UpdateCardNote.Text = Consent;
            UpdateCardMore.Text = ConsentMore;
            Add("Activer", "UpdateYes", async () => { u.SetAutomatic(true); Headline.Focus(); await u.AutoAsync(); }, "Activer la recherche automatique des mises à jour");
            Add("Non merci", "UpdateNo", () => { u.SetAutomatic(false); Headline.Focus(); }, "Ne pas rechercher automatiquement les mises à jour");
            Add("En savoir plus", "UpdateMore", () => { Show(UpdateCardMore, !UpdateCardMore.IsVisible); if (UpdateCardMore.IsVisible) Announce(UpdateCardMore); }, "En savoir plus sur la recherche des mises à jour : afficher ou masquer");
        }
        else if (u.Staged is { } ready && kind.StartsWith("prête", StringComparison.Ordinal))
        {
            UpdateCardText.Text = $"Version {ready} prête à installer";
            UpdateCardNote.Text = "Rien n'est installé sans votre accord, même en fermant l'application.";
            Add("Installer et redémarrer", "UpdateCardInstall", async () => await InstallUpdateAsync());
            Add("Plus tard", "UpdateCardWait", () => { _readyLater = true; Headline.Focus(); ShowUpdates(); }, "Installer plus tard");
        }
        else
        {
            UpdateCardText.Text = $"Version {u.Known} disponible · {Mo(u.KnownSize)}";
            UpdateCardNote.Text = "";
            Add("Voir les nouveautés", "UpdateSee", async () => { OpenUpdateView(LookButton.IsVisible ? LookButton : Headline); if (u.Found == null) await u.CheckAsync(); });
            Add("Plus tard", "UpdateSnooze", () => { u.Postpone(); Headline.Focus(); }, "Me le rappeler dans une semaine");
            Add("Ignorer cette version", "UpdateSkip", () => { u.Ignore(); Headline.Focus(); });
        }
        Show(UpdateCardNote, UpdateCardNote.Text != "");
        Announce(UpdateCardText);
    }

    // ---- Vue détaillée

    void Updates_Click(object sender, RoutedEventArgs e) => OpenUpdateView(UpdateButton);

    internal void OpenUpdateView(FrameworkElement from)
    {
        if (_updates == null || _testing) return;
        ClosePrep(back: false);
        _updateFrom = from;
        DiagnosisView.Visibility = Visibility.Collapsed;
        UpdateView.Visibility = Visibility.Visible;
        NowTab.IsSelected = true;
        UpdateScroll.ScrollToTop();
        _obstacle = null;
        _look.Start();
        ShowUpdates();
        Dispatcher.BeginInvoke(UpdateTitle.Focus, DispatcherPriority.Loaded);
    }

    void CloseUpdateView(bool back = true)
    {
        if (UpdateView.Visibility != Visibility.Visible) return;
        UpdateView.Visibility = Visibility.Collapsed;
        if (!back) return;
        DiagnosisView.Visibility = Visibility.Visible;
        if (Compact && _updateFrom == UpdateButton) PrepareTab.IsSelected = true;
        Dispatcher.BeginInvoke(() => _updateFrom?.Focus(), DispatcherPriority.Loaded);
    }

    void UpdateBack_Click(object sender, RoutedEventArgs e) => CloseUpdateView();
    async void UpdateCheck_Click(object sender, RoutedEventArgs e) => await _updates!.CheckAsync();
    async void UpdateDownload_Click(object sender, RoutedEventArgs e) => await _updates!.DownloadAsync();
    void UpdateCancel_Click(object sender, RoutedEventArgs e) => _updates!.Cancel();
    void UpdateLater_Click(object sender, RoutedEventArgs e) { _updates!.Postpone(); CloseUpdateView(); }
    void UpdateWait_Click(object sender, RoutedEventArgs e) { _readyLater = true; CloseUpdateView(); ShowUpdates(); }
    async void UpdateInstall_Click(object sender, RoutedEventArgs e) => await InstallUpdateAsync();

    void UpdateIgnore_Click(object sender, RoutedEventArgs e)
    {
        if (_updates!.Prefs.Ignored == _updates.Known?.ToString()) { _updates.Unignore(); return; }
        _updates.Ignore();
        CloseUpdateView();
    }

    async void UpdateAuto_Click(object sender, RoutedEventArgs e)
    {
        _updates!.SetAutomatic(UpdateAuto.IsChecked == true);
        await _updates.AutoAsync();
    }

    /// Adresse construite ici, jamais reprise d'une réponse. Ouverte par ce clic et rien d'autre.
    void UpdatePage_Click(object sender, RoutedEventArgs e)
    {
        try { _host.Open(new ProcessStartInfo(_updates!.Found!.Page) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception ex) { Say($"La page n'a pas pu s'ouvrir : {ex.Message}"); }
    }

    void UpdateDiscard_Click(object sender, RoutedEventArgs e)
    {
        if (_updates!.Blocked && !_confirm(new("Supprimer les fichiers de la mise à jour", "Supprimer la sauvegarde de l'ancienne version ?", ["À faire seulement si l'application fonctionne normalement.", "Le retour automatique à l'ancienne version ne sera plus possible.", "Vos résultats, rapports et réglages ne sont pas touchés."], "Supprimer"))) return;
        _updates.Discard();
        if (!_updates.Blocked) Hush("mise à jour");
        UpdateTitle.Focus();
    }

    internal async Task InstallUpdateAsync()
    {
        if (_updates is not { Staged: { } v } u || _testing) return;
        if (u.Waiting is { } wait) { Say($"L'installation attendra : {char.ToLowerInvariant(wait[0])}{wait[1..]}."); return; }
        if (!_confirm(new("Installer et redémarrer", $"Installer la version {v} à la place de la version {u.Local} ?",
            ["L'application se ferme, remplace ses propres fichiers, puis se rouvre. Comptez moins d'une minute.", "Pendant le remplacement, l'opération ne peut plus être annulée. N'éteignez pas le PC.", $"Si la version {v} ne démarre pas, la version {u.Local} est rétablie automatiquement.",
             "Vos résultats, rapports et réglages ne sont pas modifiés, ni les autres fichiers du dossier."], "Installer et redémarrer"))) return;
        if (await u.InstallAsync(Store.CountResults())) { _closing = true; Close(); return; }
        Say(u.Message, "mise à jour", u.Alert);
    }
}
