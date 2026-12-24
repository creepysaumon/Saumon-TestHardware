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
        C("arrêt du PC avec l'ancien processeur : écrit, sans soupçonner celui d'aujourd'hui", Part(sys, "cpu", crash) is { Verdict: < Verdict.Suspect } old && old.Evidence.Any(e => e.Text.Contains("s'est arrêté") && e.Text.Contains("différent")));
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
}
