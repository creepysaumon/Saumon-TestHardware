// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Text.Json.Serialization;

namespace Saumon.Core;

/// Preuve d'un écart : tout ce qu'il faut pour le comprendre et régénérer les mêmes données.
public sealed class CpuFault
{
    public int Id { get; set; }
    public string Origin { get; set; } = Divergence;
    public string Engine { get; set; } = "";
    public string Profile { get; set; } = "";
    public string Session { get; set; } = "";
    public ulong Seed { get; set; }
    public string Phase { get; set; } = "";
    public double At { get; set; }

    /// Faux si le placement n'est pas certain, ou si deux cœurs participent au calcul : aucun cœur n'est alors désigné.
    public bool Located { get; set; }
    public int Core { get; set; } = -1;
    public string Where { get; set; } = "";
    public int Group { get; set; }
    public int Logical { get; set; }
    public int SeenGroup { get; set; }
    public int SeenLogical { get; set; }
    public int Rank { get; set; }
    public int Threads { get; set; }
    /// Autre participant d'un échange, « groupe:processeur ».
    public string Partner { get; set; } = "";

    public string Kernel { get; set; } = "";
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public string Work { get; set; } = "";
    public long Block { get; set; }

    public string Kind { get; set; } = "";
    public string Expected { get; set; } = "";
    public string Obtained { get; set; } = "";
    public string Place { get; set; } = "";
    public string Xor { get; set; } = "";

    public string Same { get; set; } = NotTried;
    public string Witness { get; set; } = NotTried;
    public string WitnessWhere { get; set; } = "";

    public const string NotTried = "non tenté", Divergence = "calcul divergent", Injection = "injection volontaire";

    /// Arguments qui régénèrent les mêmes données sur la même cible. Vide si la cible n'est pas certaine.
    [JsonIgnore]
    public string[] Arguments => !Located && Partner == "" ? []
        : ["--worker", "cpu", "mode=replay", $"group={Group}", $"logical={Logical}", $"kernel={Kernel}", $"path={Path}", $"seed={Seed}", $"block={Block}",
            .. Partner == "" ? Array.Empty<string>() : [$"partner={Partner}"], "seconds=12"];
    public string Command => Arguments is { Length: > 0 } a ? $"Saumon-TestHardware.exe {string.Join(' ', a)} standalone" : "";
}

public sealed record CpuPhase(string Name, double Planned, double Actual, long Blocks, long Faults, string State);
public sealed record CpuFamily(string Name, long Blocks, string Paths, string State);
public sealed record CpuCore(int Index, string Label, long Solo, long Together, long Return, long Faults, string State);

/// Résumé final, unique, d'un passage du test processeur.
public sealed class CpuSummary
{
    public string Engine { get; set; } = "";
    public string Profile { get; set; } = "";
    public string Mode { get; set; } = "";
    public string Session { get; set; } = "";
    public ulong Seed { get; set; }
    public double Planned { get; set; }
    public double Elapsed { get; set; }
    /// Durée nominale acquise : zéro si la couverture obligatoire manque, s'il y a un écart ou si l'essai est technique.
    public double Credit { get; set; }
    public bool Complete { get; set; }
    /// Essai technique (durée réduite, cœurs choisis, rejeu) : jamais pris en compte dans l'état de santé.
    public bool Technical { get; set; }
    public bool Simulated { get; set; }
    public string End { get; set; } = "";
    public long Blocks { get; set; }
    public long Faults { get; set; }
    public long Omitted { get; set; }
    public long Cycles { get; set; }
    public long BufferBytes { get; set; }
    public long PeakBytes { get; set; }
    public List<CpuPhase> Phases { get; set; } = [];
    public List<CpuFamily> Families { get; set; } = [];
    public List<CpuCore> Cores { get; set; } = [];
    /// Obligations non remplies, puis limites à connaître.
    public List<string> Missing { get; set; } = [];
    public List<string> Limits { get; set; } = [];

    public const string Clean = "exécuté sans écart", Wrong = "écart relevé", NotRun = "non exécuté", NotSupported = "non pris en charge", NotApplicable = "sans objet";
}
