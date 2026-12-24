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

    /// Seule réponse à « cet essai concerne-t-il la pièce d'aujourd'hui ? », pour le diagnostic, la session, la fiche et les guides.
    /// La protection des écritures, elle, ne s'en sert pas : un doute sur l'identité n'y lève aucune question.
    public static Fit Of(TestResult r, string key, SystemInfo sys) => Judge(r, key, sys).Fit;
    /// Raison à écrire à côté de l'essai ; vide : c'est la même pièce, aux mêmes réglages.
    public static string Reason(TestResult r, string key, SystemInfo sys) => Judge(r, key, sys).Why;

    static readonly (Fit Fit, string Why) Fine = (Fit.Same, "");

    static (Fit Fit, string Why) Judge(TestResult r, string key, SystemInfo sys)
    {
        if (sys.Disks.FirstOrDefault(d => d.Key == key) is { } disk)
        {
            if (disk.Stable) return Fine;
            // Sans numéro de série, le rang donné par Windows ne vaut que jusqu'au redémarrage. Démarrage inconnu : il ne vaut rien.
            if (r.Machine is not { } m || !SameBoot(m.Boot, sys.Boot)) return (Fit.Unknown, "Ce disque n'a pas de numéro de série fiable : rien ne dit que c'était le même");
            return m.Disks.Any(p => p.Tag == Tag(disk)) ? Fine : (Fit.Other, "Un autre disque occupait cette place");
        }
        // Charge combinée : elle décrit un ensemble. Une seule pièce remplacée, et ce n'est plus le même.
        if (key == "power")
        {
            var parts = new[] { Judge(r, "cpu", sys), Judge(r, "ram", sys), Cards(r, sys) };
            return parts.MaxBy(p => p.Fit);
        }
        if (r.Machine is not { } c) return Fine; // ancien fichier : la portée limitée de ces essais est dite à côté
        return key switch
        {
            "cpu" when c.Cpu != "" && sys.Cpu != "" && c.Cpu != sys.Cpu => (Fit.Other, Why("cpu")),
            "ram" when c.Ram != "" && sys.Ram != "" && c.Ram != sys.Ram => Modules(c.Ram) != Modules(sys.Ram) ? (Fit.Other, Why("ram")) : (Fit.Adjusted, "Réglages de la mémoire changés depuis"),
            "platform" when c.Board != "" && sys.Board != "" && c.Board != sys.Board => (Fit.Other, "Carte mère différente de celle d'aujourd'hui"),
            _ => Fine,
        };
    }

    /// Cartes graphiques d'une charge combinée. L'ordre donné par le pilote et sa version ne changent pas les pièces ; une liste absente ne prouve rien.
    static (Fit Fit, string Why) Cards(TestResult r, SystemInfo sys)
    {
        var used = r.Load?.Expected ?? [];
        bool here = used.All(id => sys.GpuCards?.Any(c => c.Id == id) == true);
        if (sys.GpuCards is not { } now || now.Any(c => !c.Available))
            return here ? Fine : (Fit.Unknown, "Cartes graphiques mal relevées aujourd'hui : rien ne dit que ce sont les mêmes");
        if (!here) return (Fit.Other, "Carte graphique différente de celle d'aujourd'hui");
        // Carte ajoutée depuis : la charge complète d'alors ne la sollicitait pas. Un essai à deux, lui, n'en visait qu'une.
        const string driver = ", pilote ";
        if (r.Id != "power" || r.Load == null) return Fine;
        if (used.Count == 0 && now.Count > 0) return (Fit.Unknown, "Cette charge n'avait sollicité aucune carte graphique, il y en a une aujourd'hui");
        if (r.Machine is not { Gpus.Count: > 0 } m || m.Gpus.Any(g => !g.Contains(driver)) || now.Any(c => c.Driver == "")) return Fine;
        var before = m.Gpus.Select(g => g[..g.LastIndexOf(driver, StringComparison.Ordinal)]).Order(StringComparer.Ordinal);
        return before.SequenceEqual(now.Select(c => c.Name).Order(StringComparer.Ordinal)) ? Fine : (Fit.Other, "Cartes graphiques différentes de celles d'aujourd'hui");
    }

    /// Pièce remplacée, dit à côté d'un signe de Windows.
    static string Why(string key) => key == "ram" ? "Barrettes différentes de celles d'aujourd'hui" : "Processeur différent de celui d'aujourd'hui";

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
        return last is { } l && Period.ToUtc(e.Time) <= Period.ToUtc(l) ? e with { Weight = Math.Min(e.Weight, 1), Text = $"{e.Text}. {Why(e.Key)} : la pièce actuelle n'est pas mise en cause" } : e;
    }
}
