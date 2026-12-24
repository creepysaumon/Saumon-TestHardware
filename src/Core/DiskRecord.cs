// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Text.Json.Serialization;

namespace Saumon.Core;

/// Bilan structuré d'un test disque (0.1.4) : ce qui a réellement été écrit, relu et comparé. Absent des anciens fichiers : couverture inconnue.
/// Tous les volumes sont en octets logiques envoyés par l'application ; les écritures internes du SSD restent inconnues.
public sealed class DiskSummary
{
    public const string Done = "terminé", Stopped = "arrêté", Deadline = "échéance atteinte avant la couverture minimale", IoError = "erreur d'entrée-sortie",
        HostDoubt = "référence de l'hôte douteuse", Removed = "support disparu", Denied = "accès refusé", Full = "espace insuffisant", Refused = "essai refusé", Integrity = "arrêt après une donnée fausse";

    /// Volume visé, tel que demandé (« D:\ »). Le parent vérifie qu'il correspond au test lancé.
    public string Target { get; set; } = "";
    /// Empreinte du numéro de série du volume, relevée sur le fichier ouvert : jamais le numéro brut.
    public string Volume { get; set; } = "";
    /// full : essai autonome ; serve : jeu de données gardé ouvert pour le parcours carte mère ; sim : simulation de la recette.
    public string Mode { get; set; } = "full";
    public string Pattern { get; set; } = "";
    public ulong Seed { get; set; }
    public string Profile { get; set; } = "";
    public int LogicalSector { get; set; }
    public int PhysicalSector { get; set; }
    /// Voie d'entrée-sortie réellement utilisée : jamais une promesse sur le cache interne du SSD.
    public string IoMode { get; set; } = "";

    /// Plafond d'écriture accordé pour ce support et cette campagne.
    public long Budget { get; set; }
    /// Taille du fichier annoncée avant le départ : elle n'est jamais réduite après coup.
    public long Planned { get; set; }
    /// Écritures prévues, soumises (réessais compris), terminées.
    public long WritesPlanned { get; set; }
    long? _submitted;
    public long Submitted { get => _submitted ?? 0; set => _submitted = value; }
    /// Faux si le bilan reçu ne disait pas ce qui a été envoyé : ce n'est pas la même chose que zéro.
    [JsonIgnore] public bool SubmittedKnown => _submitted != null;
    public long Written { get; set; }
    /// Octets distincts relus et comparés au moins une fois, octets relus en tout, passes complètes sur toute la plage écrite.
    public long Verified { get; set; }
    public long ReadTotal { get; set; }
    public int Passes { get; set; }

    public bool InjectPlanned { get; set; }
    public bool InjectDone { get; set; }
    public bool InjectSeen { get; set; }

    public int DataFaults { get; set; }
    /// Écarts observés alors que le calcul de référence de l'hôte était douteux : gardés, jamais attribués au disque.
    public int ReferenceFaults { get; set; }
    public int ShortReads { get; set; }
    public int IoErrors { get; set; }
    public int Stalls { get; set; }
    public double SlowestMs { get; set; }

    /// Temps du processeur pour calculer et comparer les données attendues, mesuré à part des accès au disque ; 0 dans les anciens bilans.
    public double CpuSeconds { get; set; }
    public long CpuBytes { get; set; }

    public List<LatencyStat> Latency { get; set; } = [];
    /// Parcours carte mère : une mesure par reprise de lecture, sur le même fichier ; absent sinon.
    public List<LatencyStat>? Rounds { get; set; }
    public string End { get; set; } = "";
    /// Plan demandé intégralement réalisé : écriture complète, première passe complète, injection atteinte si demandée.
    public bool Complete { get; set; }
    public List<string> Missing { get; set; } = [];
    public List<string> Limits { get; set; } = [];
    public bool Simulated { get; set; }

    /// Repère haché de l'emplacement où le disque était branché pendant l'essai, posé par l'application ; vide : inconnu.
    public string Path { get; set; } = "";
    /// Relevés de santé avant et après, posés par l'application (pas par le processus de test).
    public Native.NvmeHealth? Before { get; set; }
    public Native.NvmeHealth? After { get; set; }
    public int? MaxTempC { get; set; }

    [JsonIgnore] public string Coverage => Written == 0 ? "aucune donnée écrite"
        : $"{Size(Verified)} distincts vérifiés sur {Size(Written)} écrits, {Size(ReadTotal)} de lectures cumulées, {Passes} passe{(Passes > 1 ? "s" : "")} complète{(Passes > 1 ? "s" : "")}";

    public static string Size(long b) => b >= 1L << 30 ? $"{b / (double)(1L << 30):0.#} Gio" : b >= 1L << 20 ? $"{b / (double)(1L << 20):0.#} Mio" : $"{b} octets";
    /// Taille sans arrondi : en Gio si une décimale suffit, sinon en Mio (les limites d'écriture sont des multiples de 8 Mio).
    public static string Exact(long b) => b >= 1L << 30 && b * 10 % (1L << 30) != 0 ? $"{b / (double)(1L << 20):0.######} Mio" : Size(b);
    /// Arrondi vers le bas : jamais plus que la valeur réelle.
    public static string AtLeast(long b) => b >= 1L << 30 ? $"{Math.Floor(b * 10.0 / (1L << 30)) / 10:0.#} Gio" : b >= 1L << 20 ? $"{b >> 20} Mio" : $"{b} octets";

    /// Écarts entre ce bilan et le plan demandé. Vide : bilan recevable.
    public List<string> Problems(string target, int dataErrors)
    {
        var p = new List<string>();
        if (!string.Equals(Target, target, StringComparison.OrdinalIgnoreCase)) p.Add($"bilan d'un autre volume ({Target} au lieu de {target})");
        if (Written > Submitted || Verified > Written || Submitted > Budget && Budget > 0) p.Add("compteurs du bilan incohérents");
        if (Complete && (Written == 0 || Verified < Written || Passes < 1)) p.Add("bilan déclaré complet sans relecture de toute la plage écrite");
        if (Complete && InjectPlanned && !(InjectDone && InjectSeen)) p.Add("injection prévue mais non vérifiée");
        if (dataErrors > 0 && DataFaults + ReferenceFaults == 0 && !InjectSeen) p.Add("des données fausses sont signalées, mais le bilan n'en compte aucune");
        return p;
    }
}

/// Distribution bornée des durées d'une catégorie d'accès : histogramme logarithmique, jamais la liste complète.
public sealed class LatencyStat
{
    public string Op { get; set; } = "";
    public int Size { get; set; }
    public int Depth { get; set; } = 1;
    public long Count { get; set; }
    public long Bytes { get; set; }
    /// Temps cumulé des accès de cette catégorie, en secondes.
    public double Seconds { get; set; }
    /// Lectures simultanées : temps écoulé pendant lequel elles ont été servies. Absent : accès un par un, le temps cumulé suffit.
    public double? WallSeconds { get; set; }
    public double MedianMs { get; set; }
    public double P95Ms { get; set; }
    public double P99Ms { get; set; }
    public double MaxMs { get; set; }

    [JsonIgnore] public bool Small => Count < 20;
    [JsonIgnore] public double Span => WallSeconds is > 0 and var w ? w : Seconds;
    [JsonIgnore] public double MBps => Span > 0 ? Bytes / 1e6 / Span : 0;
    [JsonIgnore] public double Iops => Span > 0 ? Count / Span : 0;
    [JsonIgnore] public string Label => $"{Op}, {DiskSummary.Size(Size)}, profondeur {Depth}";
}

/// Écart observé lors d'un test disque : la première observation est gardée telle quelle, la relecture indépendante vient ensuite.
public sealed class DiskFault
{
    public const string Data = "data", Short = "short", Io = "io", Stall = "stall", Removed = "removed", Reference = "reference";
    public int Id { get; set; }
    public string Kind { get; set; } = Data;
    /// divergence, injection, ou référence de l'hôte douteuse (jamais attribuée au SSD).
    public string Origin { get; set; } = CpuFault.Divergence;
    public string Target { get; set; } = "";
    /// Position dans le fichier temporaire : ni un secteur physique fixe, ni une cellule de mémoire flash.
    public long Offset { get; set; }
    public long Block { get; set; }
    public int Requested { get; set; }
    public int Received { get; set; }
    public string Pattern { get; set; } = "";
    public ulong Seed { get; set; }
    /// Premier octet différent, dans le fichier.
    public long ByteOffset { get; set; } = -1;
    public byte Expected { get; set; }
    public byte Read { get; set; }
    public byte Xor => (byte)(Expected ^ Read);
    public long BitsDiffering { get; set; }
    public long BytesDiffering { get; set; }
    /// Motif v2 : bloc dont proviennent les données lues à cet endroit, d'après son repère ; -1 inconnu.
    public long FoundBlock { get; set; } = -1;
    /// non faite, identique (écart persistant), correcte (passager), différente, impossible
    public string Reread { get; set; } = "non faite";
    public string Note { get; set; } = "";
    public double Ms { get; set; }
}

/// Parcours « Carte mère et interconnexions » : chemins observables sollicités séparément puis ensemble. Aucun crédit individuel, aucune mesure de tension ou de piste.
public sealed class BoardSummary
{
    public string Profile { get; set; } = "";
    public int Planned { get; set; }
    public double Actual { get; set; }
    /// Début des phases (heure locale), et préparation du fichier temporaire faite avant elles, hors de leur durée.
    public DateTime? StartAt { get; set; }
    public string Preparation { get; set; } = "";
    public double PreparationSeconds { get; set; }
    /// Liaisons relevées au repos puis sous charge ; périphériques disparus ou passés en erreur pendant le parcours.
    public List<BoardLink> Links { get; set; } = [];
    public List<string> Lost { get; set; } = [];
    public List<BoardPhaseResult> Phases { get; set; } = [];
    /// Résumé par chemin : exercé, non exercé (raison), observé passivement.
    public List<BoardPath> Paths { get; set; } = [];
    /// Inventaire passif : contrôleurs, liaisons, parents communs. Jamais de numéro de série, jamais de numéro d'emplacement M.2 inventé.
    public List<string> Topology { get; set; } = [];
    public List<string> Limits { get; set; } = [];
    /// Hypothèses vérifiables, formulées comme des essais à faire, jamais comme des causes établies.
    public List<string> Hypotheses { get; set; } = [];
    public string Halt { get; set; } = "";
    public bool Stopped { get; set; }
    /// Fins de processus autres qu'une réponse normale à une demande d'arrêt : refus, plantage, fin spontanée, arrêt forcé, bilan manquant.
    public List<BoardExit> Exits { get; set; } = [];
    [JsonIgnore] public List<string> CrashLogs { get; set; } = [];
    public int Orphans { get; set; }
    public bool Simulated { get; set; }
    public bool Complete { get; set; }
    public bool Anomaly { get; set; }
    public string Verdict { get; set; } = "";
    public const string Best = "Aucune anomalie observée sur les chemins testés",
        Partial = "Couverture partielle : certains chemins n'ont pas été exercés, rien n'est conclu pour eux";
}

public sealed class BoardPhaseResult
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public int Planned { get; set; }
    public double Actual { get; set; }
    /// Temps où tous les chemins de la phase travaillaient vraiment en même temps (un processus qui compile encore ne compte pas).
    public double Overlap { get; set; }
    public string State { get; set; } = "non lancée";
    public string Detail { get; set; } = "";
    public string[] Paths { get; set; } = [];
    /// Relectures du SSD pendant la phase (Mo/s utiles), si le SSD y participait ; null sinon.
    public double? DiskRate { get; set; }
    /// Relectures du même fichier pendant cette phase : volume, latences médiane et de queue. Null si l'association n'est pas certaine.
    public LatencyStat? DiskLatency { get; set; }
    /// Échanges vérifiés entre l'ordinateur et la carte graphique pendant la phase (Mo/s) ; null si non mesurés.
    public double? GpuRate { get; set; }
    /// Début de la phase, en secondes depuis le début du parcours.
    public double From { get; set; }
    /// Travail réellement fait par chemin.
    public List<BoardWork> Work { get; set; } = [];
}

/// Path : processeur, mémoire, carte graphique ou SSD. From : secondes depuis le début du parcours. Seconds : temps où ce chemin terminait vraiment du travail.
public sealed record BoardWork(string Path, double From, double Seconds, string Done);

public sealed record BoardPath(string Name, string State, string Detail = "");
