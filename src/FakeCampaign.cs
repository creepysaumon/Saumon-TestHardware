// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Text.Json;
using Saumon.Core;
using Saumon.Workers;

namespace Saumon;

/// Machine fictive d'une recette sans interface. Rien ici ne vient d'un fichier de campagne : la consigne est un autre fichier, écrit par la recette.
public sealed class FakeCampaignSpec
{
    public string Dir { get; set; } = "";
    public List<FakeDisk> Disks { get; set; } = [];
    public List<string> Cards { get; set; } = [];
    /// Ce que fait chaque processus de test, par nature. Absent : il finit bien, au bout de 0,3 s.
    public Dictionary<string, FakeStep> Steps { get; set; } = [];
    public double? Timeout { get; set; }
    public double Progress { get; set; } = 0.1;
    /// La campagne est annulée dès que ce fichier existe, comme avec Ctrl+C.
    public string CancelFile { get; set; } = "";
}
public sealed record FakeDisk(int Number, string Serial, char Letter);
/// End : secondes avant la fin normale ; null : tourne jusqu'à la demande d'arrêt. Crash : disparaît après ce délai. Faulty : envoie un écart vérifié au départ.
public sealed record FakeStep(double? End = 0.3, double? Crash = null, bool Faulty = false);

/// « --faux-campagne consigne.json --no-gui --config … » : même programme, même chemin, mais aucun matériel, aucun moteur réel et jamais les données de l'utilisateur.
public static class FakeCampaign
{
    public static int Run(string spec, string[] args)
    {
        // Sans dossier de données à part, un essai factice rejoindrait le vrai historique.
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SAUMON_DATA")) || !Headless.Asked(args)) return Headless.Refused;
        var s = JsonSerializer.Deserialize<FakeCampaignSpec>(File.ReadAllText(spec))!;
        return Headless.Run(args, Site(s));
    }

    internal static Headless.Site Site(FakeCampaignSpec s, Host? host = null) => new()
    {
        Host = host ?? new Host(s), ProgressSeconds = s.Progress, Timeout = s.Timeout, Cancelled = () => s.CancelFile != "" && File.Exists(s.CancelFile), ReadSeconds = 20, ExportSeconds = 60, Attach = true,
    };

    static DiskSelfTest.SimDisk Sim(FakeDisk d) => new(d.Number, d.Serial, d.Letter);
    /// Repère fictif d'une carte, de la forme des vrais.
    public static string CardId(string name) => GpuDevice.Digest("u", name);

    internal class Host(FakeCampaignSpec s) : DiskSelfTest.SimHost(s.Dir, [.. s.Disks.Select(Sim)])
    {
        int _n;
        public string Runs => Path.Combine(s.Dir, "processus.txt");
        public override SystemInfo ReadSystem() => new() { Cpu = "Processeur fictif", Disks = [.. s.Disks.Select(d => Sim(d).Info)] };
        public override Task<(List<GpuDevice> Cards, string Note)> CardsAsync() => Task.FromResult((s.Cards.Select(n => new GpuDevice { Id = CardId(n), Name = n, Vendor = "Fictif", OpenCl = "OpenCL 3.0", Kind = "dédiée", Reliable = true, GlobalBytes = 8L << 30 }).ToList(), s.Cards.Count == 0 ? "OpenCL ne voit aucune carte graphique." : ""));
        public override EventHistory History(DateTime since, List<DiskInfo> disks) => new() { Since = since };
        public override double StopSeconds => 2;
        public override (string File, IReadOnlyList<string> Args) Command(IReadOnlyList<string> args)
        {
            string kind = args[1];
            lock (this) File.AppendAllText(Runs, $"{kind}\t{string.Join(" ", args.Skip(2))}\n");
            if (kind == "disk") return base.Command(args);
            var step = s.Steps.GetValueOrDefault(kind) ?? new FakeStep();
            var fault = TraceSelfTest.Fault();
            var script = new FakeScript
            {
                Compile = 0.05, Confirms = true, Raw = step.Faulty ? TraceSelfTest.Line(fault) : "", DoneAt = step.End is { } e ? DateTime.UtcNow.AddSeconds(e) : null, ExitAt = step.Crash is { } c ? DateTime.UtcNow.AddSeconds(c) : null,
                Final = Final(kind, step), EndCode = step.Faulty ? 2 : 0,
            };
            string file = Path.Combine(s.Dir, $"consigne-{Interlocked.Increment(ref _n)}-{Guid.NewGuid():N}.json");
            File.WriteAllText(file, JsonSerializer.Serialize(new FakeSpec { Script = script }));
            return (Environment.ProcessPath!, ["--faux-worker", file, kind, .. args.Skip(2)]);
        }

        static string Final(string kind, FakeStep step)
        {
            // Un essai qui doit être arrêté, ou qui a trouvé un écart, ne prétend pas avoir tout couvert.
            if (kind == "ram") return new Msg { T = "done", Ram = RamSelfTest.Passed(12, DateTime.Now).Ram }.ToJson();
            var sum = DemoReports.FullCpu(DateTime.Now).Cpu!;
            if (step.Faulty || step.End == null) (sum.Complete, sum.Credit, sum.End, sum.Faults) = (false, 0, "arrêt demandé", step.Faulty ? 1 : 0);
            return new Msg { T = "done", Cpu = sum }.ToJson();
        }
    }
}
