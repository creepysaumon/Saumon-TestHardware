// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Text.Json;
using Saumon.Core;

namespace Saumon;

/// Recette de la reprise après un arrêt brutal, dans un dossier temporaire privé : aucune perte, aucun double, aucun composant accusé.
/// « Arrêt » : la suite n'est pas exécutée, et l'ouverture suivante repart des seuls fichiers.
public static class RecoverySelfTest
{
    /// Aucun processus de test ne peut démarrer d'ici : la commande est un fichier qui n'existe pas.
    sealed class NoHost(string dir) : RunnerHost
    {
        public override (string File, IReadOnlyList<string> Args) Command(IReadOnlyList<string> args) => (Path.Combine(dir, "aucun-processus.exe"), []);
        public override EventHistory Events(DateTime since, List<DiskInfo> disks) => new();
        public override int JournalDelayMs => 0;
    }

    static string _dir = "";
    static string Results => Path.Combine(_dir, "resultats.json");
    static string Running => Path.Combine(_dir, "en-cours.json");
    static readonly DateTime Boot = DateTime.Now.AddDays(-2);

    static void Fresh() { Store.Fault = null; foreach (var f in Directory.GetFiles(_dir)) { File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); } _ = Store.LoadResults(); }
    /// Une ouverture de l'application : tout est relu.
    static (List<TestResult> Results, Recovery Rec) Open(DateTime? boot = null) { var r = Store.LoadResults(); var rec = Store.RecoverInterrupted(r, boot ?? Boot); return (r, rec); }
    static RunningTest Cut(string run = "essai1", int minute = 0) => new() { Run = run, Id = "ram", Key = "ram", Title = "Mémoire vive", Step = "Lectures", Start = DateTime.Now.Date.AddMinutes(minute), Done = ["Écritures (terminée)"] };
    static TestResult Good(string run = "essai1", int minute = 0) => new() { Run = run, Id = "ram", Key = "ram", Title = "Mémoire vive", Status = TestStatus.Ok, Credit = 60, Seconds = 60, Start = DateTime.Now.Date.AddMinutes(minute) };
    static TestDef Test(string id = "ram") => new(id, id, "Mémoire vive", "", 2, [(id, "")]);

    static (List<TestResult> Results, string Halt) Campaign(List<TestResult> results, params TestDef[] tests)
    {
        string halt = "";
        var runner = new TestRunner([]) { Host = new NoHost(_dir) };
        runner.Halted += h => halt += h;
        runner.RunAsync(new CampaignPlan { Id = "recette", Tests = tests }, results, CancellationToken.None).GetAwaiter().GetResult();
        return (results, halt);
    }

    static void Full(string op, string file) { if (op == "écrire") throw new IOException("Espace insuffisant sur le disque.", unchecked((int)0x80070070)); }
    static Action<string, string> On(string name, Action<string, string> fault) => (op, file) => { if (Path.GetFileName(file) == name) fault(op, file); };

    public static void Run(Action<string, bool> check)
    {
        void C(string name, bool ok) => check("Reprise : " + name, ok);
        string? saved = Environment.GetEnvironmentVariable("SAUMON_DATA");
        _dir = Path.Combine(Path.GetTempPath(), "saumon-reprise-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_dir);
        Environment.SetEnvironmentVariable("SAUMON_DATA", _dir);
        try { Losses(C); Doubles(C); Campaigns(C); Old(C); Masks(C); Damaged(C); Odd(C); Rotation(C); }
        finally
        {
            Store.Fault = null;
            Environment.SetEnvironmentVariable("SAUMON_DATA", saved);
            try { foreach (var f in Directory.GetFiles(_dir)) File.SetAttributes(f, FileAttributes.Normal); Directory.Delete(_dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    static void Losses(Action<string, bool> C)
    {
        // Historique impossible à écrire à la réouverture : trois causes, même exigence.
        (string Name, Action Break, Action Repair)[] causes =
        [
            ("disque plein", () => Store.Fault = On("resultats.json", Full), () => Store.Fault = null),
            ("accès refusé au remplacement", () => Store.Fault = On("resultats.json", (op, _) => { if (op == "remplacer") throw new UnauthorizedAccessException("Accès refusé."); }), () => Store.Fault = null),
            ("fichier en lecture seule", () => { Store.SaveResults([Good("ancien", 5)]); File.SetAttributes(Results, FileAttributes.ReadOnly); }, () => File.SetAttributes(Results, FileAttributes.Normal)),
        ];
        foreach (var (name, breakIt, repair) in causes)
        {
            Fresh();
            Store.SaveRunning(Cut());
            breakIt();
            var bad = Open();
            C($"régression : {name} à la réouverture, la trace reste récupérable et l'échec est dit", bad.Rec is { Added.Status: TestStatus.AppCrash, Problem: not null } && File.Exists(Running));
            C($"{name} : une deuxième ouverture dans le même état ne perd et ne double rien", Open() is { Rec.Problem: not null } twice && twice.Results.Count(r => r.Run == "essai1") == 1 && File.Exists(Running));
            repair();
            var good = Open();
            C($"{name} résolu : trace rangée une fois, dernière étape et étapes finies gardées, aucun crédit", good.Rec is { Added: { Credit: 0, LastStep: "Lectures" }, Problem: null } && good.Rec.Added.Notes[0].Contains("Écritures (terminée)") && !File.Exists(Running) && Store.LoadResults().Count(r => r.Run == "essai1") == 1);
            C($"{name} : ouverture suivante, rien de nouveau", Open() is { Rec: { Added: null, Problem: null } } next && next.Results.Count(r => r.Run == "essai1") == 1);
        }

        Fresh();
        Store.SaveRunning(Cut());
        using (new FileStream(Running, FileMode.Open, FileAccess.Read, FileShare.None))
            C("trace tenue par un autre programme : dite, pas ignorée", Open().Rec is { Added: null, Problem: not null });
        C("trace de nouveau lisible : reprise", Open().Rec is { Added: not null, Problem: null });

        Fresh();
        File.WriteAllText(Running, "{\"Id\":\"ra");
        C("trace coupée : mise de côté, jamais effacée", Open().Rec is { Added: null, Problem: null } && !File.Exists(Running) && Directory.GetFiles(_dir, "en-cours.illisible-*").Length == 1);

        Fresh();
        File.WriteAllText(Results, "[{\"Id\":\"cpu\",");
        Store.SaveRunning(Cut());
        var torn = Open();
        C("historique illisible : une copie est gardée avant d'être remplacé", torn.Rec.Problem == null && Directory.GetFiles(_dir, "resultats.illisible-*") is [var copy] && File.ReadAllText(copy) == "[{\"Id\":\"cpu\"," && Store.LoadResults().Count == 1);
        Fresh();
        Store.SaveResults([Good("ancien")]);
        List<TestResult> locked;
        using (new FileStream(Results, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            locked = Store.LoadResults();
            C("historique momentanément inaccessible : distingué d'un fichier abîmé ou absent", locked.Count == 0 && Store.ResultsState == FileState.Denied && Store.ResultsWarning.Contains("pour l'instant") && Store.ResultsWarning.Contains("Réessayer"));
        }
        // Une copie à part ne suffit plus : l'ancien historique était bon, il doit rester l'historique.
        locked.Add(Good("nouveau", 9));
        C("accès rendu avant l'enregistrement suivant : l'ancien essai et le nouveau sont tous deux dans l'historique", Store.SaveResults(locked) == null && Store.LoadResults().Select(r => r.Run).SequenceEqual(["ancien", "nouveau"]));

        // Accès toujours refusé en lecture, mais remplacement possible : rien n'est remplacé.
        Fresh();
        Store.SaveResults([Good("ancien")]);
        List<TestResult> seen;
        string? why;
        using (new FileStream(Results, FileMode.Open, FileAccess.Read, FileShare.Delete)) { seen = Store.LoadResults(); why = Store.SaveResults([Good("nouveau", 9)]); }
        C("accès toujours refusé : l'historique jamais lu n'est pas remplacé, et la raison est donnée", seen.Count == 0 && why?.Contains("n'est pas remplacé") == true && Store.LoadResults() is [{ Run: "ancien" }]);
        using (new FileStream(Results, FileMode.Open, FileAccess.Read, FileShare.Delete))
        {
            seen = Store.LoadResults();
            C("accès toujours refusé : « Tout supprimer » ne détruit pas des essais jamais montrés", Store.EraseResults() != null);
            var run = Campaign(seen, Test());
            C("accès toujours refusé : aucune campagne lancée, la raison est dite", run.Results.Count == 0 && run.Halt.Contains("Campagne non lancée") && !File.Exists(Running));
        }
        C("accès rendu : la campagne suivante garde l'ancien essai", Campaign(seen, Test()) is { Halt: "" } && Store.LoadResults() is [{ Run: "ancien" }, _]);
    }

    /// Fichiers coupés, vides ou d'un autre format : chacun a son message, l'original est gardé, et rien n'est remplacé si la copie échoue.
    static void Damaged(Action<string, bool> C)
    {
        var note = new NoteEntry { Kind = NoteEntry.Check, Subject = "Écran", Outcome = NoteEntry.Good };
        (string File, string What, Func<FileState> Load, Func<string> Warning, Func<string?> Save, Func<int> Count)[] files =
        [
            ("resultats", "historique", () => { Store.LoadResults(); return Store.ResultsState; }, () => Store.ResultsWarning, () => Store.SaveResults([Good()]), () => Store.LoadResults().Count),
            ("carnet", "carnet", () => { Store.LoadNotes(); return Store.NotesState; }, () => Store.NotesWarning, () => Store.SaveNotes([note]), () => Store.LoadNotes().Count),
            ("reparations", "réparations", () => { Store.LoadRepairs(); return Store.RepairsState; }, () => Store.RepairsWarning, () => Store.SaveRepairs(new() { ["ram"] = DateTime.Now }), () => Store.LoadRepairs().Count),
        ];
        foreach (var f in files)
        {
            string path = Path.Combine(_dir, f.File + ".json"), other = f.File == "reparations" ? "[1]" : "{\"Version\":9}";
            string[] Copies() => Directory.GetFiles(_dir, f.File + ".illisible-*.json");
            Fresh();
            C($"{f.What} absent : première utilisation, aucun message", f.Load() == FileState.Missing && f.Warning() == "" && f.Save() == null && Copies().Length == 0);
            (string Text, FileState State, string Say)[] cases = [("[{\"Kind\":\"contr", FileState.Cut, "incomplet"), ("", FileState.Blank, "est vide"), ("\0\0\0\0", FileState.Cut, "incomplet"), (other, FileState.Foreign, "format")];
            foreach (var (text, state, say) in cases)
            {
                string name = $"{f.What}, {state switch { FileState.Blank => "vide", FileState.Foreign => "d'un autre format", _ => text.StartsWith('[') ? "coupé" : "rempli de zéros" }}";
                Fresh();
                File.WriteAllText(path, text);
                C($"{name} : reconnu et dit", f.Load() == state && f.Warning().Contains(say) && f.Warning().Contains("copie"));
                Store.Fault = (op, _) => { if (op == "mettre de côté") throw new IOException("Espace insuffisant sur le disque."); };
                C($"{name} : copie impossible, l'original n'est pas remplacé", f.Save()?.Contains("mis de côté") == true && File.ReadAllText(path) == text && Copies().Length == 0);
                Store.Fault = null;
                C($"{name} : enregistrement suivant, l'original est gardé en copie", f.Save() == null && Copies() is [var copy] && File.ReadAllText(copy) == text && f.Count() == 1 && f.Load() == FileState.Ok && f.Warning() == "");
            }
        }
        Fresh();
        Store.SaveNotes([note]);
        Store.SaveRepairs(new() { ["ram"] = DateTime.Now.AddDays(-3) });
        List<NoteEntry> notes;
        Dictionary<string, DateTime> repairs;
        using (new FileStream(Path.Combine(_dir, "carnet.json"), FileMode.Open, FileAccess.Read, FileShare.None))
        using (new FileStream(Path.Combine(_dir, "reparations.json"), FileMode.Open, FileAccess.Read, FileShare.None))
            (notes, repairs) = (Store.LoadNotes(), Store.LoadRepairs());
        notes.Add(new() { Kind = NoteEntry.Check, Subject = "Son", Outcome = NoteEntry.Bad });
        repairs["cpu"] = DateTime.Now;
        C("carnet et réparations momentanément inaccessibles, puis complétés : rien de perdu", Store.SaveNotes(notes) == null && Store.SaveRepairs(repairs) == null && Store.LoadNotes().Select(n => n.Subject).SequenceEqual(["Écran", "Son"]) && Store.LoadRepairs().Keys.Order().SequenceEqual(["cpu", "ram"]));

        // Un historique perdu ne vaut pas « aucun écart connu ».
        var now = DateTime.Now;
        static TestResult Whole(DateTime at, bool complete = true) => new() { Run = "bon", Id = "disk:SA", Key = "disk:SA", Status = TestStatus.Ok, Start = at, Credit = 60, Disk = new() { Mode = "full", Complete = complete } };
        string? Ask(DateTime? lost, DateTime? since, params TestResult[] r) => DiskSafety.BackupFirst(r, "disk:SA", since, lost);
        C("historique perdu : sauvegardes demandées, levées par une réparation ou un essai complet postérieurs, pas par un essai antérieur ou incomplet",
            Ask(null, null) == null && Ask(now, null)?.Contains("illisible") == true && Ask(now, now.AddMinutes(1)) == null && Ask(now, now.AddMinutes(-1)) != null
            && Ask(now, null, Whole(now.AddMinutes(1))) == null && Ask(now, null, Whole(now.AddMinutes(-1))) != null && Ask(now, null, Whole(now.AddMinutes(1), false)) != null);
        Fresh();
        File.WriteAllText(Results, "[{\"Id\":\"cpu\",");
        Store.LoadResults();
        var at = Store.HistoryLostAt;
        Store.SaveResults([Good()]);
        _ = Store.LoadResults();
        C("historique perdu : la date tient après l'enregistrement suivant et la réouverture", at != null && Store.HistoryLostAt is { } still && Math.Abs((still - at.Value).TotalSeconds) < 1);
        var page = SelfTest.Compose(new SystemInfo(), new(), [], [], Period.Empty, missing: "Une partie de l'historique manque.");
        C("rapport : l'historique manquant est écrit dans la page et dans le texte", page.Item2.Contains("Rapport incomplet") && page.Item3.Contains("Rapport incomplet"));
    }

    /// JSON valide, contenu inutilisable : aucun plantage, aucune réussite tirée d'une valeur par défaut.
    static void Odd(Action<string, bool> C)
    {
        const string start = "\"Start\":\"2026-12-20T10:00:00+01:00\"";
        string One(string rest) => $$"""{"Run":"x","Id":"cpu","Key":"cpu","Title":"Processeur",{{start}},"Seconds":600,"Credit":600{{rest}}}""";
        List<TestResult> Read(string json) { Fresh(); File.WriteAllText(Results, json); return Store.LoadResults(); }
        bool Safe(List<TestResult> r)
        {
            var sys = new SystemInfo();
            var d = Diagnosis.Build(sys, new(), r);
            _ = ReceptionSheet.Of(sys, d, r, []).Html();
            _ = SelfTest.Compose(sys, new(), r, [], Period.Empty);
            _ = Comparison.Campaigns(r);
            foreach (var s in Enum.GetValues<Symptom>()) _ = Isolation.For(s, d, r, sys);
            return d.Components.All(c => c.Verdict != Verdict.Clean);
        }

        var none = Read("[null]");
        C("[null] : aucun essai, aucun plantage, lecture partielle dite", none.Count == 0 && Safe(none) && Store.ResultsState == FileState.Partial && Store.ResultsWarning.Contains("en partie"));
        var mixed = Read($"[null,{One(",\"Status\":0")},7]");
        C("éléments inutilisables autour d'un bon essai : lui seul reste, et l'original est gardé avant remplacement", mixed is [{ Status: TestStatus.Ok, Credit: 600 }] && Store.SaveResults(mixed) == null && Directory.GetFiles(_dir, "resultats.illisible-*").Length == 1);
        var missing = Read($"[{One("")}]");
        C("état absent : non concluant, sans crédit, jamais une réussite", missing is [{ Status: TestStatus.Skipped, Credit: 0 }] && missing[0].Notes.Any(n => n.Contains("rien n'en est conclu")) && Safe(missing));
        var unknown = Read($"[{One(",\"Status\":42")}]");
        C("état inconnu : non concluant, sans crédit", unknown is [{ Status: TestStatus.Skipped, Credit: 0 }] && Safe(unknown));
        var hollow = Read($"[{One(",\"Status\":1,\"Errors\":null,\"Notes\":null,\"Windows\":[null],\"Gpus\":[null],\"Cpu\":{\"Families\":null},\"Ram\":{\"Memory\":null},\"Disk\":{\"Missing\":null},\"Load\":{\"Paths\":null,\"Expected\":null},\"Board\":{\"Paths\":null,\"Hypotheses\":null},\"Machine\":{\"Gpus\":null,\"Disks\":null}")}]");
        C("collections internes nulles : lues comme vides, écrans et exports sans plantage", hollow is [{ Errors.Count: 0, Notes.Count: 0, Windows.Count: 0 }] && Safe(hollow));
        var nulls = Read($"[{One(",\"Status\":1,\"Errors\":[null,{\"Key\":null,\"Text\":null},{\"Key\":\"cpu\",\"Text\":\"écart\"}]")}]");
        C("erreurs nulles au milieu d'erreurs réelles : les réelles restent", nulls is [{ Errors.Count: 2 }] && nulls[0].Errors[^1].Text == "écart" && Safe(nulls));
        var undated = Read("""[{"Id":"cpu","Key":"cpu","Status":0,"Seconds":600,"Credit":600},{"Id":"ram","Key":"ram","Status":1,"Errors":[{"Key":"ram","Text":"écart sans date"}]}]""");
        C("essais sans date : gardés avec leurs erreurs, mais aucune durée acquise", undated is [{ Credit: 0 }, { Errors.Count: 1 }] && Diagnosis.Earned(undated[0]) == 0 && undated[0].Notes.Any(n => n.Contains("date")) && Safe(undated) && Store.ResultsWarning == "");
        C("essais sans date : enregistrés puis relus à l'identique, la remarque n'est pas répétée", Store.SaveResults(undated) == null && Store.LoadResults() is [{ Notes.Count: 1 }, { Notes.Count: 1 }] && Store.ResultsState == FileState.Ok);
        C("anciens fichiers légitimes : lus sans avertissement", Read($"[{One(",\"Status\":0")}]") is [{ Status: TestStatus.Ok }] && Store.ResultsState == FileState.Ok && Store.ResultsWarning == "");
        _ = Read("[null,null]");
        C("nombre d'éléments pour la mise à jour : tout est compté, même l'inutilisable ; illisible : -1", Store.CountResults() == 2 && Read("[{").Count == 0 && Store.CountResults() == -1);

        Fresh();
        File.WriteAllText(Path.Combine(_dir, "carnet.json"), """[null,{"Subject":"Écran","Kind":"controle","At":"2026-12-20T10:00:00","Outcome":"peut-être"},{"Subject":"Son","Kind":"controle","Outcome":"aucun problème"},{"Subject":"USB","Kind":"controle","At":"2026-12-20T10:00:00","Outcome":"problème"}]""");
        C("carnet : réponse inconnue ou note sans date jamais prises pour une vérification faite", Store.LoadNotes() is [{ Subject: "USB" }] && Store.NotesState == FileState.Partial);
        File.WriteAllText(Path.Combine(_dir, "reparations.json"), """{"ram":null,"cpu":"bientôt","gpu":"2026-12-20T10:00:00"}""");
        C("réparations : date absente ou illisible, aucune réparation supposée", Store.LoadRepairs().Keys.SequenceEqual(["gpu"]) && Store.RepairsState == FileState.Partial);

        // Trace d'un essai fini dont le résultat est abîmé : ni panne du PC, ni double, et rien ne repart.
        foreach (var (name, bad) in new[] { ("vide", "{}"), ("d'un type inattendu", "\"fini\""), ("au contenu faux", "{\"Id\":\"ram\",\"Start\":12}") })
        {
            Fresh();
            File.WriteAllText(Running, $$"""{"Run":"fini","Id":"ram","Key":"ram","Title":"Mémoire vive",{{start}},"Updated":"2026-12-20T10:10:00+01:00","Done":null,"Result":{{bad}}}""");
            var got = Open(DateTime.Now); // Windows a redémarré depuis : ce n'est pas une raison d'accuser le PC
            C($"trace d'un essai fini, résultat {name} : essai terminé non concluant, pas un arrêt du PC", got.Rec is { Added: { Run: "fini", Status: TestStatus.Skipped, Credit: 0 }, Problem: null } && got.Rec.Added!.Notes[0].Contains("était terminé"));
            C($"trace d'un essai fini, résultat {name} : réouverture, toujours un seul", Open(DateTime.Now) is { Rec.Added: null, Results.Count: 1 });
        }
        Fresh();
        var ended = Good("un");
        ended.Run = null;
        Store.SaveRunning(new RunningTest { Run = "un", Id = "ram", Key = "ram", Start = ended.Start, Result = ended });
        C("résultat posé sans son repère : il reprend celui de la trace, un seul résultat après trois ouvertures", Open() is { Rec.Added: { Run: "un", Status: TestStatus.Ok } } && Open().Results.Count == 1 && Open().Results.Count == 1);
    }

    /// Limite de 200 essais : le plus ancien écart de données d'un disque ne disparaît pas tant que rien ne l'a levé.
    static void Rotation(Action<string, bool> C)
    {
        var from = DateTime.Now.AddDays(-30);
        TestResult Wrong(string key, int n) => new() { Run = $"ecart{key}{n}", Id = key, Key = key, Status = TestStatus.Errors, Start = from.AddMinutes(n), Errors = [new(key, "donnée fausse") { Kind = DiskFault.Data, Disk = new() { Kind = DiskFault.Data } }] };
        TestResult Disk(string key, int n, bool whole = true) => new() { Run = $"bon{key}{n}", Id = key, Key = key, Status = TestStatus.Ok, Credit = 60, Start = from.AddMinutes(n), Disk = new() { Mode = "full", Complete = whole } };
        TestResult Cpu(int n) => new() { Run = $"cpu{n}", Id = "cpu", Key = "cpu", Status = TestStatus.Ok, Credit = 60, Start = from.AddMinutes(n) };
        TestResult Mixed(int n) => n % 2 == 0 ? Disk("disk:B", n) : Cpu(n);
        const string A = "disk:A", B = "disk:B";
        string? Ask(IEnumerable<TestResult> r, string key) => DiskSafety.HistoryBlock(r, key, null);
        (List<TestResult> Before, List<TestResult> After) Save(List<TestResult> r) { Fresh(); C($"{r.Count} essais enregistrés", Store.SaveResults(r) == null); return (r, Store.LoadResults()); }

        foreach (int n in new[] { 199, 200, 201, 260 })
        {
            var (before, after) = Save([Wrong(A, 0), .. Enumerable.Range(1, n - 1).Select(Mixed)]);
            C($"écart de A puis {n - 1} essais sur B et le processeur : sauvegardes demandées pour A avant fermeture et après relecture, jamais pour B",
                Ask(before, A) != null && Ask(after, A) != null && Ask(before, B) == null && Ask(after, B) == null && after.Count == Math.Min(n, Store.Kept + 1) && after.Count(r => r.Key == A) == 1);
        }
        // Essai après essai, comme dans une vraie campagne.
        Fresh();
        var live = new List<TestResult> { Wrong(A, 0) };
        for (int n = 1; n <= 205; n++) { live.Add(Mixed(n)); if (n > 195) { Store.SaveResults(live); live = Store.LoadResults(); } }
        C("rotations successives : un seul essai gardé en plus, toujours le même écart", live.Count == Store.Kept + 1 && live[0].Run == "ecartdisk:A0" && Ask(live, A) != null);
        live.Add(Disk(A, 206, false));
        Store.SaveResults(live); live = Store.LoadResults();
        C("essai incomplet de A : il ne lève rien, l'écart reste", Ask(live, A) != null && live.Count(r => r.Run == "ecartdisk:A0") == 1);
        live.Add(Disk(A, 207));
        Store.SaveResults(live); live = Store.LoadResults();
        C("essai complet réussi de A : question levée, l'ancien écart part avec les autres", Ask(live, A) == null && live.Count == Store.Kept && live.All(r => r.Run != "ecartdisk:A0"));

        var solved = Save([Wrong(A, 0), Disk(A, 1), .. Enumerable.Range(2, 210).Select(Cpu)]);
        C("vraie résolution sur A, puis plus de 200 essais : rien n'est gardé en plus", solved.After.Count == Store.Kept && Ask(solved.After, A) == null);
        var twice = Save([Wrong(A, 0), Disk(A, 1), Wrong(A, 2), Wrong(B, 3), .. Enumerable.Range(4, 210).Select(Cpu)]);
        C("écarts de A et de B : chacun garde le sien, et le dernier seulement", twice.After.Count == Store.Kept + 2 && twice.After.Take(2).Select(r => r.Run).SequenceEqual(["ecartdisk:A2", "ecartdisk:B3"]));
        var simulated = Wrong(A, 0);
        simulated.Disk = new() { Simulated = true };
        C("écart simulé : jamais gardé en plus", Save([simulated, .. Enumerable.Range(1, 210).Select(Cpu)]).After.Count == Store.Kept);

        // Suppression confirmée : l'écart part vraiment ; la rotation ne le ramène pas.
        var kept = Save([Wrong(A, 0), .. Enumerable.Range(1, 210).Select(Cpu)]).After;
        kept.RemoveAt(0);
        Store.SaveResults(kept);
        C("suppression demandée de cet écart : il ne revient pas", Store.LoadResults() is { Count: Store.Kept } gone && Ask(gone, A) == null);
        // Réparation : elle date la question, elle n'efface pas l'écart.
        var fixedA = Save([Wrong(A, 0), .. Enumerable.Range(1, 210).Select(Cpu)]).After;
        C("réparation déclarée après l'écart : question levée, écart toujours visible ; réparation antérieure : question posée", DiskSafety.HistoryBlock(fixedA, A, from.AddMinutes(5)) == null && fixedA[0].Key == A && DiskSafety.HistoryBlock(fixedA, A, from.AddMinutes(-5)) != null);
        C("version précédente : le fichier reste une simple liste d'essais, lisible par elle", Store.Decode(File.ReadAllText(Results)).Count == Store.Kept + 1 && Store.CountResults() == Store.Kept + 1);
    }

    static void Doubles(Action<string, bool> C)
    {
        Fresh();
        Store.SaveRunning(Cut());
        Store.SaveResults([Good()]); // arrêt entre l'enregistrement du résultat et le retrait de la trace
        var again = Open();
        C("régression : arrêt entre le résultat et le retrait de la trace, un seul résultat, pas de faux plantage", again is { Rec: { Added: null, Problem: null }, Results: [{ Status: TestStatus.Ok, Credit: 60 }] } && !File.Exists(Running));
        C("troisième ouverture : identique", Open() is { Rec.Added: null, Results.Count: 1 });

        Fresh();
        Store.SaveEnded(Good()); // arrêt entre la fin de l'essai et l'enregistrement de l'historique
        var ended = Open();
        C("arrêt juste après la fin d'un essai : son vrai résultat est repris, pas un plantage", ended is { Rec: { Added: { Status: TestStatus.Ok, Credit: 60 }, Problem: null }, Results.Count: 1 });
        C("puis rouvert : toujours un seul", Open() is { Rec.Added: null, Results.Count: 1 });

        Fresh();
        Store.SaveRunning(Cut());
        Store.Fault = On("en-cours.json", (op, _) => { if (op == "supprimer") throw new IOException("Fichier utilisé par un autre processus."); });
        var stuck = Open();
        C("suppression de la trace refusée : résultat rangé, sans fausse alerte", stuck.Rec is { Added: not null, Problem: null } && File.Exists(Running));
        C("suppression toujours refusée, double réouverture : aucun double", Open() is { Rec.Added: null, Results.Count: 1 } && Open() is { Rec.Added: null, Results.Count: 1 });
        Store.Fault = null;

        Fresh();
        Store.SaveResults([Good("essai0", 0)]);
        Store.SaveRunning(Cut("essai1", 0));
        C("deux essais du même composant, même à la même heure : gardés tous les deux", Open() is { Rec.Added: not null, Results.Count: 2 });

        Fresh();
        Store.SaveRunning(Cut());
        C("PC redémarré depuis : arrêt du PC, avec l'heure du démarrage", Open(DateTime.Now.AddMinutes(1)).Rec.Added is { Status: TestStatus.PcCrash, Boot: not null, Credit: 0 });
    }

    static void Campaigns(Action<string, bool> C)
    {
        // Trace en attente au moment de lancer une campagne : jamais écrasée.
        Fresh();
        Store.SaveRunning(Cut());
        Store.Fault = On("resultats.json", Full);
        string before = File.ReadAllText(Running);
        var refused = Campaign([], Test());
        C("régression : trace non rangée, la campagne suivante est refusée et la trace reste intacte", refused.Halt.Contains("Campagne non lancée") && refused.Results.Count == 1 && File.ReadAllText(Running) == before);
        Store.Fault = null;
        var resumed = Campaign(refused.Results, Test());
        C("accès rendu : la trace est rangée, puis la campagne se lance", resumed.Halt == "" && resumed.Results.Count == 2 && Store.LoadResults() is { Count: 2 } two && two[0].Status == TestStatus.AppCrash && two[1].Run != two[0].Run && !File.Exists(Running));

        // Le résultat d'un essai ne peut pas être enregistré.
        Fresh();
        Store.Fault = On("resultats.json", Full);
        var full = Campaign([], Test(), Test("cpu"));
        C("régression : résultat non enregistrable, dit, suite non lancée, résultat gardé à part", full.Results.Count == 1 && full.Halt.Contains("n'a pas pu être enregistré") && full.Halt.Contains("conservé à part") && File.Exists(Running));
        Store.Fault = null;
        C("à la réouverture : le vrai résultat est repris une seule fois", Open() is { Rec: { Added.Status: TestStatus.Skipped, Problem: null }, Results.Count: 1 } && Open().Results.Count == 1);

        // Aucune trace possible : rien n'est lancé à l'aveugle.
        Fresh();
        Store.Fault = On("en-cours.json", Full);
        var blind = Campaign([], Test(), Test("cpu"));
        C("trace impossible à écrire : essai non lancé, dit, composant non accusé", blind is { Results: [{ Status: TestStatus.Skipped, Errors.Count: 0 }] } && blind.Halt.Contains("trace") && blind.Results[0].Notes.Any(n => n.Contains("Non lancé")));
        Fresh();
        Store.Fault = Full;
        var both = Campaign([], Test());
        C("rien ne peut être écrit : aucun message de succès, perte annoncée", both.Halt.Contains("sera perdu à la fermeture") && !both.Halt.Contains("conservé"));

        Fresh();
        var log = new Chronicle("essai1");
        log.Add("essai commencé"); log.Add("essai fini", why: "Ok");
        Store.SaveRunning(Cut());
        C("essai fini, mais trace jamais mise à jour : non concluant, ni plantage ni réussite", Open().Rec.Added is { Status: TestStatus.Skipped, Credit: 0 } half && half.Notes[0].Contains("était terminé"));

        // Une étape déjà faite n'est jamais recréditée ni relancée ; les preuves indépendantes restent.
        Fresh();
        var disk = new TestResult { Run = "ssd", Id = "disk:SA", Key = "disk:SA", Title = "Disque", Status = TestStatus.Errors, Start = DateTime.Now.AddHours(-2), Errors = [new("disk:SA", "donnée fausse") { Kind = DiskFault.Data }] };
        Store.SaveResults([disk]);
        Store.SaveRunning(new RunningTest { Run = "carte", Id = "board", Key = "platform", Title = "Carte mère", Step = "Carte graphique", Start = DateTime.Now.AddHours(-1), Done = ["Repos initial (terminée)", "Processeur et mémoire (terminée)"] });
        var board = Open();
        C("parcours carte mère coupé : phases finies et dernière phase gardées, preuve du SSD conservée, rien de relancé", board.Results is [{ Errors.Count: 1 }, { Status: TestStatus.AppCrash, LastStep: "Carte graphique", Credit: 0, Board: null }] && board.Results[1].Notes[0].Contains("Processeur et mémoire (terminée)") && board.Results[1].Notes[0].Contains("aucune écriture"));
        C("un arrêt de l'application n'accuse aucun composant", Diagnosis.Build(new SystemInfo(), new(), [board.Results[1]], null, DateTime.Now).Components.All(c => c.Verdict is Verdict.Untested or Verdict.Watch));
        _ = Store.ClearRunning() ?? Store.ClearChronicle();
        C("« Tout effacer » retire aussi la trace et la chronologie", !File.Exists(Running) && !File.Exists(Path.Combine(_dir, "chronologie.jsonl")));
    }

    /// Fichiers d'une version précédente : sans repère d'essai.
    static void Old(Action<string, bool> C)
    {
        const string marker = """{"Id":"ram","Title":"Mémoire vive","Key":"ram","Step":"Lectures","Start":"2026-12-20T10:00:00.1234567+01:00","Updated":"2026-12-20T10:01:00+01:00"}""";
        string Result(string start) => $$"""[{"Id":"ram","Title":"Mémoire vive","Key":"ram","Status":0,"Start":"{{start}}","Seconds":60}]""";
        Fresh();
        File.WriteAllText(Running, marker);
        var before = new DateTime(2026, 12, 19); // dernier démarrage de Windows, avant l'essai
        C("ancienne trace sans repère : reprise", Open(before) is { Rec.Added: { Status: TestStatus.AppCrash, Run: null }, Results.Count: 1 } && Open(before).Results.Count == 1);
        Fresh();
        File.WriteAllText(Running, marker);
        File.WriteAllText(Results, Result("2026-12-20T10:00:00.1234567+01:00"));
        C("ancienne trace dont le résultat est déjà là : reconnue, pas de double", Open() is { Rec.Added: null, Results: [{ Status: TestStatus.Ok }] });
        Fresh();
        File.WriteAllText(Running, marker);
        File.WriteAllText(Results, Result("2026-12-20T09:00:00+01:00"));
        C("ancien essai du même composant, à une autre heure : distinct", Open() is { Rec.Added: not null, Results.Count: 2 });
    }

    static void Masks(Action<string, bool> C)
    {
        C("chemins : nom du compte masqué, le reste lisible", Mask.Paths(@"dans C:\Users\Jean Dupont\AppData\x, D:\Essais\y") == @"dans C:\Users\…\AppData\x, D:\Essais\y" && Mask.Paths(@"C:\\Users\\jean\\a") == @"C:\\Users\\…\\a" && Mask.Paths(@"C:\Users\Public\z") == @"C:\Users\Public\z"
            && Mask.Paths(@"dans C:\Users\jean, faute de place. Suite") == @"dans C:\Users\…, faute de place. Suite");
        // Texte d'un essai refusé, qui cite le dossier choisi : visible dans l'application, masqué dans ce qui se partage.
        var refused = new TestResult { Id = "disk:SA", Key = "disk:SA", Title = "Disque", Status = TestStatus.Skipped, Start = DateTime.Now, Notes = [@"Windows refuse la création du fichier dans C:\Users\prenom.nom\Essais"] };
        var (_, html, text) = SelfTest.Compose(new SystemInfo(), new EventHistory(), [refused], [], Period.Empty);
        C("rapport : nom du compte masqué dans la page et dans le texte", html.Contains("Windows refuse") && !html.Contains("prenom.nom") && !text.Contains("prenom.nom"));
    }
}
