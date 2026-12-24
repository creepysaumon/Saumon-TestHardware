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
        try { Losses(C); Doubles(C); Campaigns(C); Old(C); Masks(C); }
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
        using (new FileStream(Results, FileMode.Open, FileAccess.Read, FileShare.None)) _ = Store.LoadResults();
        Store.SaveResults([Good("nouveau", 9)]);
        C("historique momentanément inaccessible à l'ouverture : gardé en copie, pas écrasé par une liste vide", Directory.GetFiles(_dir, "resultats.illisible-*") is [var kept] && Store.Decode(File.ReadAllText(kept)).Single().Run == "ancien");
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
