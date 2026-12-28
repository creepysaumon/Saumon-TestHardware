// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Saumon.Core.Reports;

/// Test demandé par une campagne sans interface, et ce qu'il en est advenu. Result : rang de l'essai dans le rapport ; null : jamais lancé.
public sealed record PlanStep(int Rank, string Kind, string Profile, string Title, double Seconds, string Target = "", string Why = "", string? Run = null)
{
    /// Nom du profil tel que la fenêtre l'affiche ; Profile est le nom stable du fichier de campagne.
    public string Label { get; init; } = "";
}

/// Plan réellement appliqué par « --no-gui --run ». Il est masqué comme le reste.
public sealed class AppliedPlan
{
    public required List<PlanStep> Steps { get; init; }
    public bool StopOnVerified { get; init; }
    public double TimeoutSeconds { get; init; }
    public bool DiskWrites { get; init; }
    public bool CombinedLoad { get; init; }
    /// Plafonds d'écriture accordés, par composant.
    public List<(string Key, long Bytes)> WriteCaps { get; init; } = [];
    public DateTime StartUtc { get; init; }
    public DateTime EndUtc { get; init; }
    /// Fin de la campagne : code stable et phrase.
    public string Ending { get; init; } = "";
    public string EndingText { get; init; } = "";
}

/// Photo d'un diagnostic, prise une fois. La page et le JSON en partent tous les deux : même repère, mêmes essais, mêmes comptes, sans relire Windows.
/// Tout y est déjà copié et nettoyé : rien ne peut y changer ensuite, et rien de privé n'y est plus.
public sealed class ReportSnapshot
{
    public required string Id { get; init; }
    public required DateTime Utc { get; init; }
    public required string App { get; init; }
    /// Vrai : tout l'historique. Faux : la session, ou la campagne demandée.
    public required bool Full { get; init; }
    public required Diagnosis D { get; init; }
    public required Summary Top { get; init; }
    public required List<TestResult> Results { get; init; }
    public required SystemInfo Sys { get; init; }
    public required List<(string Name, string Value)> Config { get; init; }
    /// Ce qui manque à l'historique ; vide : rien.
    public string Missing { get; init; } = "";
    /// Rapport de démonstration, sur données fictives.
    public string? Demo { get; init; }
    public AppliedPlan? Plan { get; init; }
    /// Essai en cours ou coupé vu au moment du rapport, sans y toucher.
    public TraceState Trace { get; init; }
    public string TraceNote { get; init; } = "";
    /// Disques sans identité durable : leur repère n'est sûr que jusqu'au prochain démarrage.
    public required HashSet<string> Passing { get; init; }
    /// Début de la période couverte ; null : inconnu, l'historique ne le dit pas.
    public DateTime? FromUtc { get; init; }

    /// Une seule campagne, lancée ou récupérée sans interface.
    public bool Single { get; init; }

    public string ScopeCode => Full ? "full" : Single ? "campaign" : "session";
    public string ScopeText => Full ? "historique complet" : Single ? "cette campagne seulement" : "session en cours";

    public static ReportSnapshot Take(SystemInfo sys, Diagnosis d, IReadOnlyList<TestResult> results, bool full, string missing = "", string? demo = null, AppliedPlan? plan = null, TraceState trace = TraceState.None, string note = "", DateTime? at = null, string? id = null, bool single = false)
    {
        var utc = Period.ToUtc(at ?? DateTime.UtcNow);
        // Calculé sur les données d'origine : le rapprochement des pièces se fait sur leurs vrais repères, avant qu'ils ne soient remplacés.
        var top = Summary.Of(d, sys, results);
        // Sans interface, il n'y a ni session ouverte ni onglet à consulter.
        if ((single || plan != null) && !full) top.Scope = "Cette campagne seulement" + (d.Live is { } began ? $" : tests et alertes depuis le {began:dd/MM/yyyy à HH:mm}" : "") + ". Les autres tests de l'historique n'y figurent pas.";
        var config = Report.Config(sys);
        var share = new Shareable(sys, results);
        return new ReportSnapshot
        {
            Id = id ?? $"{utc:yyyyMMdd-HHmmss}-{Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant()}", Utc = utc, App = typeof(ReportSnapshot).Assembly.GetName().Version?.ToString(3) ?? "", Full = full, Single = single || plan != null,
            D = share.Copy(d), Top = share.Copy(top), Results = share.Copy(results.ToList()), Sys = share.Copy(sys), Config = share.Copy(config), Missing = share.Text(missing), Demo = demo == null ? null : share.Text(demo),
            Passing = [.. sys.Disks.Where(k => !k.Stable).Select(k => share.Alias(k.Key))], Plan = plan == null ? null : share.Copy(plan), Trace = trace, TraceNote = share.Text(note),
            FromUtc = (d.Live is { } live ? live : results.Count == 0 ? d.ResetAt : results.Min(r => r.Start)) is { } from ? Period.ToUtc(from) : null,
        };
    }

    // ---- Repères du rapport, les mêmes dans les deux formats

    /// Composant : « cpu », « ram », « disk-1 », « gpu-1 », « power »…
    public static string Component(string key) => key.StartsWith("disk:d", StringComparison.Ordinal) ? "disk-" + key[6..] : key.StartsWith("gpu:c", StringComparison.Ordinal) ? "gpu-" + key[5..] : key switch { "power" => "combined-load", "platform" => "board", _ => Regex.Replace(key.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-') is { Length: > 0 } plain ? plain : "unknown" };
    public string Test(TestResult r) => $"test-{Results.IndexOf(r) + 1}";

    List<(string Id, TestResult Test, TestError Error)>? _proofs;
    /// Preuves détaillées de tous les essais, numérotées une fois : un écart cité par deux incidents garde un seul numéro.
    public IReadOnlyList<(string Id, TestResult Test, TestError Error)> AllProofs => _proofs ??=
        [.. Results.SelectMany(r => r.Errors.Where(e => e.Fault != null || e.Gpu != null || e.Ram != null || e.Disk != null).Select(e => (r, e))).Select((x, i) => ($"proof-{i + 1}", x.r, x.e))];

    /// Essais coupés de la période active, le plus récent d'abord.
    public IEnumerable<TestResult> Cut => Enumerable.Reverse(Results).Where(r => (RecoveredText.Cut(r) || r.Cut != null) && !Archived(r));
    public bool Archived(TestResult r) => D.ResetAt is { } at && Period.ToUtc(r.Start) <= Period.ToUtc(at);
}
