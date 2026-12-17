// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Saumon.Core;

/// Événement brut du journal Windows, réduit à ce qui sert au classement. Record : numéro d'enregistrement dans le journal Système.
public sealed record RawEvent(DateTime Time, string Provider, int Id, int Level, string[] Values, Dictionary<string, string> Named, long Record = 0);

/// Signe relevé. Weight : 1 = à noter, 2 = suspect, 3 = fortement suspect. Record vaut 0 si le numéro est inconnu.
public sealed record HwEvent(DateTime Time, string Key, int Weight, string Text, long Record = 0);

public sealed record BugCheck(DateTime Time, uint Code, ulong[] Args, string? Module);

public sealed class EventHistory
{
    public List<HwEvent> Events { get; } = [];
    public List<BugCheck> BugChecks { get; } = [];
    public bool Readable { get; set; } = true;
    public DateTime Since { get; private set; }

    static readonly string[] Providers =
    [
        "Microsoft-Windows-WHEA-Logger", "Microsoft-Windows-Kernel-Power", "Microsoft-Windows-WER-SystemErrorReporting",
        "Display", "nvlddmkm", "amdkmdag", "amdwddmg", "igfx", "igfxn", "disk", "stornvme", "storahci", "iaStorAC", "iaStorVD", "Ntfs", "Microsoft-Windows-Ntfs",
    ];

    public static EventHistory Read(DateTime since, List<DiskInfo> disks)
    {
        var raw = new List<RawEvent>();
        bool ok = true;
        string from = since.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        // Une requête par source : une source inconnue sur ce PC ne doit pas faire échouer les autres.
        foreach (var provider in Providers)
            try
            {
                using var r = new EventLogReader(new EventLogQuery("System", PathType.LogName,
                    $"*[System[Provider[@Name='{provider}'] and (Level=1 or Level=2 or Level=3) and TimeCreated[@SystemTime>='{from}']]]"));
                while (r.ReadEvent() is { } e)
                    using (e)
                    {
                        if (provider == "Display" && e.Id != 4101) continue; // 4123 et suivants ne sont que des conseils HDR
                        raw.Add(Parse(e));
                    }
            }
            catch (EventLogException) { ok &= provider != "Microsoft-Windows-Kernel-Power"; }
            catch (UnauthorizedAccessException) { ok = false; }
        var h = Classify(raw, disks);
        h.Readable = ok;
        h.Since = since;
        return h;
    }

    static RawEvent Parse(EventRecord e)
    {
        var data = XElement.Parse(e.ToXml()).Descendants().Where(x => x.Name.LocalName == "Data").ToList();
        var named = new Dictionary<string, string>();
        foreach (var d in data) if ((string?)d.Attribute("Name") is { } n) named[n] = d.Value;
        return new RawEvent(e.TimeCreated ?? DateTime.MinValue, e.ProviderName, e.Id, e.Level ?? 4, data.Select(d => d.Value).ToArray(), named, e.RecordId ?? 0);
    }

    public static EventHistory Classify(IEnumerable<RawEvent> raw, List<DiskInfo> disks)
    {
        var h = new EventHistory();
        string? DiskByPort(RawEvent e) => Find(e, @"RaidPort(\d+)") is { } n ? disks.FirstOrDefault(d => d.ScsiPort == int.Parse(n))?.Key : null;
        string? DiskByNumber(RawEvent e) => Find(e, @"Harddisk(\d+)") is { } n ? disks.FirstOrDefault(d => d.Number == int.Parse(n))?.Key : null;
        string? DiskByLetter(RawEvent e) => Find(e, @"^\\?\\?\??\\?([A-Z]):") is { } l ? disks.FirstOrDefault(d => d.Letters.Contains(l[0]))?.Key : null;

        var read = new HashSet<(long, DateTime)>();
        foreach (var e in raw.OrderBy(e => e.Time))
        {
            if (e.Record != 0 && !read.Add((e.Record, e.Time))) continue; // même enregistrement lu deux fois
            if (e.Level is < 1 or > 3) continue; // WHEA écrit aussi des messages purement informatifs
            void Add(string? key, int weight, string text) { if (key != null) h.Events.Add(new HwEvent(e.Time, key, weight, text, e.Record)); }
            switch (e.Provider, e.Id)
            {
                case ("Microsoft-Windows-WHEA-Logger", 18 or 20): Add("cpu", 3, $"Erreur matérielle fatale signalée par le processeur{Apic(e)} (WHEA {e.Id})"); break;
                case ("Microsoft-Windows-WHEA-Logger", 19): Add("cpu", 3, $"Erreur interne corrigée par le processeur{Apic(e)} (WHEA 19)"); break;
                case ("Microsoft-Windows-WHEA-Logger", 46 or 47): Add("ram", 3, $"Erreur de mémoire signalée par le matériel (WHEA {e.Id})"); break;
                case ("Microsoft-Windows-WHEA-Logger", 17): Add("power", 2, "Erreur de bus PCI Express corrigée (WHEA 17)"); break;
                case ("Microsoft-Windows-WHEA-Logger", 1): Add("power", 3, "Erreur matérielle fatale d'origine non précisée (WHEA 1)"); break;

                case ("Microsoft-Windows-Kernel-Power", 41):
                    if (Number(e, "BugcheckCode") != 0) break; // compté comme écran bleu
                    if (Number(e, "SleepInProgress") != 0) Add("power", 1, "Arrêt brutal pendant une mise en veille");
                    else if (Number(e, "PowerButtonTimestamp") != 0) Add("power", 1, "Arrêt forcé au bouton (PC figé ?)");
                    else Add("power", 2, "Arrêt ou redémarrage brutal sans écran bleu");
                    break;

                case ("Microsoft-Windows-WER-SystemErrorReporting", 1001):
                    var hex = Regex.Matches(string.Join(" ", e.Values), "0x([0-9a-fA-F]{8,16})").Select(m => ulong.Parse(m.Groups[1].Value, NumberStyles.HexNumber)).ToArray();
                    if (hex.Length > 0) h.BugChecks.Add(new BugCheck(e.Time, (uint)hex[0], hex[1..], null));
                    break;
                case ("Microsoft-Windows-WER-SystemErrorReporting", 1019):
                    // Cite le module fautif de l'écran bleu enregistré à la même seconde ou presque.
                    int near = h.BugChecks.FindLastIndex(b => Math.Abs((b.Time - e.Time).TotalSeconds) < 60);
                    if (near >= 0 && e.Values.Length > 0) h.BugChecks[near] = h.BugChecks[near] with { Module = e.Values[0] };
                    break;

                case ("Display", 4101): Add("gpu", 2, "Le pilote graphique a cessé de répondre puis a redémarré (4101)"); break;
                case ("nvlddmkm", 153): Add("gpu", 2, "Réinitialisation de la carte graphique (nvlddmkm 153)"); break;
                case ("nvlddmkm", 13): Add("gpu", 1, "Exception de calcul graphique (nvlddmkm 13), souvent un jeu ou un pilote"); break;
                case ("nvlddmkm", 14): Add("gpu", 1, "Erreur de la carte graphique (nvlddmkm 14)"); break;
                case ("amdkmdag" or "amdwddmg" or "igfx" or "igfxn", _): Add("gpu", 1, $"Erreur du pilote graphique ({e.Provider} {e.Id})"); break;

                case ("disk", 7): Add(DiskByNumber(e), 3, "Bloc défectueux (disk 7)"); break;
                case ("disk", 11): Add(DiskByNumber(e), 2, "Erreur du contrôleur (disk 11)"); break;
                case ("disk", 51): Add(DiskByNumber(e), 2, "Échec d'une écriture ou lecture de pagination (disk 51)"); break;
                case ("disk", 52): Add(DiskByNumber(e), 3, "Panne prochaine annoncée par le disque (disk 52)"); break;
                case ("disk", 153 or 154): Add(DiskByNumber(e), 2, $"Opération disque relancée ou perdue (disk {e.Id})"); break;
                case ("stornvme" or "storahci" or "iaStorAC" or "iaStorVD", 129): Add(DiskByPort(e), 3, $"Le disque ne répondait plus, Windows l'a réinitialisé ({e.Provider} 129)"); break;
                case ("stornvme" or "storahci" or "iaStorAC" or "iaStorVD", 11): Add(DiskByPort(e), 3, $"Erreur du contrôleur du disque ({e.Provider} 11)"); break;
                case ("Ntfs" or "Microsoft-Windows-Ntfs", 50 or 140): Add(DiskByLetter(e), 2, $"Écriture différée échouée, données perdues (Ntfs {e.Id})"); break;
                case ("Ntfs" or "Microsoft-Windows-Ntfs", 55): Add(DiskByLetter(e), 2, "Système de fichiers endommagé (Ntfs 55)"); break;
            }
        }
        // Lus dans l'ordre chronologique, 1019 et 1001 peuvent porter la même heure : second passage pour les modules.
        foreach (var e in raw.Where(e => e is { Provider: "Microsoft-Windows-WER-SystemErrorReporting", Id: 1019, Values.Length: > 0 }))
        {
            int i = h.BugChecks.FindIndex(b => b.Module == null && Math.Abs((b.Time - e.Time).TotalSeconds) < 60);
            if (i >= 0) h.BugChecks[i] = h.BugChecks[i] with { Module = e.Values[0] };
        }
        return h;
    }

    static string? Find(RawEvent e, string pattern) =>
        e.Values.Select(v => Regex.Match(v, pattern)).FirstOrDefault(m => m.Success)?.Groups[1].Value;
    static long Number(RawEvent e, string name) => e.Named.TryGetValue(name, out var v) && long.TryParse(v, out var n) ? n : 0;
    static string Apic(RawEvent e) => e.Named.TryGetValue("ApicId", out var v) ? $", APIC {v}" : "";
}
