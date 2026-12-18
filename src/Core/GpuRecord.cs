// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace Saumon.Core;

/// Carte graphique vue par OpenCL ou par Windows. Aucun identifiant matériel brut n'est gardé : seulement un repère local haché.
public sealed class GpuDevice
{
    /// Repère local : « u » + empreinte de l'UUID matériel si l'identité est fiable, « n » + empreinte du nom et de l'emplacement sinon.
    public string Id { get; set; } = "";
    /// Ordre d'énumération dans cette session : jamais une identité.
    public int Index { get; set; } = -1;
    public string Name { get; set; } = "";
    public string Vendor { get; set; } = "";
    public string Platform { get; set; } = "";
    public string Driver { get; set; } = "";
    public string OpenCl { get; set; } = "";
    public int ComputeUnits { get; set; }
    public int ClockMhz { get; set; }
    public long GlobalBytes { get; set; }
    public long MaxAllocBytes { get; set; }
    /// Mémoire partagée avec le processeur (carte intégrée), null si inconnu.
    public bool? Shared { get; set; }
    /// « dédiée », « intégrée » ou « inconnue ».
    public string Kind { get; set; } = "inconnue";
    /// L'UUID matériel distingue deux cartes du même modèle et reconnaît une carte remplacée.
    public bool Reliable { get; set; }
    public string IdentityNote { get; set; } = "";
    /// Rapprochement certain avec l'adaptateur DXGI de Windows (même LUID pendant cette session).
    public bool DxgiMatched { get; set; }
    public long DedicatedBytes { get; set; }
    public bool Fp64 { get; set; }
    public bool Fp16 { get; set; }
    public bool Denormals { get; set; }
    /// Faux pour une carte vue par Windows mais inutilisable par OpenCL : Reason dit pourquoi.
    public bool Available { get; set; } = true;
    public string Reason { get; set; } = "";

    [JsonIgnore] public string Key => $"gpu:{Id}";
    [JsonIgnore] public string Title => Name == "" ? "Carte graphique" : Name;

    /// Empreinte courte et salée : reconnaît la même carte sur ce PC sans exposer son identifiant.
    public static string Digest(string prefix, string raw) =>
        prefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("saumon-gpu/" + raw)))[..10].ToLowerInvariant();
}

/// Écart vérifié, ou observation technique, sur une carte : tout ce qu'il faut pour comprendre et rejouer.
public sealed class GpuFault
{
    public int Id { get; set; }
    public string Origin { get; set; } = CpuFault.Divergence;
    /// mémoire, transfert, copie, calcul, référence
    public string Kind { get; set; } = "";
    public string Target { get; set; } = "";
    public string TargetName { get; set; } = "";
    public string Driver { get; set; } = "";
    public string Session { get; set; } = "";
    public string Phase { get; set; } = "";
    public double At { get; set; }
    public string Kernel { get; set; } = "";
    public string Options { get; set; } = "";
    public ulong Seed { get; set; }
    public long Global { get; set; }
    public int Local { get; set; }
    public long Block { get; set; }

    // Mémoire et transferts.
    public int Buffer { get; set; } = -1;
    public long ChunkBytes { get; set; }
    /// Décalage logique exact en octets depuis le début de la plage testée (pas une adresse physique).
    public long Offset { get; set; } = -1;
    public string Pattern { get; set; } = "";
    public int Pass { get; set; }
    public bool Inverted { get; set; }
    public string Direction { get; set; } = "";
    public long Size { get; set; }

    public string Expected { get; set; } = "";
    public string Obtained { get; set; } = "";
    public string Xor { get; set; } = "";
    public int Bits { get; set; }
    /// Comparaisons fausses dans le lot qui a produit cette preuve.
    public long Count { get; set; } = 1;

    /// Arguments qui reproduisent les mêmes entrées logiques sur la même carte. Vide si une donnée manque.
    public string[] Replay { get; set; } = [];
    [JsonIgnore] public string Command => Replay.Length == 0 ? "" : $"Saumon-TestHardware.exe {string.Join(' ', Replay)} standalone";
}

public sealed record GpuPhaseResult(string Name, double Planned, double Actual, long Work, long Faults, string State, string Detail = "");
public sealed record GpuFamily(string Name, long Blocks, string State);

/// Couverture mémoire : chaque quantité a son sens propre, aucune ne se déduit d'une autre.
public sealed class GpuMemory
{
    public long TargetBytes { get; set; }
    public long PeakBytes { get; set; }
    /// Plage logique distincte relue et comparée en entier au moins une fois, sans erreur d'API.
    public long DistinctBytes { get; set; }
    /// Volume cumulé comparé par la carte, toutes passes confondues.
    public long CheckedBytes { get; set; }
    /// Volume relu par le processeur, indépendamment du noyau de contrôle.
    public long CpuCheckedBytes { get; set; }
    public int Passes { get; set; }
    public int BitPositions { get; set; }
    public long ChunkBytes { get; set; }
    public int Buffers { get; set; }
    public string Budget { get; set; } = "";
    public bool Prudent { get; set; }
}

/// Bilan unique et versionné d'un passage sur une carte.
public sealed class GpuSummary
{
    public const string Version = "gpu-1";
    /// Format écrit dans chaque bilan : un fichier d'un autre format n'est jamais lu comme une réussite.
    public string Format { get; set; } = Version;
    public string Engine { get; set; } = "";
    public string Mode { get; set; } = "";
    public string Profile { get; set; } = "";
    public string Session { get; set; } = "";
    public ulong Seed { get; set; }
    public GpuDevice Target { get; set; } = new();
    public double Planned { get; set; }
    /// Durée de charge réelle, sans détection, compilation ni fermeture, mesurées à part.
    public double Elapsed { get; set; }
    public double Detect { get; set; }
    public double Compile { get; set; }
    public double Close { get; set; }
    /// Délai entre la demande d'arrêt et la fin du travail, si un arrêt a été demandé.
    public double? StopLatency { get; set; }
    public bool Complete { get; set; }
    /// Durée nominale acquise : seulement un profil complet, sans écart, hors essai, injection, rejeu ou alimentation.
    public double Credit { get; set; }
    public bool Technical { get; set; }
    public bool Simulated { get; set; }
    /// État de fin, distinct des observations.
    public string End { get; set; } = "";
    public string LastStep { get; set; } = "";
    public long Faults { get; set; }
    public long FaultBits { get; set; }
    public long Omitted { get; set; }
    public long ApiErrors { get; set; }
    /// Calculs de référence pour lesquels le processeur s'est contredit : un signe contre le processeur, jamais une erreur de la carte.
    public long CpuDisagreements { get; set; }
    public long TransferBytes { get; set; }
    public long RoundTrips { get; set; }
    public GpuMemory Memory { get; set; } = new();
    public List<GpuPhaseResult> Phases { get; set; } = [];
    public List<GpuFamily> Families { get; set; } = [];
    public List<string> Missing { get; set; } = [];
    public List<string> Limits { get; set; } = [];

    public const string Done = "terminé", Stopped = "arrêté", Deadline = "échéance dépassée", Lost = "perte du périphérique", Api = "erreur d'API",
        Resource = "ressource indisponible", Build = "compilation refusée", BadReference = "référence de contrôle invalide", Timeout = "délai dépassé",
        Diverged = "écart vérifié", NoDevice = "carte introuvable", Incomplete = "plan incomplet";
    public const string Clean = "exécuté sans écart", Wrong = "écart relevé", NotRun = "non exécuté", Partial = "incomplet", NotSupported = "non pris en charge", Optional = "facultatif, non exécuté";

    /// Cohérence interne et avec la demande. Une liste vide n'est pas une réussite : elle dit seulement que rien n'est impossible.
    public List<string> Problems(string? requested, int errorMessages)
    {
        var p = new List<string>();
        if (Format != Version || Engine == "") p.Add("version du bilan absente ou inconnue");
        if (requested != null && Target.Id != requested) p.Add($"bilan d'une autre carte ({Target.Id} au lieu de {requested})");
        if (Faults < 0 || FaultBits < 0 || Omitted < 0 || Memory.CheckedBytes < 0 || Memory.DistinctBytes < 0 || Elapsed < 0) p.Add("compteurs négatifs");
        if (Memory.DistinctBytes > Memory.PeakBytes) p.Add("plus de mémoire vérifiée que de mémoire obtenue");
        if (Memory.DistinctBytes > 0 && Memory.CheckedBytes < Memory.DistinctBytes) p.Add("volume contrôlé inférieur à la plage vérifiée");
        if (Faults > 0 && FaultBits == 0) p.Add("écarts sans bit différent");
        if (Faults > 0 && errorMessages == 0) p.Add("écarts annoncés sans leur détail");
        if (errorMessages > 0 && Faults == 0) p.Add("détails d'écarts sans écart compté");
        if (Credit > 0 && (!Complete || Faults > 0 || Technical || Simulated || Mode != "full")) p.Add("durée acquise sans protocole complet");
        if (Credit > Planned + 1e-6) p.Add("durée acquise supérieure à la durée prévue");
        if (Complete && Phases.Any(x => x.State != Clean && x.State != Wrong)) p.Add("profil annoncé complet avec une phase incomplète");
        if (Complete && Mode == "full" && Elapsed < Planned - Math.Max(2, Planned * 0.03)) p.Add("profil annoncé complet avant son échéance");
        return p;
    }
}
