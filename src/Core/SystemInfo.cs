// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Saumon.Core;

/// Compteurs de fiabilité donnés par Windows (MSFT_StorageReliabilityCounter), souvent réservés à l'administrateur. Null : inconnu.
public sealed record Reliability(int? TemperatureC, byte? WearPct, ulong? ReadErrors, ulong? WriteErrors, ulong? PowerOnHours);

public sealed record DiskInfo(int Number, string Model, string Firmware, long Size, string Letters, string TestPath, int ScsiPort, int? Health, Native.NvmeHealth? Nvme, string Serial = "")
{
    /// Le numéro Windows peut changer d'un démarrage à l'autre : le numéro de série garde le bon historique au bon disque.
    public string Key => Serial == "" ? $"disk:{Number}" : $"disk:{Serial}";
    public string Title => $"{Model} ({(Letters == "" ? "sans lettre" : string.Join(" ", Letters.Select(l => l + ":")))})";
    /// Bus déclaré par Windows (STORAGE_BUS_TYPE) ; -1 inconnu.
    public int Bus { get; init; } = -1;
    /// SSD, HDD ou inconnu. Un bus SATA peut servir l'un ou l'autre ; le format M.2 ne dit rien du protocole.
    public string Media { get; init; } = "inconnu";
    /// Faux : seul l'état est consultable (pas de volume, cible ambiguë, volume réparti…). Untestable dit pourquoi.
    public bool Testable { get; init; } = true;
    public string Untestable { get; init; } = "";
    /// Limite du rapprochement volume ↔ disque ↔ contrôleur ; vide si le rapprochement est sûr.
    public string Mapping { get; init; } = "";
    public Reliability? Counters { get; init; }
    /// Raison des informations de santé absentes (couche observée, droit refusé…).
    public string HealthNote { get; init; } = "";
    /// Identifiant Plug and Play du disque, pour la topologie (jamais affiché tel quel).
    public string Pnp { get; init; } = "";
    /// Première installation de ce disque sur ce Windows (temps universel) ; null : inconnue.
    public DateTime? FirstSeen { get; init; }
    /// Identité qui survit à un redémarrage. Sinon la clé n'est qu'un rang donné par Windows, valable jusqu'au suivant.
    public bool Stable => Serial != "";

    public string BusName => Bus switch
    {
        1 => "SCSI", 3 => "ATA", 7 => "USB", 8 => "RAID", 10 => "SAS", 11 => "SATA", 12 => "SD", 13 => "MMC", 16 => "espace de stockage", 17 => "NVMe", 18 => "SCM", 19 => "UFS",
        _ => "inconnu",
    };
    public bool IsSsd => Media == "SSD" || Bus == 17;
}

public sealed class SystemInfo
{
    public string Cpu { get; internal set; } = "";
    public int CpuFamily { get; internal set; }
    public int CpuModel { get; internal set; }
    public uint Microcode { get; internal set; }
    public int BaseMhz { get; private set; }
    public List<CoreInfo> Cores { get; internal set; } = [];
    public string Board { get; internal set; } = "";
    public string Bios { get; internal set; } = "";
    public ulong RamBytes { get; private set; }
    public string Ram { get; internal set; } = "";
    public List<string> Gpus { get; private set; } = [];
    public List<DiskInfo> Disks { get; set; } = [];
    /// Arbre Plug and Play lu passivement (topologie des liaisons) ; vide s'il est illisible.
    public List<DevNode> Devices { get; set; } = [];
    /// Cartes vues par le processus d'inventaire OpenCL et DXGI ; null tant qu'il n'a pas répondu.
    public List<GpuDevice>? GpuCards { get; set; }
    public string GpuNote { get; set; } = "";
    /// Démarrage de Windows, en temps universel ; null dans un inventaire simulé, où les numéros de disque ne changent pas.
    public DateTime? Boot { get; set; }
    public string Windows { get; internal set; } = "";
    public bool IsAdmin { get; private set; }

    /// Révision de la carte mère, quand le fabricant l'a vraiment renseignée.
    static string Revision(string? v) => (v ?? "").Trim() is { Length: > 0 } r && !Regex.IsMatch(r, @"default|o\.e\.m|not applicable|to be filled|^x\.x$|^0+$", RegexOptions.IgnoreCase) ? $", révision {r}" : "";

    /// Carte mère et BIOS pour l'inventaire passif, lus dans le registre de Windows. L'âge d'un BIOS n'est pas un défaut.
    public static string BoardLine()
    {
        using var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
        string V(string name) => (k?.GetValue(name) as string ?? "").Trim();
        return BoardLine($"{V("BaseBoardManufacturer")} {V("BaseBoardProduct")}".Trim() + Revision(V("BaseBoardVersion")), V("BIOSVersion") + (V("BIOSReleaseDate") is { Length: > 0 } d ? $" (date du fabricant, mois/jour/année : {d})" : ""));
    }
    public static string BoardLine(string board, string bios) => $"Carte mère : {(board == "" ? "non renseignée" : board)}, BIOS {(bios == "" ? "non renseigné" : bios)} ; l'âge d'un BIOS n'est pas un défaut à lui seul";

    public static SystemInfo Read()
    {
        // Topologie illisible : l'application s'ouvre quand même, le test processeur dira qu'il ne peut rien conclure.
        List<CoreInfo> cores;
        try { cores = Native.Cores(); } catch (Exception e) when (e is InvalidDataException or System.ComponentModel.Win32Exception) { cores = []; }
        var s = new SystemInfo { Cores = cores, RamBytes = Native.Memory().TotalPhys, IsAdmin = Environment.IsPrivilegedProcess, Boot = DateTime.UtcNow.AddMilliseconds(-Environment.TickCount64) };
        s.Devices = Topology.Read();
        using (var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
        {
            s.Cpu = (k?.GetValue("ProcessorNameString") as string ?? "Processeur").Trim();
            s.BaseMhz = k?.GetValue("~MHz") as int? ?? 0;
            var m = Regex.Match(k?.GetValue("Identifier") as string ?? "", @"Family (\d+) Model (\d+)");
            if (m.Success) { s.CpuFamily = int.Parse(m.Groups[1].Value); s.CpuModel = int.Parse(m.Groups[2].Value); }
            // Selon la version de Windows, la révision occupe les 4 premiers octets ou les 4 derniers de 8.
            if (k?.GetValue("Update Revision") is byte[] { Length: >= 4 } rev)
            {
                s.Microcode = BitConverter.ToUInt32(rev, 0);
                if (s.Microcode == 0 && rev.Length >= 8) s.Microcode = BitConverter.ToUInt32(rev, 4);
            }
        }
        s.Windows = $"{Environment.OSVersion.Version}";
        foreach (var o in Query("SELECT Manufacturer,Product,Version FROM Win32_BaseBoard")) s.Board = $"{o["Manufacturer"]} {o["Product"]}".Trim() + Revision(o["Version"] as string);
        foreach (var o in Query("SELECT SMBIOSBIOSVersion,ReleaseDate FROM Win32_BIOS"))
            s.Bios = $"{o["SMBIOSBIOSVersion"]}" + (o["ReleaseDate"] is string { Length: >= 8 } d ? $" du {d[6..8]}/{d[4..6]}/{d[..4]}" : "");
        s.Ram = string.Join(", ", Query("SELECT Manufacturer,PartNumber,Capacity,ConfiguredClockSpeed FROM Win32_PhysicalMemory")
            .GroupBy(o => $"{Convert.ToUInt64(o["Capacity"] ?? 0UL) >> 30} Go {o["Manufacturer"]} {o["PartNumber"]}".Trim() + $" à {o["ConfiguredClockSpeed"]} MT/s")
            .Select(g => $"{g.Count()} × {g.Key}"));
        s.Gpus = Query("SELECT Name,DriverVersion,PNPDeviceID FROM Win32_VideoController")
            .Where(o => (o["PNPDeviceID"] as string ?? "").StartsWith("PCI")).Select(o => $"{o["Name"]} (pilote {o["DriverVersion"]})").ToList();
        var installed = s.Devices.Where(n => n.Installed != null).GroupBy(n => n.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Installed, StringComparer.OrdinalIgnoreCase);
        s.Disks = [.. ReadDisks().Select(d => d with { FirstSeen = installed.GetValueOrDefault(d.Pnp) })];
        return s;
    }

    /// Volume vu par Windows : lettre, espace libre, disque annoncé, étendues physiques.
    public sealed record VolumeProbe(char Letter, long Free, Native.DiskId? Id, List<(int Disk, long Offset, long Length)>? Extents);
    /// Disque physique vu par Windows : identité, port, taille, identifiant Plug and Play, type de média, santé et bus déclarés (null : inconnu).
    public sealed record PhysicalProbe(int Number, Native.DiskId? Id, int Port, long Size, string Pnp, int? MediaType, int? Health, int? Bus);

    /// État des SSD relu maintenant : une hausse d'erreurs ou une alerte apparue pendant les tests doit se voir. Illisible : l'état précédent reste.
    public void RefreshHealth(Func<DiskInfo, Native.NvmeHealth?> read) => Disks = Disks.Select(d => read(d) is { } n ? d with { Nvme = n } : d).ToList();

    /// État de santé déclaré maintenant par Windows pour un disque ; null s'il est inconnu.
    public static int? HealthNow(int disk)
    {
        foreach (var o in Query("SELECT DeviceId,HealthStatus FROM MSFT_PhysicalDisk", @"root\Microsoft\Windows\Storage"))
            if (o["DeviceId"] as string == disk.ToString(CultureInfo.InvariantCulture) && o["HealthStatus"] is { } h) return HealthOf(new Dictionary<int, int> { [disk] = Convert.ToInt32(h) }, disk);
        return null;
    }

    static List<DiskInfo> ReadDisks()
    {
        var vols = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
            .Select(d => new VolumeProbe(d.Name[0], d.AvailableFreeSpace, Native.DiskOfVolume(d.Name[0]), Native.Extents(d.Name[0]))).ToList();
        var msft = Query("SELECT DeviceId,HealthStatus,MediaType,BusType FROM MSFT_PhysicalDisk", @"root\Microsoft\Windows\Storage")
            .Where(o => int.TryParse(o["DeviceId"] as string, out _)).GroupBy(o => int.Parse((string)o["DeviceId"])).ToDictionary(g => g.Key, g => g.First());
        int? Int(ManagementObject? o, string p) { try { return o?[p] is { } v ? Convert.ToInt32(v) : null; } catch (ManagementException) { return null; } }
        var health = msft.Where(kv => Int(kv.Value, "HealthStatus") != null).ToDictionary(kv => kv.Key, kv => Int(kv.Value, "HealthStatus")!.Value);
        var phys = Query("SELECT Index,SCSIPort,Size,PNPDeviceID FROM Win32_DiskDrive").Select(o =>
        {
            int n = Convert.ToInt32(o["Index"]);
            var m = msft.GetValueOrDefault(n);
            return new PhysicalProbe(n, Native.DiskOfPhysical(n), Convert.ToInt32(o["SCSIPort"] ?? -1), Convert.ToInt64(o["Size"] ?? 0L), o["PNPDeviceID"] as string ?? "",
                Int(m, "MediaType"), HealthOf(health, n), Int(m, "BusType"));
        }).ToList();
        var counters = Query("SELECT DeviceId,Temperature,Wear,ReadErrorsUncorrected,WriteErrorsUncorrected,PowerOnHours FROM MSFT_StorageReliabilityCounter", @"root\Microsoft\Windows\Storage")
            .Where(o => int.TryParse(o["DeviceId"] as string, out _)).GroupBy(o => int.Parse((string)o["DeviceId"])).ToDictionary(g => g.Key, g => g.First());
        Reliability? Counters(int n)
        {
            if (!counters.TryGetValue(n, out var o)) return null;
            ulong? U(string p) { try { return o[p] is { } v ? Convert.ToUInt64(v) : null; } catch (ManagementException) { return null; } }
            // Zéro est une valeur possible mais aussi le remplissage d'un champ non fourni : une température nulle est tenue pour inconnue.
            return new Reliability(U("Temperature") is { } t and > 0 and < 150 ? (int)t : null, U("Wear") is { } w and <= 255 ? (byte)w : null, U("ReadErrorsUncorrected"), U("WriteErrorsUncorrected"), U("PowerOnHours"));
        }
        return Merge(vols, phys, Native.ReadNvmeHealth, Counters, Environment.IsPrivilegedProcess);
    }

    /// Rapproche volumes, disques physiques et santé. Un rapprochement multiple ou incertain limite la portée du verdict et refuse le test ciblé.
    public static List<DiskInfo> Merge(IEnumerable<VolumeProbe> volumes, IEnumerable<PhysicalProbe> physical, Func<int, Native.NvmeHealth?> nvme, Func<int, Reliability?> reliability, bool admin)
    {
        var phys = physical.GroupBy(p => p.Number).ToDictionary(g => g.Key, g => g.First());
        var notes = new Dictionary<int, List<string>>();
        void Note(int disk, string t) => (notes.TryGetValue(disk, out var l) ? l : notes[disk] = []).Add(t);
        var attached = new Dictionary<int, List<VolumeProbe>>();
        foreach (var v in volumes)
        {
            if (v.Id is not { } id) continue; // volume dont le disque n'est pas identifiable : ignoré plutôt que deviné
            var disks = v.Extents?.Select(e => e.Disk).Distinct().ToList();
            if (disks is { Count: > 1 })
            {
                foreach (int d in disks) Note(d, $"le volume {v.Letter}: est réparti sur plusieurs disques : test ciblé refusé, verdict limité au volume");
                continue;
            }
            if (disks is [int only] && only != id.Number) { Note(id.Number, $"le volume {v.Letter}: est annoncé sur deux disques différents selon la source : test ciblé refusé"); continue; }
            (attached.TryGetValue(id.Number, out var l) ? l : attached[id.Number] = []).Add(v);
        }
        var numbers = phys.Keys.Union(attached.Keys).Order().ToList();
        var ids = numbers.ToDictionary(n => n, n => phys.GetValueOrDefault(n)?.Id ?? attached.GetValueOrDefault(n)?[0].Id);
        var serials = ids.Values.Where(i => i is { Serial: not "" }).GroupBy(i => i!.Serial).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        var list = new List<DiskInfo>();
        foreach (int n in numbers)
        {
            var p = phys.GetValueOrDefault(n);
            var id = ids[n];
            int bus = p?.Bus ?? id?.BusType ?? -1;
            string model = id?.Model is { Length: > 0 } m ? m : "Disque";
            if (bus is 14 or 15 || model.Contains("Virtual", StringComparison.OrdinalIgnoreCase)) continue; // disques virtuels exclus
            string serial = id?.Serial ?? "";
            if (serials.Contains(serial)) { Note(n, "deux disques annoncent le même numéro de série : identité suivie par le numéro Windows, qui peut changer"); serial = ""; }
            else if (serial != "" && Identity.Filler(serial)) { Note(n, "numéro de série de remplissage, commun à d'autres disques : identité suivie par le numéro Windows, qui peut changer"); serial = ""; }
            else if (serial == "") Note(n, "numéro de série absent : identité suivie par le numéro Windows, qui peut changer");
            var vols = attached.GetValueOrDefault(n) ?? [];
            string letters = string.Concat(vols.Select(v => v.Letter).Order());
            string media = p?.MediaType switch { 4 or 5 => "SSD", 3 => "HDD", _ => bus == 17 ? "SSD" : "inconnu" };
            if (bus == 8) Note(n, "contrôleur RAID ou VMD : le support physique derrière ce volume n'est pas identifié, verdict limité au volume et au contrôleur");
            if (bus == 16) Note(n, "espace de stockage : verdict limité au volume");
            if (bus == 7) Note(n, "pont USB : la santé du support est souvent masquée par le pont");
            var health = new List<string>();
            var nv = media == "HDD" ? null : nvme(n);
            if (nv == null && bus == 17) health.Add("journal de santé NVMe illisible (accès refusé ou pilote)");
            if (nv == null && bus is 7 or 8) health.Add("santé masquée par le pont ou le contrôleur");
            var rel = reliability(n);
            if (rel == null && bus != 17) health.Add("compteurs de fiabilité de Windows indisponibles" + (admin ? "" : " (souvent réservés à l'administrateur)"));
            if (p?.Health == null) health.Add("état de santé non déclaré par Windows");
            bool hasVolume = vols.Count > 0;
            string untestable = !hasVolume ? "aucun volume avec une lettre sur ce disque : seul l'état est consultable"
                : notes.GetValueOrDefault(n)?.FirstOrDefault(t => t.Contains("refusé")) is { } refused ? refused : "";
            list.Add(new DiskInfo(n, model, id?.Firmware ?? "", p?.Size ?? 0, letters, hasVolume ? vols.MaxBy(v => v.Free)!.Letter + @":\" : "", p?.Port ?? -1, p?.Health, nv, serial)
            {
                Bus = bus, Media = media, Testable = untestable == "", Untestable = untestable, Mapping = string.Join(" ; ", notes.GetValueOrDefault(n) ?? []),
                Counters = media == "HDD" && rel != null ? rel with { WearPct = null } : rel, HealthNote = string.Join(" ; ", health), Pnp = p?.Pnp ?? "",
            });
        }
        return list;
    }

    /// État de santé déclaré par Windows (MSFT_PhysicalDisk.HealthStatus : 0 sain, 1 avertissement, 2 mauvais). Absent ou « inconnu » (5) : null, jamais « sain ».
    public static int? HealthOf(IReadOnlyDictionary<int, int> health, int disk) => health.TryGetValue(disk, out int h) && h is 0 or 1 or 2 ? h : null;

    static List<ManagementObject> Query(string q, string scope = @"root\cimv2")
    {
        try { using var s = new ManagementObjectSearcher(scope, q); return s.Get().Cast<ManagementObject>().ToList(); }
        catch (Exception e) when (e is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException) { return []; }
    }
}

/// Mesures en direct des cartes NVIDIA (nvidia-smi est installé avec le pilote). Une valeur absente, illisible ou ambiguë reste nulle : jamais 0 par substitution.
public sealed record GpuInfo(string Name, string Id, int? TemperatureC, double? Watts, int? Mhz, int? LoadPct, ulong? FreeBytes)
{
    /// target : repère local de la carte voulue (UUID haché) ; null pour la première. Toute l'opération est bornée dans le temps.
    public static GpuInfo? Read(string? target = null, int timeoutMs = 4000)
    {
        string exe = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
        if (!File.Exists(exe)) return null;
        try
        {
            var psi = new ProcessStartInfo(exe, "--query-gpu=uuid,name,temperature.gpu,power.draw,clocks.gr,utilization.gpu,memory.free --format=csv,noheader,nounits")
            { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
            using var p = Process.Start(psi)!;
            var read = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs)) { try { p.Kill(true); } catch (InvalidOperationException) { } return null; }
            return read.Wait(1000) ? Parse(read.Result, target) : null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return null; } // pas de carte NVIDIA, ou outil inutilisable
    }

    public static GpuInfo? Parse(string text, string? target)
    {
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = line.Split(',', StringSplitOptions.TrimEntries);
            if (f.Length < 7 || !f[0].StartsWith("GPU-", StringComparison.OrdinalIgnoreCase)) continue;
            string id = GpuDevice.Digest("u", f[0][4..].Replace("-", "").ToUpperInvariant());
            if (target != null && id != target) continue;
            double? N(int i) => double.TryParse(f[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) && v >= 0 ? v : null;
            // 0 °C ou plus de 150 °C : relevé impossible, donc inconnu, jamais affiché comme une mesure.
            return new GpuInfo(f[1], id, N(2) is > 0 and < 150 ? (int?)N(2) : null, N(3), (int?)N(4), (int?)N(5), N(6) is { } mb ? (ulong)mb << 20 : null);
        }
        return null;
    }
}
