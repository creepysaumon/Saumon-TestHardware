// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Saumon.Core;

public sealed record DiskInfo(int Number, string Model, string Firmware, long Size, string Letters, string TestPath, int ScsiPort, int Health, Native.NvmeHealth? Nvme, string Serial = "")
{
    /// Le numéro Windows peut changer d'un démarrage à l'autre : le numéro de série garde le bon historique au bon disque.
    public string Key => Serial == "" ? $"disk:{Number}" : $"disk:{Serial}";
    public string Title => $"{Model} ({string.Join(" ", Letters.Select(l => l + ":"))})";
}

public sealed class SystemInfo
{
    public string Cpu { get; internal set; } = "";
    public int CpuFamily { get; private set; }
    public int CpuModel { get; private set; }
    public uint Microcode { get; private set; }
    public int BaseMhz { get; private set; }
    public List<CoreInfo> Cores { get; private set; } = [];
    public string Board { get; internal set; } = "";
    public string Bios { get; internal set; } = "";
    public ulong RamBytes { get; private set; }
    public string Ram { get; internal set; } = "";
    public List<string> Gpus { get; private set; } = [];
    public List<DiskInfo> Disks { get; set; } = [];
    /// Cartes vues par le processus d'inventaire OpenCL et DXGI ; null tant qu'il n'a pas répondu.
    public List<GpuDevice>? GpuCards { get; set; }
    public string GpuNote { get; set; } = "";
    public string Windows { get; internal set; } = "";
    public bool IsAdmin { get; private set; }

    public static SystemInfo Read()
    {
        // Topologie illisible : l'application s'ouvre quand même, le test processeur dira qu'il ne peut rien conclure.
        List<CoreInfo> cores;
        try { cores = Native.Cores(); } catch (Exception e) when (e is InvalidDataException or System.ComponentModel.Win32Exception) { cores = []; }
        var s = new SystemInfo { Cores = cores, RamBytes = Native.Memory().TotalPhys, IsAdmin = Environment.IsPrivilegedProcess };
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
        foreach (var o in Query("SELECT Manufacturer,Product FROM Win32_BaseBoard")) s.Board = $"{o["Manufacturer"]} {o["Product"]}".Trim();
        foreach (var o in Query("SELECT SMBIOSBIOSVersion,ReleaseDate FROM Win32_BIOS"))
            s.Bios = $"{o["SMBIOSBIOSVersion"]}" + (o["ReleaseDate"] is string { Length: >= 8 } d ? $" du {d[6..8]}/{d[4..6]}/{d[..4]}" : "");
        s.Ram = string.Join(", ", Query("SELECT Manufacturer,PartNumber,Capacity,ConfiguredClockSpeed FROM Win32_PhysicalMemory")
            .GroupBy(o => $"{Convert.ToUInt64(o["Capacity"] ?? 0UL) >> 30} Go {o["Manufacturer"]} {o["PartNumber"]}".Trim() + $" à {o["ConfiguredClockSpeed"]} MT/s")
            .Select(g => $"{g.Count()} × {g.Key}"));
        s.Gpus = Query("SELECT Name,DriverVersion,PNPDeviceID FROM Win32_VideoController")
            .Where(o => (o["PNPDeviceID"] as string ?? "").StartsWith("PCI")).Select(o => $"{o["Name"]} (pilote {o["DriverVersion"]})").ToList();
        s.Disks = ReadDisks();
        return s;
    }

    static List<DiskInfo> ReadDisks()
    {
        var wmi = Query("SELECT Index,SCSIPort,Size FROM Win32_DiskDrive").ToDictionary(o => Convert.ToInt32(o["Index"]), o => (Port: Convert.ToInt32(o["SCSIPort"] ?? -1), Size: Convert.ToInt64(o["Size"] ?? 0L)));
        var health = Query("SELECT DeviceId,HealthStatus FROM MSFT_PhysicalDisk", @"root\Microsoft\Windows\Storage")
            .Where(o => int.TryParse(o["DeviceId"] as string, out _)).GroupBy(o => int.Parse((string)o["DeviceId"]))
            .ToDictionary(g => g.Key, g => Convert.ToInt32(g.First()["HealthStatus"] ?? 0));
        return DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
            .Select(d => (Drive: d, Id: Native.DiskOfVolume(d.Name[0])))
            .Where(x => x.Id is { BusType: not (14 or 15) } id && !id.Model.Contains("Virtual", StringComparison.OrdinalIgnoreCase)) // disques virtuels exclus
            .GroupBy(x => x.Id!.Number).OrderBy(g => g.Key)
            .Select(g =>
            {
                var id = g.First().Id!;
                var w = wmi.GetValueOrDefault(g.Key, (Port: -1, Size: 0L));
                return new DiskInfo(g.Key, id.Model, id.Firmware, w.Size, string.Concat(g.Select(x => x.Drive.Name[0])),
                    g.MaxBy(x => x.Drive.AvailableFreeSpace).Drive.Name, w.Port, health.GetValueOrDefault(g.Key), Native.ReadNvmeHealth(g.Key), id.Serial);
            }).ToList();
    }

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
