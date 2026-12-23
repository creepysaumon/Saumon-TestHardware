// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using Saumon.Core;
using Saumon.Workers;

namespace Saumon;

static partial class BoardSelfTest
{
    /// Parcours carte mère d'une campagne simulée : horloge simulée, chemins simulés, et vrai test disque sur support simulé.
    internal sealed class CampaignLauncher(Func<FakeSpec> spec, Action<string, string> launched) : IBoardLauncher
    {
        readonly SimClock _clock = new();
        public IBoardClock Clock => _clock;
        public DiskSummary? DiskDone { get; private set; }
        public int DiskFinals { get; private set; }
        public IBoardWorker Start(string kind, string args, int seconds)
        {
            launched(kind, args);
            var script = new Script();
            if (kind == "disk")
            {
                var (sum, _, lines) = FakeWorker.Disk(spec(), [$"seconds={seconds}", .. TestRunner.Split(args)], null);
                DiskDone = sum;
                DiskFinals = lines.Count(l => Msg.Parse(l) is { T: "done" });
                if (sum == null) script = new Script(ExitAt: 0, Refusal: lines.Select(Msg.Parse).LastOrDefault(m => m?.T == "skip")?.Text ?? "refus");
            }
            return new SimLauncher(_clock, _ => script).Start(kind, args, seconds);
        }
    }
}
