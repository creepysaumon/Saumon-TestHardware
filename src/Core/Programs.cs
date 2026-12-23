// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Text.RegularExpressions;

namespace Saumon.Core;

/// Plantage d'un programme noté par Windows (journal Application, « Application Error » 1000). Family : dossier d'installation, ou à défaut le programme.
/// Aucun chemin n'est gardé : il peut contenir le nom de l'utilisateur.
public sealed record AppFault(DateTime Time, string App, string Family, string Module, bool SystemModule, uint Code, string Offset, long Record);

/// Un programme qui plante a le plus souvent un défaut à lui. Des programmes sans rapport, qui plantent à des endroits variés,
/// orientent vers ce qu'ils ont en commun : le processeur ou la mémoire vive. Cela reste une piste, jamais une preuve.
public static class Programs
{
    const int WindowDays = 30, Few = 3, Many = 5;

    /// Accès mémoire impossible, instruction inconnue ou interdite, moteur .NET corrompu. Les autres codes (arrêt volontaire, exception ordinaire) sont des décisions du programme.
    static readonly HashSet<uint> Codes = [0xC0000005, 0xC000001D, 0xC0000096, 0x80131506];
    /// Briques communes à presque tous les programmes : les y retrouver ne désigne pas un logiciel étranger.
    static readonly HashSet<string> Common = new(StringComparer.OrdinalIgnoreCase)
        { "unknown", "ntdll.dll", "kernelbase.dll", "kernel32.dll", "ucrtbase.dll", "msvcrt.dll", "vcruntime140.dll", "msvcp140.dll", "coreclr.dll", "clr.dll", "clrjit.dll", "wpfgfx_cor3.dll", "combase.dll", "user32.dll" };

    /// Champs lus par position : Windows 10 ne les nomme pas. Null si l'événement est incomplet.
    public static AppFault? Parse(RawEvent e)
    {
        if (e.Values.Length < 8 || e.Values[0] == "" || !uint.TryParse(e.Values[6].Replace("0x", ""), System.Globalization.NumberStyles.HexNumber, null, out uint code)) return null;
        string app = e.Values[0], path = e.Values.Length > 10 ? e.Values[10] : "", from = e.Values.Length > 11 ? e.Values[11] : "", module = e.Values[3] == "" ? "unknown" : e.Values[3];
        var m = Regex.Match(path, @"\\Program Files(?: \(x86\))?\\([^\\]+)\\", RegexOptions.IgnoreCase);
        string family = m.Success && m.Groups[1].Value is var f && !f.Equals("Common Files", StringComparison.OrdinalIgnoreCase) && !f.Equals("WindowsApps", StringComparison.OrdinalIgnoreCase) ? f : app;
        bool system = Common.Contains(module) || Regex.IsMatch(from, @"^[A-Z]:\\Windows\\(System32|SysWOW64|WinSxS|Microsoft\.NET)\\(?!DriverStore\\)", RegexOptions.IgnoreCase);
        return new AppFault(e.Time, app, family.ToLowerInvariant(), module, system, code, e.Values[7].TrimStart('0').ToLowerInvariant(), e.Record);
    }

    /// L'application elle-même et ses processus de test : leurs plantages ont leur propre trace et n'appuient jamais une piste.
    static bool Own(AppFault f) => f.App.StartsWith("Saumon-TestHardware", StringComparison.OrdinalIgnoreCase);
    static bool Near(AppFault a, AppFault b) => Math.Abs((a.Time - b.Time).TotalDays) <= WindowDays;

    /// Module étranger (surcouche, antivirus, pilote) qui plante dans plusieurs programmes.
    static List<IGrouping<string, AppFault>> Foreign(IEnumerable<AppFault> all) =>
        all.Where(f => !f.SystemModule).GroupBy(f => f.Module.ToLowerInvariant()).Where(g => g.Select(f => f.Family).Distinct().Count() >= 2).ToList();

    /// Plantages sans explication logicielle visible : ni l'application elle-même, ni un endroit déjà vu, ni un module étranger partagé.
    /// Seuls les plantages fournis comptent, et seulement à moins de 30 jours l'un de l'autre : à l'appelant de retirer d'abord ce qui est archivé ou réparé.
    public static List<AppFault> Varied(IReadOnlyList<AppFault> all)
    {
        var mine = all.Where(f => Codes.Contains(f.Code) && !Own(f)).ToList();
        var foreign = Foreign(mine).SelectMany(g => g.Where(f => g.Any(o => o.Family != f.Family && Near(o, f)))).ToHashSet();
        return mine.Where(f => !foreign.Contains(f))
            .GroupBy(f => (Where: f.Module.Equals("unknown", StringComparison.OrdinalIgnoreCase) ? f.App.ToLowerInvariant() : f.Module.ToLowerInvariant(), f.Offset))
            .SelectMany(g => g.Where(f => g.Count(o => Near(o, f)) == 1)).OrderBy(f => f.Time).ToList();
    }

    public static void Analyse(EventHistory history, ComponentReport cpu, ComponentReport ram, ComponentReport soft, Func<ComponentReport?, DateTime, bool> counts, Func<uint, bool> corruption)
    {
        foreach (var c in new[] { cpu, ram })
        {
            (int Weight, List<AppFault> Faults, int Families, bool Blue) best = (0, [], 0, false);
            // Ce qui est archivé ou réparé pour ce composant est retiré avant toute comparaison : il ne doit plus rien changer, dans un sens ni dans l'autre.
            var mine = Varied([.. history.Faults.Where(f => counts(c, f.Time))]);
            // Fenêtre glissante : des plantages dispersés sur des mois ne sont pas rapprochés. À poids égal, la plus récente l'emporte.
            foreach (var end in mine)
            {
                var from = end.Time.AddDays(-WindowDays);
                var l = mine.Where(f => f.Time >= from && f.Time <= end.Time).ToList();
                int families = l.Select(f => f.Family).Distinct().Count();
                bool blue = history.BugChecks.Where(b => b.Time >= from && b.Time <= end.Time.AddDays(1) && corruption(b.Code) && counts(c, b.Time)).Select(b => b.Code).Distinct().Count() >= 2;
                int weight = families >= Many || families >= Few && blue ? 2 : families >= Few ? 1 : 0;
                if (weight > 0 && weight >= best.Weight) best = (weight, l, families, blue);
            }
            if (best.Weight == 0) continue;
            var last = best.Faults[^1].Time;
            c.Evidence.Add(new(best.Weight, $"{best.Families} programmes sans rapport entre eux ont planté à des endroits variés en moins de {WindowDays} jours ({Names(best.Faults)}), le dernier le {last:dd/MM/yyyy HH:mm}"
                + (best.Blue ? ", et des écrans bleus de types différents sur la même période" : "")
                + " : un seul logiciel l'explique mal. Le processeur ou la mémoire vive sont à vérifier en premier, sans exclure un logiciel présent partout (antivirus, pilote)", last)
                { When = [.. best.Faults.Select(f => f.Time)], Solidity = "Piste à vérifier" });
        }
        foreach (var g in Foreign(history.Faults.Where(f => Codes.Contains(f.Code) && !Own(f) && counts(soft, f.Time))).Where(g => g.Select(f => f.Family).Distinct().Count() >= Few))
            soft.Evidence.Add(new(1, $"Le module {g.First().Module} apparaît dans les plantages de {g.Select(f => f.Family).Distinct().Count()} programmes différents ({Names([.. g])}), le dernier le {g.Max(f => f.Time):dd/MM/yyyy} : mettez à jour ou retirez le logiciel qui l'installe. Un module cité n'est pas forcément fautif", g.Max(f => f.Time))
                { When = [.. g.Select(f => f.Time)], Solidity = "Piste à vérifier" });
    }

    static string Names(List<AppFault> l)
    {
        var names = l.GroupBy(f => f.Family).OrderByDescending(g => g.Count()).Select(g => g.GroupBy(f => f.App).OrderByDescending(a => a.Count()).First().Key).ToList();
        return string.Join(", ", names.Take(6)) + (names.Count > 6 ? $" et {names.Count - 6} autres" : "");
    }
}
