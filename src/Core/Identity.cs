// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Text.RegularExpressions;

namespace Saumon.Core;

/// Disque tel que Windows le rangeait pendant un essai. Tag : repère haché, jamais le numéro de série. Stable : le repère survit à un redémarrage.
public sealed record DiskPlace(string Tag, bool Stable, int Number, string Letters, int Port);

/// Pièces présentes pendant un essai : le minimum pour ne pas attribuer un résultat à une autre pièce. Aucune série brute.
public sealed class MachineContext
{
    public const string Version = "ctx-1";
    public string Format { get; set; } = Version;
    public DateTime At { get; set; }
    /// Démarrage de Windows, en temps universel : les numéros de disque ne valent que d'ici au suivant.
    public DateTime? Boot { get; set; }
    public string Cpu { get; set; } = "";
    public uint Microcode { get; set; }
    public ulong RamBytes { get; set; }
    public string Ram { get; set; } = "";
    public string Board { get; set; } = "";
    public string Bios { get; set; } = "";
    public List<string> Gpus { get; set; } = [];
    public List<DiskPlace> Disks { get; set; } = [];
    /// Version de l'application, donc des moteurs de test.
    public string App { get; set; } = "";

    public static MachineContext Of(SystemInfo s, DateTime? at = null) => new()
    {
        At = Period.ToUtc(at ?? DateTime.Now), Boot = s.Boot, Cpu = s.Cpu, Microcode = s.Microcode, RamBytes = s.RamBytes, Ram = s.Ram, Board = s.Board, Bios = s.Bios, Gpus = s.GpuCards is { Count: > 0 } g ? [.. g.Select(c => c.Driver == "" ? c.Name : $"{c.Name}, pilote {c.Driver}")] : [.. s.Gpus], App = typeof(MachineContext).Assembly.GetName().Version?.ToString(3) ?? "",
        Disks = [.. s.Disks.Select(d => new DiskPlace(Identity.Tag(d), d.Stable, d.Number, d.Letters, d.ScsiPort))],
    };
}

/// La pièce d'un résultat est-elle encore celle d'aujourd'hui ? Same : oui. Adjusted : mêmes pièces, réglages différents. Unknown : rien ne le dit. Other : non.
public enum Fit { Same, Adjusted, Unknown, Other }

/// Rapprochement entre un résultat ou un événement et une pièce présente. Un doute n'accorde aucun crédit et n'accuse personne ; l'information reste visible.
public static class Identity
{
    /// Numéros de série de remplissage, rencontrés sur des boîtiers USB et des SSD sans marque : ils ne distinguent rien.
    public static bool Filler(string serial)
    {
        string s = Regex.Replace(serial, @"[\s._\-]", "").ToUpperInvariant();
        return s.Length < 2 || s.Distinct().Count() == 1 || "0123456789ABCDEF0123456789ABCDEF".StartsWith(s, StringComparison.Ordinal) || "123456789ABCDEF0123456789".StartsWith(s, StringComparison.Ordinal)
            || s is "DEFAULTSTRING" or "TOBEFILLEDBYOEM" or "NOTAPPLICABLE" or "NONE" or "UNKNOWN" or "SERIALNUMBER";
    }

    public static string Tag(DiskInfo d) => GpuDevice.Digest("d", d.Stable ? d.Key : $"{d.Model}|{d.Size}|{d.ScsiPort}|{d.Number}");

    static bool SameBoot(DateTime? a, DateTime? b) => a is { } x && b is { } y && Math.Abs((x - y).TotalMinutes) < 2;
    /// Barrettes sans leur fréquence : retirer un profil XMP ne change pas les pièces.
    static string Modules(string ram) => Regex.Replace(ram, @" à \d* MT/s", "");

    public static Fit Of(TestResult r, string key, SystemInfo sys)
    {
        if (sys.Disks.FirstOrDefault(d => d.Key == key) is { } disk)
        {
            if (disk.Stable || sys.Boot == null) return Fit.Same;
            // Sans numéro de série, le rang donné par Windows ne vaut que jusqu'au redémarrage.
            if (r.Machine is not { } m || !SameBoot(m.Boot, sys.Boot)) return Fit.Unknown;
            return m.Disks.Any(p => p.Tag == Tag(disk)) ? Fit.Same : Fit.Other;
        }
        if (r.Machine is not { } c) return Fit.Same; // ancien fichier : la portée limitée de ces essais est jugée ailleurs
        return key switch
        {
            "cpu" when c.Cpu != "" && sys.Cpu != "" => c.Cpu != sys.Cpu ? Fit.Other : Fit.Same,
            "ram" when c.Ram != "" && sys.Ram != "" => Modules(c.Ram) != Modules(sys.Ram) ? Fit.Other : c.Ram != sys.Ram ? Fit.Adjusted : Fit.Same,
            _ => Fit.Same,
        };
    }

    public static string Why(string key, Fit fit) => (key, fit) switch
    {
        ("ram", Fit.Adjusted) => "Réglages de la mémoire changés depuis : cette réussite ne vaut pas pour les réglages actuels",
        ("ram", _) => "Barrettes différentes de celles d'aujourd'hui",
        ("cpu", _) => "Processeur différent de celui d'aujourd'hui",
        (_, Fit.Other) => "Un autre disque occupait cette place",
        _ => "Ce disque n'a pas de numéro de série fiable : rien ne dit que c'était le même",
    };

    /// Événements d'un disque désigné par son seul numéro ou sa seule lettre : ils ne valent que pour le disque qui les portait à ce moment.
    public static List<HwEvent> Review(IEnumerable<HwEvent> events, IReadOnlyList<TestResult> results, SystemInfo sys)
    {
        var known = results.Where(r => r.Machine is { Disks.Count: > 0 }).Select(r => r.Machine!).ToList();
        return [.. events.Select(e => e.Key.StartsWith("disk:", StringComparison.Ordinal) && e.Locator is { Length: > 0 } ? Disk(e, known, sys) : e.Key is "ram" or "cpu" ? Part(e, results, sys) : e)];
    }

    static HwEvent Disk(HwEvent e, List<MachineContext> known, SystemInfo sys)
    {
        if (sys.Disks.FirstOrDefault(d => d.Key == e.Key) is not { } now) return e;
        var t = Period.ToUtc(e.Time);
        HwEvent Lost(string why) => e with { Key = "platform", Weight = Math.Min(e.Weight, 1), Text = $"{e.Text} sur {Place(e.Locator!)} : {why}. Cet événement n'est attribué à aucun disque présent", Candidates = [e.Key] };
        // Relevé fait par l'application pendant le même démarrage : il dit exactement quel disque portait ce numéro.
        if (known.LastOrDefault(m => m.Boot is { } b && b <= t && t <= m.At.AddDays(1) && !known.Any(o => o.Boot > m.Boot && o.Boot <= t && !SameBoot(o.Boot, m.Boot))) is { } ctx
            && ctx.Disks.FirstOrDefault(p => At(p, e.Locator!)) is { } place)
        {
            if (place.Tag == Tag(now) && (now.Stable || SameBoot(ctx.Boot, sys.Boot))) return e;
            if (place.Stable && sys.Disks.FirstOrDefault(d => d.Stable && Tag(d) == place.Tag) is { } moved) return e with { Key = moved.Key };
            return Lost("un autre disque occupait alors cette place");
        }
        if (now.FirstSeen is { } first && t < first.AddMinutes(-5)) return Lost($"« {now.Title} » n'a été installé que le {first.ToLocalTime():dd/MM/yyyy}");
        if (sys.Boot is { } boot && t < boot && (sys.Disks.Count > 1 || !now.Stable))
            return e with { Weight = Math.Min(e.Weight, 2), Text = $"{e.Text}, sur {Place(e.Locator!)} d'un démarrage précédent : attribution plausible, à confirmer", Candidates = [.. sys.Disks.Select(d => d.Key)] };
        return e;
    }

    static bool At(DiskPlace p, string locator) => locator.StartsWith('#') ? p.Number.ToString() == locator[1..] : locator.StartsWith(':') ? p.Letters.Contains(locator[1]) : false;
    static string Place(string locator) => locator.StartsWith('#') ? $"le disque n° {locator[1..]} de Windows" : $"le volume {locator[1..]}:";

    /// Signe relevé avant un changement de barrettes ou de processeur connu : gardé comme piste, sans accuser la pièce actuelle.
    static HwEvent Part(HwEvent e, IReadOnlyList<TestResult> results, SystemInfo sys)
    {
        var last = results.Where(r => Of(r, e.Key, sys) == Fit.Other).Select(r => (DateTime?)r.Start).Max();
        return last is { } l && Period.ToUtc(e.Time) <= Period.ToUtc(l) ? e with { Weight = Math.Min(e.Weight, 1), Text = $"{e.Text}. {Why(e.Key, Fit.Other)} : la pièce actuelle n'est pas mise en cause" } : e;
    }
}
