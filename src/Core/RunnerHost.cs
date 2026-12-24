// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Diagnostics;
using Saumon.Workers;

namespace Saumon.Core;

/// Tout ce que l'application demande au système pour préparer, lancer et surveiller un essai.
/// La recette le remplace en entier : aucun disque, journal, périphérique ni moteur réel n'est alors touché.
public class RunnerHost
{
    public static readonly RunnerHost Real = new();

    public virtual Native.DiskId? DiskOfVolume(string root) => root.Length > 0 ? Native.DiskOfVolume(root[0]) : null;
    public virtual Native.DiskId? DiskOfPhysical(int number) => Native.DiskOfPhysical(number);
    public virtual Native.NvmeHealth? Health(DiskInfo d) => DiskSafety.Health(d);

    /// Empreinte du volume derrière cette racine ; null s'il n'est pas identifiable (aucune écriture n'est alors autorisée).
    public virtual string? VolumeTag(string root)
    {
        try { return DiskSession.Identify(root).Digest; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    /// Octets libres pour l'utilisateur, ou null si l'espace est illisible : une valeur inconnue n'autorise rien.
    public virtual long? Free(string root)
    {
        try { return new DriveInfo(root).AvailableFreeSpace; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    public virtual long Reserve(string root) => DiskArgs.ReserveFor(root);
    public virtual string? CheckFolder(string root, string folder) => DiskSession.CheckFolder(root, folder);
    public virtual bool Present(string root) => Directory.Exists(root);
    public virtual string? PathTag(DiskInfo d) => Topology.PathTag(Topology.Read(), d);
    public virtual List<DevNode> Devices() => Topology.Read();
    public virtual string BoardLine() => SystemInfo.BoardLine();
    public virtual EventHistory Events(DateTime since, List<DiskInfo> disks) => EventHistory.Read(since, disks);
    /// Windows met un instant à écrire son journal après un incident.
    public virtual int JournalDelayMs => 500;
    /// Délai laissé à un processus de test pour répondre à la demande d'arrêt de l'utilisateur. Long : arrêter de force un calcul de carte graphique peut faire redémarrer son pilote.
    public virtual double StopSeconds => 30;

    /// Moment où une partie de l'historique des essais a été perdue de vue ; null : rien ne manque.
    public virtual DateTime? HistoryLost => Store.HistoryLostAt;

    /// Ouverture de la fenêtre : composants, cartes graphiques, journaux de Windows, fichiers d'essai laissés par un arrêt brutal.
    public virtual SystemInfo ReadSystem() => SystemInfo.Read();
    public virtual Task<(List<GpuDevice> Cards, string Note)> CardsAsync() => TestRunner.InventoryAsync();
    public virtual EventHistory History(DateTime since, List<DiskInfo> disks) => EventHistory.Read(since, disks, programs: true);
    public virtual DiskSession.CleanReport CleanLeftovers() => DiskTest.CleanLeftovers();

    /// Outil de Windows, page ou dossier ouvert par un bouton de conseil.
    public virtual System.Diagnostics.Process? Open(System.Diagnostics.ProcessStartInfo what) => System.Diagnostics.Process.Start(what);

    /// Programme et arguments d'un processus de test.
    public virtual (string File, IReadOnlyList<string> Args) Command(IReadOnlyList<string> args) => (Environment.ProcessPath!, args);
    public virtual IBoardClock BoardClock(CancellationToken stop) => new TestRunner.RealClock(stop);
    public virtual IBoardLauncher BoardLauncher(Action<Msg> forward) => new TestRunner.ProcessLauncher(this, forward);
}
