// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Net;
using Saumon.Core;
using Saumon.Workers;
using Period = Saumon.Core.Period;

namespace Saumon;

/// Une même preuve dit la même chose partout : diagnostic, session en cours, fiche, page enregistrée, et après relecture du fichier.
public static partial class GuideSelfTest
{
    /// Ce que chaque vue dit d'une pièce. Counted : l'essai vaut pour elle. Told : il reste visible, avec ce qui l'empêche de compter.
    sealed record Views(bool Diagnosis, bool Live, bool Sheet, bool Again, string Text)
    {
        public bool Counted => Diagnosis && Live && Sheet && Again;
        public bool Refused => !Diagnosis && !Live && !Sheet && !Again;
    }

    static Views Look(SystemInfo sys, string key, params TestResult[] r)
    {
        var all = r.ToList();
        bool Good(Diagnosis d) => d.Components.First(c => c.Key == key) is { Verdict: Verdict.Clean, Passed.Count: > 0 } c && c.Passed.Any(p => p.Contains("réussi"));
        var d = Diagnosis.Build(sys, new(), all);
        var session = Session.Open(Now.AddDays(-2).ToUniversalTime(), sys.Disks);
        bool Mark(List<TestResult> x, out string text)
        {
            var row = ReceptionSheet.Of(sys, Diagnosis.Build(sys, new(), x), x, []).Rows[Diagnosis.Build(sys, new(), x).Components.Where(c => c.Key != "software").ToList().FindIndex(c => c.Key == key)];
            text = row.Work + ". " + row.Conclusion;
            return row.Mark == "ok";
        }
        bool sheet = Mark(all, out string said);
        bool again = Mark(Store.Decode(Store.Encode(all)), out _);
        return new(Good(d), Good(Diagnosis.Now(sys, new(), all, session)), sheet, again, said + "\n" + string.Join("\n", d.Components.First(c => c.Key == key).Evidence.Select(e => e.Text)) + "\n" + WebUtility.HtmlDecode(Report.Html(sys, d, all)));
    }

    static SystemInfo With(Action<SystemInfo> change) { var s = Machine(); change(s); return s; }
    static GpuDevice Gpu(string id, string name, string driver = "100") => new() { Id = id, Name = name, Driver = driver, Available = true };

    /// Charge combinée : elle décrit un ensemble de pièces. Une seule donnée change à la fois.
    static void Together(Action<string, bool> C)
    {
        var sys = Machine();
        TestResult Load(SystemInfo on, double hours = 2) => LoadSelfTest.Recorded(on, Now.AddHours(-hours), Late(0));
        C("charge combinée, même PC : elle compte partout", Look(sys, "power", Load(sys)).Counted);
        foreach (var (name, on, why) in new (string, SystemInfo, string)[]
        {
            ("processeur remplacé", With(s => s.Cpu = "Processeur B"), "rocesseur"),
            ("barrettes remplacées", With(s => s.Ram = "2 × 8 Go Marque Y à 6000 MT/s"), "arrettes"),
            ("fréquence de la mémoire changée", With(s => s.Ram = "2 × 16 Go Marque X à 4800 MT/s"), "églages de la mémoire"),
            ("carte remplacée", With(s => s.GpuCards = [Gpu("fffff9", "Autre carte")]), "arte"),
            ("carte retirée depuis", With(s => s.GpuCards!.Add(Gpu("abcde2", "Carte graphique B"))), "arte"),
            ("carte ajoutée depuis", With(s => s.GpuCards = []), "arte"),
        })
        {
            var r = on.GpuCards!.Count == 0 ? LoadSelfTest.Recorded(on, Now.AddHours(-2), LoadSelfTest.Meter(("cpu", 0, 360), ("ram", 0, 360))) : Load(on);
            var v = Look(sys, "power", r);
            C($"charge combinée, {name} : elle ne vaut plus ici, nulle part, et la raison est écrite", v.Refused && v.Text.Contains(why) && v.Text.Contains("non comptée"));
            C($"charge combinée, {name} : elle compte toujours pour sa configuration d'origine", Look(on, "power", r).Counted);
        }
        var two = With(s => s.GpuCards = [Gpu("abcde1", "Carte graphique A"), Gpu("abcde2", "Carte graphique B")]);
        var turned = With(s => s.GpuCards = [Gpu("abcde2", "Carte graphique B"), Gpu("abcde1", "Carte graphique A")]);
        C("mêmes cartes, dans un autre ordre : rien n'a changé", Look(turned, "power", Load(two)).Counted);
        C("pilote de la carte changé : les pièces sont les mêmes", Look(With(s => s.GpuCards![0].Driver = "200"), "power", Load(sys)).Counted);
        foreach (var (name, blind) in new[] { ("liste des cartes absente", With(s => s.GpuCards = null)), ("carte vue par Windows, sans OpenCL", With(s => s.GpuCards = [new() { Name = "Carte graphique A", Available = false, Reason = "OpenCL ne la voit pas" }])) })
        {
            var v = Look(blind, "power", Load(sys));
            C($"{name} : ni la même, ni une autre ; l'essai ne compte pas et ne parle pas de remplacement", v.Refused && v.Text.Contains("rien ne dit") && !v.Text.Contains("arte graphique différente"));
        }
        var legacy = Load(sys); legacy.Machine = null;
        C("ancienne charge sans relevé des pièces : visible, limite dite, pas de coche", !Look(sys, "power", legacy).Sheet && Look(sys, "power", legacy).Text.Contains("non relevées"));
        var future = Load(sys); future.Load!.Format = "load-9";
        C("bilan d'une version inconnue : visible, jamais compté", Look(sys, "power", future).Refused);

        var pair = Done(sys, TestDef.CpuGpu, 3);
        pair.Credit = 480; // valeur retouchée ou d'une autre version : un essai à deux ne vaut jamais la charge complète
        C("essai à deux seul : jamais la charge combinée complète, même avec une durée écrite", Look(sys, "power", pair).Refused);
        var after = Done(sys, TestDef.CpuGpu, 1);
        C("essai à deux puis charge complète, et l'inverse : même réponse", Look(sys, "power", pair, Load(sys)).Counted && Look(sys, "power", Load(sys), after).Counted);

        foreach (var (name, blank) in new (string, Action<SystemInfo>)[] { ("processeur", s => s.Cpu = ""), ("mémoire", s => s.Ram = "") })
            C($"{name} non nommé par Windows, alors ou aujourd'hui : pas de coche sur la fiche, et c'est dit", new[] { (With(blank), sys), (sys, With(blank)) }.All(x => Look(x.Item1, "power", Load(x.Item2)) is { Sheet: false } v && v.Text.Contains("mal relevées")));

        // L'arrêt du PC pendant un essai appartient aux pièces d'alors.
        var crash = Done(With(s => s.Cpu = "Processeur B"), "cpu", 5, TestStatus.PcCrash);
        ComponentReport Part(SystemInfo s, string key, params TestResult[] r) => Diagnosis.Build(s, new(), [.. r]).Components.First(c => c.Key == key);
        C("arrêt du PC avec l'ancien processeur : écrit, sans soupçonner celui d'aujourd'hui", Part(sys, "cpu", crash) is { Verdict: < Verdict.Suspect } old && old.Evidence.Any(e => e.Text.Contains("a été coupé") && e.Text.Contains("Windows a redémarré") && e.Text.Contains("différent")));
        C("arrêt du PC avec le même processeur : piste gardée", Part(sys, "cpu", Done(sys, "cpu", 5, TestStatus.PcCrash)).Verdict == Verdict.Suspect);
        TestResult Path(SystemInfo on) => new() { Id = "board", Key = "platform", Title = "Parcours", Status = TestStatus.Ok, Credit = 0, Start = Now.AddHours(-3), Seconds = 120, Planned = 120, Machine = MachineContext.Of(on), Board = new BoardSummary { Verdict = BoardSummary.Partial, Paths = [new("Processeur et mémoire", "exercé")], Hypotheses = ["liaison à vérifier"] } };
        var board = Part(sys, "platform", Path(With(s => s.Board = "Carte mère B")));
        C("parcours fait sur une autre carte mère : visible, sans piste ni chemin attribué à celle d'aujourd'hui", board.Verdict < Verdict.Watch && board.Paths.Count == 0 && board.Evidence.Any(e => e.Text.Contains("arte mère différente")) && Part(sys, "platform", Path(sys)) is { Verdict: Verdict.Watch, Paths.Count: 1 });
    }

    /// Une durée écrite dans le fichier ne crée pas une réussite : le bilan doit être complet, connu et sans écart.
    static void Credited(Action<string, bool> C)
    {
        var sys = Machine();
        string ssd = sys.Disks[0].Key;
        TestResult New(string key, double hours = 2)
        {
            var at = Now.AddHours(-hours);
            if (key == "power") return LoadSelfTest.Recorded(sys, at, Late(0));
            if (key == "ram") { var m = RamSelfTest.Passed(90, at); m.Machine = MachineContext.Of(sys, at); return m; }
            var r = Done(sys, key, hours);
            if (key == "cpu") r.Cpu = new() { Engine = "cpu", Complete = true, Mode = "full", Credit = 480, Planned = 480, Elapsed = 480 };
            else if (key == ssd) r.Disk = new() { Target = @"C:\", Complete = true, Mode = "full", Budget = 2L << 30, Submitted = 1L << 30, Written = 1L << 30, Verified = 1L << 30, ReadTotal = 2L << 30, Passes = 2 };
            else r.Gpus = [new() { Engine = "gpu", Target = sys.GpuCards![0], Mode = "full", Complete = true, Planned = 480, Elapsed = 480, Credit = 480, End = GpuSummary.Done }];
            return r;
        }
        (string Key, string Name, (string Name, Action<TestResult> Do)[] Bad)[] all =
        [
            ("cpu", "processeur", [("incomplet", r => r.Cpu!.Complete = false), ("technique", r => r.Cpu!.Technical = true), ("simulé", r => r.Cpu!.Simulated = true), ("rejeu", r => r.Cpu!.Mode = "replay"), ("charge soutenue", r => r.Cpu!.Mode = "all"), ("avec écart compté", r => r.Cpu!.Faults = 1)]),
            ("ram", "mémoire", [("incomplet", r => r.Ram!.Complete = false), ("technique", r => r.Ram!.Technical = true), ("simulé", r => r.Ram!.Simulated = true), ("charge seule", r => r.Ram!.Mode = "load"), ("version inconnue", r => r.Ram!.Format = "ram-9"), ("avec écart compté", r => r.Ram!.Faults = 1), ("référence contredite", r => r.Ram!.ReferenceFaults = 1), ("durée plus grande que prévu", r => (r.Credit, r.Ram!.Credit) = (9000, 9000))]),
            (Card, "carte graphique", [("incomplet", r => r.Gpus![0].Complete = false), ("technique", r => r.Gpus![0].Technical = true), ("simulé", r => r.Gpus![0].Simulated = true), ("rejeu", r => r.Gpus![0].Mode = "replay"), ("version inconnue", r => r.Gpus![0].Format = "gpu-9"), ("avec écart compté", r => r.Gpus![0].Faults = 1), ("référence contredite", r => r.Gpus![0].End = GpuSummary.BadReference), ("d'une autre carte", r => r.Gpus![0].Target = Gpu("fffff9", "Autre")), ("sans bilan", r => r.Gpus = [])]),
            (ssd, "disque", [("incomplet", r => r.Disk!.Complete = false), ("simulé", r => r.Disk!.Simulated = true), ("rejeu", r => r.Disk!.Mode = "replay"), ("consultation", r => r.Disk!.Mode = "state"), ("avec écart compté", r => r.Disk!.DataFaults = 1), ("référence contredite", r => r.Disk!.ReferenceFaults = 1), ("relu en partie", r => r.Disk!.Verified = 1)]),
            ("power", "charge combinée", [("incomplet", r => r.Load!.Complete = false), ("simulé", r => r.Load!.Simulated = true), ("version inconnue", r => r.Load!.Format = "load-9"), ("arrêté", r => r.Load!.Halt = "écart relevé"), ("trop peu de travail commun", r => r.Load!.Common = 10), ("sans bilan", r => r.Load = null)]),
        ];
        foreach (var (key, name, bad) in all)
        {
            C($"crédit, {name} : essai complet, compté partout", Look(sys, key, New(key)).Counted);
            var kinds = bad.Concat(new (string, Action<TestResult>)[]
            {
                ("état « interrompu » avec une durée", r => r.Status = TestStatus.Stopped), ("état « non concluant » avec une durée", r => r.Status = TestStatus.Skipped),
                ("écart relevé, mais état « réussi »", r => r.Errors = [new(key, "erreur")]), ("écart dû à la référence, mais état « réussi »", r => r.Errors = [new(key, "référence") { Disk = new() { Origin = DiskFault.Reference } }]),
            }).ToList();
            foreach (var (what, change) in kinds)
            {
                var r = New(key);
                change(r);
                var v = Look(sys, key, r);
                C($"crédit, {name}, bilan {what} : la durée écrite ne crée pas de réussite ({v.Diagnosis}/{v.Live}/{v.Sheet}/{v.Again})", v.Refused);
                var prior = New(key, 5);
                prior.Status = TestStatus.Errors; prior.Credit = 0; prior.Errors = [Wrong(key == "power" || key == ssd ? "cpu" : key)];
                C($"crédit, {name}, bilan {what} : pas d'amélioration dans la comparaison", Proofs.Simulated(r) || !Comparison.Of(new(prior.Start, [prior]), new(r.Start, [r])).Conclusion.Contains("ne s'est pas reproduit"));
            }
        }
        // Une protection sur les données ne se lève pas avec moins.
        var wrong = New(ssd, 9); wrong.Status = TestStatus.Errors; wrong.Credit = 0; wrong.Errors = [new(ssd, "donnée") { Kind = DiskFault.Data, Disk = new() { Kind = DiskFault.Data } }];
        string? Ask(Action<TestResult> change) { var r = New(ssd); change(r); return DiskSafety.HistoryBlock([wrong, r], ssd, null); }
        C("écart de données : levé par un essai complet et compté, pas par un essai sans durée, avec erreur ou relu en partie", Ask(_ => { }) == null && Ask(r => r.Credit = 0) != null && Ask(r => r.Errors = [new(ssd, "référence") { Disk = new() { Origin = DiskFault.Reference } }]) != null && Ask(r => r.Disk!.DataFaults = 1) != null && Ask(r => r.Disk!.Verified = 1) != null);

        // Disque sans numéro fiable, démarrage de Windows inconnu : lettre et numéro ne prouvent rien.
        SystemInfo Loose(DateTime? boot) => With(s => { s.Boot = boot; s.Disks[0] = s.Disks[0] with { Serial = "" }; });
        var none = Loose(null); string key0 = none.Disks[0].Key;
        TestResult On(SystemInfo on, TestStatus st = TestStatus.Ok) { var r = New(ssd); (r.Id, r.Key, r.Status, r.Machine) = (key0, key0, st, MachineContext.Of(on, r.Start)); if (st == TestStatus.Errors) { r.Credit = 0; r.Errors = [new(key0, "donnée") { Kind = DiskFault.Data, Disk = new() { Kind = DiskFault.Data } }]; } return r; }
        var known = DateTime.UtcNow.AddHours(-20);
        C("disque sans numéro fiable, démarrage inconnu des deux côtés ou d'un seul : réussite non transmise", new[] { (none, none), (none, Loose(known)), (Loose(known), none) }.All(x => Look(x.Item1, key0, On(x.Item2)) is { Refused: true } v && v.Text.Contains("rien ne dit que c'était le même")));
        C("même cas, avec un écart : écrit sans accuser le disque présent, mais les sauvegardes restent demandées", Diagnosis.Build(none, new(), [On(none, TestStatus.Errors)]).Components.First(c => c.Key == key0).Verdict < Verdict.Suspect && DiskSafety.HistoryBlock([On(none, TestStatus.Errors)], key0, null) != null);
        C("même disque, même démarrage connu : la réussite compte", Look(Loose(known), key0, On(Loose(known))).Counted);
        C("disque au numéro fiable, démarrage inconnu : la réussite compte", Look(sys, ssd, New(ssd)).Counted);
    }

    /// Nouveaux textes et exports : caractères spéciaux affichés tels quels, aucune série, aucun compte, aucun chemin personnel.
    static void Texts(Action<string, bool> C)
    {
        const string odd = "Proc « é » <b>\"X\" & 'Y'</b>";
        var sys = With(s => { s.Cpu = odd; s.Ram = "2 × 16 Go <i>&\"Z\"</i> à 6000 MT/s"; s.Board = "Carte <script>alert(1)</script>"; });
        TestResult[] all = [LoadSelfTest.Recorded(Machine(), Now.AddHours(-5), Late(0)), Done(Machine(), "cpu", 4, TestStatus.PcCrash), Done(sys, "ram", 3, TestStatus.Stopped)];
        all[1].LastStep = @"étape <u>&</u> dans C:\Users\prenom.nom\Essais";
        var d = Diagnosis.Build(sys, new(), [.. all]);
        const string missing = "Historique <s>&\"coupé\"</s> dans C:\\Users\\prenom.nom\\x.json";
        foreach (var (name, html) in new[] { ("rapport", Report.Html(sys, d, [.. all], missing: missing)), ("fiche", ReceptionSheet.Of(sys, d, all, [], missing: missing).Html()) })
        {
            string plain = WebUtility.HtmlDecode(html);
            C($"{name} : accents, guillemets, & et < écrits comme du texte, jamais comme des balises", !html.Contains("<b>\"X\"") && !html.Contains("<script>alert") && !html.Contains("<u>&") && !html.Contains("<s>&") && plain.Contains(odd) && plain.Contains("<s>&\"coupé\"</s>"));
            C($"{name} : ni série, ni nom de compte, ni dossier personnel", !plain.Contains("SECRET") && !plain.Contains("prenom.nom"));
        }
        var c = Comparison.Of(new(all[0].Start, [all[0], all[1]]), new(all[2].Start, [all[2]]));
        C("comparaison : aucune série, noms de pièces inchangés", string.Join(" ", [c.Conclusion, .. c.Same, .. c.Changed, .. c.Unknown, .. c.Protocol, .. c.Results]) is var t && !t.Contains("SECRET") && t.Contains(odd));
    }

    /// Avant et après : la conclusion ne dépasse jamais ce qui est connu et comparable.
    static void Weighing(Action<string, bool> C)
    {
        var sys = Machine();
        var slow = With(s => s.Ram = "2 × 16 Go Marque X à 4800 MT/s");
        Comparison Of(TestResult a, TestResult b) => Comparison.Of(new(a.Start, [a]), new(b.Start, [b]));
        string Say(Comparison c) => string.Join(" ", [c.Conclusion, .. c.Changed, .. c.Unknown, .. c.Protocol, .. c.Same, .. c.Results]);
        TestResult Ram(SystemInfo on, double hours, bool ok = true, double minutes = 90)
        {
            var r = RamSelfTest.Passed(minutes, Now.AddHours(-hours));
            (r.Machine, r.Profile) = (MachineContext.Of(on, r.Start), "Mémoire · complet");
            if (!ok) { (r.Status, r.Credit, r.Errors) = (TestStatus.Errors, 0, [Wrong("ram")]); (r.Ram!.Complete, r.Ram.Credit, r.Ram.Faults, r.Ram.FaultBits) = (false, 0, 1, 1); }
            return r;
        }
        bool Blames(Comparison c) => c.Conclusion.Contains("piste") && !c.Conclusion.Contains("pas une piste");
        TestResult App(TestResult r, string v) { r.Machine!.App = v; return r; }

        var five = Of(Ram(sys, 9, false), Ram(slow, 1));
        C($"un seul réglage changé, essais comparables : piste à confirmer, aucune réparation déclarée ({five.Conclusion})", Blames(five) && five.Conclusion.Contains("à confirmer") && five.Conclusion.Contains("4800") && five.Conclusion.Contains("pas la preuve d'une réparation"));

        var blind = Ram(sys, 9, false); blind.Machine = null;
        var one = Of(blind, Ram(slow, 1));
        C($"pièces d'avant non relevées : dites manquantes, aucune piste ({one.Conclusion})", !Blames(one) && one.Conclusion.Contains("manque") && one.Changed.Count == 0);
        var half = Ram(sys, 9, false); half.Machine!.Bios = "";
        var part = Of(half, Ram(sys, 1));
        C("BIOS relevé d'un seul côté : information manquante, pas un changement", !Blames(part) && part.Changed.Count == 0 && part.Conclusion.Contains("manque"));

        var two = Of(App(Ram(sys, 9, false), "0.2.4"), App(Ram(sys, 1), "0.2.5"));
        C($"seule l'application a changé : dite, aucune pièce, aucun retour en arrière conseillé ({two.Conclusion})", !Blames(two) && Say(two).Contains("ersion de l'application") && two.Conclusion.Contains("application") && !two.Conclusion.Contains("ancien réglage") && !two.Conclusion.Contains("Revenir"));

        var loose = With(s => s.Disks.Add(s.Disks[0] with { Number = 1, Letters = "D", TestPath = @"D:\", Serial = "" }));
        var moved = With(s => s.Disks[0] = s.Disks[0] with { Serial = "" });
        foreach (var (name, a, b) in new[] { ("des deux côtés", loose, loose), ("d'un côté", sys, moved), ("de l'autre", moved, sys) })
        {
            var three = Of(Ram(a, 9, false), Ram(b, 1));
            C($"disque sans numéro fiable {name} : identité incertaine, aucun remplacement déduit", !Blames(three) && three.Changed.Count == 0 && three.Conclusion.Contains("manque"));
        }
        var added = With(s => s.Disks.Add(s.Disks[0] with { Number = 1, Letters = "D", Serial = "SECRET-SERIE-2" }));
        C("disque au numéro fiable ajouté : vrai changement, dit", Of(Ram(sys, 9, false), Ram(added, 1)).Changed is [var plus] && plus.Contains("1 en plus"));

        // Même profil affiché, contenu différent : la conclusion se limite dans les deux sens.
        foreach (var (name, change) in new (string, Action<TestResult>)[]
        {
            ("durée prévue", r => { (r.Planned, r.Seconds, r.Credit) = (480, 480, 480); (r.Ram!.Planned, r.Ram.Elapsed, r.Ram.Credit) = (480, 480, 480); }),
            ("moteur", r => r.Ram!.Engine = "ancien moteur"), ("mémoire vérifiée", r => { r.Ram!.Committed /= 4; r.Ram.Full /= 4; r.Ram.Distinct /= 4; }), ("bilan inconnu", r => r.Ram = null),
        })
        {
            var (weak, weakBad) = (Ram(slow, 1), Ram(slow, 9, false));
            change(weak); change(weakBad);
            var gone = Of(Ram(sys, 9, false), weak);
            C($"même profil, {name} différent, problème disparu : conclusion limitée et expliquée ({gone.Conclusion})", !Blames(gone) && !gone.Same.Any(s => s.Contains("même profil")) && (gone.Conclusion.Contains("pas comparables") || gone.Conclusion.Contains("pas concluant")));
            var clean = Ram(sys, 9); change(clean);
            var came = Of(clean, Ram(slow, 1, false));
            C($"même profil, {name} différent, problème apparu : conclusion limitée elle aussi", !Blames(came) && (came.Conclusion.Contains("pas comparables") || came.Conclusion.Contains("pas concluant")));
        }

        var many = With(s => { s.Ram = slow.Ram; s.Bios = "2.0"; });
        var six = Of(Ram(sys, 9, false), Ram(many, 1));
        C("deux réglages changés : décrits tous les deux, aucun désigné", six.Changed.Count == 2 && !Blames(six) && six.Conclusion.Contains("impossible de dire lequel"));
        var crash = Ram(slow, 1); (crash.Status, crash.Credit) = (TestStatus.PcCrash, 0);
        var other = Of(Ram(sys, 9, false), crash);
        C($"autre défaut après le changement : décrit à part, pas de cause commune ({other.Conclusion})", !Blames(other) && other.Conclusion.Contains("pas le même") && other.Conclusion.Contains("séparément"));
        C("même défaut avant et après : dit, sans amélioration", Of(Ram(sys, 9, false), Ram(slow, 1, false)).Conclusion is var still && still.Contains("toujours là") && !still.Contains("disparu"));

        foreach (var (name, change) in new (string, Action<TestResult>)[] { ("interrompu", r => (r.Status, r.Credit) = (TestStatus.Stopped, 0)), ("non concluant", r => (r.Status, r.Credit) = (TestStatus.Skipped, 0)), ("au bilan de version inconnue", r => r.Ram!.Format = "ram-9"), ("incomplet", r => r.Ram!.Complete = false) })
        {
            var end = Ram(slow, 1); change(end);
            var seven = Of(Ram(sys, 9, false), end);
            C($"dernier essai {name} : aucune amélioration annoncée ({seven.Conclusion})", !Blames(seven) && !seven.Conclusion.Contains("ne s'est pas reproduit") && seven.Conclusion.Contains("pas concluant"));
            var begin = Ram(sys, 9); change(begin);
            C($"premier essai {name}, problème ensuite : rien ne dit qu'il est nouveau", Of(begin, Ram(slow, 1, false)).Conclusion is var late && !late.Contains("piste") && late.Contains("pas concluant"));
        }
        // La fiche distingue elle aussi un vrai changement d'une information absente.
        var now = With(s => s.Bios = "");
        C("fiche : BIOS non relevé aujourd'hui, information manquante, pas un changement", ReceptionSheet.Of(now, Diagnosis.Build(now, new(), []), [Ram(sys, 3)], []).Changes is var ch && !ch.Any(x => x.Contains('→')) && ch.Any(x => x.Contains("BIOS") && x.Contains("non relevé")));
    }
}
