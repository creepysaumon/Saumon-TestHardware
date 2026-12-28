// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Saumon.Core;
using Saumon.Core.Reports;

namespace Saumon;

/// Exports de la fenêtre : formats, emplacement unique, ouverture à la demande, échecs séparés.
public static partial class WindowSelfTest
{
    /// Machine simulée qui note ce que l'application voudrait ouvrir, sans rien ouvrir.
    sealed class Doors(string dir, Func<string, FakeScript> script) : Host(dir, script)
    {
        public new readonly List<string> Opened = [];
        public bool Refuse;
        public override System.Diagnostics.Process? Open(System.Diagnostics.ProcessStartInfo what)
        {
            if (Refuse) throw new System.ComponentModel.Win32Exception(1155, "Aucune application n'est associée à ce fichier.");
            Opened.Add(what.FileName);
            return null;
        }
    }

    static Button Said(MainWindow w, string id) => Ui.Find<Button>(w.Notices).Single(b => Id(b) == id);
    static bool Offers(MainWindow w, string id) => Ui.Find<Button>(w.Notices).Any(b => Id(b) == id);

    static void Exports(Action<string, bool> C, Func<string> data)
    {
        string dir = data(), to = Directory.CreateDirectory(Path.Combine(dir, "mes rapports")).FullName;
        // Une coupure à retrouver : l'écart avait été enregistré avant que l'application ne disparaisse.
        using (var t = new RunTrace(new RunningTest { Run = "coupe", Id = "cpu", Key = "cpu", Title = "Processeur", Step = "Tous les fils", Start = DateTime.Now.AddSeconds(-728), Planned = 1800, Profile = "Étendu · 30 min" })) { t.See("cpu", "cpu", TraceSelfTest.Received(TraceSelfTest.Fault())); t.Flush(2); }
        var host = new Doors(dir, _ => Short());
        var w = Open(host, _ => Answer.Yes);
        ExportAsk? asked = null;
        ExportChoice? answer = new(ReportFormats.Both, to);
        w.AskExport = a => { asked = a; return answer; };
        bool Saved() => Banner(w).Contains("Rapport enregistré") || Banner(w).Contains("n'a pas été enregistré");
        void Again() { if (Offers(w, "NoticeClose-rapport")) Click(Said(w, "NoticeClose-rapport")); }

        C("coupure retrouvée : le rapport se demande depuis le message, sans choisir de format", Offers(w, "RecoveryReport"));
        Click(Said(w, "RecoveryReport"));
        Until(Saved);
        string page = Directory.GetFiles(to, "*.html", SearchOption.AllDirectories).Single(), json = Directory.GetFiles(to, "*.json", SearchOption.AllDirectories).Single();
        using (var d = JsonDocument.Parse(File.ReadAllBytes(json)))
        {
            string id = d.RootElement.GetProperty("reportId").GetString()!;
            C("coupure retrouvée : page et JSON en une action, même identifiant, preuve comprise", asked is { Direct: true } && ReportFiles.Problems(d.RootElement).Count == 0 && File.ReadAllText(page).Contains(id) && Banner(w).Contains(id) && d.RootElement.GetProperty("proofs").GetArrayLength() == 1
                && d.RootElement.GetProperty("summary").GetProperty("interruptedTestCount").GetInt32() == 1 && d.RootElement.GetProperty("scope").GetProperty("code").GetString() == "session");
        }
        C("après l'enregistrement : les chemins sont montrés, rien ne s'ouvre tout seul", Banner(w).Contains(page) && Banner(w).Contains(json) && host.Opened.Count == 0);
        Click(Said(w, "ReportOpenPage"));
        Click(Said(w, "ReportOpenFolder"));
        C("ouvrir la page, ouvrir le dossier : à la demande", host.Opened.SequenceEqual([page, Path.GetDirectoryName(page)!]));
        host.Refuse = true;
        Click(Said(w, "ReportOpenPage"));
        C("ouverture impossible : dite à part, le rapport reste annoncé comme enregistré", Banner(w).Contains("Le rapport est bien enregistré, mais la page n'a pas pu s'ouvrir") && Banner(w).Contains("Rapport enregistré"));
        host.Refuse = false;

        Again();
        string alone = Path.Combine(to, "seul.json");
        answer = new(ReportFormats.Json, alone);
        Click(w.FullReportButton);
        Until(Saved);
        C("rapport complet, JSON seul : pas de page, donc pas de bouton pour l'ouvrir", asked is { Direct: false } && File.Exists(alone) && !Offers(w, "ReportOpenPage") && Offers(w, "ReportOpenFolder") && JsonDocument.Parse(File.ReadAllBytes(alone)).RootElement.GetProperty("scope").GetProperty("code").GetString() == "full");
        Again();
        string html = Path.Combine(to, "seule.html");
        answer = new(ReportFormats.Html, html);
        Click(w.ReportButton);
        Until(Saved);
        C("session, page seule : une vraie page", File.ReadAllText(html).StartsWith("<!DOCTYPE html>") && Offers(w, "ReportOpenPage"));

        Again();
        ReportFiles.Fault = (op, _) => { if (op == "publier") throw new IOException("Espace insuffisant sur le disque."); };
        int before = Directory.GetFileSystemEntries(to).Length;
        answer = new(ReportFormats.Both, to);
        Click(w.FullReportButton);
        Until(Saved);
        ReportFiles.Fault = null;
        C("écriture impossible : aucun succès annoncé, rien de créé, on peut réessayer", Banner(w).Contains("n'a pas été enregistré (Espace insuffisant") && !Banner(w).Contains("Rapport enregistré") && Directory.GetFileSystemEntries(to).Length == before && Offers(w, "NoticeRetry-rapport"));
        Click(Said(w, "NoticeRetry-rapport"));
        Until(() => Banner(w).Contains("Rapport enregistré"));
        C("réessayer : le rapport est enregistré", Directory.GetFileSystemEntries(to).Length == before + 1);

        Again();
        answer = null;
        Click(w.ReportButton);
        C("choix annulé : aucun message, aucun fichier", !Saved() && Directory.GetFileSystemEntries(to).Length == before + 1);

        // Export pendant un test : la photo est prise, le test continue.
        answer = new(ReportFormats.Json, Path.Combine(to, "pendant.json"));
        var slow = new Doors(data(), _ => new() { DoneAt = DateTime.UtcNow.AddSeconds(60) });
        var busy = Open(slow, _ => Answer.Yes);
        busy.AskExport = _ => answer;
        Choose(busy, "Mémoire");
        Click(busy.StartButton);
        Until(() => slow.Loads.Count == 1 && !Idle(busy));
        _ = busy.Dispatcher.Invoke(() => { busy.FullReportButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); return 0; });
        Until(() => Banner(busy).Contains("Rapport enregistré"));
        using (var d = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(to, "pendant.json"))))
            C("export pendant un test : signalé en cours, pas coupé, et le test continue", d.RootElement.GetProperty("completeness").GetProperty("runningTest").GetString() == "active" && d.RootElement.GetProperty("summary").GetProperty("interruptedTestCount").GetInt32() == 0 && !Idle(busy) && slow.Loads.Count == 1);
        Click(busy.StopButton);
        Until(() => Idle(busy));
        Close(busy);

        // La petite fenêtre du choix.
        foreach (var area in new[] { new Rect(0, 0, 1280, 700), new Rect(0, 0, 640, 360) })
        {
            var box = ExportWindow.Build(w, new("Exporter la session", "Ce rapport contient la session en cours.", "Rapport"), area);
            (box.WindowStartupLocation, box.Left, box.Top, box.ShowActivated) = (WindowStartupLocation.Manual, -20000, -20000, false);
            box.Show();
            Pump();
            var radios = Ui.Find<RadioButton>(box).ToList();
            C($"choix du format, écran de {area.Width:0} × {area.Height:0} : trois formats, les deux proposés d'emblée, tout est nommé et les boutons sont visibles", radios.Count == 3 && ExportWindow.Chosen(box) == ReportFormats.Both && radios.All(r => Name(r) != "" && Id(r) != "")
                && Ui.Find<Button>(box).Count() == 2 && Ui.Find<Button>(box).All(b => b.IsVisible && b.TranslatePoint(new(0, b.ActualHeight), box).Y <= box.ActualHeight) && box.ActualHeight <= area.Height && box.ActualWidth <= area.Width);
            radios[2].IsChecked = true;
            C($"choix du format, écran de {area.Width:0} × {area.Height:0} : un seul choix à la fois", ExportWindow.Chosen(box) == ReportFormats.Json && radios.Count(r => r.IsChecked == true) == 1);
            box.Close();
        }
        Close(w);
    }
}
