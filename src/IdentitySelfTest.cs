// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Buffers.Binary;
using System.Text.Json;
using Saumon.Core;

namespace Saumon;

/// Recette de l'identité des pièces : disques sans série, numéros réattribués, barrettes changées, et champs vraiment fournis par le matériel.
public static class IdentitySelfTest
{
    static readonly DateTime Boot = DateTime.UtcNow.AddHours(-5), Now = DateTime.Now;

    static DiskInfo Disk(int n, string serial, string letters = "", string model = "SSD", int port = 0) => new(n, model, "", 1_000_000_000_000, letters == "" ? ((char)('C' + n)).ToString() : letters, (char)('C' + n) + @":\", port, 0, null, serial) { Bus = 17 };
    static SystemInfo Pc(DateTime? boot, params DiskInfo[] disks) { var s = new SystemInfo { Boot = boot, Cpu = "Processeur A", Ram = "2 × 16 Go Marque X à 6000 MT/s" }; s.Disks.AddRange(disks); return s; }
    static TestResult Good(string key, SystemInfo pc, double hours, bool context = true) => new()
    {
        Id = key, Key = key, Title = "Essai", Start = Now.AddHours(-hours), Seconds = 1800, Credit = 1800, WindowsReadable = true, Machine = context ? MachineContext.Of(pc, Now.AddHours(-hours)) : null,
        Disk = key.StartsWith("disk:", StringComparison.Ordinal) ? new() { Complete = true, Mode = "full", Target = "D:\\" } : null, Ram = key == "ram" ? RamSelfTest.Passed(90, Now).Ram : null,
    };
    static TestResult Bad(TestResult r)
    {
        r.Status = TestStatus.Errors; r.Credit = 0;
        r.Errors = [r.Key == "ram" ? new("ram", "écart") { Ram = new() } : new(r.Key, "donnée") { Kind = DiskFault.Data, Disk = new() { Kind = DiskFault.Data, Reread = "identique" } }];
        return r;
    }
    static ComponentReport Of(SystemInfo pc, string key, EventHistory? h, params TestResult[] r) => Diagnosis.Build(pc, h ?? new(), [.. r]).Components.First(c => c.Key == key);
    static EventHistory Log(SystemInfo pc, params RawEvent[] e) => EventHistory.Classify(e, pc.Disks);
    static RawEvent Bad7(double hours, int disk) => new(Now.AddHours(-hours), "disk", 7, 2, [$@"\Device\Harddisk{disk}\DR{disk}"], []);

    public static void Run(Action<string, bool> check)
    {
        void C(string name, bool ok) => check("Identité : " + name, ok);

        // Numéros de série.
        C("numéros de remplissage reconnus, vrais numéros gardés", new[] { "0000000000", "0000_0000_0000_0000.", "123456789ABC", "FFFFFFFF", " ", "0123456789", "DEFAULT STRING", "TO BE FILLED BY OEM" }.All(Identity.Filler)
            && new[] { "S6P7NX0T512345", "E823_8FA6_BF53_0001_001B_448B_4A5C_1234.", "WD-WCC4N0123456", "50026B7785A1B2C3" }.All(s => !Identity.Filler(s)));
        List<DiskInfo> Merged(params string[] serials) => SystemInfo.Merge([], serials.Select((s, i) => new SystemInfo.PhysicalProbe(i, new(i, "SSD", "", 17, s), i, 1L << 40, "", 4, 0, 17)), _ => null, _ => null, false);
        C("D04 : deux disques au même numéro, ou numéro de remplissage : identité dite incertaine", Merged("S6P7NX0T5", "S6P7NX0T5").All(d => !d.Stable && d.Mapping != "") && Merged("000000000000") is [{ Stable: false, Mapping: not "" }] && Merged("S6P7NX0T5") is [{ Stable: true }]);

        // D04 : crédit et culpabilité d'un disque sans numéro.
        var here = Pc(Boot, Disk(0, "S6P7NX0T1"), Disk(1, ""));
        var before = Pc(Boot.AddDays(-3), Disk(0, "S6P7NX0T1"), Disk(1, ""));
        C("D04 : disque sans numéro, même démarrage : sa réussite compte", Of(here, "disk:1", null, Good("disk:1", here, 1)).Verdict == Verdict.Clean);
        C("D04 : disque sans numéro, démarrage précédent : aucune réussite transmise", Of(here, "disk:1", null, Good("disk:1", before, 60)) is { Verdict: Verdict.Untested } u && u.Evidence.Any(e => e.Weight == 0 && e.Text.Contains("non comptée")));
        C("D04 : ancien fichier sans contexte : aucune réussite transmise à un disque sans numéro", Of(here, "disk:1", null, Good("disk:1", before, 60, false)).Verdict == Verdict.Untested);
        C("D04 : même démarrage, mais autre modèle au même rang : aucune réussite transmise", Of(here, "disk:1", null, Good("disk:1", Pc(Boot, Disk(0, "S6P7NX0T1"), Disk(1, "", model: "Autre")), 1)).Verdict == Verdict.Untested);
        C("D04 : écart relevé avant un redémarrage : écrit, mais disque actuel pas accusé", Of(here, "disk:1", null, Bad(Good("disk:1", before, 60))) is { Verdict: < Verdict.Suspect } b0 && b0.Evidence.Any(e => e.Text.Contains("non attribuée") && e.Solidity == "Attribution incertaine"));
        C("D04 : la protection des écritures reste, elle, prudente", DiskSafety.HistoryBlock([Bad(Good("disk:1", before, 60))], "disk:1", null) != null);
        C("disque au numéro fiable : réussite et écart suivent le disque après un redémarrage", Of(here, "disk:S6P7NX0T1", null, Good("disk:S6P7NX0T1", before, 60)).Verdict == Verdict.Clean && Of(here, "disk:S6P7NX0T1", null, Bad(Good("disk:S6P7NX0T1", before, 60))).Verdict == Verdict.Faulty);

        // Événements désignés par un numéro ou une lettre.
        var two = Pc(Boot, Disk(0, "S6P7NX0T1"), Disk(1, "S6P7NX0T2"));
        ComponentReport D1(SystemInfo pc, EventHistory h, params TestResult[] r) => Of(pc, "disk:S6P7NX0T2", h, r);
        C("événement du démarrage en cours : attribué au disque qui porte ce numéro", D1(two, Log(two, Bad7(1, 1))).Evidence.Any(e => e.Weight == 3));
        C("même numéro après un redémarrage, sans autre preuve : attribution seulement plausible", D1(two, Log(two, Bad7(60, 1))).Evidence.Single(e => e.Weight > 0) is { Weight: 2 } p && p.Text.Contains("plausible"));
        var swapped = Pc(Boot.AddDays(-3), Disk(0, "S6P7NX0T2"), Disk(1, "S6P7NX0T1"));
        C("numéros échangés depuis : l'événement suit le bon disque", Of(two, "disk:S6P7NX0T1", Log(two, Bad7(60, 1)), Good("cpu", swapped, 59)).Evidence.Any(e => e.Weight == 3) && D1(two, Log(two, Bad7(60, 1)), Good("cpu", swapped, 59)).Evidence.All(e => e.Weight == 0));
        var gone = Pc(Boot.AddDays(-3), Disk(0, "S6P7NX0T1"), Disk(1, "ANCIEN-9912"));
        var lost = Diagnosis.Build(two, Log(two, Bad7(60, 1)), [Good("cpu", gone, 59)]);
        C("disque remplacé depuis : ni l'ancien ni le nouveau n'est accusé, l'événement reste visible", lost.Components.First(c => c.Key == "disk:S6P7NX0T2").Evidence.All(e => e.Weight == 0) && lost.Components.First(c => c.Key == "platform").Evidence.Any(e => e.Text.Contains("aucun disque présent")));
        var fresh = Pc(Boot, Disk(0, "S6P7NX0T1"), Disk(1, "S6P7NX0T2") with { FirstSeen = DateTime.UtcNow.AddHours(-10) });
        C("événement plus ancien que l'installation du disque : pas attribué au nouveau", D1(fresh, Log(fresh, Bad7(60, 1))).Evidence.All(e => e.Weight == 0));
        var letter = new RawEvent(Now.AddHours(-60), "Ntfs", 55, 2, ["D:"], []);
        C("D04 : lettre D: passée à un autre disque : aucune faute transmise", D1(fresh, Log(fresh, letter)).Evidence.All(e => e.Weight == 0));
        C("disque absent aujourd'hui : événement gardé, attribué à personne", Log(two, Bad7(1, 7)).Events is [{ Key: "platform", Weight: 1 }]);

        // Barrettes et processeur.
        var old = Pc(Boot.AddDays(-3)); old.Ram = "2 × 8 Go Marque Y à 3200 MT/s";
        var slow = Pc(Boot.AddDays(-3)); slow.Ram = "2 × 16 Go Marque X à 4800 MT/s";
        var whea = new RawEvent(Now.AddHours(-70), "Microsoft-Windows-WHEA-Logger", 47, 3, [], []);
        C("barrettes changées : l'ancienne réussite ne vaut pas pour les nouvelles", Of(two, "ram", null, Good("ram", old, 60)).Verdict == Verdict.Untested);
        C("barrettes changées : l'ancien écart n'accuse pas les nouvelles", Of(two, "ram", null, Bad(Good("ram", old, 60))).Verdict < Verdict.Suspect);
        C("barrettes changées : l'ancien signe de Windows reste une piste", Of(two, "ram", Log(two, whea), Good("ram", old, 60)).Verdict < Verdict.Suspect && Of(two, "ram", Log(two, whea)).Verdict == Verdict.Suspect);
        C("mêmes barrettes, autre fréquence : l'écart reste, la réussite ne compte plus", Of(two, "ram", null, Bad(Good("ram", slow, 60))).Verdict == Verdict.Faulty && Of(two, "ram", null, Good("ram", slow, 60)).Verdict == Verdict.Untested);
        var other = Pc(Boot.AddDays(-3)); other.Cpu = "Processeur B";
        C("processeur changé : aucun soupçon transmis", Of(two, "cpu", Log(two, new RawEvent(Now.AddHours(-70), "Microsoft-Windows-WHEA-Logger", 19, 3, [], [])), Good("ram", other, 60), Cpu(other)).Verdict < Verdict.Suspect);
        TestResult Cpu(SystemInfo pc) => new() { Id = "cpu", Key = "cpu", Start = Now.AddHours(-60), Seconds = 60, Status = TestStatus.Stopped, Credit = 0, Machine = MachineContext.Of(pc) };

        // Contexte enregistré.
        string saved = JsonSerializer.Serialize(MachineContext.Of(two));
        C("contexte joint au résultat : aucune série brute, relu à l'identique", !saved.Contains("S6P7NX0T") && JsonSerializer.Deserialize<MachineContext>(saved) is { Format: MachineContext.Version, Disks.Count: 2 });
        C("contexte joint au résultat : petit", saved.Length < 700);
        C("contexte gardé après un arrêt brutal", Store.Recover(new RunningTest { Id = "ram", Key = "ram", Start = Now, Updated = Now, Machine = MachineContext.Of(two) }, Now.AddDays(-1))!.Machine is { Disks.Count: 2 });
        C("ancien fichier sans contexte : relu tel quel, rien d'inventé", Store.Decode("""[{"Id":"cpu","Title":"Processeur","Key":"cpu","Status":0,"Start":"2026-12-14T04:00:49+01:00","Seconds":60,"Errors":[],"Notes":[]}]""")[0] is { Machine: null, Ram: null, Load: null });

        Windows(C, two);
    }

    /// D07 : champs du matériel, enregistrement binaire et journal partiel.
    static void Windows(Action<string, bool> C, SystemInfo pc)
    {
        RawEvent W(int id, params (string, string)[] f) => new(Now, "Microsoft-Windows-WHEA-Logger", id, 3, [], f.ToDictionary(x => x.Item1, x => x.Item2));
        var link = Whea.Read(W(17, ("Segment", "0"), ("Bus", "0"), ("Device", "1"), ("Function", "0"), ("PrimaryDeviceName", @"PCI\VEN_8086&DEV_A70D")));
        C("D07 : liaison, segment, bus, périphérique et fonction repris", link.Pci == new PciPlace(0, 0, 1, 0) && Whea.Link(link) == ", périphérique 8086:A70D, place 0:00:01.0");
        C("D07 : place impossible, rien n'est repris", Whea.Read(W(17, ("Bus", "0"), ("Device", "77"), ("Function", "0"))).Pci == null);
        C("D07 : mémoire sans champ valable, aucune barrette désignée", Whea.MemoryText(Whea.Read(W(47, ("ValidBits", "0x0"), ("Module", "1"), ("Bank", "2")))) is var no && no.Contains("aucune barrette n'est désignée") && !no.Contains("module 1"));
        C("D07 : seuls les champs déclarés valables sont cités", Whea.Read(W(47, ("ValidBits", "0x40"), ("Module", "1"), ("Bank", "2"))).Memory.SequenceEqual(["banc 2"]));
        C("D07 : module valable, correspondance avec une barrette laissée à vérifier", Whea.MemoryText(Whea.Read(W(47, ("ValidBits", "0x20"), ("Module", "1")))).Contains("à vérifier dans son manuel"));

        byte[] Cper(int bus, int device, int function)
        {
            var b = new byte[128 + 72 + 208];
            BinaryPrimitives.WriteUInt32LittleEndian(b, 0x52455043); BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(6), 0xFFFFFFFF); BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(10), 1); BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(20), (uint)b.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(128), 200); BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(132), 208);
            new Guid("d995e954-bbc1-430f-ad91-b44dcb3c6f35").TryWriteBytes(b.AsSpan(144));
            var s = b.AsSpan(200);
            BinaryPrimitives.WriteUInt64LittleEndian(s, 8); BinaryPrimitives.WriteUInt16LittleEndian(s[24..], 0x10DE); BinaryPrimitives.WriteUInt16LittleEndian(s[26..], 0x2684);
            (s[31], s[32], s[35]) = ((byte)function, (byte)device, (byte)bus);
            return b;
        }
        var good = Cper(1, 0, 0);
        C("D07 : enregistrement binaire vérifié, place et appareil lus", Whea.Read(W(17, ("RawData", Convert.ToHexString(good)))) is { Binary: Whea.GoodBinary, Vendor: "10DE", DeviceId: "2684" } g && g.Pci == new PciPlace(0, 1, 0, 0));
        C("D07 : champs et binaire en désaccord, aucune place retenue", Whea.Read(W(17, ("Bus", "3"), ("Device", "0"), ("Function", "0"), ("RawData", Convert.ToHexString(good)))).Pci == null);
        var rnd = new Random(20261224);
        C("D07 : enregistrement tronqué ou abîmé, jamais d'exception ni de lecture hors limites", Enumerable.Range(0, 2000).All(_ =>
        {
            var b = good[..rnd.Next(good.Length + 1)].ToArray();
            for (int k = rnd.Next(6); k > 0 && b.Length > 0; k--) b[rnd.Next(b.Length)] = (byte)rnd.Next(256);
            return Whea.Read(W(17, ("RawData", Convert.ToHexString(b)))) != null;
        }) && Whea.Read(W(17, ("RawData", "zz"))).Binary == Whea.BadBinary);

        DevNode N(string id, string parent, string cls, string name, int bus, int dev) => new(id, parent, cls, name) { Bus = bus, Address = dev << 16 };
        List<DevNode> tree = [N(@"PCI\VEN_8086&DEV_A70D&1", "R", "System", "Port 1", 0, 1), N(@"PCI\VEN_8086&DEV_A70D&2", "R", "System", "Port 2", 0, 6), N(@"PCI\VEN_10DE&DEV_2684", @"PCI\VEN_8086&DEV_A70D&1", "Display", "Carte", 1, 0), N(@"PCI\VEN_144D&DEV_A80C", @"PCI\VEN_8086&DEV_A70D&2", "SCSIAdapter", "NVMe", 2, 0)];
        C("D07 : deux ports identiques départagés par leur place", string.Join(" ", Topology.Candidates(tree, "8086", "A70D", (0, 6, 0))) is var c2 && c2.Contains("Port 2") && c2.Contains("NVMe") && !c2.Contains("Carte"));

        var part = new EventHistory { Since = Now.AddDays(-30) };
        part.Sources.AddRange([new("Microsoft-Windows-WHEA-Logger", EventSource.Partial, 2), new("disk", EventSource.Read, 0)]);
        part.Oldest = Now.AddDays(-4);
        C("D07 : journal partiel, source manquante et début du journal dits", part.Gaps.Contains("erreurs matérielles (lue en partie)") && part.Gaps.Contains("ne remonte qu'au") && !part.Gaps.Contains("stockage disk"));
        C("D07 : la limite atteint le diagnostic", Diagnosis.Build(pc, part, []).Coverage.Contains("Relevé incomplet"));
    }
}
