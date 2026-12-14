// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Text.Encodings.Web;
using System.Text.Json;

namespace Saumon.Core;

public enum TestStatus { Ok, Errors, Crashed, PcCrash, Skipped, Stopped }

public sealed record TestError(string Key, string Text, int Core = -1);

public sealed class TestResult
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Key { get; set; } = "";
    public TestStatus Status { get; set; }
    public DateTime Start { get; set; }
    public double Seconds { get; set; }
    public string LastStep { get; set; } = "";
    public List<TestError> Errors { get; set; } = [];
    public List<string> Notes { get; set; } = [];
}

/// Ce qui tourne en ce moment. Écrit sur le disque avant chaque étape, pour être retrouvé après un écran bleu.
public sealed class RunningTest
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Key { get; set; } = "";
    public string Step { get; set; } = "";
    public DateTime Start { get; set; }
    public DateTime Updated { get; set; }
}

public static class Store
{
    /// SAUMON_DATA sert aux essais, pour ne pas toucher aux vraies données.
    static readonly string Dir = Environment.GetEnvironmentVariable("SAUMON_DATA") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Saumon-TestHardware");
    static readonly string ResultsFile = Path.Combine(Dir, "resultats.json"), RunningFile = Path.Combine(Dir, "en-cours.json"), RepairsFile = Path.Combine(Dir, "reparations.json");
    static readonly JsonSerializerOptions Opt = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static List<TestResult> LoadResults() => Load<List<TestResult>>(ResultsFile) ?? [];
    public static void SaveResults(List<TestResult> r) => WriteThrough(ResultsFile, r.TakeLast(200).ToList());
    /// Date de la dernière réparation déclarée, par composant.
    public static Dictionary<string, DateTime> LoadRepairs() => Load<Dictionary<string, DateTime>>(RepairsFile) ?? [];
    public static void SaveRepairs(Dictionary<string, DateTime> r) => WriteThrough(RepairsFile, r);

    /// Les premières versions désignaient les disques par leur numéro Windows.
    public static void MigrateDiskKeys(List<TestResult> results, List<DiskInfo> disks)
    {
        foreach (var d in disks)
        {
            string old = $"disk:{d.Number}";
            if (old == d.Key) continue;
            foreach (var r in results)
            {
                if (r.Id == old) r.Id = d.Key;
                if (r.Key == old) r.Key = d.Key;
                for (int i = 0; i < r.Errors.Count; i++) if (r.Errors[i].Key == old) r.Errors[i] = r.Errors[i] with { Key = d.Key };
            }
        }
    }

    public static void SaveRunning(RunningTest t) { t.Updated = DateTime.Now; WriteThrough(RunningFile, t); }
    public static void ClearRunning() { try { File.Delete(RunningFile); } catch (IOException) { } }

    /// Test interrompu par un arrêt du PC, s'il y en a un.
    public static TestResult? RecoverInterrupted()
    {
        var t = Load<RunningTest>(RunningFile);
        if (t == null) return null;
        ClearRunning();
        var boot = DateTime.Now - TimeSpan.FromMilliseconds(Environment.TickCount64);
        if (boot <= t.Updated) return null; // Windows n'a pas redémarré : seule l'application a été fermée
        return new TestResult
        {
            Id = t.Id, Title = t.Title, Key = t.Key, Status = TestStatus.PcCrash, Start = t.Start,
            Seconds = (t.Updated - t.Start).TotalSeconds, LastStep = t.Step,
        };
    }

    static T? Load<T>(string file) where T : class
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<T>(File.ReadAllText(file), Opt) : null; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    static void WriteThrough<T>(string file, T value)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            string tmp = file + ".tmp";
            using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(f, value, Opt);
                f.Flush(true);
            }
            File.Move(tmp, file, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
