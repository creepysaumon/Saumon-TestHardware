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
public sealed record HwEvent(DateTime Time, string Key, int Weight, string Text, long Record = 0)
{
    // Champs ajoutés en 0.1.3, absents des anciennes copies : identité limitée, rapprochement prudent.
    /// Source et numéro de l'événement Windows : meilleure identité qu'un numéro d'enregistrement seul, réutilisable après effacement du journal.
    public string? Provider { get; init; }
    public int Code { get; init; }
    /// Disques possibles quand l'événement ne désigne qu'un port partagé : aucun n'est accusé seul.
    public string[]? Candidates { get; init; }
    /// Ce que l'événement désignait vraiment : « #1 » disque n° 1, « :D » volume D. Les deux peuvent changer de disque (ajouté en 0.2.4).
    public string? Locator { get; init; }
}

/// Redémarrage noté par Windows (Kernel-Power 41), avec ou sans code d'écran bleu : sert à rapprocher ce qui vient d'un même redémarrage.
public sealed record Restart(DateTime Time, long Record, uint BugCheck, bool Button);

/// Une source du journal de Windows et ce qui en a été lu. State : lue, lue en partie, refusée, illisible.
public sealed record EventSource(string Name, string State, int Count)
{
    public const string Read = "lue", Partial = "lue en partie", Denied = "refusée par Windows", Broken = "illisible";
    public bool Whole => State == Read;
}

public sealed record BugCheck(DateTime Time, uint Code, ulong[] Args, string? Module);

public sealed class EventHistory
{
    public List<HwEvent> Events { get; } = [];
    public List<BugCheck> BugChecks { get; } = [];
    public List<Restart> Restarts { get; } = [];
    /// Plantages de programmes (journal Application), lus seulement pour le diagnostic complet.
    public List<AppFault> Faults { get; } = [];
    public bool ProgramsReadable { get; set; } = true;
    public bool Readable { get; set; } = true;
    /// Ce que chaque source a donné. « lue » sans événement veut dire que rien n'a été écrit, pas que rien n'est arrivé.
    public List<EventSource> Sources { get; } = [];
    /// Plus ancien événement encore présent dans le journal Système : avant cette date, rien ne peut être dit. Null : inconnu.
    public DateTime? Oldest { get; internal set; }
    /// Le journal ne remonte pas jusqu'au début de la période demandée.
    public bool Short => Oldest is { } o && o > Since.AddHours(1);
    /// Ce qui manque au relevé, en une phrase ; vide si toutes les sources ont été lues depuis le début de la période.
    public string Gaps
    {
        get
        {
            var l = new List<string>();
            var missed = Sources.Where(s => !s.Whole).ToList();
            if (missed.Count > 0) l.Add($"{string.Join(", ", missed.Select(s => $"{Friendly(s.Name)} ({s.State})"))} : des événements peuvent manquer");
            if (Short) l.Add($"le journal de Windows ne remonte qu'au {Oldest:dd/MM/yyyy} : rien n'est connu avant");
            return l.Count == 0 ? "" : $"Relevé incomplet : {string.Join(" ; ", l)}.";
        }
    }
    static string Friendly(string provider) => provider switch
    {
        "Microsoft-Windows-WHEA-Logger" => "erreurs matérielles", "Microsoft-Windows-Kernel-Power" => "arrêts brutaux", "Microsoft-Windows-WER-SystemErrorReporting" => "écrans bleus",
        "Display" or "nvlddmkm" or "amdkmdag" or "amdwddmg" or "igfx" or "igfxn" => $"pilote graphique {provider}", "Ntfs" or "Microsoft-Windows-Ntfs" => "système de fichiers", _ => $"stockage {provider}",
    };
    public DateTime Since { get; internal set; }

    /// Même journal, limité à ce qui suit une date.
    public EventHistory After(DateTime start)
    {
        var h = new EventHistory { Readable = Readable, ProgramsReadable = ProgramsReadable, Since = start, Oldest = Oldest };
        h.Sources.AddRange(Sources);
        bool Later(DateTime t) => Period.ToUtc(t) > Period.ToUtc(start);
        h.Events.AddRange(Events.Where(e => Later(e.Time)));
        h.BugChecks.AddRange(BugChecks.Where(b => Later(b.Time)));
        h.Restarts.AddRange(Restarts.Where(r => Later(r.Time)));
        h.Faults.AddRange(Faults.Where(f => Later(f.Time)));
        return h;
    }

    static readonly string[] Providers =
    [
        "Microsoft-Windows-WHEA-Logger", "Microsoft-Windows-Kernel-Power", "Microsoft-Windows-WER-SystemErrorReporting",
        "Display", "nvlddmkm", "amdkmdag", "amdwddmg", "igfx", "igfxn", "disk", "stornvme", "storahci", "iaStorAC", "iaStorVD", "Ntfs", "Microsoft-Windows-Ntfs",
    ];

    /// programs : lit aussi les plantages de programmes. Inutile pendant un test, qui ne surveille que les incidents matériels.
    public static EventHistory Read(DateTime since, List<DiskInfo> disks, bool programs = false)
    {
        var raw = new List<RawEvent>();
        bool ok = true;
        string from = since.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        // Une requête par source : une source inconnue sur ce PC ne doit pas faire échouer les autres.
        var sources = new List<EventSource>();
        foreach (var provider in Providers)
        {
            int before = raw.Count;
            string state = EventSource.Read;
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
            catch (EventLogException) { state = raw.Count > before ? EventSource.Partial : EventSource.Broken; ok = false; }
            catch (UnauthorizedAccessException) { state = EventSource.Denied; ok = false; }
            sources.Add(new(provider, state, raw.Count - before));
        }
        bool seen = true;
        if (programs)
            try
            {
                using var r = new EventLogReader(new EventLogQuery("Application", PathType.LogName, $"*[System[Provider[@Name='Application Error'] and (EventID=1000) and TimeCreated[@SystemTime>='{from}']]]"));
                while (r.ReadEvent() is { } e) using (e) raw.Add(Parse(e));
            }
            catch (Exception x) when (x is EventLogException or UnauthorizedAccessException) { seen = false; }
        var h = Classify(raw, disks);
        h.Readable = ok;
        h.ProgramsReadable = seen;
        h.Since = since;
        h.Sources.AddRange(sources);
        h.Oldest = First();
        return h;
    }

    /// Date du plus ancien événement du journal Système.
    static DateTime? First()
    {
        try
        {
            using var r = new EventLogReader(new EventLogQuery("System", PathType.LogName));
            using var e = r.ReadEvent();
            return e?.TimeCreated;
        }
        catch (Exception x) when (x is EventLogException or UnauthorizedAccessException) { return null; }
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
        // Un port partagé par plusieurs disques ne désigne aucun d'eux : l'événement reste « à localiser », avec ses candidats.
        List<DiskInfo> OnPort(RawEvent e) => Find(e, @"RaidPort(\d+)") is { } n ? disks.Where(d => d.ScsiPort == int.Parse(n)).ToList() : [];
        string? DiskByNumber(RawEvent e) => Find(e, @"Harddisk(\d+)") is { } n ? disks.FirstOrDefault(d => d.Number == int.Parse(n))?.Key : null;
        string? DiskByLetter(RawEvent e) => Find(e, @"^\\?\\?\??\\?([A-Z]):") is { } l ? disks.FirstOrDefault(d => d.Letters.Contains(l[0]))?.Key : null;

        var read = new HashSet<(string, long, DateTime)>();
        // Le journal Application numérote à part : un même numéro n'y désigne pas le même événement.
        foreach (var e in raw.OrderBy(e => e.Time))
        {
            if (e.Record != 0 && !read.Add((e.Provider == "Application Error" ? "a" : "", e.Record, e.Time))) continue; // même enregistrement lu deux fois
            if (e.Level is < 1 or > 3) continue; // WHEA écrit aussi des messages purement informatifs
            void Add(string? key, int weight, string text, string[]? candidates = null) { if (key != null) h.Events.Add(new HwEvent(e.Time, key, weight, text, e.Record) { Provider = e.Provider, Code = e.Id, Candidates = candidates, Locator = key.StartsWith("disk:", StringComparison.Ordinal) ? Named(e) : null }); }
            // Disque ou volume absent d'aujourd'hui : l'événement reste visible, sans être attribué.
            void Unit(string? key, int weight, string text) { if (key != null) Add(key, weight, text); else if (Named(e) is { } at) Add("platform", 1, $"{text} sur {(at[0] == '#' ? $"le disque n° {at[1..]} de Windows" : $"le volume {at[1..]}:")}, absent aujourd'hui : non attribué"); }
            void Port(int weight, string text)
            {
                var on = OnPort(e);
                if (on.Count == 1) Add(on[0].Key, weight, text);
                else if (on.Count > 1) Add("platform", 2, $"{text} : ce contrôleur dessert {on.Count} disques ({string.Join(", ", on.Select(d => d.Title))}), impossible de savoir lequel", [.. on.Select(d => d.Key)]);
            }
            switch (e.Provider, e.Id)
            {
                case ("Microsoft-Windows-WHEA-Logger", 18 or 20): Add("cpu", 3, $"Erreur matérielle fatale signalée par le processeur{Apic(e)} (WHEA {e.Id})"); break;
                case ("Microsoft-Windows-WHEA-Logger", 19): Add("cpu", 3, $"Erreur interne corrigée par le processeur{Apic(e)} (WHEA 19)"); break;
                case ("Microsoft-Windows-WHEA-Logger", 46 or 47): Add("ram", 3, $"Erreur de mémoire signalée par le matériel (WHEA {e.Id}){(e.Named.Count > 0 ? Whea.MemoryText(Whea.Read(e)) : "")}"); break;
                // Erreur corrigée d'une liaison PCI Express : elle désigne un lien, pas l'alimentation. Chaque périphérique reste à part.
                case ("Microsoft-Windows-WHEA-Logger", 17): Add("platform", 1, $"Erreur PCI Express corrigée (WHEA 17){Whea.Link(Whea.Read(e))} : liaison entre la carte mère et un périphérique, sans désigner l'alimentation"); break;
                case ("Microsoft-Windows-WHEA-Logger", 1): Add("platform", 3, "Erreur matérielle fatale d'origine non précisée (WHEA 1)"); break;

                case ("Microsoft-Windows-Kernel-Power", 41):
                    h.Restarts.Add(new Restart(e.Time, e.Record, (uint)Number(e, "BugcheckCode"), Number(e, "PowerButtonTimestamp") != 0));
                    if (Number(e, "BugcheckCode") != 0) break; // compté comme écran bleu
                    if (Number(e, "SleepInProgress") != 0) Add("power", 1, "Arrêt brutal pendant une mise en veille");
                    else if (Number(e, "PowerButtonTimestamp") != 0) Add("power", 1, "Arrêt forcé au bouton (PC figé ?)");
                    // Seul, il ne désigne pas l'alimentation : coupure de courant, PC figé, alimentation ou carte mère restent possibles.
                    else Add("power", 1, AbruptText);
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

                case ("Application Error", 1000): if (Programs.Parse(e) is { } fault) h.Faults.Add(fault); break;

                case ("Display", 4101): Add("gpu", 2, "Le pilote graphique a cessé de répondre puis a redémarré (4101)"); break;
                case ("nvlddmkm", 153): Add("gpu", 2, "Réinitialisation de la carte graphique (nvlddmkm 153)"); break;
                case ("nvlddmkm", 13): Add("gpu", 1, "Exception de calcul graphique (nvlddmkm 13), souvent un jeu ou un pilote"); break;
                case ("nvlddmkm", 14): Add("gpu", 1, "Erreur de la carte graphique (nvlddmkm 14)"); break;
                case ("amdkmdag" or "amdwddmg" or "igfx" or "igfxn", _): Add("gpu", 1, $"Erreur du pilote graphique ({e.Provider} {e.Id})"); break;

                case ("disk", 7): Unit(DiskByNumber(e), 3, "Bloc défectueux (disk 7)"); break;
                case ("disk", 11): Unit(DiskByNumber(e), 2, "Erreur du contrôleur (disk 11)"); break;
                case ("disk", 51): Unit(DiskByNumber(e), 2, "Échec d'une écriture ou lecture de pagination (disk 51)"); break;
                case ("disk", 52): Unit(DiskByNumber(e), 3, "Panne prochaine annoncée par le disque (disk 52)"); break;
                case ("disk", 153 or 154): Unit(DiskByNumber(e), 2, $"Opération disque relancée ou perdue (disk {e.Id})"); break;
                case ("stornvme" or "storahci" or "iaStorAC" or "iaStorVD", 129): Port(3, $"Le disque ne répondait plus, Windows l'a réinitialisé ({e.Provider} 129)"); break;
                case ("stornvme" or "storahci" or "iaStorAC" or "iaStorVD", 11): Port(3, $"Erreur du contrôleur du disque ({e.Provider} 11)"); break;
                case ("Ntfs" or "Microsoft-Windows-Ntfs", 50 or 140): Unit(DiskByLetter(e), 2, $"Écriture différée échouée, données perdues (Ntfs {e.Id})"); break;
                case ("Ntfs" or "Microsoft-Windows-Ntfs", 55): Unit(DiskByLetter(e), 2, "Système de fichiers endommagé (Ntfs 55)"); break;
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

    public const string AbruptText = "Arrêt ou redémarrage brutal sans écran bleu, cause indéterminée";

    /// Copies gardées avec les tests par les versions 0.1.0 à 0.1.2 : ramenées aux règles actuelles (mêmes textes, écrits par l'application elle-même).
    public static HwEvent Normalize(HwEvent e) => (e.Key, e.Text) switch
    {
        ("power", "Arrêt ou redémarrage brutal sans écran bleu") => e with { Weight = 1, Text = AbruptText, Provider = e.Provider ?? "Microsoft-Windows-Kernel-Power", Code = 41 },
        ("power", "Erreur de bus PCI Express corrigée (WHEA 17)") => e with { Key = "platform", Weight = 1, Text = "Erreur PCI Express corrigée (WHEA 17) : liaison entre la carte mère et un périphérique, sans désigner l'alimentation" },
        ("power", "Erreur matérielle fatale d'origine non précisée (WHEA 1)") => e with { Key = "platform" },
        _ => e,
    };

    static string? Find(RawEvent e, string pattern) =>
        e.Values.Select(v => Regex.Match(v, pattern)).FirstOrDefault(m => m.Success)?.Groups[1].Value;
    static long Number(RawEvent e, string name) => e.Named.TryGetValue(name, out var v) && long.TryParse(v, out var n) ? n : 0;
    static string? Named(RawEvent e) => Find(e, @"Harddisk(\d+)") is { } n ? "#" + n : Find(e, @"^\\?\\?\??\\?([A-Z]):") is { } l ? ":" + l : null;
    static string Apic(RawEvent e) => e.Named.TryGetValue("ApicId", out var v) ? $", APIC {v}" : "";
}
