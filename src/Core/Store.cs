// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Saumon.Core;

/// Inventory (0.1.4) : consultation de l'état ou analyse passive, jamais un test réussi.
/// AppCrash (0.1.4) : l'application a disparu pendant un test sans redémarrage de Windows (plantage ou fermeture forcée). Toujours ajouté en fin de liste : les fichiers gardent le numéro.
public enum TestStatus { Ok, Errors, Crashed, PcCrash, Skipped, Stopped, Inventory, AppCrash }

public sealed record TestError(string Key, string Text, int Core = -1)
{
    /// Preuve détaillée d'un écart de calcul du processeur ; absente des anciens fichiers et des autres tests.
    public CpuFault? Fault { get; set; }
    /// Preuve détaillée d'un écart d'une carte graphique ; absente des anciens fichiers.
    public GpuFault? Gpu { get; set; }
    /// Nature de l'erreur (0.1.3) : « stall » disque figé, « data » données relues fausses, « io » erreur d'entrée-sortie. Absente : ancien fichier.
    public string? Kind { get; set; }
    /// Preuve détaillée d'un écart du test disque (0.1.4) ; absente des anciens fichiers.
    public DiskFault? Disk { get; set; }
}

/// Mesures relevées pendant un test graphique, pour la carte réellement testée. Null : indisponible, jamais zéro par substitution.
public sealed record GpuSensors(int Samples, string Source, int? MaxTempC, double? MaxWatts, int? MinMhz, int? MaxMhz, int? MaxLoad);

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

    // Champs ajoutés en 0.1.1 : absents des anciens fichiers, où ils restent à null.
    public string? Profile { get; set; }
    public double? Planned { get; set; }
    /// Secondes acquises pour l'état de santé : la durée nominale d'un protocole complet, zéro sinon.
    public double? Credit { get; set; }
    public CpuSummary? Cpu { get; set; }
    /// Incidents relevés par Windows pendant le test. Ils gardent leur gravité : ce ne sont pas des écarts de calcul.
    public List<HwEvent>? Windows { get; set; }

    // Champs ajoutés en 0.1.2. Absents : test d'une version précédente, couverture inconnue.
    /// Un bilan par carte testée par ce processus (une seule pour un test de carte, plusieurs pour l'alimentation).
    public List<GpuSummary>? Gpus { get; set; }
    public GpuSensors? Sensors { get; set; }

    // Champ ajouté en 0.1.3.
    /// Démarrage de Windows qui a suivi un arrêt du PC pendant ce test : rattache l'écran bleu et le redémarrage brutal au même incident.
    public DateTime? Boot { get; set; }

    // Champs ajoutés en 0.1.4. Absents : test d'une version précédente, couverture inconnue.
    /// Bilan structuré du test disque : écrit, relu, comparé, latences, santé avant et après.
    public DiskSummary? Disk { get; set; }
    /// Bilan du parcours « Carte mère et interconnexions ».
    public BoardSummary? Board { get; set; }
    /// Lancement de la campagne dont ce test fait partie.
    public DateTime? Campaign { get; set; }

    [JsonIgnore] public string Name => string.IsNullOrEmpty(Profile) ? Title : $"{Title} ({Profile})";
}

/// Ce qui tourne en ce moment. Écrit sur le disque avant chaque étape, pour être retrouvé après un écran bleu.
public sealed class RunningTest
{
    /// Repère unique de cet essai, repris par le résultat et par la chronologie ; vide dans les fichiers d'une version précédente.
    public string Run { get; set; } = "";
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Key { get; set; } = "";
    public string Step { get; set; } = "";
    public string? Profile { get; set; }
    public double? Planned { get; set; }
    public DateTime Start { get; set; }
    public DateTime Updated { get; set; }
    public DateTime? Campaign { get; set; }
    /// Étapes réellement finies avant celle en cours ; vide dans les fichiers d'une version précédente.
    public List<string> Done { get; set; } = [];
}

public static class Store
{
    /// SAUMON_DATA sert aux essais, pour ne pas toucher aux vraies données.
    public static string Dir => Environment.GetEnvironmentVariable("SAUMON_DATA") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Saumon-TestHardware");
    static string ResultsFile => Path.Combine(Dir, "resultats.json");
    static string RunningFile => Path.Combine(Dir, "en-cours.json");
    static string RepairsFile => Path.Combine(Dir, "reparations.json");
    static readonly JsonSerializerOptions Opt = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static List<TestResult> LoadResults() => Load<List<TestResult>>(ResultsFile) ?? [];
    public static void SaveResults(List<TestResult> r) => WriteThrough(ResultsFile, r.TakeLast(200).ToList());
    public static string Encode(List<TestResult> r) => JsonSerializer.Serialize(r, Opt);
    public static List<TestResult> Decode(string json) => JsonSerializer.Deserialize<List<TestResult>>(json, Opt) ?? [];
    /// Date de la dernière réparation déclarée, par composant.
    public static Dictionary<string, DateTime> LoadRepairs() => Load<Dictionary<string, DateTime>>(RepairsFile) ?? [];
    public static void SaveRepairs(Dictionary<string, DateTime> r) => WriteThrough(RepairsFile, r);

    static string PeriodPath => Path.Combine(Dir, "periode.json");

    /// Réinitialisations des alertes matérielles. Fichier absent : comportement d'origine. Fichier illisible ou d'une version future :
    /// gardé tel quel, ignoré, et signalé. Un fichier temporaire laissé par une écriture interrompue n'est jamais lu.
    public static Period LoadPeriod(DateTime? nowUtc = null)
    {
        var now = nowUtc ?? DateTime.UtcNow;
        string text;
        try { if (!File.Exists(PeriodPath)) return Period.Empty; text = File.ReadAllText(PeriodPath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { return Period.Resolve(null, PeriodState.Corrupt, now, $"Le fichier des réinitialisations n'a pas pu être lu ({e.Message}). Les alertes anciennes sont affichées comme avant la réinitialisation."); }
        var (file, state) = ParsePeriod(text);
        return state switch
        {
            PeriodState.Corrupt => Period.Resolve(null, state, now, "Le fichier des réinitialisations est illisible ou incomplet. Il est conservé sans modification ; en attendant, les alertes anciennes sont affichées comme avant la réinitialisation."),
            PeriodState.Unsupported => Period.Resolve(null, state, now, "Le fichier des réinitialisations vient d'une version plus récente de Saumon-TestHardware. Il est conservé et ignoré ; les alertes anciennes sont affichées."),
            _ => Period.Resolve(file, state, now),
        };
    }

    static (PeriodFile?, PeriodState) ParsePeriod(string text)
    {
        try
        {
            var f = JsonSerializer.Deserialize<PeriodFile>(text, Opt);
            if (f == null || f.Resets == null || f.Resets.Any(r => r == null || r.Disks == null || r.At == default)) return (null, PeriodState.Corrupt);
            return f.Version > PeriodFile.CurrentVersion ? (null, PeriodState.Unsupported) : (f, PeriodState.Active);
        }
        catch (JsonException) { return (null, PeriodState.Corrupt); }
    }

    /// Écrit les réinitialisations. Renvoie null en cas de succès, sinon la raison ; l'état précédent reste alors intact sur le disque.
    /// Un fichier existant illisible est d'abord mis de côté, jamais écrasé sans copie.
    public static string? SavePeriod(PeriodFile file)
    {
        try
        {
            if (File.Exists(PeriodPath) && ParsePeriod(File.ReadAllText(PeriodPath)).Item2 is PeriodState.Corrupt or PeriodState.Unsupported)
                File.Copy(PeriodPath, Path.Combine(Dir, $"periode.illisible-{DateTime.Now:yyyyMMdd-HHmmss}.json"), false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return $"l'ancien fichier illisible n'a pas pu être mis de côté ({e.Message})"; }
        return WriteThrough(PeriodPath, file);
    }

    /// Les premières versions désignaient les disques par leur numéro Windows. Révisé en 0.1.4 : un numéro peut être réutilisé par un autre disque,
    /// donc rien n'est transféré sur cette seule base. Un disque sans numéro de série garde la clé « disk:N », un ancien résultat d'un disque identifié depuis reste à part.
    public static void MigrateDiskKeys(List<TestResult> results, List<DiskInfo> disks) { }

    /// La version 0.1.0 rangeait les incidents de Windows parmi les erreurs du test : ils comptaient alors deux fois, et trop lourd.
    public static void MigrateWindowsErrors(List<TestResult> results)
    {
        const string mark = "Signalé par Windows pendant le test : ";
        foreach (var r in results.Where(r => r.Errors.Any(e => e.Text.StartsWith(mark, StringComparison.Ordinal))))
        {
            var old = r.Errors.Where(e => e.Text.StartsWith(mark, StringComparison.Ordinal)).ToList();
            (r.Windows ??= []).AddRange(old.Select(e => new HwEvent(r.Start, e.Key, 2, System.Text.RegularExpressions.Regex.Replace(e.Text[mark.Length..], @", \d+ fois$", ""))));
            r.Errors.RemoveAll(old.Contains);
            if (r.Errors.Count == 0 && r.Status == TestStatus.Errors) r.Status = TestStatus.Skipped;
        }
    }

    public static void SaveRunning(RunningTest t) { t.Updated = DateTime.Now; WriteThrough(RunningFile, t); }
    public static void ClearRunning() { try { File.Delete(RunningFile); } catch (IOException) { } }

    /// Test interrompu par un arrêt du PC ou par la disparition de l'application, s'il y en a un. Une fermeture normale attend la fin du test et ne laisse rien.
    public static TestResult? RecoverInterrupted()
    {
        var t = Load<RunningTest>(RunningFile);
        if (t == null) return null;
        ClearRunning();
        return Recover(t, DateTime.Now - TimeSpan.FromMilliseconds(Environment.TickCount64));
    }

    public static TestResult? Recover(RunningTest t, DateTime boot)
    {
        bool pc = boot > t.Updated; // sinon Windows n'a pas redémarré : seule l'application s'est arrêtée
        var res = new TestResult
        {
            Id = t.Id, Title = t.Title, Key = t.Key, Status = pc ? TestStatus.PcCrash : TestStatus.AppCrash, Start = t.Start,
            Seconds = (t.Updated - t.Start).TotalSeconds, LastStep = t.Step, Profile = t.Profile, Planned = t.Planned, Credit = 0, Boot = pc ? boot : null, Campaign = t.Campaign,
            Notes = t.Done is { Count: > 0 } done ? [$"Étapes finies avant l'arrêt : {string.Join(", ", done)}. Rien n'est repris automatiquement, aucune écriture n'est relancée."]
                : t.Id == "board" || t.Id.StartsWith("disk", StringComparison.Ordinal) ? ["Aucune étape finie avant l'arrêt. Rien n'est repris automatiquement, aucune écriture n'est relancée."] : [],
        };
        if (Chronicle.Of(t.Run) is { Count: > 0 } lines) res.Notes.Add($"Dernières transitions notées : {string.Join(" ; ", lines.TakeLast(8).Select(l => l.Text))}. Elles situent l'arrêt dans le temps, elles n'en disent pas la cause.");
        return res;
    }

    internal static T? Load<T>(string file) where T : class
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<T>(File.ReadAllText(file), Opt) : null; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    /// Écriture atomique : fichier temporaire écrit jusqu'au disque, puis remplacement. Renvoie null en cas de succès, sinon la raison.
    internal static string? WriteThrough<T>(string file, T value)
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
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return e.Message; }
    }
}
