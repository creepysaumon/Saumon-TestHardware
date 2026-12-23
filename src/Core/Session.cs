// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

namespace Saumon.Core;

/// Ce qui compte pour l'onglet « Maintenant » : les tests et les alertes depuis l'ouverture de l'application. Le passé reste dans l'onglet « Historique ».
/// Disks : compteurs cumulatifs relevés au départ, pour ne montrer que leur hausse.
public sealed record Session(DateTime StartUtc, List<DiskBaseline> Disks)
{
    /// Au-delà de ce délai sans test, une nouvelle campagne repart d'un écran vierge même si l'application est restée ouverte.
    public static readonly TimeSpan Idle = TimeSpan.FromHours(12);

    /// Coupure plus ancienne : elle appartient au passé, l'historique la garde.
    public static readonly TimeSpan Recent = TimeSpan.FromHours(24);

    /// interrupted : test coupé par un arrêt du PC ou de l'application, retrouvé à l'ouverture. Sa campagne reste la session en cours : c'est elle que l'utilisateur vient de lancer.
    public static Session Open(DateTime nowUtc, IEnumerable<DiskInfo> disks, TestResult? interrupted = null)
    {
        var now = Period.ToUtc(nowUtc);
        bool recent = interrupted != null && now - Period.ToUtc(interrupted.Start).AddSeconds(interrupted.Seconds) <= Recent;
        var start = !recent ? now : Period.ToUtc(interrupted!.Campaign ?? interrupted.Start).AddSeconds(-1);
        return new(start < now ? start : now, disks.Select(d => new DiskBaseline(d.Key, d.Serial, d.Nvme?.MediaErrors)).ToList());
    }

    public bool Has(DateTime t) => Period.ToUtc(t) > StartUtc;
    public List<TestResult> Of(IEnumerable<TestResult> results) => results.Where(r => Has(r.Start)).ToList();

    /// Session à utiliser pour une campagne lancée maintenant.
    public Session ForCampaign(DateTime nowUtc, IEnumerable<TestResult> results, IEnumerable<DiskInfo> disks)
    {
        var mine = Of(results);
        return mine.Count > 0 && Period.ToUtc(nowUtc) - mine.Max(r => Period.ToUtc(r.Start).AddSeconds(r.Seconds)) > Idle ? Open(nowUtc, disks) : this;
    }

    internal Period AsPeriod(DateTime nowUtc) => Period.Resolve(new PeriodFile { Resets = [new ResetEntry { Id = "session", At = StartUtc, Disks = Disks }] }, PeriodState.Active, nowUtc);
}
