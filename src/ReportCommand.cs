// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Text;
using Saumon.Core;
using Saumon.Core.Reports;
using Saumon.Workers;
using Period = Saumon.Core.Period;

namespace Saumon;

/// « --report fichier.html », « --report fichier.json » et « --report-both dossier ». Lecture seule : la trace d'un essai n'est ni rangée, ni effacée, ni prise pour une coupure s'il tourne encore.
public static class ReportCommand
{
    /// Matériel, historique de Windows et état de l'essai en cours, lus une fois.
    internal sealed record Source(SystemInfo Sys, EventHistory History, List<TestResult> Results, Dictionary<string, DateTime> Repairs, Period Period, TraceState Trace, string Note, string Missing);

    /// Remplacé par la recette : aucun matériel réel n'y est lu.
    internal static Func<Source> Gather = Read;

    static Source Read()
    {
        var sys = SystemInfo.Read();
        (sys.GpuCards, sys.GpuNote) = TestRunner.InventoryAsync().GetAwaiter().GetResult(); // même inventaire que l'application, dans un processus séparé
        var results = Store.LoadResults();
        Store.MigrateDiskKeys(results, sys.Disks);
        Store.MigrateWindowsErrors(results);
        var (state, note) = Look(results);
        return new(sys, EventHistory.Read(DateTime.Now.AddDays(-60), sys.Disks, programs: true), results, Store.LoadRepairs(), Store.LoadPeriod(), state, note, Store.ResultsNote);
    }

    /// Essai en cours, coupé, ou impossible à savoir : dit dans le rapport, sans rien changer sur le disque. Un essai coupé y est ajouté pour ce rapport seulement.
    /// add faux : le diagnostic est déjà fait, l'essai coupé est seulement signalé.
    internal static (TraceState State, string Note) Look(List<TestResult> results, bool add = true)
    {
        var (state, trace, found) = Store.Peek(results);
        string name = trace == null ? "" : $" « {(string.IsNullOrEmpty(trace.Title) ? trace.Id : trace.Title)} », lancé le {trace.Start:dd/MM/yyyy à HH:mm}";
        if (add && state == TraceState.Interrupted && found != null) results.Add(found);
        return (state, state switch
        {
            TraceState.Active => $"Un test est en cours{name}. Il ne figure pas encore dans ce rapport.",
            TraceState.Interrupted => $"Le test{name}, a été interrompu et n'est pas encore rangé dans l'historique. {(add ? "Il figure dans ce rapport ; l'application" : "Il ne figure pas dans ce rapport ; l'application")} le rangera à sa prochaine ouverture.",
            TraceState.Doubtful => $"La trace d'un test{name} existe, mais on ne peut pas savoir s'il est en cours ou interrompu. Il ne figure pas dans ce rapport.",
            _ => "",
        });
    }

    static readonly UTF8Encoding Utf8 = new(false);

    /// 0 : rapport écrit. 2 : demande incomplète ou type de fichier refusé. 5 : rapport non écrit.
    public static int Run(string[] args, TextWriter? to = null, TextWriter? errors = null)
    {
        using var stdout = to == null ? new StreamWriter(Console.OpenStandardOutput(), Utf8) { AutoFlush = true } : null;
        using var stderr = errors == null ? new StreamWriter(Console.OpenStandardError(), Utf8) { AutoFlush = true } : null;
        TextWriter o = to ?? stdout!, e = errors ?? stderr!;
        bool both = args[0] == "--report-both";
        if (args.Length != 2 || string.IsNullOrWhiteSpace(args[1]) || args[1].StartsWith("--", StringComparison.Ordinal))
        {
            e.WriteLine(both ? "Indiquez un dossier : --report-both \"C:\\Rapports\"" : "Indiquez un fichier : --report rapport.html ou --report rapport.json");
            return 2;
        }
        ReportFormats? format = both ? ReportFormats.Both : Path.GetExtension(args[1]).ToLowerInvariant() switch { ".html" or ".htm" => ReportFormats.Html, ".json" => ReportFormats.Json, _ => null };
        if (format is not { } f)
        {
            e.WriteLine($"Type de fichier refusé : « {Path.GetExtension(args[1])} ». Utilisez .html, .htm ou .json. Pour les deux à la fois : --report-both dossier");
            return 2;
        }
        var s = Gather();
        var d = Diagnosis.Build(s.Sys, s.History, s.Results, s.Repairs, null, s.Period);
        var shot = ReportSnapshot.Take(s.Sys, d, s.Results, true, s.Missing, trace: s.Trace, note: s.Note);
        o.Write(SelfTest.Words(s.Sys, d, s.Results, s.Missing));
        if (s.Note != "") o.WriteLine(s.Note);
        var saved = both ? ReportFiles.SavePair(shot, args[1]) : ReportFiles.SaveOne(shot, args[1], f);
        if (!saved.Ok) { e.WriteLine($"Rapport non écrit : {saved.Problem}."); return 5; }
        foreach (var file in saved.Files) o.WriteLine($"Rapport {shot.Id} : {file}");
        return 0;
    }
}
