// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Collections.Concurrent;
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
    /// Preuve détaillée d'un écart de mémoire vive (0.2.4) ; absente des anciens fichiers.
    public RamFault? Ram { get; set; }
}

/// Mesures relevées pendant un test graphique, pour la carte réellement testée. Null : indisponible, jamais zéro par substitution.
public sealed record GpuSensors(int Samples, string Source, int? MaxTempC, double? MaxWatts, int? MinMhz, int? MaxMhz, int? MaxLoad);

public sealed class TestResult
{
    /// Repère unique de l'essai, le même que dans la trace en cours et la chronologie ; absent des anciens fichiers.
    public string? Run { get; set; }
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
    /// Secondes du lancement au résultat, mise en route et fin comprises : sert à annoncer des durées justes, jamais à la santé.
    public double? Took { get; set; }
    /// Secondes acquises pour l'état de santé : la durée nominale d'un protocole complet, zéro sinon.
    public double? Credit { get; set; }
    public CpuSummary? Cpu { get; set; }
    /// Incidents relevés par Windows pendant le test. Ils gardent leur gravité : ce ne sont pas des écarts de calcul.
    public List<HwEvent>? Windows { get; set; }
    /// Journal de Windows lisible pour toute la durée du test (ajouté en 0.2.1). Null : non enregistré, aucune conclusion possible.
    public bool? WindowsReadable { get; set; }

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
    // Champs ajoutés en 0.2.4. Absents : test d'une version précédente, couverture inconnue.
    /// Bilan structuré du test de la mémoire vive : réservé, écrit, comparé, vérifié pour toutes les étapes.
    public RamSummary? Ram { get; set; }
    /// Charge combinée : temps où tous les composants prévus travaillaient vraiment ensemble.
    public LoadSummary? Load { get; set; }
    /// Pièces présentes pendant ce test : un remplacement ne transmet ni réussite, ni faute.
    public MachineContext? Machine { get; set; }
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
    public MachineContext? Machine { get; set; }
    /// Essai terminé, résultat pas encore rangé dans l'historique : à la réouverture, c'est lui qui est repris, pas un arrêt brutal.
    public TestResult? Result { get; set; }
    /// Un résultat était posé dans la trace, mais il est inutilisable.
    [JsonIgnore] public bool Ended { get; set; }
}

/// Ce que la réouverture a retrouvé. Problem : la trace n'a pas pu être rangée dans l'historique ; elle est alors toujours à sa place, et rien ne doit l'écraser.
public sealed record Recovery(TestResult? Added, string? Problem);

public static class Store
{
    /// SAUMON_DATA sert aux essais, pour ne pas toucher aux vraies données.
    public static string Dir => Environment.GetEnvironmentVariable("SAUMON_DATA") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Saumon-TestHardware");
    static string ResultsFile => Path.Combine(Dir, "resultats.json");
    static string RunningFile => Path.Combine(Dir, "en-cours.json");
    static string RepairsFile => Path.Combine(Dir, "reparations.json");
    static readonly JsonSerializerOptions Opt = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// État de chaque fichier à sa dernière lecture, et nombre d'éléments inutilisables. Ce qui n'a pas pu être lu en entier n'est jamais écrasé en silence.
    static readonly ConcurrentDictionary<string, (FileState State, int Lost, DateTime When)> Seen = new();
    static (FileState State, int Lost, DateTime When) At(string file) => Seen.TryGetValue(file, out var s) ? s : (FileState.Missing, 0, default);
    static bool Incomplete(FileState s) => s is not (FileState.Ok or FileState.Missing);
    public static FileState ResultsState => At(ResultsFile).State;
    public static FileState RepairsState => At(RepairsFile).State;
    public static FileState NotesState => At(NotesFile).State;
    /// Historique lu en partie seulement, ou pas du tout.
    public static bool ResultsUnread => Incomplete(ResultsState);

    static T Read<T>(string file, T empty, Func<string, (T, FileState, int)> parse)
    {
        var (text, state, _) = Saved.Text(file);
        int lost = 0;
        if (state == FileState.Ok) (empty, state, lost) = parse(text);
        Seen[file] = (state, lost, DateTime.Now);
        return empty;
    }
    static List<TestResult> ReadResults(string file) => Read(file, new List<TestResult>(), t => Saved.Array(t, Opt, e => Saved.Result(e, Opt)));
    public static List<TestResult> LoadResults() => ReadResults(ResultsFile);

    /// Éléments de l'historique sur le disque, utilisables ou non ; -1 : historique illisible. Sert à vérifier qu'une mise à jour retrouve les mêmes données.
    public static int CountResults()
    {
        var (text, state, _) = Saved.Text(ResultsFile);
        if (state == FileState.Missing) return 0;
        try { using var doc = JsonDocument.Parse(text); return doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.GetArrayLength() : -1; }
        catch (JsonException) { return -1; }
    }

    /// Renvoie null si l'historique est durablement écrit, sinon la raison ; l'ancien fichier reste alors intact.
    /// Accès refusé à la dernière lecture : le fichier est relu d'abord, et ses essais rejoignent r. Toujours refusé : rien n'est remplacé.
    public static string? SaveResults(List<TestResult> r) => SettleResults(r) ?? Aside(ResultsFile) ?? WriteThrough(ResultsFile, Rotate(r));

    /// Historique resté inaccessible : relu, et ajouté devant r sans doubler un essai. Null : rien n'attend plus.
    public static string? SettleResults(List<TestResult> r)
    {
        if (Seen.ContainsKey(ResultsFile) && ResultsState != FileState.Denied) return null;
        bool first = !Seen.ContainsKey(ResultsFile);
        var old = LoadResults();
        if (first && ResultsState != FileState.Denied) return null; // jamais lu dans cette session : seul son état comptait
        if (ResultsState == FileState.Denied) return Locked;
        r.InsertRange(0, old.Where(o => !r.Any(x => string.IsNullOrEmpty(o.Run) ? x.Id == o.Id && x.Start == o.Start : x.Run == o.Run)));
        return null;
    }
    const string Locked = "le fichier existe, mais Windows en refuse la lecture pour l'instant : il n'est pas remplacé";

    /// Avant de remplacer un fichier illisible, ou lu en partie : l'original est gardé en copie. Impossible : il n'est pas remplacé.
    static string? Aside(string file)
    {
        if (!Incomplete(At(file).State)) return null;
        if (At(file).State == FileState.Denied) return Locked;
        // Datée de la lecture : c'est à ce moment qu'une partie du contenu a été perdue de vue.
        string copy = Path.Combine(Dir, $"{Path.GetFileNameWithoutExtension(file)}.illisible-{At(file).When:yyyyMMdd-HHmmss-fff}.json");
        try
        {
            Fault?.Invoke("mettre de côté", file);
            if (File.Exists(file)) File.Copy(file, copy, false);
            Seen[file] = (FileState.Ok, 0, DateTime.Now);
            return null;
        }
        catch (Exception e) when (Expected(e)) { return $"l'ancien fichier illisible n'a pas pu être mis de côté ({e.Message}) : il n'est pas remplacé"; }
    }

    /// Une partie de l'historique est perdue de vue depuis cette date : un écart relevé avant peut manquer. Null : rien ne manque.
    public static DateTime? HistoryLostAt
    {
        get
        {
            if (ResultsUnread) return At(ResultsFile).When;
            try
            {
                return Directory.Exists(Dir) ? Directory.GetFiles(Dir, "resultats.illisible-*.json").Select(f => Path.GetFileNameWithoutExtension(f)["resultats.illisible-".Length..])
                    .Select(s => DateTime.TryParseExact(s, "yyyyMMdd-HHmmss-fff", null, System.Globalization.DateTimeStyles.None, out var t) ? t : (DateTime?)null).Max() : null;
            }
            catch (Exception e) when (Expected(e)) { return null; }
        }
    }

    /// Nombre de tests gardés : au-delà, les plus anciens sont oubliés.
    public const int Kept = 200;
    /// Les derniers essais et, pour chaque disque, le dernier écart de données que rien n'a levé, même plus ancien : l'oublier lèverait la question sur les sauvegardes.
    /// Un seul essai par disque, vingt au plus. Il part comme les autres dès qu'un essai complet réussi l'a suivi, ou s'il est supprimé.
    static List<TestResult> Rotate(List<TestResult> r)
    {
        int cut = r.Count - Kept;
        if (cut <= 0) return r;
        var old = r.Take(cut).ToHashSet();
        var open = old.SelectMany(x => x.Errors.Where(Proofs.Data).Select(e => e.Key)).Distinct().Select(k => DiskSafety.OpenFault(r, k, null)).OfType<TestResult>().Where(old.Contains).Distinct();
        return [.. open.OrderBy(x => x.Start).TakeLast(20), .. r.Skip(cut)];
    }
    public static string Encode(List<TestResult> r) => JsonSerializer.Serialize(r, Opt);
    public static List<TestResult> Decode(string json) => JsonSerializer.Deserialize<List<TestResult>>(json, Opt) ?? [];
    /// Notes écrites par l'utilisateur, à part des mesures.
    static string NotesFile => Path.Combine(Dir, "carnet.json");
    public static List<NoteEntry> LoadNotes() => Read(NotesFile, new List<NoteEntry>(), t => Saved.Array(t, Opt, e => Saved.Note(e, Opt)));
    /// Même règle que l'historique : un fichier inaccessible est relu et complété, un fichier illisible est mis de côté, et sinon rien n'est remplacé.
    public static string? SaveNotes(List<NoteEntry> n) => SettleNotes(n) ?? Aside(NotesFile) ?? WriteThrough(NotesFile, n);
    public static string? SettleNotes(List<NoteEntry> n)
    {
        if (Seen.ContainsKey(NotesFile) && NotesState != FileState.Denied) return null;
        bool first = !Seen.ContainsKey(NotesFile);
        var old = LoadNotes();
        if (first && NotesState != FileState.Denied) return null;
        if (NotesState == FileState.Denied) return Locked;
        n.InsertRange(0, old.Where(o => n.All(x => x.Id != o.Id)));
        return null;
    }

    /// Date de la dernière réparation déclarée, par composant.
    public static Dictionary<string, DateTime> LoadRepairs() => Read(RepairsFile, new Dictionary<string, DateTime>(), Saved.Dates);
    public static string? SaveRepairs(Dictionary<string, DateTime> r) => SettleRepairs(r) ?? Aside(RepairsFile) ?? WriteThrough(RepairsFile, r);
    public static string? SettleRepairs(Dictionary<string, DateTime> r)
    {
        if (Seen.ContainsKey(RepairsFile) && RepairsState != FileState.Denied) return null;
        bool first = !Seen.ContainsKey(RepairsFile);
        var old = LoadRepairs();
        if (first && RepairsState != FileState.Denied) return null;
        if (RepairsState == FileState.Denied) return Locked;
        foreach (var (k, t) in old) if (!r.TryGetValue(k, out var mine) || mine < t) r[k] = t;
        return null;
    }

    /// Suppression demandée de tout l'historique, ou de toutes les réparations. Ce qui n'a pas pu être lu n'a pas été montré : ce n'est pas supprimé.
    public static string? EraseResults() => ResultsState == FileState.Denied ? Locked : SaveResults([]);
    public static string? EraseRepairs() => RepairsState == FileState.Denied ? Locked : SaveRepairs([]);

    /// Ce qui n'a pas pu être lu, à dire à l'ouverture et dans les rapports ; vide : tout a été lu.
    /// what : « L'historique des tests »… ; missing : ce qui en résulte.
    static string Unread(string file, string what, string missing)
    {
        var (state, lost, _) = At(file);
        const string kept = "Il ne sera pas effacé : une copie en est gardée avant le prochain enregistrement.";
        return state switch
        {
            FileState.Denied => $"{what} ne peut pas être lu pour l'instant : Windows en refuse l'accès, un autre programme l'utilise peut-être. Il n'est ni effacé, ni remplacé. {missing} Fermez l'autre programme, puis cliquez sur « Réessayer ».",
            FileState.Blank => $"{what} est vide alors qu'il ne devrait pas l'être : son contenu a sans doute été perdu lors d'un arrêt du PC. {kept} {missing}",
            FileState.Cut => $"{what} est illisible : le fichier est abîmé ou incomplet. {kept} {missing}",
            FileState.Foreign => $"{what} est illisible : son format n'est pas celui de cette version. {kept} {missing}",
            FileState.Partial => $"{what} n'a pu être lu qu'en partie : {Diagnosis.Plural(lost, "élément est inutilisable", "éléments sont inutilisables")}. {kept} {missing}",
            _ => "",
        };
    }
    /// Pour un rapport ou une fiche ; vide : rien ne manque.
    public static string ResultsNote => ResultsUnread ? "Une partie de l'historique des tests n'a pas pu être lue : des essais et des écarts plus anciens peuvent manquer ici." : "";
    public static string ResultsWarning => Unread(ResultsFile, "L'historique des tests", $"{(ResultsState == FileState.Partial ? "Le reste est affiché, sans rien déduire de ce qui manque" : "Les anciens tests ne sont pas affichés")}, et vos sauvegardes vous seront demandées avant tout essai qui écrit sur un disque.");
    public static string RepairsWarning => Unread(RepairsFile, "Le fichier des réparations déclarées", "Les réparations qu'il contenait ne sont plus prises en compte : d'anciens problèmes peuvent réapparaître.");
    public static string NotesWarning => Unread(NotesFile, "Le carnet de vos notes", "Les notes qui manquent ne sont pas comptées comme des vérifications faites.");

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
            if (f == null || f.Resets == null || f.Resets.Any(r => r == null || r.Id == null || r.Disks == null || r.Disks.Contains(null!) || r.At == default)) return (null, PeriodState.Corrupt);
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

    /// Ces écritures renvoient null si elles sont durables, sinon la raison.
    public static string? SaveRunning(RunningTest t) { t.Updated = DateTime.Now; return WriteThrough(RunningFile, t); }
    /// Trace d'un essai en cours, ou pas encore rangée dans l'historique.
    public static bool TracePending => File.Exists(RunningFile);
    /// Essai terminé : son résultat est d'abord posé dans la trace, puis dans l'historique, puis la trace est retirée. À tout instant, un des deux le contient.
    public static string? SaveEnded(TestResult r) => SaveRunning(new RunningTest { Run = r.Run ?? "", Id = r.Id, Key = r.Key, Title = r.Title, Profile = r.Profile, Planned = r.Planned, Start = r.Start, Campaign = r.Campaign, Step = r.LastStep, Result = r });
    public static string? ClearRunning()
    {
        try { Fault?.Invoke("supprimer", RunningFile); File.Delete(RunningFile); return null; }
        catch (Exception e) when (Expected(e)) { return e.Message; }
    }

    static string ChronicleFile => Path.Combine(Dir, "chronologie.jsonl");
    public static string? ClearChronicle()
    {
        try { Fault?.Invoke("supprimer", ChronicleFile); File.Delete(ChronicleFile); return null; }
        catch (Exception e) when (Expected(e)) { return e.Message; }
    }
    /// Il reste une trace ou une chronologie, même sans aucun résultat affiché.
    public static bool HasTraces => TracePending || File.Exists(ChronicleFile);

    /// Retire la trace de cet essai, et d'aucun autre : un résultat supprimé ne doit pas revenir à la réouverture.
    public static string? ForgetRunning(TestResult r)
    {
        var (text, state, denied) = Saved.Text(RunningFile);
        return state == FileState.Denied ? denied : state == FileState.Ok && Trace(text) is { } t && Same(t, r) ? ClearRunning() : null;
    }

    /// Même essai : même repère, ou, pour les fichiers d'une version précédente, même test lancé au même instant. Deux essais du même composant restent distincts.
    static bool Same(RunningTest t, TestResult r) => t.Run != "" ? r.Run == t.Run : string.IsNullOrEmpty(r.Run) && r.Id == t.Id && r.Start == t.Start;

    /// Test interrompu par un arrêt du PC ou par la disparition de l'application, s'il y en a un. Une fermeture normale attend la fin du test et ne laisse rien.
    /// La trace n'est retirée qu'une fois son résultat durablement dans l'historique. Appelée aussi avant chaque campagne : une trace en attente n'est jamais écrasée.
    public static Recovery RecoverInterrupted(List<TestResult> results, DateTime? boot = null)
    {
        var (text, state, denied) = Saved.Text(RunningFile);
        if (state == FileState.Missing) return new(null, null);
        if (state == FileState.Denied) return new(null, $"la trace du dernier essai n'a pas pu être lue ({denied})");
        var t = Trace(text);
        if (t == null)
        {
            try { File.Move(RunningFile, Path.Combine(Dir, $"en-cours.illisible-{DateTime.Now:yyyyMMdd-HHmmss-fff}.json")); return new(null, null); }
            catch (Exception e) when (Expected(e)) { return new(null, $"la trace illisible du dernier essai n'a pas pu être mise de côté ({e.Message})"); }
        }
        TestResult? added = null;
        // Historique resté inaccessible : relu d'abord, le résultat y est peut-être déjà.
        SettleResults(results);
        if (!results.Any(r => Same(t, r)))
        {
            added = t.Result ?? Recover(t, boot ?? DateTime.Now - TimeSpan.FromMilliseconds(Environment.TickCount64))!;
            results.Add(added);
        }
        // Relu sur le disque : être dans la liste en mémoire ne prouve pas que l'enregistrement précédent a réussi.
        if (!OnDisk(t) && SaveResults(results) is { } why) return new(added, why);
        ClearRunning(); // refusé : sans gravité, la prochaine ouverture reconnaîtra l'essai et ne l'ajoutera pas deux fois
        return new(added, null);
    }

    /// Trace lue avec la même prudence que l'historique ; null : inutilisable.
    static RunningTest? Trace(string text)
    {
        try
        {
            // Le résultat est lu à part : abîmé, il ne doit pas faire perdre la trace de son essai.
            if (System.Text.Json.Nodes.JsonNode.Parse(text == "" ? "null" : text) is not System.Text.Json.Nodes.JsonObject trace) return null;
            trace.TryGetPropertyValue(nameof(RunningTest.Result), out var kept);
            trace.Remove(nameof(RunningTest.Result));
            if (trace.Deserialize<RunningTest>(Opt) is not { } t) return null;
            Saved.Mend(t);
            if (t.Id == "" || t.Start == default) return null;
            if (t.Key == "") t.Key = t.Id;
            if (t.Updated < t.Start) t.Updated = t.Start;
            if (kept != null)
            {
                // Un résultat était posé : l'essai était fini, même si l'on ne peut plus le lire.
                using var doc = JsonDocument.Parse(kept.ToJsonString());
                t.Result = Saved.Try(doc.RootElement, e => Saved.Result(e, Opt)).Item1;
                if (t.Result == null) t.Ended = true; else if (t.Run != "") t.Result.Run = t.Run;
            }
            return t;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or NotSupportedException or ArgumentException) { return null; }
    }

    static bool OnDisk(RunningTest t)
    {
        var (text, state, _) = Saved.Text(ResultsFile);
        return state == FileState.Ok && Saved.Array(text, Opt, e => Saved.Result(e, Opt)).Items.Any(r => Same(t, r));
    }

    public static TestResult? Recover(RunningTest t, DateTime boot)
    {
        bool pc = boot > t.Updated; // sinon Windows n'a pas redémarré : seule l'application s'est arrêtée
        var lines = Chronicle.Of(t.Run);
        var res = new TestResult
        {
            Run = t.Run == "" ? null : t.Run, Id = t.Id, Title = t.Title, Key = t.Key, Status = pc ? TestStatus.PcCrash : TestStatus.AppCrash, Start = t.Start,
            Seconds = (t.Updated - t.Start).TotalSeconds, LastStep = t.Step, Profile = t.Profile, Planned = t.Planned, Credit = 0, Boot = pc ? boot : null, Campaign = t.Campaign, Machine = t.Machine,
            Notes = t.Done is { Count: > 0 } done ? [$"Étapes finies avant l'arrêt : {string.Join(", ", done)}. Rien n'est repris automatiquement, aucune écriture n'est relancée."]
                : t.Id == "board" || t.Id.StartsWith("disk", StringComparison.Ordinal) ? ["Aucune étape finie avant l'arrêt. Rien n'est repris automatiquement, aucune écriture n'est relancée."] : [],
        };
        if (t.Ended || lines.Any(l => l.What == "essai fini"))
        {
            // La trace n'avait pas pu être mise à jour : l'essai était fini, seul son résultat a été perdu.
            res.Status = TestStatus.Skipped;
            res.Boot = null;
            res.Notes.Insert(0, "L'essai était terminé, mais son résultat n'a pas pu être enregistré avant la fermeture de l'application : il n'est pas concluant");
        }
        if (lines.Count > 0) res.Notes.Add($"Dernières transitions notées : {string.Join(" ; ", lines.TakeLast(8).Select(l => l.Text))}. Elles situent l'arrêt dans le temps, elles n'en disent pas la cause.");
        return res;
    }

    internal static T? Load<T>(string file) where T : class
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<T>(File.ReadAllText(file), Opt) : null; }
        catch (Exception e) when (e is JsonException || Expected(e)) { return null; }
    }

    /// Recette seulement : fait échouer une opération sur un fichier (disque plein, accès refusé). L'opération est « écrire », « remplacer » ou « supprimer ».
    internal static Action<string, string>? Fault;
    static bool Expected(Exception e) => e is IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException or ArgumentException;

    /// Écriture atomique : fichier temporaire écrit jusqu'au disque, puis remplacement. Renvoie null en cas de succès, sinon la raison.
    /// Un antivirus peut tenir le fichier un instant : trois essais avant d'y renoncer.
    internal static string? WriteThrough<T>(string file, T value)
    {
        string? why = null;
        for (int i = 0; i < 3; i++)
        {
            if (i > 0) Thread.Sleep(40);
            if ((why = WriteOnce(file, value)) == null) return null;
        }
        return why;
    }

    static string? WriteOnce<T>(string file, T value)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            string tmp = file + ".tmp";
            using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(f, value, Opt);
                Fault?.Invoke("écrire", file);
                f.Flush(true);
            }
            Fault?.Invoke("remplacer", file);
            File.Move(tmp, file, true);
            return null;
        }
        catch (Exception e) when (Expected(e)) { return e.Message; }
    }
}
