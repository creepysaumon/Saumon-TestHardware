// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

#if RECETTE
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using Saumon.Core;
using Saumon.Core.Updates;

namespace Saumon;

/// Recette locale des mises à jour (tools/recette-maj.ps1), compilée seulement avec « -p:Recette=true » : jamais dans une version publiée, « livraison verifier » la refuse.
/// GitHub est remplacé par un dossier du PC, la machine par des données fictives. Le remplacement des fichiers, les processus et les verrous sont les vrais.
/// Variables d'environnement, transmises d'elles-mêmes de la fenêtre à l'auxiliaire puis à la nouvelle version :
///   RECETTE_PUBLICATION  dossier qui contient le ZIP, le manifeste et la signature
///   RECETTE_AUTO         « installer » : la fenêtre cherche, télécharge, accepte et installe seule
///   RECETTE_PANNE        « version:panne », avec pour panne « fermeture » (se ferme avant d'être prête), « muette » (ne confirme jamais), « figee » (ne confirme pas et refuse de se fermer) ou « coupure » (l'auxiliaire disparaît pendant le remplacement)
///   RECETTE_JOURNAL      fichier où chaque processus note ce qu'il a vu
static class Recette
{
    static string Var(string n) => Environment.GetEnvironmentVariable(n) ?? "";
    static bool Fails(string what) => Var("RECETTE_PANNE") == $"{AppVersion.Local}:{what}";

    public static TimeSpan ConfirmMax => TimeSpan.FromSeconds(15);
    public static TimeSpan CloseMax => TimeSpan.FromSeconds(8);
    public static TimeSpan FreeMax => TimeSpan.FromSeconds(8);

    public static void Note(string text)
    {
        if (Var("RECETTE_JOURNAL") is not { Length: > 0 } file) return;
        for (int i = 0; i < 20; i++)
        {
            try { File.AppendAllText(file, $"{DateTime.Now:HH:mm:ss.fff}  {AppVersion.Local}  {Environment.ProcessId,6}  {text}\r\n"); return; }
            catch (IOException) { Thread.Sleep(25); }
        }
    }

    /// Hors de l'écran. Le bouton de la barre des tâches reste : sans lui, Windows ne sait pas demander sa fermeture à la fenêtre principale.
    public static void Hide(Window w) => (w.WindowStartupLocation, w.Left, w.Top, w.ShowActivated) = (WindowStartupLocation.Manual, -20000, -20000, false);

    /// Coupure pendant le remplacement : l'auxiliaire s'arrête net, comme à une coupure de courant, sans rien ranger.
    public static void Cut(string step)
    {
        Note("étape : " + step);
        if (Fails("coupure") && step.StartsWith("remplacé " + Package.Exe, StringComparison.Ordinal)) { Note("coupure simulée"); Process.GetCurrentProcess().Kill(); }
    }

    public static UpdateService Service(UpdateGate gate) => new(new UpdateContext
    {
        Client = new ReleaseClient(new Folder(Var("RECETTE_PUBLICATION")), AppVersion.Local), Gate = gate, Dir = Installation.Current.Dir, Keys = TrustedKeys.Embedded,
        Obstacle = Installation.Current.Obstacle, StartHelper = UpdateProgram.StartHelper,
    });

    public static Window Window(UpdateService updates, string? after)
    {
        Note("fenêtre" + (after == null ? "" : " ouverte par l'auxiliaire"));
        if (after != null && Fails("fermeture")) { Note("panne simulée : fermeture avant d'être prête"); Environment.Exit(1); }
        string dir = Directory.CreateDirectory(Path.Combine(Store.Dir, "machine-fictive")).FullName;
        var demo = DemoReports.Cases(DateTime.Now)[0] with { Raw = [], Results = [] };
        var w = new MainWindow(new DemoHost(demo, dir) { SecondsPerTest = 5 }, _ => Answer.No, c => { Note("accord : " + c.Title); return true; }, updates, after != null && (Fails("muette") || Fails("figee")) ? null : after);
        Hide(w);
        w.Loaded += async (_, _) => await Drive(w, updates, after);
        return w;
    }

    static async Task Drive(MainWindow w, UpdateService u, string? after)
    {
        for (int i = 0; i < 600 && !w.ResetButton.IsEnabled; i++) await Task.Delay(50);
        await Task.Delay(500);
        string told = string.Join(" | ", Ui.Find<System.Windows.Controls.TextBlock>(w.Notices).Select(t => t.Text).Where(t => t.Length > 20));
        Note($"prête ; {Store.LoadResults().Count} résultat(s) lisible(s)" + (told == "" ? "" : " ; message : " + told.ReplaceLineEndings(" ")));
        if (after != null)
        {
            if (Fails("muette")) { Note("panne simulée : aucune confirmation"); return; } // l'auxiliaire demandera la fermeture
            if (Fails("figee"))
            {
                Note("panne simulée : ne confirme pas et refuse de se fermer");
                w.Closing += (_, e) => { Note("fermeture demandée, refusée"); e.Cancel = true; };
                await Task.Delay(TimeSpan.FromSeconds(30));
                Note("fin de la version figée");
                Environment.Exit(1);
            }
            for (int i = 0; i < 200 && Directory.Exists(Path.Combine(Installation.Current.Dir, UpdateTransaction.FolderName)); i++) await Task.Delay(100);
            Note("dossier de travail " + (Directory.Exists(Path.Combine(Installation.Current.Dir, UpdateTransaction.FolderName)) ? "encore présent" : "supprimé"));
            w.Close();
            return;
        }
        if (Var("RECETTE_AUTO") == "installer")
        {
            await u.CheckAsync();
            Note($"recherche : {u.State}, version {u.Known}, {u.KnownSize} octets. {u.Message}");
            await u.DownloadAsync();
            Note($"téléchargement : {u.Phase}. {u.Message}");
            if (u.Staged == null) { w.Close(); return; }
            await w.InstallUpdateAsync();
            Note($"installation demandée. {u.Message}");
        }
        if (w.IsLoaded) w.Close();
    }

    /// Répond comme GitHub, à partir d'un dossier : dernière version, redirection vers le stockage, puis fichier.
    sealed class Folder(string dir) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage q, CancellationToken stop)
        {
            var files = Directory.Exists(dir) ? Directory.GetFiles(dir).Order(StringComparer.Ordinal).ToList() : [];
            string path = q.RequestUri!.AbsolutePath;
            HttpResponseMessage r;
            if (files.Count == 0) r = new(HttpStatusCode.NotFound) { Content = new ByteArrayContent([]) };
            else if (path.EndsWith("/releases/latest", StringComparison.Ordinal))
            {
                string zip = files.First(f => f.EndsWith(".zip", StringComparison.Ordinal)), version = Path.GetFileName(zip).Split('-')[2];
                r = new(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(new
                    {
                        tag_name = version, draft = false, prerelease = false, body = $"## Recette {version}\n- Version de recette locale.",
                        assets = files.Select((f, i) => new { id = i + 1, name = Path.GetFileName(f), size = new FileInfo(f).Length, state = "uploaded" }),
                    })),
                };
            }
            else if (q.RequestUri.Host == "api.github.com")
            {
                r = new(HttpStatusCode.Found) { Content = new ByteArrayContent([]) };
                r.Headers.Location = new Uri("https://release-assets.githubusercontent.com/" + path.Split('/')[^1]);
            }
            else r = new(HttpStatusCode.OK) { Content = new StreamContent(File.OpenRead(files[int.Parse(path.Trim('/')) - 1])) };
            r.RequestMessage = q;
            return Task.FromResult(r);
        }
    }
}
#endif
