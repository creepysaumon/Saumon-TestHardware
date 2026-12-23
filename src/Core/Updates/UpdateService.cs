// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Diagnostics;

namespace Saumon.Core.Updates;

public enum UpdatePhase { Idle, Checking, Downloading, Ready, Installing }
/// Ce que dit le dernier contrôle : jamais « à jour » sur une erreur.
public enum CheckState { Never, Current, Newer, Failed }

/// Tout ce dont le service a besoin, remplaçable par la recette : horloge, réseau, installation, lancement de l'auxiliaire.
public sealed class UpdateContext
{
    public required ReleaseClient Client { get; init; }
    public required UpdateGate Gate { get; init; }
    public required string Dir { get; init; }
    public required TrustedKeys Keys { get; init; }
    public AppVersion Local { get; init; } = AppVersion.Local;
    public TimeProvider Clock { get; init; } = TimeProvider.System;
    /// Raison qui empêche l'installation intégrée, ou vide.
    public Func<string> Obstacle { get; init; } = () => "";
    public string License { get; init; } = Installation.OwnLicense;
    public Func<string, long?> Free { get; init; } = dir => { try { return new DriveInfo(Path.GetPathRoot(dir)!).AvailableFreeSpace; } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; } };
    /// Lance l'auxiliaire et attend qu'il tienne la place. Faux : il n'a pas répondu.
    public Func<UpdateTransaction, CancellationToken, Task<bool>> StartHelper { get; init; } = (_, _) => Task.FromResult(false);
}

/// Recherche, téléchargement et accord d'installation. Un seul travail à la fois, toujours interrompu par un test.
/// Employé depuis le fil de la fenêtre ; ne connaît pas la fenêtre.
public sealed class UpdateService(UpdateContext c) : IDisposable
{
    public const string AfterTest = "Disponible après le diagnostic";
    const long Margin = 200L << 20;

    public UpdatePhase Phase { get; private set; }
    public AppVersion Local => c.Local;
    /// Version trouvée pendant cette session, avec ses notes.
    public Release? Found { get; private set; }
    public double Progress { get; private set; }
    /// Dernier message précis d'une action demandée ; vide sinon.
    public string Message { get; private set; } = "";
    public bool Alert { get; private set; }
    public event Action? Changed;

    /// Raison d'attendre, donnée par la fenêtre (test, chargement, rejeu), ou null.
    public Func<string?> Busy { get; set; } = () => null;

    CancellationTokenSource? _stop;
    Task _work = Task.CompletedTask;
    Task? _check;
    bool _yielded;
    UpdatePrefsFile _prefs = new();
    bool _prefsReadable = true;
    UpdateTransaction? _tx;
    string _failure = "";

    public UpdatePrefsFile Prefs => _prefs;
    public bool PrefsReadable => _prefsReadable;
    /// Paquet prêt à installer, ou null.
    public AppVersion? Staged => _tx?.Journal.Stage == Stage.Ready ? AppVersion.Parse(_tx.Journal.To) : null;
    public bool Blocked => _tx?.Journal.Stage == Stage.Blocked;
    DateTime Now => c.Clock.GetUtcNow().UtcDateTime;

    /// Un test, une trace non rangée ou un processus de test, ici ou dans une autre fenêtre : aucune recherche, aucun téléchargement, aucune installation.
    public string? Waiting => Busy() is { } why ? why : Store.TracePending || c.Gate.TestActive ? AfterTest : null;

    void Set(UpdatePhase p) { Phase = p; Changed?.Invoke(); }
    void Say(string text, bool alert = false) { Message = text; Alert = alert; Changed?.Invoke(); }

    // ---- Ouverture

    /// Relit les réglages et ce qu'une mise à jour précédente a laissé. Renvoie de quoi informer l'utilisateur, ou null. Aucun accès réseau.
    /// Une transaction finie est annoncée une fois, puis ses fichiers sont supprimés.
    public (string Text, bool Alert)? Open()
    {
        (_prefs, _prefsReadable) = UpdatePrefs.Load();
        var (state, tx) = UpdateTransaction.Open(c.Dir);
        _tx = tx;
        if (state == FolderState.Unreadable) return ($"Le journal d'une mise à jour précédente est illisible. Rien n'a été supprimé : le dossier « {UpdateTransaction.FolderName} », à côté de l'application, est conservé. Si l'application fonctionne normalement, vous pouvez le supprimer vous-même.", true);
        if (tx == null) return null;
        var j = tx.Journal;
        (string, bool)? told = null;
        switch (j.Stage)
        {
            case Stage.Confirmed: told = ($"Version {j.To} installée. Vos résultats et vos réglages sont conservés.", false); Finish(); break;
            case Stage.Restored:
                if (j.Faulty) Save(p => p.Faulty = j.To);
                told = (j.Faulty ? $"{j.Reason} La version {j.From} a été rétablie et fonctionne comme avant. La version {j.To} ne sera plus proposée d'elle-même. Vos résultats sont conservés. Cela ne dit rien de votre matériel."
                    : $"La version {j.To} n'a pas été installée. {j.Reason} La version {j.From} est conservée, vos résultats aussi.", true);
                Finish();
                break;
            case Stage.Blocked: told = ($"{j.Reason} Rien n'a été écrasé.\n{UpdateHelper.Procedure(c.Dir)}", true); break;
            case Stage.Download: Finish(); break; // coupure pendant un téléchargement : rien d'utilisable
            case Stage.Ready:
                if (!(AppVersion.Parse(j.To)!.Value > c.Local) || j.From != c.Local.ToString()) { Finish(); break; } // version installée à la main entre-temps
                if (j.Reason != "") told = (j.Reason, true);
                Phase = UpdatePhase.Ready;
                break;
        }
        Changed?.Invoke();
        return told;
    }

    /// Supprime les fichiers d'une transaction terminée. L'auxiliaire peut encore se fermer : on réessaie un moment, puis à la prochaine ouverture.
    void Finish()
    {
        if (_tx is not { } tx) return;
        _tx = null;
        _ = Task.Run(async () =>
        {
            for (int i = 0; i < 40; i++)
            {
                using (var work = c.Gate.HelperActive ? null : c.Gate.EnterWork()) if (work != null && tx.Clean()) return;
                await Task.Delay(500).ConfigureAwait(false);
            }
        });
    }

    /// Fenêtre ouverte par l'auxiliaire : dit que cette version est utilisable, puis attend qu'il en prenne acte.
    /// Faux : rien à confirmer (retour à l'ancienne version, par exemple), l'état déjà lu reste le bon.
    public async Task<bool> ConfirmAsync(string id, int results)
    {
        if (_tx is not { } tx || tx.Journal.Id != id || tx.Journal.Stage != Stage.Relaunched || tx.Journal.To != c.Local.ToString()) return false;
        await Task.Run(() => tx.Confirm(c.Local, results));
        for (int i = 0; i < 150 && UpdateTransaction.Open(c.Dir).Tx?.Journal.Stage == Stage.Relaunched && c.Gate.HelperActive; i++) await Task.Delay(200);
        if (!c.Gate.HelperActive && UpdateTransaction.Open(c.Dir).Tx is { Journal.Stage: Stage.Relaunched } alone && alone.Confirmed(null)) alone.Move(Stage.Confirmed, "");
        return true;
    }

    // ---- Réglages

    void Save(Action<UpdatePrefsFile> change)
    {
        string? why = UpdatePrefs.Change(p => { change(p); return true; });
        (_prefs, _prefsReadable) = UpdatePrefs.Load();
        if (why != null) Say($"Ce réglage n'a pas pu être enregistré ({why.TrimEnd('.')}).", true);
        Changed?.Invoke();
    }

    public void SetAutomatic(bool on) => Save(p => p.Automatic = on);
    public void Postpone() { if (Known is { } v) Save(p => { p.Postponed = v.ToString(); p.PostponedUntil = Now + UpdatePrefs.Delay; }); }
    public void Ignore() { if (Known is { } v) Save(p => p.Ignored = v.ToString()); }
    public void Unignore() => Save(p => { p.Ignored = null; p.Postponed = null; p.PostponedUntil = null; });

    /// Version plus récente connue, de cette session ou du dernier contrôle réussi.
    public AppVersion? Known => (Found?.Version ?? AppVersion.Parse(_prefs.Known)) is { } v && v > c.Local ? v : null;
    public long KnownSize => Found?.Zip?.Size ?? _prefs.KnownSize;

    /// À annoncer d'elle-même : plus récente, ni ignorée, ni reportée, ni défaillante ici. La version suivante redevient éligible.
    public AppVersion? Offer
    {
        get
        {
            if (Known is not { } v) return null;
            string s = v.ToString();
            bool postponed = _prefs.Postponed == s && _prefs.PostponedUntil is { } until && until > Now && until <= Now + UpdatePrefs.Delay;
            return _prefs.Ignored == s || _prefs.Faulty == s || postponed ? null : v;
        }
    }

    public CheckState State => _failure != "" || _prefs.LastAttempt > (_prefs.LastSuccess ?? DateTime.MinValue) ? CheckState.Failed : _prefs.LastSuccess == null ? CheckState.Never : Known != null ? CheckState.Newer : CheckState.Current;

    // ---- Recherche

    /// Recherche automatique : accord lisible, application au repos, une tentative par 24 heures. Un échec reste discret.
    public Task AutoAsync() => Phase is UpdatePhase.Checking or UpdatePhase.Downloading or UpdatePhase.Installing || Waiting != null || c.Gate.UpdateActive || !UpdatePrefs.TryReserve(Now) ? Task.CompletedTask : Check(manual: false);

    /// Recherche demandée : dépasse la cadence locale, jamais le délai exigé par GitHub. Deux demandes simultanées n'en font qu'une.
    public Task CheckAsync()
    {
        if (_check is { IsCompleted: false } running) return running;
        if (Phase is UpdatePhase.Downloading or UpdatePhase.Installing) return Task.CompletedTask;
        if (Waiting is { } why) { Say(why + "."); return Task.CompletedTask; }
        (_prefs, _prefsReadable) = UpdatePrefs.Load();
        if (_prefs.NotBefore is { } until && until > Now && until <= Now.AddDays(1)) { Say($"GitHub demande d'attendre avant une nouvelle recherche. Réessayez après {until.ToLocalTime():HH:mm}.", true); return Task.CompletedTask; }
        if (_prefsReadable) UpdatePrefs.Change(p => { p.LastAttempt = Now; return true; }, replaceUnreadable: false);
        return Check(manual: true);
    }

    Task Check(bool manual) => _check = Run(UpdatePhase.Checking, async stop =>
    {
        if (manual) { Message = ""; Alert = false; }
        try
        {
            var r = await c.Client.LatestAsync(stop);
            stop.ThrowIfCancellationRequested(); // réponse arrivée après une demande de test : écartée
            Found = r;
            _failure = "";
            if (_prefsReadable) UpdatePrefs.Change(p => { p.LastSuccess = Now; p.LastAttempt = p.LastAttempt > Now || p.LastAttempt == null ? Now : p.LastAttempt; p.NotBefore = null; p.Known = r.Version.ToString(); p.KnownSize = r.Zip?.Size ?? 0; return true; }, replaceUnreadable: false);
            (_prefs, _prefsReadable) = UpdatePrefs.Load();
            if (!_prefsReadable) { _prefs.LastSuccess = Now; _prefs.LastAttempt = Now; }
        }
        catch (ReleaseException e)
        {
            _failure = e.Message;
            if (e.NotBeforeUtc is { } until && _prefsReadable) UpdatePrefs.Change(p => { p.NotBefore = until; return true; }, replaceUnreadable: false);
            (_prefs, _prefsReadable) = UpdatePrefs.Load();
            if (manual) { Message = "Vérification impossible. " + e.Message; Alert = true; }
        }
    });

    /// Raison du dernier échec de recherche, pour la vue détaillée.
    public string Failure => _failure;

    /// Déroulé commun : phase, annulation, surveillance d'un test lancé ailleurs, retour à un état exact.
    Task Run(UpdatePhase phase, Func<CancellationToken, Task> body)
    {
        if (_stop != null) return _work;
        var stop = _stop = new CancellationTokenSource();
        _yielded = false;
        Set(phase);
        return _work = Do();
        async Task Do()
        {
            using var watch = new Timer(_ => { try { if (c.Gate.TestActive) stop.Cancel(); } catch (ObjectDisposedException) { } }, null, 200, 200);
            try { await body(stop.Token); }
            catch (OperationCanceledException) { if (_yielded || c.Gate.TestActive) { Message = "Interrompu pour laisser la place au diagnostic."; Alert = false; } else if (phase == UpdatePhase.Downloading) { Message = "Téléchargement annulé. Votre version actuelle est conservée."; Alert = false; } }
            finally
            {
                _stop = null;
                watch.Dispose();
                stop.Dispose();
                Phase = Staged != null ? UpdatePhase.Ready : UpdatePhase.Idle;
                Changed?.Invoke();
            }
        }
    }

    /// Recherche ou téléchargement en cours.
    public bool Working => _stop != null;
    public void Cancel() { try { _stop?.Cancel(); } catch (ObjectDisposedException) { } }

    /// Un test est demandé : interrompt la recherche ou le téléchargement et attend que ses fichiers soient fermés et supprimés.
    public async Task YieldAsync() { if (_stop == null) return; _yielded = true; Cancel(); await _work; }

    /// Occupe la place pour un essai. Null : les fichiers de l'application sont en cours de remplacement.
    public IDisposable? EnterTest() => c.Gate.EnterTest();

    // ---- Téléchargement

    /// Raison pour laquelle cette version ne peut pas être installée d'ici, ou vide. Elle reste annoncée, avec sa page de téléchargement.
    public string InstallObstacle(Release r) => c.Keys.Problem != "" ? $"{c.Keys.Problem}. L'installation intégrée est indisponible"
        : !c.Keys.Any ? "cette version de l'application a été construite sans la clé publique du mainteneur. L'installation intégrée est indisponible"
        : !r.Installable ? r.Problem : c.Obstacle();

    public Task DownloadAsync()
    {
        if (Found is not { } r || !(r.Version > c.Local) || _stop != null || Phase == UpdatePhase.Installing) return Task.CompletedTask;
        if (Waiting is { } wait) { Say(wait + "."); return Task.CompletedTask; }
        if (InstallObstacle(r) is { Length: > 0 } why) { Say($"Installation impossible d'ici : {why}.", true); return Task.CompletedTask; }
        Progress = 0; Message = ""; Alert = false;
        return Run(UpdatePhase.Downloading, stop => Download(r, stop));
    }

    async Task Download(Release r, CancellationToken stop)
    {
        using var work = c.Gate.EnterWork();
        if (work == null || c.Gate.UpdateActive) { Say("Une autre fenêtre s'occupe déjà d'une mise à jour. Réessayez dans un instant.", true); return; }
        UpdateTransaction? tx = null;
        bool kept = false;
        try
        {
            if (UpdateTransaction.Open(c.Dir).Tx is { } old && !old.Clean()) throw new IOException("les fichiers d'un téléchargement précédent sont encore utilisés");
            _tx = null;
            // La preuve d'origine d'abord : sans elle, le paquet n'est pas même demandé.
            var signature = await c.Client.SmallAsync(r.Signature!, Package.SignatureBytes, stop);
            var manifest = await c.Client.SmallAsync(r.Manifest!, Package.MaxManifest, stop);
            if (!ManifestSignature.Verify(manifest, signature, c.Keys)) throw new Refused("la signature du mainteneur n'est pas valable");
            var (m, why) = PackageManifest.Read(manifest);
            if (m == null) throw new Refused(why);
            if (m.Number != r.Version || m.Archive.Name != r.Zip!.Name || m.Archive.Size != r.Zip.Size) throw new Refused("le manifeste ne correspond pas à la version publiée");
            if (r.Zip.Sha256 is { } digest && digest != m.Archive.Sha256) throw new Refused("l'empreinte donnée par GitHub ne correspond pas au manifeste");
            long exe = new FileInfo(Path.Combine(c.Dir, Package.Exe)) is { Exists: true } f ? f.Length : 0;
            // ZIP, nouvelle version, sauvegarde et copie de restauration.
            long need = m.Archive.Size + m.Expanded + 2 * exe + Margin;
            if (c.Free(c.Dir) is not { } free) throw new IOException("l'espace libre est illisible");
            if (free < need) throw new IOException($"il faut {need >> 20} Mio libres sur ce disque, il en reste {free >> 20}");

            tx = UpdateTransaction.Begin(c.Dir, c.Local, r.Version);
            using (var zip = tx.CreateZip())
            {
                long shown = 0;
                var here = SynchronizationContext.Current;
                string sha = await c.Client.DownloadAsync(r.Zip, zip, n =>
                {
                    if (n - shown < r.Zip.Size / 100 && n != r.Zip.Size) return;
                    shown = n;
                    void Show() { Progress = (double)n / r.Zip.Size; if (!stop.IsCancellationRequested) Changed?.Invoke(); }
                    if (here == null) Show(); else here.Post(_ => Show(), null);
                }, stop);
                if (sha != m.Archive.Sha256) throw new Refused("son empreinte ne correspond pas");
                zip.Flush(true);
                if (await Task.Run(() => tx.Prepare(zip, manifest, signature, c.Keys, stop), stop) is { Length: > 0 } bad) throw new Refused(bad);
            }
            stop.ThrowIfCancellationRequested();
            _tx = tx;
            kept = true;
            Say($"Version {r.Version} téléchargée et vérifiée. Installez-la quand vous voulez.");
        }
        catch (Refused e) { Say($"Le fichier reçu n'a pas pu être vérifié : {e.Message}. Votre version actuelle est conservée.", true); }
        catch (ReleaseException e) { Say($"Téléchargement impossible. {e.Message} Votre version actuelle est conservée.", true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say($"Téléchargement impossible : {e.Message.TrimEnd('.')}. Votre version actuelle est conservée.", true); }
        finally
        {
            if (!kept && tx != null) { if (tx.Journal.Stage == Stage.Ready) tx.Journal.Stage = Stage.Download; tx.Clean(); }
        }
    }

    sealed class Refused(string why) : Exception(why);

    /// Renonce au paquet téléchargé, ou range une mise à jour bloquée que l'utilisateur déclare réglée.
    public void Discard()
    {
        if (_stop != null || Phase == UpdatePhase.Installing || _tx is not { } tx) return;
        using var work = c.Gate.EnterWork();
        if (work == null || c.Gate.UpdateActive) { Say("Une autre fenêtre s'occupe déjà d'une mise à jour. Réessayez dans un instant.", true); return; }
        try { if (tx.Journal.Stage == Stage.Blocked) tx.Move(Stage.Restored); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say($"Suppression impossible : {e.Message}", true); return; }
        bool done = tx.Clean();
        _tx = done ? null : tx;
        Phase = Staged != null ? UpdatePhase.Ready : UpdatePhase.Idle;
        Say(done ? "Les fichiers de la mise à jour ont été supprimés." : "Certains fichiers de la mise à jour sont encore utilisés. Réessayez dans un instant.", !done);
    }

    // ---- Installation

    /// Après l'accord explicite. Vrai : l'auxiliaire attend, la fenêtre doit se fermer. Faux : rien n'a changé, la raison est dans Message.
    public async Task<bool> InstallAsync(int results)
    {
        if (_stop != null || _tx is not { Journal.Stage: Stage.Ready } tx) return false;
        if (Waiting is { } wait) { Say(wait + "."); return false; }
        if ((!c.Keys.Any ? "la clé publique du mainteneur manque" : c.Obstacle()) is { Length: > 0 } why) { Say($"Installation impossible d'ici : {why}.", true); return false; }
        // Tenu jusqu'à la fin de ce processus : aucun essai ne peut commencer, ici ou ailleurs.
        var hold = c.Gate.EnterUpdate();
        if (hold == null) { Say("Un test ou une autre mise à jour est en cours dans une autre fenêtre. Réessayez ensuite.", true); return false; }
        Message = ""; Alert = false;
        Set(UpdatePhase.Installing);
        bool engaged = false, started = false;
        try
        {
            if (await Task.Run(() => tx.VerifyStaged(c.Keys)) is { Length: > 0 } bad)
            {
                Say($"Le fichier reçu n'a pas pu être vérifié : {bad}. Votre version actuelle est conservée.", true);
                if (tx.Clean()) _tx = null;
                return false;
            }
            using var me = Process.GetCurrentProcess();
            var (pid, born) = (me.Id, me.StartTime.ToUniversalTime());
            await Task.Run(() => tx.Engage(c.License, results, pid, born));
            engaged = true;
            started = await c.StartHelper(tx, CancellationToken.None);
            if (!started) Say("L'installation n'a pas pu démarrer. Un antivirus bloque peut-être le programme. Votre version actuelle est conservée.", true);
            return started;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Say($"L'installation n'a pas pu démarrer : {e.Message.TrimEnd('.')}. Votre version actuelle est conservée.", true);
            return false;
        }
        finally
        {
            if (started) _hold = hold;
            else
            {
                // Un auxiliaire en retard relit le journal avant d'agir : il n'y trouvera plus d'accord.
                try { if (engaged) tx.Move(Stage.Ready, ""); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                hold.Dispose();
                Phase = Staged != null ? UpdatePhase.Ready : UpdatePhase.Idle;
                Changed?.Invoke();
            }
        }
    }
    IDisposable? _hold;

    public void Dispose() { Cancel(); _hold?.Dispose(); c.Client.Dispose(); }
}
