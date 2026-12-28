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
    [LibraryImport("kernel32", SetLastError = true)] public static partial int VirtualFree(void* addr, nuint size, uint type);
    [LibraryImport("kernel32", SetLastError = true)] private static partial int GetPhysicallyInstalledSystemMemory(ulong* kb);
    /// Mémoire installée déclarée par la carte mère, en octets ; null si elle ne le dit pas.
    public static long? InstalledMemory() { ulong kb; return GetPhysicallyInstalledSystemMemory(&kb) != 0 && kb is > 0 and < 1UL << 40 ? (long)kb << 10 : null; }
    [LibraryImport("kernel32", SetLastError = true)] public static partial int SetProcessWorkingSetSize(nint proc, nint min, nint max);
    [LibraryImport("kernel32", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint sec, uint disp, uint flags, nint template);
    [LibraryImport("kernel32", SetLastError = true)]
    private static partial int DeviceIoControl(SafeFileHandle h, uint code, void* inBuf, int inLen, void* outBuf, int outLen, int* ret, nint ov);
    [LibraryImport("kernel32")] public static partial uint SetErrorMode(uint mode);
    [LibraryImport("kernel32")] public static partial uint SetThreadExecutionState(uint flags);
    /// Console du programme parent (-1), pour recevoir son Ctrl+C. 0 : il n'en a pas.
    [LibraryImport("kernel32")] public static partial int AttachConsole(int pid);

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

    // Volumes et fichiers : lecture seule, aucun droit particulier.
    [StructLayout(LayoutKind.Sequential, Pack = 4)] // FILETIME n'est aligné que sur 4 octets
    public struct FileInfoByHandle
    {
        public uint Attributes;
        public long Created, Accessed, Written;
        public uint VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        public readonly ulong FileId => (ulong)IndexHigh << 32 | IndexLow;
    }
    [LibraryImport("kernel32", SetLastError = true)] private static partial int GetFileInformationByHandle(SafeFileHandle h, FileInfoByHandle* info);
    [LibraryImport("kernel32", EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true)] private static partial uint GetFinalPathNameByHandle(SafeFileHandle h, char* buf, uint len, uint flags);
    [LibraryImport("kernel32", EntryPoint = "GetVolumeNameForVolumeMountPointW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] private static partial int GetVolumeNameForVolumeMountPoint(string mount, char* buf, uint len);
    [LibraryImport("kernel32", EntryPoint = "GetVolumePathNameW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] private static partial int GetVolumePathName(string path, char* buf, uint len);
    [LibraryImport("kernel32", EntryPoint = "QueryDosDeviceW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] private static partial uint QueryDosDevice(string name, char* buf, uint len);
    [LibraryImport("kernel32", EntryPoint = "GetVolumeInformationByHandleW", SetLastError = true)]
    private static partial int GetVolumeInformationByHandle(SafeFileHandle h, char* name, uint nameLen, uint* serial, uint* maxComp, uint* flags, char* fs, uint fsLen);
    [LibraryImport("kernel32", SetLastError = true)] private static partial int SetFileInformationByHandle(SafeFileHandle h, int infoClass, void* info, uint size);

    public static FileInfoByHandle? FileInfo(SafeFileHandle h)
    {
        FileInfoByHandle i;
        return GetFileInformationByHandle(h, &i) != 0 ? i : null;
    }

    /// Chemin réel du fichier ouvert, exprimé par le GUID du volume (\\?\Volume{…}\…) : indépendant de la lettre.
    public static string? FinalPathByGuid(SafeFileHandle h)
    {
        char* b = stackalloc char[1024];
        uint n = GetFinalPathNameByHandle(h, b, 1024, 1); // VOLUME_NAME_GUID
        return n is > 0 and < 1024 ? new string(b, 0, (int)n) : null;
    }

    /// \\?\Volume{…}\ monté sur la racine donnée, ou null.
    /// Recette : bouton par défaut d'une boîte de dialogue de ce processus, puis réponse. (0, 0) tant qu'elle n'est pas ouverte.
    public static (nint Window, int Default) Dialog()
    {
        // Seules les boîtes de ce processus : celles des autres programmes ne sont ni lues ni touchées.
        for (nint h = 0; (h = FindWindowExW(0, h, "#32770", null)) != 0;)
        {
            _ = GetWindowThreadProcessId(h, out int pid);
            if (pid == Environment.ProcessId && IsWindowVisible(h) != 0) return (h, (int)(SendMessageW(h, 0x0400, 0, 0) & 0xFFFF));
        }
        return (0, 0);
    }
    public static void Answer(nint dialog, int button) => PostMessageW(dialog, 0x0111, button, 0);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint FindWindowExW(nint parent, nint after, string cls, string? title);
    [DllImport("user32.dll")] static extern int IsWindowVisible(nint h);
    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(nint h, out int pid);
    [DllImport("user32.dll")] static extern nint SendMessageW(nint h, int msg, nint w, nint l);
    [DllImport("user32.dll")] static extern int PostMessageW(nint h, int msg, nint w, nint l);

    /// Ferme la sortie standard de ce processus : le lecteur, à l'autre bout, voit la fin du flux.
    public static void CloseStandardOutput() => CloseHandle(GetStdHandle(-11));
    [DllImport("kernel32.dll")] static extern nint GetStdHandle(int which);
    [DllImport("kernel32.dll")] static extern int CloseHandle(nint handle);

    public static string? VolumeGuid(string root)
    {
        char* b = stackalloc char[64];
        return GetVolumeNameForVolumeMountPoint(root, b, 64) != 0 ? new string(b) : null;
    }

    public static string? VolumePath(string path)
    {
        char* b = stackalloc char[1024];
        return GetVolumePathName(path, b, 1024) != 0 ? new string(b) : null;
    }

    /// Cible d'une lettre de lecteur (\Device\HarddiskVolumeN normalement, \??\C:\dossier pour une lettre substituée).
    public static string? DosDevice(char letter)
    {
        char* b = stackalloc char[1024];
        return QueryDosDevice($"{letter}:", b, 1024) > 0 ? new string(b) : null;
    }

    public static (uint Serial, string FileSystem)? VolumeInfo(SafeFileHandle h)
    {
        uint serial, max, flags;
        char* fs = stackalloc char[64];
        return GetVolumeInformationByHandle(h, null, 0, &serial, &max, &flags, fs, 64) != 0 ? (serial, new string(fs)) : null;
    }

    /// Marque pour suppression le fichier ouvert par ce handle : seul l'objet vérifié disparaît, jamais un autre fichier du même nom.
    public static bool DeleteOpened(SafeFileHandle h)
    {
        byte delete = 1;
        return SetFileInformationByHandle(h, 4, &delete, 1) != 0; // FileDispositionInfo
    }

    [LibraryImport("kernel32", EntryPoint = "CreateHardLinkW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] private static partial int CreateHardLinkW(string link, string existing, nint sec);
    /// Lien physique (recette seulement : simuler un fichier substitué).
    public static bool CreateHardLink(string link, string existing) => CreateHardLinkW(link, existing, 0) != 0;

    /// Ouvre un dossier (racine de volume comprise) pour en lire les attributs.
    public static SafeFileHandle OpenDirectory(string path) => CreateFile(path, 0x80, 7, 0, 3, 0x02000000, 0);

    /// Ouvre un objet sans suivre un lien ou un point de réanalyse (FILE_FLAG_OPEN_REPARSE_POINT), pour l'examiner puis éventuellement le supprimer.
    public static SafeFileHandle OpenForInspection(string path) =>
        CreateFile(path, 0x00010000 | 0x80, 0, 0, 3, 0x00200000 | 0x02000000, 0); // DELETE | FILE_READ_ATTRIBUTES, OPEN_EXISTING, OPEN_REPARSE_POINT | BACKUP_SEMANTICS

    /// Vrai si Windows accorde le droit de supprimer (donc de remplacer) ce fichier, même pendant qu'il s'exécute. Rien n'est supprimé.
    public static bool CanDelete(string path) { using var h = CreateFile(path, 0x00010000 | 0x80, 7, 0, 3, 0, 0); return !h.IsInvalid; }

    /// Tailles de secteur logique et physique du volume (StorageAccessAlignmentProperty), et décalage de la partition par rapport au secteur physique.
    public static (int Logical, int Physical, int Offset)? Alignment(char letter)
    {
        using var h = CreateFile($@"\\.\{letter}:", 0, 3, 0, 3, 0, 0);
        if (h.IsInvalid) return null;
        int* query = stackalloc int[3];
        query[0] = 6; query[1] = 0; query[2] = 0; // StorageAccessAlignmentProperty, requête standard
        int* d = stackalloc int[8];
        new Span<int>(d, 8).Clear();
        int ret;
        if (DeviceIoControl(h, 0x2D1400, query, 12, d, 32, &ret, 0) == 0 || ret < 28) return null;
        return (d[4], d[5], d[6]);
    }

    /// Volume réparti sur plusieurs disques (miroir, agrégat) : sa cible physique n'est pas unique.
    public static List<(int Disk, long Offset, long Length)>? Extents(char letter)
    {
        using var h = CreateFile($@"\\.\{letter}:", 0, 3, 0, 3, 0, 0);
        if (h.IsInvalid) return null;
        const int size = 8 + 24 * 16;
        byte* b = stackalloc byte[size];
        int ret;
        if (DeviceIoControl(h, 0x560000, null, 0, b, size, &ret, 0) == 0 || ret < 8) return null; // IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS
        int n = *(int*)b;
        if (n < 0 || 8 + n * 24 > ret) return null;
        var l = new List<(int, long, long)>();
        for (int i = 0; i < n; i++) l.Add((*(int*)(b + 8 + i * 24), *(long*)(b + 16 + i * 24), *(long*)(b + 24 + i * 24)));
        return l;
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
        return Describe(h, num[1]);
    }

    /// Journal de santé NVMe (page 0x02). Une valeur absente ou hors de la réponse reste nulle : jamais zéro par substitution.
    /// Les compteurs sont gardés sur 128 bits, comme le disque les donne.
    public sealed record NvmeHealth(byte CriticalWarning, int? TemperatureC, byte? SparePct, byte? SpareThreshold, byte? UsedPct,
        UInt128? UnsafeShutdowns, UInt128? MediaErrors, UInt128? PowerOnHours)
    {
        /// Unités de 1 000 × 512 octets, arrondies par le disque.
        public UInt128? DataUnitsRead { get; init; }
        public UInt128? DataUnitsWritten { get; init; }
        public UInt128? HostReads { get; init; }
        public UInt128? HostWrites { get; init; }
        public UInt128? PowerCycles { get; init; }
        public UInt128? ErrorLogEntries { get; init; }
        public uint? WarningTempMinutes { get; init; }
        public uint? CriticalTempMinutes { get; init; }
        /// Limites de température annoncées par le contrôleur (Identify Controller, octets 266 et 268), en °C ; null s'il ne les donne pas.
        public int? WarnTempC { get; init; }
        public int? CritTempC { get; init; }
        /// Octets du journal réellement rendus par le disque (512 attendus).
        public int Returned { get; init; } = 512;

        /// Bits de l'avertissement critique (NVMe, page 0x02, octet 0).
        [System.Text.Json.Serialization.JsonIgnore]
        public IEnumerable<string> Warnings
        {
            get
            {
                if ((CriticalWarning & 0x01) != 0) yield return "réserve de secours sous le seuil";
                if ((CriticalWarning & 0x02) != 0) yield return "température hors des limites";
                if ((CriticalWarning & 0x04) != 0) yield return "fiabilité dégradée (erreurs internes)";
                if ((CriticalWarning & 0x08) != 0) yield return "support passé en lecture seule";
                if ((CriticalWarning & 0x10) != 0) yield return "mémoire de secours du contrôleur défaillante";
                if ((CriticalWarning & 0x20) != 0) yield return "zone de journal persistante en lecture seule ou défaillante";
                if ((CriticalWarning & 0xC0) != 0) yield return $"bit réservé (0x{CriticalWarning & 0xC0:X2})";
            }
        }
        [System.Text.Json.Serialization.JsonIgnore] public bool ReadOnly => (CriticalWarning & 0x08) != 0;
        /// Données écrites par l'hôte depuis la mise en service, en octets (unités × 512 000), ou null.
        [System.Text.Json.Serialization.JsonIgnore] public UInt128? BytesWritten => DataUnitsWritten * 512_000;
        [System.Text.Json.Serialization.JsonIgnore] public UInt128? BytesRead => DataUnitsRead * 512_000;
    }

    /// Journal de santé NVMe (page 0x02), avec les droits minimaux d'abord ; jamais d'accès en écriture. Null si le disque n'est pas NVMe ou refuse la lecture.
    public static NvmeHealth? ReadNvmeHealth(int disk)
    {
        const int header = 8, proto = 40, total = header + proto + 512;
        byte* b = stackalloc byte[total];
        foreach (uint access in (uint[])[0, 0x80000000])
        {
            using var h = CreateFile($@"\\.\PhysicalDrive{disk}", access, 3, 0, 3, 0, 0);
            if (h.IsInvalid) continue;
            new Span<byte>(b, total).Clear();
            int* q = (int*)b;
            q[0] = 50; q[1] = 0;            // StorageDeviceProtocolSpecificProperty, requête standard
            q[2] = 3; q[3] = 2; q[4] = 2;   // NVMe, page de journal, SMART / Health
            q[6] = proto; q[7] = 512;
            int ret;
            if (DeviceIoControl(h, 0x2D1400, b, total, b, total, &ret, 0) == 0) continue;
            if (ParseNvmeHealth(new ReadOnlySpan<byte>(b, total), ret) is { } n)
            {
                var (warn, crit) = ReadNvmeLimits(h);
                return n with { WarnTempC = warn, CritTempC = crit };
            }
        }
        return null;
    }

    /// Limites de température du contrôleur NVMe (Identify Controller), en lecture seule. Inconnues si le pilote ne les transmet pas.
    static (int? Warn, int? Crit) ReadNvmeLimits(SafeFileHandle h)
    {
        const int header = 8, proto = 40, total = header + proto + 4096;
        var buf = new byte[total];
        fixed (byte* b = buf)
        {
            int* q = (int*)b;
            q[0] = 49; q[1] = 0;            // StorageAdapterProtocolSpecificProperty, requête standard
            q[2] = 3; q[3] = 1; q[4] = 1;   // NVMe, Identify, contrôleur
            q[6] = proto; q[7] = 4096;
            int ret;
            return DeviceIoControl(h, 0x2D1400, b, total, b, total, &ret, 0) == 0 ? (null, null) : ParseNvmeLimits(buf, ret);
        }
    }

    /// Décode WCTEMP et CCTEMP. Zéro, valeur impossible ou champ hors de la réponse : limite inconnue.
    public static (int? Warn, int? Crit) ParseNvmeLimits(ReadOnlySpan<byte> b, int returned)
    {
        const int header = 8;
        returned = Math.Min(returned, b.Length);
        if (returned < header + 24) return (null, null);
        int off = BinaryPrimitives.ReadInt32LittleEndian(b[(header + 16)..]), len = BinaryPrimitives.ReadInt32LittleEndian(b[(header + 20)..]);
        if (off < 40 || len < 270 || header + (long)off + 270 > returned) return (null, null);
        var p = b[(header + off)..];
        static int? C(int kelvin) => kelvin is > 273 and < 473 ? kelvin - 273 : null;
        return (C(BinaryPrimitives.ReadUInt16LittleEndian(p[266..])), C(BinaryPrimitives.ReadUInt16LittleEndian(p[268..])));
    }

    /// Décode la réponse (en-tête de 8 octets, descripteur de protocole, page de santé). returned : octets rendus par le pilote.
    /// Le décalage et la longueur annoncés sont vérifiés ; un champ hors des octets reçus reste inconnu, les autres restent valides.
    public static NvmeHealth? ParseNvmeHealth(ReadOnlySpan<byte> b, int returned)
    {
        const int header = 8;
        if (returned > b.Length) returned = b.Length;
        if (returned < header + 24) return null;
        int off = BinaryPrimitives.ReadInt32LittleEndian(b[(header + 16)..]), len = BinaryPrimitives.ReadInt32LittleEndian(b[(header + 20)..]);
        if (off < 40 || len <= 0) return null; // décalage relatif au descripteur de protocole (40 octets)
        long start = header + (long)off;
        int avail = (int)Math.Min(Math.Min(len, 512), returned - start);
        if (avail < 1) return null;
        var p = b.Slice((int)start, avail).ToArray();
        byte? B(int i) => i < avail ? p[i] : null;
        uint? D(int i) => i + 4 <= avail ? BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(i)) : null;
        UInt128? U(int i) => i + 16 <= avail ? BinaryPrimitives.ReadUInt128LittleEndian(p.AsSpan(i)) : null;
        // Température composite en kelvins ; 0 ou une valeur impossible : inconnue.
        int? temp = avail >= 3 && (p[1] | p[2] << 8) is int k and > 200 and < 500 ? k - 273 : null;
        return new NvmeHealth(p[0], temp, B(3), B(4), B(5), U(144), U(160), U(128))
        {
            DataUnitsRead = U(32), DataUnitsWritten = U(48), HostReads = U(64), HostWrites = U(80), PowerCycles = U(112), ErrorLogEntries = U(176),
            WarningTempMinutes = D(192), CriticalTempMinutes = D(196), Returned = avail,
        };
    }

    /// Identité d'un disque physique (avec ou sans volume), sans droit particulier.
    public static DiskId? DiskOfPhysical(int number)
    {
        using var h = CreateFile($@"\\.\PhysicalDrive{number}", 0, 3, 0, 3, 0, 0);
        return h.IsInvalid ? null : Describe(h, number);
    }

    static DiskId? Describe(SafeFileHandle h, int number)
    {
        int ret;
        int* query = stackalloc int[3];
        query[0] = query[1] = query[2] = 0; // StorageDeviceProperty
        byte* d = stackalloc byte[1024];
        new Span<byte>(d, 1024).Clear();
        if (DeviceIoControl(h, 0x2D1400, query, 12, d, 1024, &ret, 0) == 0) return null;
        return new DiskId(number, (Text(d, 12) + " " + Text(d, 16)).Trim(), Text(d, 20), *(int*)(d + 28), Text(d, 24));

        static string Text(byte* d, int field)
        {
            int o = *(int*)(d + field);
            return o is > 0 and < 1024 ? (Marshal.PtrToStringAnsi((nint)(d + o)) ?? "").Trim() : "";
        }
    }
}
