// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Text.Json;
using Saumon.Core;
using Saumon.Workers;

namespace Saumon;

/// Campagnes entières : même décision que la fenêtre, vrai lanceur de tests, processus factices, supports simulés. Les octets sont comptés là où ils sont soumis.
public static partial class DiskSelfTest
{
    const long Gio = 1L << 30, Mio = 1L << 20;

    /// Un support simulé, tel que Windows le montrerait à cet instant.
    internal sealed class SimDisk(int number, string serial, char letter, string letters = "")
    {
        public DiskInfo Info { get; init; } = new(number, "SSD " + serial, "", 1L << 40, letters == "" ? $"{letter}" : letters, $@"{letter}:\", 0, 0, null, serial) { Bus = 17, Media = "SSD" };
        public Native.DiskId Id = new(number, "SSD " + serial, "", 17, serial);
        public string? Volume = "v" + serial;
        public long? Free = 9 * Gio;
        public string Root => Info.TestPath;
    }

    internal class SimHost(string dir, params SimDisk[] disks) : RunnerHost
    {
        public readonly string Ledger = Path.Combine(dir, "ecritures.txt");
        /// Processus lancés : nature et arguments.
        public readonly List<(string Kind, string Args)> Launched = [];
        public string Lie = "", BoardLie = "";
        public long? CrashAfter;
        /// Appelé juste avant chaque lancement d'un processus disque.
        public Action BeforeDisk = () => { };
        int _specs;
        BoardSelfTest.CampaignLauncher? _board;

        SimDisk? Of(string root) => disks.FirstOrDefault(d => d.Root == root);
        public override Native.DiskId? DiskOfVolume(string root) => Of(root)?.Id;
        public override Native.DiskId? DiskOfPhysical(int number) => disks.FirstOrDefault(d => d.Id.Number == number)?.Id;
        public override Native.NvmeHealth? Health(DiskInfo d) => null;
        public override string? VolumeTag(string root) => Of(root)?.Volume;
        public override long? Free(string root) => Of(root)?.Free;
        public override long Reserve(string root) => 5 * Gio;
        public override string? CheckFolder(string root, string folder) => folder.StartsWith(root, StringComparison.Ordinal) ? null : "dossier hors du volume";
        public override bool Present(string root) => true;
        public override string? PathTag(DiskInfo d) => null;
        public override List<DevNode> Devices() => [];
        public override string BoardLine() => "Carte mère simulée";
        public override EventHistory Events(DateTime since, List<DiskInfo> d) => new();
        public override int JournalDelayMs => 0;

        FakeSpec Spec(string args, string lie)
        {
            BeforeDisk();
            var d = Of(TestRunner.DiskPath(args)!)!;
            return new FakeSpec { Number = d.Id.Number, Model = d.Id.Model, Serial = d.Id.Serial, Volume = d.Volume ?? "", Free = d.Free ?? 0, Ledger = Ledger, CrashAfter = CrashAfter, Lie = lie };
        }
        public override (string File, IReadOnlyList<string> Args) Command(IReadOnlyList<string> args)
        {
            if (args[1] != "disk") throw new InvalidOperationException("la recette ne lance aucun moteur réel");
            Launched.Add((args[1], string.Join(" ", args.Skip(2))));
            string file = Path.Combine(dir, $"consigne-{_specs++}.json");
            File.WriteAllText(file, JsonSerializer.Serialize(Spec(string.Join(" ", args.Skip(2).Where(a => a.StartsWith("path=", StringComparison.Ordinal))), Lie)));
            return (Environment.ProcessPath!, ["--faux-worker", file, args[1], .. args.Skip(2)]);
        }
        public override IBoardLauncher BoardLauncher(Action<Msg> forward)
        {
            string last = "";
            return _board = new(() => Spec(last, BoardLie), (k, a) => { if (k == "disk") last = a; Launched.Add((k, a)); });
        }
        public override IBoardClock BoardClock(CancellationToken stop) => _board!.Clock;

        public long Sent => Lines("envoyé").Sum(long.Parse);
        public List<string> Opened => Lines("ouvert");
        List<string> Lines(string what) => !File.Exists(Ledger) ? [] : File.ReadAllLines(Ledger).Select(l => l.Split('\t')).Where(p => p[0] == what).Select(p => p[1]).ToList();
    }

    /// Ce qu'une campagne a affiché, appliqué, soumis et lancé.
    sealed record Trip(List<Ask> Asked, CampaignPlan? Plan, List<TestResult> Results, long Shown, long Applied, long Sent, SimHost Host, string? Halt)
    {
        public int DiskRuns => Host.Launched.Count(l => l.Kind == "disk");
        public TestResult? Ssd => Results.LastOrDefault(r => r.Key.StartsWith("disk:", StringComparison.Ordinal));
        public BoardSummary? Board => Results.LastOrDefault(r => r.Id == "board")?.Board;
        public string Why => string.Join(" / ", new[] { Ssd is { Status: TestStatus.Skipped } ? Ssd.Disk?.Missing.FirstOrDefault() : null, Board?.Paths.FirstOrDefault(p => p.Name.StartsWith("SSD", StringComparison.Ordinal)) is { State: "non exercé" } p ? p.Detail : null }
            .Where(w => !string.IsNullOrEmpty(w)).Distinct());
        /// Le parcours a relu des données du SSD ; le test SSD est allé au bout.
        public bool BoardUsedSsd => Board?.Paths.Any(p => p.Name.StartsWith("SSD", StringComparison.Ordinal) && p.State.StartsWith("exercé", StringComparison.Ordinal)) == true;
        public bool SsdDone => Ssd is { Status: TestStatus.Ok, Disk.Complete: true };
        public bool OthersUsed => Board?.Paths.Count(p => (p.Name.StartsWith("Processeur", StringComparison.Ordinal) || p.Name == "Carte graphique") && p.State.StartsWith("exercé", StringComparison.Ordinal)) == 2;
    }

    static TestDef SsdTest(SimDisk d, string folder = "")
    {
        var p = DiskProfile.For(180);
        return new(d.Info.Key, d.Info.Key, "Disque " + d.Info.Title, "", p.Seconds, [("disk", p.Args(d.Root, p.Cap))]) { Profile = p.Name, Folder = folder };
    }
    static TestDef BoardTest(SimDisk? d, string folder = "") => new("board", "platform", "Carte mère et interconnexions", "", 120, [])
    { Profile = "2 min", BoardDisk = d?.Info.Key, BoardDiskWhy = d == null ? "non choisi" : "", BoardGpu = "simulée", Folder = folder };

    static void Campaigns(Action<string, bool> C, Action<string> info)
    {
        string? saved = Environment.GetEnvironmentVariable("SAUMON_DATA");
        string root = Path.Combine(Path.GetTempPath(), "saumon-campagnes-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        Environment.SetEnvironmentVariable("SAUMON_DATA", Path.Combine(root, "donnees"));
        try { Matrix(C, info, root); }
        finally
        {
            Environment.SetEnvironmentVariable("SAUMON_DATA", saved);
            try { Directory.Delete(root, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    static void Matrix(Action<string, bool> C, Action<string> info, string root)
    {
        int n = 0;
        string run = Guid.NewGuid().ToString("N")[..6]; // supports propres à cette recette : le verrou par support est réel
        SimDisk Disk(int number = 1, char letter = 'T', string letters = "") => new(number, $"{run}-{++n}", letter, letters);
        SimHost Host(params SimDisk[] d) => new(Directory.CreateDirectory(Path.Combine(root, $"cas-{++n}")).FullName, d);

        // Réponses par défaut : tout accepter. launch : ce qui change entre l'accord et le lancement.
        Trip Go(string name, SimHost host, SimDisk[] disks, TestDef[] tests, Func<Ask, Answer>? answer = null, Action? launch = null, List<TestResult>? history = null, Func<CampaignPlan, CampaignPlan>? tamper = null)
        {
            var asked = new List<Ask>();
            var results = history ?? [];
            int before = results.Count;
            var plan = WriteApproval.Decide(tests, disks.Select(d => d.Info).ToList(), results, _ => null, host, a => { asked.Add(a); return answer?.Invoke(a) ?? Answer.Yes; });
            launch?.Invoke();
            if (plan != null && tamper != null) plan = tamper(plan);
            var runner = new TestRunner(disks.Select(d => d.Info).ToList()) { Host = host };
            string? halt = null;
            runner.Halted += h => halt = h;
            if (plan != null) runner.RunAsync(plan, results, CancellationToken.None).GetAwaiter().GetResult();
            var t = new Trip(asked, plan, results.Skip(before).ToList(), asked.Where(a => a.Kind == AskKind.Write).Sum(a => a.Cap), disks.DistinctBy(d => d.Info.Key).Sum(d => runner.Budget.CapOf(d.Info.Key)), host.Sent, host, halt);
            info($"{name} | affiché {DiskSummary.Exact(t.Shown)} | appliqué {DiskSummary.Exact(t.Applied)} | soumis {DiskSummary.Exact(t.Sent)} | {t.DiskRuns} processus disque, {host.Launched.Count - t.DiskRuns} autres | {(t.Why == "" ? "-" : t.Why)}");
            // Règles communes à tous les cas.
            C($"campagne « {name} » : le texte affiche exactement la limite acceptée, et rien au-delà n'est soumis",
                asked.Where(a => a.Kind == AskKind.Write).All(a => a.Text.Contains($"au plus {DiskSummary.Exact(a.Cap)} écrits") && a.Cap % WriteBudget.Block == 0) && t.Applied <= t.Shown && t.Sent <= t.Shown);
            return t;
        }

        foreach (bool boardFirst in new[] { false, true })
        {
            string order = boardFirst ? "carte mère puis SSD" : "SSD puis carte mère";
            Trip Both(string name, long atAsk, long atLaunch)
            {
                var d = Disk(); d.Free = atAsk;
                return Go($"{name}, {order}", Host(d), [d], boardFirst ? [BoardTest(d), SsdTest(d)] : [SsdTest(d), BoardTest(d)], launch: () => d.Free = atLaunch);
            }
            var t = Both("9 Gio libres", 9 * Gio, 9 * Gio);
            C($"régression : 9 Gio libres ({order}), 2 Gio annoncés et 2 Gio soumis en tout, les deux essais aboutissent", t is { Shown: 2 * Gio, Applied: 2 * Gio, Sent: 2 * Gio, DiskRuns: 2, SsdDone: true, BoardUsedSsd: true });
            t = Both("21 Gio libres", 21 * Gio, 21 * Gio);
            C($"21 Gio libres ({order}) : le profil garde ses 8 Gio, les deux essais aboutissent", t is { Shown: 8 * Gio, Applied: 8 * Gio, Sent: 8 * Gio, SsdDone: true, BoardUsedSsd: true });
            t = Both("9 puis 21 Gio libres", 9 * Gio, 21 * Gio);
            C($"régression : espace libéré après l'accord ({order}), la limite acceptée de 2 Gio ne remonte pas", t is { Applied: 2 * Gio, Sent: 2 * Gio, SsdDone: true, BoardUsedSsd: true });
            t = Both("21 puis 9 Gio libres", 21 * Gio, 9 * Gio);
            C($"espace réduit après l'accord ({order}) : essais réduits, réserve respectée", t is { Shown: 8 * Gio, Sent: <= 4 * Gio and > 0, SsdDone: true, BoardUsedSsd: true });
        }

        var a = Disk(); a.Free = 9 * Gio;
        var alone = Go("SSD seul, 9 puis 21 Gio libres", Host(a), [a], [SsdTest(a)], launch: () => a.Free = 21 * Gio);
        C("régression : SSD seul accepté avec 9 Gio libres, 21 Gio au lancement : 2 Gio et pas davantage", alone is { Shown: 2 * Gio, Applied: 2 * Gio, Sent: 2 * Gio, SsdDone: true });
        a = Disk();
        var spaced = Go("SSD seul, dossier avec espaces", Host(a), [a], [SsdTest(a, @"T:\Mes essais ici")]);
        C("dossier avec espaces : accepté, transmis et utilisé tel quel", spaced.SsdDone && spaced.Host.Opened.SequenceEqual([@"T:\Mes essais ici"]) && spaced.Asked[^1].Text.Contains(@"T:\Mes essais ici"));

        // Refus et abandons : zéro octet, aucun processus disque, aucun fichier.
        static bool Nothing(Trip t) => t is { Sent: 0, DiskRuns: 0 } && t.Host.Opened.Count == 0;
        a = Disk();
        var no = Go("réponse Non", Host(a), [a], [SsdTest(a), BoardTest(a)], q => q.Kind == AskKind.Write ? Answer.No : Answer.Yes);
        C("régression : Non ferme aussi l'écriture par le parcours carte mère ; processeur et carte graphique restent exercés", Nothing(no) && no.Ssd == null && no.Why.Contains("pas autorisé") && no.OthersUsed && no.Asked.Count(q => q.Kind == AskKind.Write) == 1);
        TestResult bad = new() { Id = a.Info.Key, Key = a.Info.Key, Start = DateTime.Now.AddHours(-3), Status = TestStatus.Errors, Disk = new DiskSummary(), Errors = [new(a.Info.Key, "x") { Disk = new DiskFault() }] };
        var unsafeData = Go("sauvegardes non confirmées", Host(a), [a], [SsdTest(a), BoardTest(a)], q => q.Kind == AskKind.Backup ? Answer.No : Answer.Yes, history: [bad]);
        C("sauvegardes non confirmées après une donnée fausse : aucune écriture par aucun chemin", Nothing(unsafeData) && unsafeData.Asked.Count(q => q.Kind == AskKind.Backup) == 1 && unsafeData.OthersUsed);
        var safeData = Go("sauvegardes confirmées", Host(a), [a], [SsdTest(a), BoardTest(a)], history: [bad]);
        C("sauvegardes confirmées : essais lancés, dans la même limite", safeData is { SsdDone: true, BoardUsedSsd: true, Sent: 2 * Gio } && safeData.Plan!.Consents.Values.Single().BackupConfirmed);
        var newer = new TestResult { Id = "x", Key = a.Info.Key, Start = DateTime.Now.AddMinutes(5), Status = TestStatus.Errors, Disk = new DiskSummary(), Errors = [new(a.Info.Key, "x") { Disk = new DiskFault() }] };
        var history2 = new List<TestResult> { bad };
        var later = Go("donnée fausse relevée après l'accord", Host(a), [a], [SsdTest(a)], history: history2, launch: () => history2.Add(newer));
        C("donnée fausse relevée après la confirmation des sauvegardes : écriture refusée", Nothing(later) && later.Why.Contains("données fausses"));
        foreach (var kind in new[] { AskKind.Start, AskKind.Write, AskKind.Backup })
        {
            var cancel = Go($"annulation globale ({kind})", Host(a), [a], [SsdTest(a), BoardTest(a)], q => q.Kind == kind ? Answer.Cancel : Answer.Yes, history: [bad]);
            C($"annulation à la question « {kind} » : aucune campagne, aucun processus", cancel.Plan == null && Nothing(cancel) && cancel.Host.Launched.Count == 0 && cancel.Results.Count == 0);
        }
        a = Disk(); a.Free = null;
        var blind = Go("espace illisible", Host(a), [a], [SsdTest(a), BoardTest(a)]);
        C("espace illisible : aucune écriture proposée ni faite, raison donnée", Nothing(blind) && blind.Asked.All(q => q.Kind == AskKind.Start) && blind.Why.Contains("illisible") && blind.OthersUsed);
        a = Disk();
        var goneBlind = Go("espace illisible au lancement", Host(a), [a], [SsdTest(a), BoardTest(a)], launch: () => a.Free = null);
        C("espace devenu illisible après l'accord : aucun fichier créé", Nothing(goneBlind) && goneBlind.Why.Contains("illisible"));

        // Test SSD décoché, parcours carte mère seul.
        a = Disk(); a.Free = 21 * Gio;
        var only = Go("SSD décoché, carte mère acceptée", Host(a), [a], [BoardTest(a)]);
        C("carte mère seule : accord explicite qui cite sa préparation, 2 Gio au plus même avec beaucoup d'espace", only is { Shown: 2 * Gio, Sent: 2 * Gio, BoardUsedSsd: true } && only.Asked[^1].Text.Contains("préparation du parcours carte mère"));
        var onlyNo = Go("SSD décoché, carte mère refusée", Host(a), [a], [BoardTest(a)], q => q.Kind == AskKind.Write ? Answer.No : Answer.Yes);
        C("carte mère seule refusée : processeur et carte graphique continuent sans SSD", Nothing(onlyNo) && onlyNo.OthersUsed && !onlyNo.BoardUsedSsd);

        // Plusieurs supports.
        SimDisk x = Disk(1, 'T'), y = Disk(2, 'U');
        var two = Go("deux SSD, le premier refusé", Host(x, y), [x, y], [SsdTest(x), SsdTest(y), BoardTest(x)], q => q.Kind == AskKind.Write && q.Disk == x.Info.Key ? Answer.No : Answer.Yes);
        C("deux SSD, un refusé : l'autre seul est écrit, dans sa limite, sans report du parcours sur lui", two is { Sent: 2 * Gio, DiskRuns: 1 } && two.Host.Opened.SequenceEqual([@"U:\"]) && !two.BoardUsedSsd && two.OthersUsed);
        var parts = Disk(1, 'T', "TU");
        var second = new SimDisk(1, parts.Id.Serial, 'U');
        var shared = Go("deux partitions du même SSD", Host(parts, second), [parts, second], [SsdTest(parts), BoardTest(parts)]);
        C("deux partitions d'un même SSD : une seule question, un seul plafond", shared.Asked.Count(q => q.Kind == AskKind.Write) == 1 && shared.Sent == 2 * Gio && shared.Host.Opened.All(o => o == @"T:\"));

        // Cible changée entre l'accord et le lancement.
        a = Disk();
        var letter = Go("lettre réattribuée à un autre disque", Host(a), [a], [SsdTest(a), BoardTest(a)], launch: () => a.Id = a.Id with { Serial = "AUTRE" });
        C("lettre réattribuée à un autre disque : rien n'est écrit", Nothing(letter) && letter.Why.Contains("ne désigne plus"));
        a = Disk();
        var volume = Go("autre volume derrière la lettre", Host(a), [a], [SsdTest(a), BoardTest(a)], launch: () => a.Volume = "autre");
        C("autre volume du même disque derrière la lettre : rien n'est écrit", Nothing(volume) && volume.Why.Contains("volume"));
        a = Disk();
        var host = Host(a);
        host.BeforeDisk = () => a.Volume = "autre";
        var late = Go("volume changé pendant le lancement", host, [a], [SsdTest(a)]);
        C("volume changé au tout dernier moment : le processus de test refuse lui-même, avant tout fichier", late is { Sent: 0, DiskRuns: 1 } && late.Host.Opened.Count == 0 && late.Ssd!.Notes.Any(m => m.Contains("ne désigne plus le volume")));

        // Peu de place.
        a = Disk(); a.Free = 5 * Gio + 400 * Mio;
        var tiny = Go("moins de 256 Mio disponibles", Host(a), [a], [SsdTest(a), BoardTest(a)]);
        C("moins de 256 Mio possibles : aucune écriture proposée, raison donnée", Nothing(tiny) && tiny.Shown == 0 && tiny.Why.Contains("pas assez d'espace"));
        foreach (bool boardFirst in new[] { false, true })
        {
            a = Disk(); a.Free = 5 * Gio + 600 * Mio + 5; // 300 Mio, soit 296 Mio en blocs entiers
            var one = Go($"300 Mio disponibles, {(boardFirst ? "carte mère" : "SSD")} d'abord", Host(a), [a], boardFirst ? [BoardTest(a), SsdTest(a)] : [SsdTest(a), BoardTest(a)]);
            C($"300 Mio possibles ({(boardFirst ? "carte mère" : "SSD")} d'abord) : arrondis à 296 Mio, un seul essai, annoncé avant l'accord", one is { Shown: 296 * Mio, DiskRuns: 1, Sent: <= 296 * Mio and >= 256 * Mio } && one.Asked[^1].Text.Contains("que pour l'un des deux"));
        }

        // Bilans douteux et arrêts brutaux : rien n'est jamais recrédité.
        a = Disk();
        host = Host(a); host.CrashAfter = 512 * Mio;
        var crash = Go("processus SSD interrompu", host, [a], [SsdTest(a), BoardTest(a)]);
        C("processus SSD qui disparaît en cours d'écriture : plantage relevé, campagne arrêtée, aucune écriture de plus", crash is { Sent: 512 * Mio, DiskRuns: 1, Ssd.Status: TestStatus.Crashed } && crash.Halt != null);
        foreach (string lie in new[] { "sans envoi", "double" })
        {
            a = Disk();
            host = Host(a); host.Lie = lie;
            var odd = Go($"bilan SSD incohérent ({lie})", host, [a], [SsdTest(a), BoardTest(a)]);
            C($"bilan SSD incohérent ({lie}) : aucun octet rendu, la carte mère garde seulement sa part", odd is { Sent: 2 * Gio, SsdDone: false } && TestRunner.Sent(odd.Ssd!.Disk, lie == "double" ? 2 : 1, false, a.Root) == null);
            a = Disk();
            host = Host(a); host.BoardLie = lie;
            odd = Go($"bilan carte mère incohérent ({lie})", host, [a], [BoardTest(a), SsdTest(a)]);
            C($"bilan du SSD incohérent dans le parcours carte mère ({lie}) : le test SSD suivant garde seulement sa part", odd.Sent == 2 * Gio);
        }

        // Une autorisation ne sert qu'une fois, pour ce qui a été accepté.
        a = Disk();
        host = Host(a);
        var first = Go("première campagne", host, [a], [SsdTest(a)]);
        var again = new TestRunner([a.Info]) { Host = host };
        string? refused = null;
        again.Halted += h => refused = h;
        again.RunAsync(first.Plan!, [], CancellationToken.None).GetAwaiter().GetResult();
        C("même plan relancé : refusé avant toute réservation", refused != null && host.Sent == first.Sent && host.Opened.Count == 1);
        a.Free = 7 * Gio;
        var next = Go("seconde campagne", Host(a), [a], [SsdTest(a)]);
        C("seconde campagne : nouvelle question et nouveau plafond", next is { Shown: 1 * Gio, Sent: 1 * Gio } && next.Asked.Any(q => q.Kind == AskKind.Write));
        a = Disk();
        var foreign = Go("autorisation d'une autre campagne", Host(a), [a], [SsdTest(a), BoardTest(a)], tamper: p => new CampaignPlan { Id = "autre", Tests = p.Tests, Consents = p.Consents });
        C("autorisation d'une autre campagne : refusée", Nothing(foreign) && foreign.Why.Contains("autre campagne"));
        a = Disk();
        var moved = Go("emplacement modifié après l'accord", Host(a), [a], [SsdTest(a), BoardTest(a)], tamper: p => new CampaignPlan { Id = p.Id, Tests = p.Tests.Select(t => t with { Folder = @"T:\ailleurs" }).ToList(), Consents = p.Consents });
        C("emplacement modifié après l'accord : refusé", Nothing(moved) && moved.Why.Contains("emplacement"));
        a = Disk();
        var extra = Go("parcours ajouté après l'accord", Host(a), [a], [SsdTest(a)], tamper: p => new CampaignPlan { Id = p.Id, Tests = [.. p.Tests, BoardTest(a)], Consents = p.Consents });
        C("parcours carte mère ajouté après l'accord : il n'écrit pas", extra is { DiskRuns: 1, Sent: <= 2 * Gio, BoardUsedSsd: false } && extra.Why.Contains("pas partie"));
        a = Disk();
        var none = Go("plan sans autorisation", Host(a), [a], [SsdTest(a)], tamper: p => new CampaignPlan { Id = p.Id, Tests = p.Tests });
        C("plan sans autorisation : refusé", Nothing(none) && none.Why.Contains("pas autorisé"));

        Replays(C, Disk, Host, bad);
    }

    static void Replays(Action<string, bool> C, Func<int, char, string, SimDisk> disk, Func<SimDisk[], SimHost> make, TestResult seen)
    {
        var d = disk(1, 'T', "");
        d.Free = 100 * Gio;
        var fault = new DiskFault { Pattern = DiskPattern.V2, Seed = 7 };
        TestResult bad = new() { Id = d.Info.Key, Key = d.Info.Key, Start = seen.Start, Status = TestStatus.Errors, Disk = new DiskSummary(), Errors = [new(d.Info.Key, "x") { Disk = fault }] };
        (WriteConsent? Consent, string? Why, List<Ask> Asked) Ask(Func<Ask, Answer> answer, string folder = "")
        {
            var asked = new List<Ask>();
            var (ok, why) = WriteApproval.DecideReplay(fault, d.Info, folder, [bad], null, make([d]), q => { asked.Add(q); return answer(q); });
            return (ok, why, asked);
        }
        var yes = Ask(_ => Answer.Yes);
        C("rejeu : confirmation propre de 256 Mio, puis sauvegardes demandées à cause de l'écart relevé", yes.Consent is { Cap: 256 * Mio, BackupConfirmed: true } && yes.Asked.Select(q => q.Kind).SequenceEqual([AskKind.Replay, AskKind.Backup]) && yes.Asked[0].Text.Contains("au plus 256 Mio écrits"));
        C("rejeu : refus de l'une ou l'autre question, rien n'est autorisé", Ask(_ => Answer.No).Consent == null && Ask(q => q.Kind == AskKind.Backup ? Answer.No : Answer.Yes).Consent == null);
        var host = make([d]);
        string said = TestRunner.ReplayAsync(fault, d.Info, yes.Consent!, host).GetAwaiter().GetResult();
        C("rejeu : sur le support autorisé, 256 Mio et pas davantage", host.Sent == 256 * Mio && host.Opened.Count == 1 && said.Contains("sans écart"));
        d.Volume = "autre";
        host = make([d]);
        said = TestRunner.ReplayAsync(fault, d.Info, yes.Consent!, host).GetAwaiter().GetResult();
        C("rejeu : volume changé depuis l'accord, refusé avant tout processus", said.StartsWith("Rejeu refusé", StringComparison.Ordinal) && host.Launched.Count == 0);
        d.Free = 5 * Gio;
        C("rejeu : pas assez d'espace, aucune question", Ask(_ => Answer.Yes) is { Consent: null, Why: not null, Asked.Count: 0 });
    }
}
