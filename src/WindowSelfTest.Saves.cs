// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Windows;
using System.Windows.Controls;
using Saumon.Core;

namespace Saumon;

/// Sauvegarde refusée : ce qui n'est pas sur le disque n'existe pas. L'écran, les exports et les protections gardent le dernier état confirmé.
public static partial class WindowSelfTest
{
    /// Donnée fausse relue sur un disque simulé : aucun support réel n'a été touché.
    static TestResult WrongData(string disk, double hours, string run = "ecart") => new()
    {
        Run = run + disk, Id = disk, Key = disk, Title = "Disque " + disk, Status = TestStatus.Errors, Credit = 0, Start = DateTime.Now.AddHours(-hours), Seconds = 60,
        Errors = [new(disk, "donnée fausse relue") { Kind = DiskFault.Data, Disk = new() { Kind = DiskFault.Data, Target = @"T:\" } }], Disk = new() { Target = @"T:\", Mode = "full", DataFaults = 1, End = DiskSummary.Integrity },
    };
    static TestResult Plain(string run, double hours) => new() { Run = run, Id = "ram", Key = "ram", Title = "Mémoire vive", Status = TestStatus.Ok, Credit = 0, Start = DateTime.Now.AddHours(-hours), Seconds = 60 };

    static void Refuse(string name, string op = "remplacer") => Store.Fault = (o, f) => { if (o == op && Path.GetFileName(f) == name) throw new UnauthorizedAccessException("Accès refusé."); };
    static List<Button> Buttons(DependencyObject root, string label) => Ui.Find<Button>(root).Where(b => Label(b) == label).ToList();
    static bool Press(DependencyObject root, string label) { if (Buttons(root, label).FirstOrDefault() is not { } b) return false; Click(b); return true; }
    /// Attend la fin de l'analyse qui suit une modification.
    static void Settle(MainWindow w, Func<bool>? done = null) { Until(done ?? (() => true), 5); for (int i = 0; i < 12; i++) { Pump(); Thread.Sleep(10); } Until(() => Idle(w), 10); }

    /// Une fenêtre avec deux disques simulés, et ce que l'application demande avant d'écrire.
    sealed class Desk
    {
        public readonly List<AskKind> Asked = [];
        public required Host Host { get; init; }
        public required DiskInfo A { get; init; }
        public required DiskInfo B { get; init; }
        public MainWindow W = null!;
        public void Open() => W = WindowSelfTest.Open(Host, a => { Asked.Add(a.Kind); return a.Kind == AskKind.Backup ? Answer.No : Answer.Yes; }, _ => true);

        /// Questions posées pour un test SSD, ou pour un parcours carte mère qui utilise ce disque. Les sauvegardes ne sont pas confirmées : rien ne doit être écrit.
        public string Questions(DiskInfo d, bool board)
        {
            Asked.Clear();
            foreach (var x in new[] { A, B })
            {
                Combo(W, $"Que faire avec le disque {x.Model}").SelectedIndex = x == d ? 1 : 0;
                Pump();
            }
            Combo(W, "Durée du parcours carte mère").SelectedIndex = board ? 1 : 0;
            Pump();
            Pick(W, "SSD-carte-mere").SelectedIndex = !board ? 0 : d == A ? 2 : 3;
            Pump();
            Choose(W, board ? "Carte mère" : "Disque " + d.Model);
            Click(W.StartButton);
            Settle(W, () => Idle(W));
            Until(() => Idle(W), 60);
            return string.Join(" ", Asked);
        }

        public string Replay()
        {
            Asked.Clear();
            Press(W.PastCards, "Refaire ce motif (fichier neuf, 30 s)");
            Until(() => Asked.Count > 0 && Idle(W), 20);
            Settle(W);
            return string.Join(" ", Asked);
        }
        public bool Repaired(DiskInfo d) => ((Dictionary<string, DateTime>)Field("_repairs").GetValue(W)!).ContainsKey(d.Key);
        public List<TestResult> Results => (List<TestResult>)Field("_results").GetValue(W)!;
        static System.Reflection.FieldInfo Field(string name) => typeof(MainWindow).GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        /// Diagnostic, rapport et fiche disent tous que l'écart de ce disque est toujours là.
        public bool Known(DiskInfo d) => Texts(W.PastCards).Contains("Erreurs constatées") && System.Net.WebUtility.HtmlDecode(W.Compose(true)).Contains("Erreurs constatées")
            && W.Sheet().Rows.First(r => r.Element.Contains(d.Model)).Mark == "bad" && W.Sheet().Alerts.Count > 0;
        public bool Declare(DiskInfo d) { var b = Ui.Find<Button>(W.PastCards).FirstOrDefault(b => Name(b).StartsWith("Déclarer une réparation : ", StringComparison.Ordinal) && Name(b).Contains(d.Model)); if (b == null) return false; Click(b); Settle(W); return true; }
    }

    static Desk Two(string dir)
    {
        string run = Guid.NewGuid().ToString("N")[..6];
        DiskSelfTest.SimDisk a = new(1, "A" + run, 'T'), b = new(2, "B" + run, 'U');
        return new Desk { Host = new Host(dir, _ => Short(), a, b), A = a.Info, B = b.Info };
    }

    const string Needed = "Start Write Backup", Free = "Start Write";

    static void RefusedRepair(Action<string, bool> C, Func<string> data)
    {
        var d = Two(data());
        Store.SaveResults([WrongData(d.A.Key, 5), Plain("autre", 4)]);
        d.Open();
        string first = d.Questions(d.A, false);
        C($"écart relevé sur le disque A : autoriser l'écriture ne suffit pas, les sauvegardes sont demandées, et « Non » n'écrit rien ({first})", first == Needed && d.Host.Sent == 0 && d.Host.Launched.Count == 0);

        Refuse("reparations.json");
        bool shown = d.Declare(d.A);
        C("réparation refusée par le disque : dite, sans prétendre qu'elle durera jusqu'à la fermeture", shown && Banner(d.W).Contains("n'a pas pu être enregistrée") && Banner(d.W).Contains("Rien n'a changé") && !Banner(d.W).Contains("sera perdue à la fermeture"));
        C("réparation refusée : l'écart reste dans le diagnostic, la fiche et le rapport", !d.Repaired(d.A) && d.Known(d.A) && Buttons(d.W.PastCards, "Annuler cette réparation").Count == 0);
        string ssd = d.Questions(d.A, false), board = d.Questions(d.A, true), replay = d.Replay();
        C($"réparation refusée : sauvegardes toujours demandées pour le test SSD ({ssd}), le parcours carte mère ({board}) et le rejeu ({replay}), aucun octet écrit", ssd == Needed && board == Needed && replay == "Replay Backup" && d.Host.Sent == 0);

        // Une sauvegarde sans rapport réussit ensuite : elle ne valide pas la réparation refusée.
        Store.Fault = null;
        d.Declare(d.B);
        Press(d.W.PastCards, "Supprimer…");
        Settle(d.W, () => Store.LoadResults().All(r => r.Run != "autre"));
        C("sauvegarde ultérieure sans rapport : la réparation refusée n'est pas enregistrée après coup, et elle reste signalée", !Store.LoadRepairs().ContainsKey(d.A.Key) && !d.Repaired(d.A) && Banner(d.W).Contains("n'a pas pu être enregistrée"));
        Close(d.W);

        d.Asked.Clear();
        d.Open();
        ssd = d.Questions(d.A, false);
        C($"après réouverture : écart visible, sauvegardes demandées ({ssd})", d.Known(d.A) && ssd == Needed && d.Host.Sent == 0);

        Refuse("reparations.json");
        d.Declare(d.A);
        Store.Fault = null;
        bool again = Press(d.W.Notices, "Réessayer");
        Settle(d.W, () => Store.LoadRepairs().ContainsKey(d.A.Key));
        C("« Réessayer », une fois l'accès rendu : la réparation est enregistrée et le message disparaît", again && Store.LoadRepairs().ContainsKey(d.A.Key) && d.Repaired(d.A) && !Banner(d.W).Contains("n'a pas pu être enregistrée"));

        // Annulation refusée, puis réussie.
        Refuse("reparations.json");
        Press(d.W.PastCards, "Annuler cette réparation");
        Settle(d.W);
        C("annulation refusée : la réparation reste en place partout", d.Repaired(d.A) && Store.LoadRepairs().ContainsKey(d.A.Key) && Buttons(d.W.PastCards, "Annuler cette réparation").Count == 1 && Banner(d.W).Contains("Rien n'a changé"));
        Store.Fault = null;
        Press(d.W.PastCards, "Annuler cette réparation");
        Settle(d.W, () => Store.LoadRepairs().Count == 0);
        ssd = d.Questions(d.A, false);
        C($"annulation réussie : l'écart compte de nouveau, sauvegardes demandées ({ssd})", !d.Repaired(d.A) && d.Known(d.A) && ssd == Needed && d.Host.Sent == 0);

        // Réparation vraiment enregistrée : plus de question sur les sauvegardes. Le disque B garde sa propre histoire.
        d.Declare(d.A);
        Settle(d.W, () => Store.LoadRepairs().ContainsKey(d.A.Key));
        ssd = d.Questions(d.A, false);
        C($"réparation enregistrée : plus de question sur les sauvegardes ({ssd}), et l'essai se fait", ssd == Free && d.Host.Sent > 0);
        Close(d.W);

        var two = Two(data());
        Store.SaveResults([WrongData(two.A.Key, 5), WrongData(two.B.Key, 4)]);
        two.Open();
        two.Declare(two.A);
        Settle(two.W, () => Store.LoadRepairs().Count == 1);
        string other = two.Questions(two.B, false);
        C($"réparer A ne lève rien pour B ({other})", Store.LoadRepairs().Keys.SequenceEqual([two.A.Key]) && other == Needed && two.Host.Sent == 0);
        Close(two.W);
    }

    static void RefusedRemoval(Action<string, bool> C, Func<string> data)
    {
        var d = Two(data());
        Store.SaveResults([WrongData(d.A.Key, 5)]);
        d.Open();
        Refuse("resultats.json");
        Press(d.W.PastCards, "Supprimer…");
        Settle(d.W);
        string ssd = d.Questions(d.A, false);
        C($"suppression d'un test refusée : il reste affiché, dans le rapport et dans les protections ({ssd})", d.Results.Count == 1 && d.Known(d.A) && ssd == Needed && Banner(d.W).Contains("Rien n'a changé") && Store.LoadResults().Count == 1);
        Store.Fault = null;
        d.Declare(d.B);
        C("sauvegarde sans rapport ensuite : le test non supprimé est toujours là", Store.LoadResults().Count == 1 && d.Results.Count == 1);
        Press(d.W.Notices, "Réessayer");
        Settle(d.W, () => Store.LoadResults().Count == 0);
        C("« Réessayer » : supprimé pour de bon", Store.LoadResults().Count == 0 && d.Results.Count == 0 && !Banner(d.W).Contains("n'a pas pu être enregistrée"));
        Close(d.W);

        // Trace restée à sa place : le test supprimé ne revient pas à la réouverture.
        d = Two(data());
        Store.SaveEnded(Plain("coince", 1));
        Refuse("en-cours.json", "supprimer");
        d.Open();
        Store.Fault = null;
        C("trace qui n'a pas pu être retirée : son résultat est rangé une fois", Store.LoadResults().Count == 1 && Store.TracePending);
        Press(d.W.PastCards, "Supprimer…");
        Settle(d.W, () => Store.LoadResults().Count == 0);
        Close(d.W);
        d.Open();
        C("test supprimé alors que sa trace restait en attente : il ne réapparaît pas à la réouverture", Store.LoadResults().Count == 0 && d.Results.Count == 0 && !Store.TracePending);
        Close(d.W);

        // Résultat tout juste mesuré, non enregistrable : gardé à part et repris, même si l'on supprime un autre test entre-temps.
        d = Two(data());
        Store.SaveResults([Plain("ancien", 9)]);
        d.Open();
        Refuse("resultats.json");
        Choose(d.W, "Mémoire");
        Click(d.W.StartButton);
        Until(() => d.Results.Count == 2 && Idle(d.W), 30);
        string? run = d.Results[^1].Run;
        C("résultat tout juste mesuré et non enregistrable : gardé à part, dit", Store.TracePending && Store.LoadResults().Count == 1 && Banner(d.W).Contains("conservé à part"));
        Store.Fault = null;
        Close(d.W);
        d.Open();
        C("à la réouverture : le vrai résultat est repris une seule fois, sous le même repère", d.Results.Count(r => r.Run == run) == 1 && Store.LoadResults().Count == 2 && !Store.TracePending);
        Close(d.W);
    }

    static void RefusedNotes(Action<string, bool> C, Func<string> data)
    {
        var d = Two(data());
        d.Open();
        d.W.GuidesTab.IsSelected = true;
        Pump();
        ComboBox Check() => Ui.Find<ComboBox>(d.W.GuidesPanel).First(c => Id(c) == "Controle-1");
        ReceptionRow Screen() => d.W.Sheet().Humans.First(r => r.Element == "Écran");
        void Set(int i) { Check().SelectedIndex = i; Pump(); }
        Refuse("carnet.json");
        Set(1);
        C("vérification non enregistrée : la fiche garde « à vérifier » et la liste revient en arrière", Screen().Mark == "" && Check().SelectedIndex == 0 && Banner(d.W).Contains("Rien n'a changé"));
        Store.Fault = null;
        Set(2);
        Refuse("carnet.json");
        Set(0);
        C("retrait refusé : le problème noté reste dans la fiche, sur le disque et à l'écran", Screen().Mark == "bad" && Check().SelectedIndex == 2 && Store.LoadNotes() is [{ Outcome: NoteEntry.Bad }]);

        var fold = Ui.Find<Expander>(d.W.GuidesPanel).First(e => Id(e) == "Guide-barrettes");
        fold.IsExpanded = true;
        Pump();
        int Modules() => Buttons(d.W.GuidesPanel, "Retirer cette note").Count;
        Press(d.W.GuidesPanel, "Noter : erreurs");
        Pump();
        C("note de barrette refusée : absente de l'écran et des conclusions", Modules() == 0 && Store.LoadNotes().Count == 1);
        Store.Fault = null;
        Press(d.W.GuidesPanel, "Noter : aucune erreur");
        Pump();
        C("note suivante enregistrée : seule, sans la note refusée", Modules() == 1 && Store.LoadNotes().Where(n => n.Kind == NoteEntry.Module).ToList() is [{ Outcome: NoteEntry.Good }]);
        Refuse("carnet.json");
        Press(d.W.GuidesPanel, "Retirer cette note");
        Pump();
        C("retrait d'une note refusé : elle reste", Modules() == 1 && Store.LoadNotes().Count == 2);
        Store.Fault = null;
        // Deux actions refusées attendent : le retrait du contrôle « Écran » et celui de la note. Chacune a son bouton.
        var retry = Ui.Find<Button>(d.W.Notices).FirstOrDefault(b => Id(b).StartsWith("NoticeRetry-", StringComparison.Ordinal) && Id(b).EndsWith("Barrettes", StringComparison.Ordinal));
        if (retry != null) Click(retry);
        Pump();
        C("« Réessayer » termine l'action demandée, et elle seule", retry != null && Modules() == 0 && Store.LoadNotes() is [{ Kind: NoteEntry.Check }] && Screen().Mark == "bad" && Banner(d.W).Contains("Écran"));
        Close(d.W);
    }

    static string Put(string name, string text) { Directory.CreateDirectory(Store.Dir); string f = Path.Combine(Store.Dir, name); File.WriteAllText(f, text); return f; }
    static string[] Aside(string name) => Directory.GetFiles(Store.Dir, name + ".illisible-*.json");

    /// Fichiers coupés par un arrêt du PC : la fenêtre s'ouvre, dit lequel, garde l'original, et demande les sauvegardes avant d'écrire.
    static void TornFiles(Action<string, bool> C, Func<string> data)
    {
        var d = Two(data());
        const string torn = "[{\"Kind\":\"contr", repairs = "{\"disk:SA\":\"2026-";
        Put("carnet.json", torn);
        Put("reparations.json", repairs);
        Store.SaveResults([WrongData(d.A.Key, 5)]);
        d.Open();
        C("carnet et réparations coupés : dits dès l'ouverture, chacun par son nom", Banner(d.W).Contains("Le carnet de vos notes est illisible") && Banner(d.W).Contains("Le fichier des réparations déclarées est illisible") && !Banner(d.W).Contains("L'historique des tests"));
        d.W.GuidesTab.IsSelected = true;
        Pump();
        Ui.Find<ComboBox>(d.W.GuidesPanel).First(c => Id(c) == "Controle-1").SelectedIndex = 1;
        Pump();
        C("carnet coupé puis note ajoutée : la note est enregistrée et l'original gardé en copie", Store.LoadNotes().Count == 1 && Aside("carnet") is [var a] && File.ReadAllText(a) == torn);
        d.Declare(d.A);
        Settle(d.W, () => Store.LoadRepairs().Count == 1);
        C("réparations coupées puis réparation déclarée : enregistrée et original gardé en copie", Store.LoadRepairs().ContainsKey(d.A.Key) && Aside("reparations") is [var b] && File.ReadAllText(b) == repairs);
        Close(d.W);

        d = Two(data());
        string history = Put("resultats.json", "[{\"Id\":\"disk");
        d.Open();
        string ssd = d.Questions(d.A, false), board = d.Questions(d.B, true);
        C($"historique coupé : un ancien écart peut manquer, sauvegardes demandées pour le test SSD ({ssd}) et le parcours carte mère ({board}), rien n'est écrit sans elles", ssd == Needed && board == Needed && d.Host.Sent == 0);
        C("historique coupé : le rapport dit qu'il est incomplet, la fiche aussi", System.Net.WebUtility.HtmlDecode(d.W.Compose(true)).Contains("Rapport incomplet") && d.W.Sheet().Limits.Any(l => l.Contains("n'a pas pu être lue")));
        Choose(d.W, "Mémoire");
        Click(d.W.StartButton);
        Until(() => d.Results.Count > 0 && Idle(d.W), 30);
        Close(d.W);
        d.Open();
        ssd = d.Questions(d.A, false);
        C($"historique coupé, un essai enregistré, puis réouverture : original gardé et question toujours posée ({ssd})", Aside("resultats").Length == 1 && Store.LoadResults().Count > 0 && ssd == Needed && d.Host.Sent == 0);
        Close(d.W);
        // Nouvel écart sur A : le problème est affiché, une réparation peut être déclarée.
        Store.SaveResults([.. Store.LoadResults(), WrongData(d.A.Key, 0)]);
        d.Open();
        d.Declare(d.A);
        Settle(d.W, () => Store.LoadRepairs().Count == 1);
        ssd = d.Questions(d.A, false);
        string other = d.Questions(d.B, false);
        C($"réparation déclarée ensuite pour A : question levée pour A ({ssd}), pas pour B ({other})", ssd == Free && other == Needed);
        Close(d.W);

        d = Two(data());
        Put("resultats.json", "[null]");
        Put("carnet.json", "[null]");
        Put("reparations.json", "{\"ram\":null}");
        d.Open();
        d.W.GuidesTab.IsSelected = true;
        Pump();
        C("[null] partout : la fenêtre s'ouvre, l'historique, les guides et le rapport s'affichent", d.Results.Count == 0 && d.W.Compose(true).Contains("</html>") && d.W.Sheet().Rows.All(r => r.Mark != "ok") && Banner(d.W).Contains("en partie"));
        Close(d.W);
    }

    /// Historique tenu par un autre programme à l'ouverture : son contenu est bon, il faut le retrouver, pas le remplacer.
    static void LockedHistory(Action<string, bool> C, Func<string> data)
    {
        var d = Two(data());
        Store.SaveResults([WrongData(d.A.Key, 5), Plain("autre", 4)]);
        using (new FileStream(Path.Combine(Store.Dir, "resultats.json"), FileMode.Open, FileAccess.Read, FileShare.Delete))
        {
            d.Open();
            C("historique tenu par un autre programme : dit comme passager, avec « Réessayer »", d.Results.Count == 0 && Banner(d.W).Contains("pour l'instant") && Buttons(d.W.Notices, "Réessayer").Count == 1);
            Choose(d.W, "Mémoire");
            Click(d.W.StartButton);
            Settle(d.W);
            C("historique toujours refusé : aucun test lancé, la raison est dite", d.Host.Launched.Count == 0 && d.Results.Count == 0 && Banner(d.W).Contains("Aucun test lancé"));
        }
        Press(d.W.Notices, "Réessayer");
        Settle(d.W, () => d.Results.Count == 2);
        C("« Réessayer », accès rendu : les anciens essais sont affichés et le message disparaît", d.Results.Count == 2 && d.Known(d.A) && !Banner(d.W).Contains("pour l'instant") && Aside("resultats").Length == 0);
        string ssd = d.Questions(d.A, false);
        C($"l'écart retrouvé protège de nouveau le disque ({ssd})", ssd == Needed && d.Host.Sent == 0);
        Close(d.W);
    }

    /// « Tout supprimer », avec un refus à chaque étape : ce qui est dit est ce qui est sur le disque.
    static void RefusedClear(Action<string, bool> C, Func<string> data)
    {
        string At(string name) => Path.Combine(Store.Dir, name);
        (string File, string Op, int Tests, int Repairs, bool Trace, bool Log)[] steps =
        [
            ("resultats.json", "remplacer", 2, 1, true, true), ("reparations.json", "écrire", 0, 1, true, true),
            ("en-cours.json", "supprimer", 0, 0, true, true), ("chronologie.jsonl", "supprimer", 0, 0, false, true),
        ];
        foreach (var s in steps)
        {
            var d = Two(data());
            Store.SaveResults([Plain("ancien", 9)]);
            Store.SaveRepairs(new() { ["ram"] = DateTime.Now.AddDays(-1) });
            Store.SavePeriod(Period.Empty.WithReset(DateTime.UtcNow.AddDays(-20), [], "recette"));
            new Chronicle("coince").Add("essai commencé");
            Store.SaveEnded(Plain("coince", 1));
            Refuse("en-cours.json", "supprimer"); // la trace ne peut pas être retirée à l'ouverture : elle est encore là au moment de tout supprimer
            d.Open();
            string trace = File.ReadAllText(At("en-cours.json"));
            Refuse(s.File, s.Op);
            Click(d.W.ClearButton);
            Settle(d.W, () => Banner(d.W) != "");
            string said = Banner(d.W);
            C($"tout supprimer, refus sur {s.File} : la suite n'est pas touchée, et la fenêtre montre ce qui reste sur le disque", Store.LoadResults().Count == s.Tests && d.Results.Count == s.Tests && Store.LoadRepairs().Count == s.Repairs
                && Store.TracePending == s.Trace && (!s.Trace || File.ReadAllText(At("en-cours.json")) == trace) && File.Exists(At("chronologie.jsonl")) == s.Log && File.Exists(At("periode.json")));
            C($"refus sur {s.File} : suppression jamais annoncée comme totale, et le bouton reste proposé", said.Contains(s.Tests > 0 ? "Rien n'a été supprimé" : "Suppression incomplète") && d.W.ClearPanel.Visibility == Visibility.Visible);
            Close(d.W);

            Store.Fault = null;
            d.Open();
            int left = Store.LoadResults().Count;
            C($"refus sur {s.File}, puis redémarrage : aucun plantage, aucun double, ce qui reste est affiché", d.Results.Count == left && left == (s.Tests > 0 ? 2 : s.Trace ? 1 : 0) && d.W.ClearPanel.Visibility == Visibility.Visible);
            Click(d.W.ClearButton);
            Settle(d.W, () => d.W.ClearPanel.Visibility == Visibility.Collapsed);
            C($"refus sur {s.File}, puis nouvelle demande : tout est parti, la réinitialisation reste", Store.LoadResults().Count == 0 && Store.LoadRepairs().Count == 0 && !Store.TracePending && !File.Exists(At("chronologie.jsonl")) && File.Exists(At("periode.json")) && d.W.ClearPanel.Visibility == Visibility.Collapsed);
            Close(d.W);
        }
    }
}
