// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using Microsoft.Win32.SafeHandles;

namespace Saumon;

/// Cœur physique vu par Windows. Index sert à la grille et au test mémoire ; seul le couple groupe + bit local désigne un processeur logique.
public sealed record CoreInfo(int Index, byte Efficiency, ushort Group, ulong Mask)
{
    /// Vide sur un processeur homogène, « P » ou « E » sur un hybride Intel à deux classes, sinon « classe n » telle que Windows la donne.
    public string Class { get; init; } = "";
    public string Label => Class == "" ? $"Cœur {Index}" : $"Cœur {Index} ({Class})";
    public string Short => Class is "P" or "E" ? Class + Index : Class == "" ? $"{Index}" : $"{Index} c{Efficiency}";

    /// Processeurs logiques du cœur, dans l'ordre des bits du masque (qui peut être troué).
    public List<CpuTarget> Targets()
    {
        var l = new List<CpuTarget>();
        for (ulong m = Mask; m != 0; m &= m - 1) l.Add(new CpuTarget(this, System.Numerics.BitOperations.TrailingZeroCount(m), l.Count));
        return l;
    }
}

/// Processeur logique précis : bit local dans le groupe Windows, rang parmi les frères SMT du cœur.
public sealed record CpuTarget(CoreInfo Core, int Logical, int Rank)
{
    public string Label => $"{Core.Label}, CPU {Logical}" + (Core.Group > 0 ? $" du groupe {Core.Group}" : "");
    public string Id => $"{Core.Group}:{Logical}";
}

public static unsafe partial class Native
{
    [StructLayout(LayoutKind.Sequential)]
    struct ProcessorNumber { public ushort Group; public byte Number, Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    struct GROUP_AFFINITY { public ulong Mask; public ushort Group, R0, R1, R2; }

    [StructLayout(LayoutKind.Sequential)]
    public struct MEMORYSTATUSEX
    {
        public uint Length, Load;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtended;
    }

    [LibraryImport("kernel32", SetLastError = true)] private static partial int SetThreadGroupAffinity(nint thread, GROUP_AFFINITY* a, nint prev);
    [LibraryImport("kernel32")] private static partial nint GetCurrentThread();
    [LibraryImport("kernel32")] private static partial void GetCurrentProcessorNumberEx(ProcessorNumber* n);
    [LibraryImport("winmm", EntryPoint = "timeBeginPeriod")] public static partial uint TimerPeriod(uint ms);
    [LibraryImport("kernel32", SetLastError = true)] private static partial int GetLogicalProcessorInformationEx(int rel, byte* buf, uint* len);
    [LibraryImport("kernel32", SetLastError = true)] private static partial int GlobalMemoryStatusEx(MEMORYSTATUSEX* m);
    [LibraryImport("kernel32", SetLastError = true)] public static partial void* VirtualAlloc(void* addr, nuint size, uint type, uint protect);
    [LibraryImport("kernel32", SetLastError = true)] public static partial int VirtualLock(void* addr, nuint size);
    [LibraryImport("kernel32", SetLastError = true)] public static partial int SetProcessWorkingSetSize(nint proc, nint min, nint max);
    [LibraryImport("kernel32", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint sec, uint disp, uint flags, nint template);
    [LibraryImport("kernel32", SetLastError = true)]
    private static partial int DeviceIoControl(SafeFileHandle h, uint code, void* inBuf, int inLen, void* outBuf, int outLen, int* ret, nint ov);
    [LibraryImport("kernel32")] public static partial uint SetErrorMode(uint mode);
    [LibraryImport("kernel32")] public static partial uint SetThreadExecutionState(uint flags);

    public static MEMORYSTATUSEX Memory()
    {
        var m = new MEMORYSTATUSEX { Length = (uint)sizeof(MEMORYSTATUSEX) };
        if (GlobalMemoryStatusEx(&m) == 0) throw new System.ComponentModel.Win32Exception();
        return m;
    }

    public static bool Pin(CoreInfo core, bool firstThreadOnly)
        => Pin(core.Group, firstThreadOnly ? core.Mask & (~core.Mask + 1) : core.Mask);

    public static bool Pin(ushort group, ulong mask) => TryPin(group, mask) == 0;

    /// 0 si Windows accepte le placement du fil courant, sinon le code d'erreur Win32.
    public static int TryPin(ushort group, ulong mask)
    {
        var a = new GROUP_AFFINITY { Group = group, Mask = mask };
        return SetThreadGroupAffinity(GetCurrentThread(), &a, 0) != 0 ? 0 : Math.Max(1, Marshal.GetLastPInvokeError());
    }

    /// Processeur logique qui exécute réellement le fil courant.
    public static (ushort Group, int Logical) CurrentProcessor()
    {
        ProcessorNumber n;
        GetCurrentProcessorNumberEx(&n);
        return (n.Group, n.Number);
    }

    /// Cœurs physiques, avec leur classe d'efficacité sur les processeurs hétérogènes.
    public static List<CoreInfo> Cores()
    {
        uint len = 0;
        GetLogicalProcessorInformationEx(0, null, &len);
        var buf = new byte[len];
        fixed (byte* p = buf)
            if (GetLogicalProcessorInformationEx(0, p, &len) == 0) throw new System.ComponentModel.Win32Exception();
        // Bit « hybride » d'Intel : sans lui, rien ne justifie d'appeler P et E deux classes d'efficacité.
        bool hybrid = X86Base.CpuId(0, 0).Eax >= 7 && X86Base.CpuId(0, 0).Ebx == 0x756E6547 && (X86Base.CpuId(7, 0).Edx >> 15 & 1) != 0;
        return ParseCores(buf.AsSpan(0, (int)len), hybrid);
    }

    /// Lit une liste SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX de relations « cœur ». Refuse toute donnée incohérente.
    public static List<CoreInfo> ParseCores(ReadOnlySpan<byte> b, bool hybrid)
    {
        var raw = new List<(byte Eff, ushort Group, ulong Mask)>();
        var used = new Dictionary<ushort, ulong>();
        while (b.Length > 0)
        {
            int size = b.Length >= 48 ? BinaryPrimitives.ReadInt32LittleEndian(b[4..]) : 0;
            if (size < 48 || size > b.Length || BinaryPrimitives.ReadInt32LittleEndian(b) != 0 || BinaryPrimitives.ReadUInt16LittleEndian(b[30..]) != 1)
                throw new InvalidDataException("Windows décrit les cœurs du processeur de façon incohérente.");
            ulong mask = BinaryPrimitives.ReadUInt64LittleEndian(b[32..]);
            ushort group = BinaryPrimitives.ReadUInt16LittleEndian(b[40..]);
            if (mask == 0 || (used.GetValueOrDefault(group) & mask) != 0) throw new InvalidDataException("Windows décrit un cœur sans processeur logique, ou deux fois le même.");
            used[group] = used.GetValueOrDefault(group) | mask;
            raw.Add((b[9], group, mask));
            b = b[size..];
        }
        if (raw.Count == 0) throw new InvalidDataException("Windows ne décrit aucun cœur de processeur.");
        var classes = raw.Select(r => r.Eff).Distinct().Order().ToList();
        string Name(byte eff) => classes.Count == 1 ? "" : classes.Count == 2 && hybrid ? (eff == classes[1] ? "P" : "E") : $"classe {eff}";
        return raw.Select((r, i) => new CoreInfo(i, r.Eff, r.Group, r.Mask) { Class = Name(r.Eff) }).ToList();
    }

    public sealed record DiskId(int Number, string Model, string Firmware, int BusType, string Serial);

    /// Disque physique portant un volume. Ne demande aucun droit particulier.
    public static DiskId? DiskOfVolume(char letter)
    {
        using var h = CreateFile($@"\\.\{letter}:", 0, 3, 0, 3, 0, 0);
        if (h.IsInvalid) return null;
        int ret;
        int* num = stackalloc int[3];
        if (DeviceIoControl(h, 0x2D1080, null, 0, num, 12, &ret, 0) == 0) return null; // GET_DEVICE_NUMBER
        int* query = stackalloc int[3];
        query[0] = query[1] = query[2] = 0; // StorageDeviceProperty
        byte* d = stackalloc byte[1024];
        new Span<byte>(d, 1024).Clear();
        if (DeviceIoControl(h, 0x2D1400, query, 12, d, 1024, &ret, 0) == 0) return null;
        return new DiskId(num[1], (Text(d, 12) + " " + Text(d, 16)).Trim(), Text(d, 20), *(int*)(d + 28), Text(d, 24));

        static string Text(byte* d, int field)
        {
            int o = *(int*)(d + field);
            return o is > 0 and < 1024 ? (Marshal.PtrToStringAnsi((nint)(d + o)) ?? "").Trim() : "";
        }
    }

    public sealed record NvmeHealth(byte CriticalWarning, int TemperatureC, byte SparePct, byte SpareThreshold, byte UsedPct,
        ulong UnsafeShutdowns, ulong MediaErrors, ulong PowerOnHours);

    /// Journal de santé NVMe (page 0x02). Renvoie null si le disque n'est pas NVMe ou si l'accès est refusé.
    public static NvmeHealth? ReadNvmeHealth(int disk)
    {
        const int header = 8, proto = 40, total = header + proto + 512;
        byte* b = stackalloc byte[total];
        foreach (uint access in (uint[])[0xC0000000, 0])
        {
            using var h = CreateFile($@"\\.\PhysicalDrive{disk}", access, 3, 0, 3, 0, 0);
            if (h.IsInvalid) continue;
            new Span<byte>(b, total).Clear();
            int* q = (int*)b;
            q[0] = 50; q[1] = 0;            // StorageDeviceProtocolSpecificProperty, requête standard
            q[2] = 3; q[3] = 2; q[4] = 2;   // NVMe, page de journal, SMART / Health
            q[6] = proto; q[7] = 512;
            int ret;
            if (DeviceIoControl(h, 0x2D1400, b, total, b, total, &ret, 0) == 0 || ret < total) continue;
            byte* s = b + header + proto;
            int temp = s[1] | s[2] << 8;
            if (temp == 0) continue;
            return new NvmeHealth(s[0], temp - 273, s[3], s[4], s[5], *(ulong*)(s + 144), *(ulong*)(s + 160), *(ulong*)(s + 128));
        }
        return null;
    }
}
