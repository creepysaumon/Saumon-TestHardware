// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Saumon;

public sealed record CoreInfo(int Index, bool Performance, ushort Group, ulong Mask)
{
    /// Premier processeur logique du cœur.
    public int FirstCpu => Group * 64 + System.Numerics.BitOperations.TrailingZeroCount(Mask);
    public string Label => $"Cœur {Index} ({(Performance ? "P" : "E")}, CPU {FirstCpu})";
}

public static unsafe partial class Native
{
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

    public static bool Pin(ushort group, ulong mask)
    {
        var a = new GROUP_AFFINITY { Group = group, Mask = mask };
        return SetThreadGroupAffinity(GetCurrentThread(), &a, 0) != 0;
    }

    /// Cœurs physiques, avec distinction P / E sur les processeurs hybrides.
    public static List<CoreInfo> Cores()
    {
        uint len = 0;
        GetLogicalProcessorInformationEx(0, null, &len);
        var buf = new byte[len];
        var raw = new List<(byte eff, ushort group, ulong mask)>();
        fixed (byte* p = buf)
        {
            if (GetLogicalProcessorInformationEx(0, p, &len) == 0) throw new System.ComponentModel.Win32Exception();
            for (uint o = 0; o < len; o += *(uint*)(p + o + 4))
            {
                var ga = (GROUP_AFFINITY*)(p + o + 32);
                raw.Add((p[o + 9], ga->Group, ga->Mask));
            }
        }
        byte max = raw.Max(r => r.eff);
        return raw.Select((r, i) => new CoreInfo(i, r.eff == max, r.group, r.mask)).ToList();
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
