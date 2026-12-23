// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Saumon.Core;
using Saumon.Core.Updates;

namespace Saumon;

/// Points d'entrée des mises à jour : service de la fenêtre ordinaire, reprise à l'ouverture, auxiliaire et restauration à la main.
/// Les processus de test, la recette, les rapports et les captures ne passent jamais par ici.
static class UpdateProgram
{
    static UpdateGate? _gate;
    static UpdateGate Gate => _gate ??= UpdateGate.For(Installation.Current.Dir);

    /// Un processus de test occupe la place : les fichiers ne peuvent pas être remplacés pendant qu'il tourne. Null : remplacement en cours, essai refusé.
    public static IDisposable? EnterTest() => Gate.EnterTest();

    public static UpdateService Service() =>
#if RECETTE
        Recette.Service(Gate);
#else
        new(new UpdateContext
        {
            Client = new ReleaseClient(ReleaseClient.Network(), AppVersion.Local), Gate = Gate, Dir = Installation.Current.Dir, Keys = TrustedKeys.Embedded,
            Obstacle = Installation.Current.Obstacle, StartHelper = StartHelper,
        });
#endif

    /// Copie vérifiée de l'ancien programme, lancée avec le seul identifiant de la mise à jour.
    public static Task<bool> StartHelper(UpdateTransaction tx, CancellationToken stop) => Task.Run(() => Launch(tx, UpdateHelper.Apply), stop);

    static bool Launch(UpdateTransaction tx, string role)
    {
        try
        {
            var psi = new ProcessStartInfo(tx.BackupExe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(tx.BackupExe)! };
            psi.ArgumentList.Add(role);
            psi.ArgumentList.Add(tx.Journal.Id);
            using var p = Process.Start(psi)!;
            for (var sw = Stopwatch.StartNew(); sw.Elapsed.TotalSeconds < 60; Thread.Sleep(100))
            {
                if (Gate.HelperActive) return true;
                if (p.HasExited) return false;
            }
            return false;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException) { return false; }
    }

    /// Avant la fenêtre : une mise à jour inachevée passe d'abord. Renvoie un code de sortie s'il ne faut pas ouvrir la fenêtre.
    public static int? BeforeWindow(string? after)
    {
        if (!Installation.Published && !Directory.Exists(Path.Combine(Installation.Current.Dir, UpdateTransaction.FolderName))) return null;
        var (action, tx) = UpdateStart.Decide(Installation.Current.Dir, Gate, after);
        if (action == StartAction.Wait)
        {
            Tell("Une mise à jour est en cours. Saumon-TestHardware va se rouvrir tout seul dans un instant.");
            return 0;
        }
        if (action != StartAction.Restore) return null;
        if (Environment.IsPrivilegedProcess)
        {
            Tell("Une mise à jour a été interrompue. Fermez cette fenêtre, puis rouvrez Saumon-TestHardware normalement, sans les droits d'administrateur : l'ancienne version sera rétablie.");
            return 0;
        }
        if (Launch(tx!, UpdateHelper.Restore)) return 0;
        Tell($"Une mise à jour a été interrompue, et l'ancienne version n'a pas pu être rétablie automatiquement.\n\n{UpdateHelper.Procedure(Installation.Current.Dir)}");
        return 3;
    }

#if RECETTE
    static void Tell(string text) => Recette.Note("message : " + text.ReplaceLineEndings(" "));
#else
    static void Tell(string text) => MessageBox.Show(text, "Saumon-TestHardware", MessageBoxButton.OK, MessageBoxImage.Information);
#endif

    // ---- Auxiliaire

    /// Lancé par l'application depuis le dossier de travail. Refusé partout ailleurs, et refusé avec des droits d'administrateur.
    public static int Helper(string role, string id)
    {
        if (UpdateHelper.Home(Installation.Current.Dir) is not { } home || Environment.IsPrivilegedProcess) return 3;
        return Work(home, (helper, ready) =>
        {
            if (role == UpdateHelper.Apply) return helper.RunApply(home, id, ready);
            if (UpdateTransaction.Open(home).Tx is not { } tx || tx.Journal.Id != id) return HelperEnd.Unchanged;
            ready();
            return Again(helper, tx);
        });
    }

    static HelperEnd Again(UpdateHelper h, UpdateTransaction tx) => h.RunRestore(tx, tx.Journal.Reason != "" ? tx.Journal.Reason : $"La mise à jour vers la version {tx.Journal.To} a été interrompue.", tx.Journal.Faulty);

    /// Ouvert à la main depuis « …\Saumon-TestHardware-mise-a-jour\ancien » : voie de secours quand le programme principal ne démarre plus.
    public static int Rescue(string home)
    {
        var tx = UpdateTransaction.Open(home).Tx;
        bool useful = tx?.Journal.Stage is Stage.Engaged or Stage.Replacing or Stage.Relaunched or Stage.Restoring or Stage.Blocked;
        var gate = UpdateGate.For(home);
        if (!useful || gate.HelperActive || Environment.IsPrivilegedProcess)
        {
            Tell(gate.HelperActive ? "Une mise à jour est en cours. Attendez une minute avant de réessayer."
                : Environment.IsPrivilegedProcess ? "Rouvrez ce fichier normalement, sans les droits d'administrateur."
                : $"Il n'y a rien à restaurer ici. Ouvrez « {Path.Combine(home, Package.Exe)} ».");
            return 0;
        }
        if (tx!.RestoreObstacle() is { Length: > 0 } why)
        {
            Tell($"L'ancienne version ne peut pas être rétablie automatiquement : {why}. Rien n'a été modifié.\n\nDécompressez de nouveau le fichier .zip de la version voulue dans « {home} ». Vos résultats et réglages sont à part et ne sont pas touchés.");
            return 3;
        }
        var app = Ready();
        var asked = new Window { Title = "Saumon-TestHardware", Width = 520, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterScreen, FontSize = 14 };
        Dress(asked);
        var p = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        p.Children.Add(Ui.Text($"La mise à jour vers la version {tx.Journal.To} n'est pas allée au bout. Rétablir la version {tx.Journal.From} ?", 0));
        p.Children.Add(Ui.Text("Seuls les fichiers de l'application sont remis en place. Vos résultats, rapports et réglages ne changent pas.", 8, "Muted"));
        var row = new WrapPanel { Margin = new Thickness(0, 16, 0, 0) };
        bool yes = false;
        row.Children.Add(Ui.Button("Restaurer l'ancienne version", "Restaurer l'ancienne version", "RescueGo", () => { yes = true; asked.Close(); }));
        row.Children.Add(Ui.Button("Fermer sans rien changer", "Fermer sans rien changer", "RescueClose", asked.Close));
        p.Children.Add(row);
        asked.Content = p;
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
#if RECETTE
        if (Environment.GetEnvironmentVariable("RECETTE_AUTO") == "secours") { Recette.Note("secours : accord donné"); return Work(home, (helper, ready) => { ready(); return Again(helper, tx); }); }
#endif
        asked.ShowDialog();
        return yes ? Work(home, (helper, ready) => { ready(); return Again(helper, tx); }) : 0;
    }

    static App Ready()
    {
        if (System.Windows.Application.Current is App a) return a;
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        Theme.Apply(app.Resources, SystemParameters.HighContrast);
        return app;
    }

    static void Dress(Window w) { w.SetResourceReference(Control.BackgroundProperty, "Bg"); w.SetResourceReference(Control.ForegroundProperty, "Ink"); }

    /// Petite fenêtre qui dit ce qui se passe pendant que le travail se fait à part. Elle disparaît seule, sauf s'il faut une action de l'utilisateur.
    static int Work(string home, Func<UpdateHelper, Action, HelperEnd> run)
    {
        var gate = UpdateGate.For(home);
        // Dans cet ordre : quand la fenêtre voit l'auxiliaire, l'installation est déjà réservée.
        var hold = gate.JoinUpdate();
        var alone = hold == null ? null : gate.EnterHelper();
        if (alone == null) { hold?.Dispose(); return 3; }
        var app = Ready();
        var text = Ui.Text("Mise à jour de Saumon-TestHardware…", 0);
        System.Windows.Automation.AutomationProperties.SetLiveSetting(text, System.Windows.Automation.AutomationLiveSetting.Polite);
        var body = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        var bar = new ProgressBar { IsIndeterminate = true, Height = 6, Margin = new Thickness(0, 14, 0, 0) };
        System.Windows.Automation.AutomationProperties.SetName(bar, "Mise à jour en cours");
        body.Children.Add(text);
        body.Children.Add(bar);
        var w = new Window { Title = "Saumon-TestHardware : mise à jour", Width = 460, SizeToContent = SizeToContent.Height, MinHeight = 120, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterScreen, FontSize = 14, Content = body, ShowActivated = false };
        Dress(w);
        bool over = false;
        w.Closing += (_, e) => e.Cancel = !over; // le remplacement ne s'interrompt pas en fermant cette fenêtre
        w.Closed += (_, _) => app.Shutdown();
#if RECETTE
        Recette.Hide(w);
#endif
        var end = HelperEnd.Blocked;
        w.Loaded += async (_, _) =>
        {
            var helper = new UpdateHelper(new UpdateSystem(), TrustedKeys.Embedded, t => w.Dispatcher.BeginInvoke(() => text.Text = t))
#if RECETTE
            { ConfirmMax = Recette.ConfirmMax, CloseMax = Recette.CloseMax, FreeMax = Recette.FreeMax, Cut = Recette.Cut }
#endif
            ;
            string? broken = null;
            try { end = await Task.Run(() => run(helper, () => { })); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception) { broken = e.Message; }
            // Lâché avant tout message : l'utilisateur doit pouvoir rouvrir l'application.
            alone.Dispose();
            hold!.Dispose();
            over = true;
            if (end != HelperEnd.Blocked) { w.Close(); return; }
            bar.Visibility = Visibility.Collapsed;
            text.Text = $"La mise à jour n'a pas pu se terminer{(broken == null ? "" : $" ({broken.TrimEnd('.')})")}. La sauvegarde de l'ancienne version est conservée.\n\n{UpdateHelper.Procedure(home)}";
            body.Children.Add(Ui.Button("Fermer", "Fermer", "HelperClose", w.Close));
#if RECETTE
            w.Close();
#endif
        };
        app.Run(w);
        return end is HelperEnd.Confirmed or HelperEnd.Restored ? 0 : 3;
    }
}
