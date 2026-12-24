// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using System.Text.Json.Serialization;

namespace Saumon.Core;

/// Résultat d'une relecture après une première observation. Toujours ajouter en fin de liste : les fichiers gardent le numéro.
public enum Reread { NotTried, SameWrong, Correct, OtherWrong }

/// Écart relevé dans la mémoire : la première observation est gardée telle quelle, les relectures viennent ensuite.
/// Word est un index logique dans le tampon de cet essai : ni une adresse physique, ni une barrette.
public sealed class RamFault
{
    public int Id { get; set; }
    /// divergence, injection volontaire, ou référence douteuse (jamais attribuée à la mémoire).
    public string Origin { get; set; } = CpuFault.Divergence;
    public string Engine { get; set; } = "";
    public string Profile { get; set; } = "";
    public string Session { get; set; } = "";
    public ulong Seed { get; set; }
    public string Phase { get; set; } = "";
    public string Motif { get; set; } = "";
    public int Pass { get; set; }
    public bool Down { get; set; }
    public bool Inverted { get; set; }
    public double At { get; set; }
    public int Segment { get; set; }
    public long Word { get; set; } = -1;
    [JsonIgnore] public long Offset => Word * 8;

    public string Expected { get; set; } = "";
    public string Obtained { get; set; } = "";
    public string Xor { get; set; } = "";
    public int Bits { get; set; }
    /// La comparaison par blocs a vu un écart, déjà disparu mot par mot : aucune valeur fausse n'est inventée.
    public bool Vanished { get; set; }
    /// Déplacement de bloc : « donnée altérée », « bloc mal placé », « bloc non écrit », « sentinelle écrasée ». Vide ailleurs.
    public string Nature { get; set; } = "";

    /// Relecture par le même lecteur, puis par un autre cœur physique vérifié ; segment gardé de façon exclusive entre-temps.
    public Reread Same { get; set; }
    public Reread Witness { get; set; }
    public string WitnessWhere { get; set; } = "";
    /// Valeur attendue recalculée de deux façons indépendantes au moment de l'écart.
    public bool ReferenceValid { get; set; } = true;

    /// Faux si le placement du lecteur n'est pas certain : aucun cœur n'est alors désigné et Core vaut -1.
    public bool Located { get; set; }
    public int Core { get; set; } = -1;
    public string Where { get; set; } = "";
    /// Cœur demandé (rang), code rendu par Windows (0 : accepté), puis ce qui a été observé avant et après la lecture du segment.
    public int Asked { get; set; } = -1;
    public int PinResult { get; set; }
    public int SeenGroup { get; set; } = -1;
    public int SeenLogical { get; set; } = -1;
}

/// Comparaisons terminées, en segments entiers, pour un motif, un sens et une polarité. Un remplissage n'y figure jamais.
public sealed record RamSlot(string Motif, string Direction, string Polarity, bool Mandatory, int Planned, int Done, long Faults)
{
    [JsonIgnore] public bool Complete => Planned > 0 && Done >= Planned;
    [JsonIgnore] public string Label => $"{Motif}, {Direction}, {Polarity}";
}

/// Lecteur : cœur demandé, placement vérifié ou non, segments comparés et écarts vus.
public sealed record RamReader(int Core, string Label, bool Verified, long Segments, long Faults);

/// Mémoire vue au départ. Valeurs inconnues : null, jamais zéro par substitution.
public sealed class RamMemory
{
    /// Installée d'après la carte mère, utilisable par Windows, disponible au départ.
    public long? Installed { get; set; }
    public long Usable { get; set; }
    public long Available { get; set; }
    /// Laissée libre pour Windows et les autres programmes ; plancher sous lequel l'essai s'arrête.
    public long Margin { get; set; }
    public long Floor { get; set; }
    /// Cible calculée, puis réellement réservée, puis verrouillée en mémoire vive.
    public long Target { get; set; }
    public long Allocated { get; set; }
    public long Locked { get; set; }
    /// Plus bas niveau de mémoire disponible relevé pendant l'essai.
    public long? Lowest { get; set; }
}

/// Bilan unique et versionné d'un essai de la mémoire vive.
public sealed class RamSummary
{
    public const string Version = "ram-1";
    public string Format { get; set; } = Version;
    public string Engine { get; set; } = "";
    /// full : test autonome ; load : charge combinée ; board : parcours carte mère. Seul full peut valoir une durée.
    public string Mode { get; set; } = "";
    public string Profile { get; set; } = "";
    public string Session { get; set; } = "";
    public ulong Seed { get; set; }
    public double Planned { get; set; }
    public double Elapsed { get; set; }
    /// Repos voulu (rétention), compris dans la durée : ce n'est ni un gel ni du calcul.
    public double Rest { get; set; }
    public RamMemory Memory { get; set; } = new();
    public long SegmentBytes { get; set; }
    /// Zone sur laquelle le profil s'engage, fixée avant le premier travail compté.
    public long Committed { get; set; }

    // Quatre quantités distinctes : aucune ne se déduit d'une autre.
    /// Octets écrits, toutes passes confondues : une activité, jamais une vérification.
    public long Filled { get; set; }
    /// Octets comparés cumulés, toutes passes confondues.
    public long Compared { get; set; }
    /// Plage logique distincte comparée au moins une fois en entier.
    public long Distinct { get; set; }
    /// Plage logique vérifiée pour tous les motifs obligatoires, dans les deux polarités.
    public long Full { get; set; }

    /// Fenêtres de bits mobiles : positions exercées dans les deux polarités sur toutes les fenêtres, volume de ces fenêtres.
    public int WalkPositions { get; set; }
    public long WalkBytes { get; set; }
    /// Plage relue par un autre cœur physique vérifié que celui qui l'avait écrite.
    public long Crossed { get; set; }
    /// Plage relue après un repos sans réécriture, et plus court repos effectif.
    public long Retained { get; set; }
    public double RetainedFor { get; set; }
    /// Cycles obligatoires (0 ou 1), puis cycles complets en plus.
    public int Cycles { get; set; }
    public int ExtraCycles { get; set; }

    public long Faults { get; set; }
    public long FaultBits { get; set; }
    /// Écarts comptés sans être détaillés.
    public long Omitted { get; set; }
    /// Écarts relevés avec une référence qui s'est contredite : gardés, jamais attribués à la mémoire.
    public long ReferenceFaults { get; set; }
    public long Injected { get; set; }
    /// Segments pendant lesquels le lecteur a quitté le cœur demandé.
    public long Migrations { get; set; }

    public bool Complete { get; set; }
    public double Credit { get; set; }
    public bool Technical { get; set; }
    public bool Simulated { get; set; }
    public string End { get; set; } = "";
    public string LastStep { get; set; } = "";
    public List<RamSlot> Slots { get; set; } = [];
    public List<RamReader> Readers { get; set; } = [];
    public List<string> Missing { get; set; } = [];
    public List<string> Limits { get; set; } = [];

    public const string Done = "terminé", Stopped = "arrêté", Deadline = "échéance atteinte avant la couverture prévue", Pressure = "mémoire disponible devenue insuffisante",
        Reserve = "réservation insuffisante", BadReference = "référence de contrôle invalide";
    public const string Up = "croissant", Descending = "décroissant", Shuffled = "permuté", Straight = "motif", Opposite = "inverse";

    /// Cohérence interne et avec la demande. Vide : rien d'impossible, ce qui n'est pas encore une réussite.
    /// errors : preuves de mémoire reçues ; mode : celui demandé au processus.
    public List<string> Problems(string mode, double seconds, int errors)
    {
        var p = new List<string>();
        if (Format != Version || Engine == "") p.Add("version du bilan de la mémoire absente ou inconnue");
        if (Mode != mode) p.Add($"bilan de la mémoire d'un autre mode ({(Mode == "" ? "non dit" : Mode)} au lieu de {mode})");
        if (Math.Abs(Planned - seconds) > 0.5) p.Add("bilan de la mémoire d'un autre essai : la durée prévue ne correspond pas");
        if (Slots == null || Readers == null || Missing == null || Limits == null || Memory == null) { p.Add("bilan de la mémoire tronqué"); return p; }
        if (new[] { Filled, Compared, Distinct, Full, Committed, Memory.Allocated, Memory.Locked, Faults, FaultBits, Omitted, ReferenceFaults, WalkBytes, Crossed, Retained }.Any(x => x < 0)
            || !double.IsFinite(Elapsed) || Elapsed < 0 || !double.IsFinite(Credit) || Credit < 0) p.Add("compteurs négatifs ou illisibles");
        if (Memory.Locked > Memory.Allocated) p.Add("plus de mémoire verrouillée que réservée");
        if (Distinct > Memory.Allocated || Committed > Memory.Allocated) p.Add("plus de mémoire vérifiée que réservée");
        if (Full > Distinct || Full > Committed) p.Add("couverture complète plus grande que la zone comparée");
        if (Compared < Distinct) p.Add("volume comparé inférieur à la plage distincte");
        if (Distinct > 0 && Filled == 0) p.Add("comparaison annoncée sans aucun remplissage");
        if (Slots.Any(s => s.Done < 0 || s.Done > s.Planned || s.Planned < 0)) p.Add("segments terminés impossibles");
        if (Faults > 0 && errors == 0) p.Add("écarts de mémoire annoncés sans leur détail");
        if (errors > 0 && Faults + ReferenceFaults + Injected == 0) p.Add("détails d'écarts de mémoire sans écart compté");
        if (Complete && Mode == "full")
        {
            var need = Slots.Where(s => s.Mandatory).ToList();
            if (need.Count == 0 || Committed == 0) p.Add("profil annoncé complet sans étape obligatoire");
            else if (need.Any(s => !s.Complete)) p.Add("profil annoncé complet avec une étape obligatoire inachevée");
            else if (Full < Committed) p.Add("profil annoncé complet sans toute la zone prévue");
            // Le bilan ne décide pas seul de ce qui était prévu : le plan est recalculé d'après la durée demandée.
            var plan = Workers.RamPlan.Build(Mode, seconds, Seed).Mandatory;
            if (!need.Select(s => s.Motif).SequenceEqual(plan.SelectMany(m => Enumerable.Repeat(m.Name, m.Slots)))) p.Add("profil annoncé complet sans toutes les étapes de ce profil");
            if (plan.Any(m => m.Kind == Workers.RamStepKind.Walk) && WalkPositions < 64) p.Add("profil annoncé complet sans toutes les positions de bits");
            if (plan.Any(m => m.Kind == Workers.RamStepKind.Retain) && Retained <= 0) p.Add("profil annoncé complet sans l'étape de repos");
            if (Elapsed < Planned - Math.Max(2, Planned * 0.03)) p.Add("profil annoncé complet avant son échéance");
        }
        if (Credit > 0 && (!Complete || Faults > 0 || ReferenceFaults > 0 || Technical || Simulated || Mode != "full")) p.Add("durée acquise sans protocole complet");
        if (Credit > Planned + 1e-6) p.Add("durée acquise supérieure à la durée prévue");
        return p;
    }

    /// Étendue des contrôles, pour décider ce qu'une durée peut lever : 0 rien, 1 premier tri, 2 standard, 3 approfondi.
    [JsonIgnore] public int Depth => !Complete || Mode != "full" || Technical || Simulated ? 0
        : Retained > 0 && Slots.Any(s => s.Direction == Shuffled && s.Complete) && WalkPositions == 64 ? 3 : WalkPositions == 64 ? 2 : 1;
}
