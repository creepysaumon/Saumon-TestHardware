// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

using Saumon.Core.Updates;
using Saumon.Workers;

namespace Saumon;

public static class Program
{
    /// Un seul exécutable : interface par défaut, ou processus de test isolé avec « --worker ».
    /// Isoler chaque test permet de survivre à un plantage (accès invalide, instruction illégale)
    /// provoqué par un matériel défectueux, et de savoir ce qui tournait à ce moment.
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length >= 2 && args[0] == "--worker")
        {
            // Une liste de cartes n'est pas une charge. Tout le reste empêche de remplacer les fichiers de l'application, et inversement.
            using var place = args.Contains("mode=list") ? null : UpdateProgram.EnterTest();
            return place == null && !args.Contains("mode=list") ? WorkerHost.Refuse("Une mise à jour de l'application est en cours. Aucun test lancé : réessayez dans un instant.") : WorkerHost.Run(args[1], args[2..]);
        }
        if (args.Length >= 3 && args[0] == "--faux-worker") return FakeWorker.Run(args[1], args[2], args[3..]); // recette seulement : aucun matériel
        if (args.Length >= 1 && args[0] == "--selftest") return SelfTest.Run(args.Length > 1 ? args[1] : "");
        if (args.Length >= 1 && args[0] is "--report" or "--report-both") return ReportCommand.Run(args);
        if (args.Length >= 3 && args[0] == "--faux-campagne") return FakeCampaign.Run(args[1], args[2..]); // recette seulement : machine fictive et processus factices
        // Avant toute fenêtre : une demande mal écrite donne l'aide et un code, jamais l'interface ni une campagne.
        if (Headless.Asked(args)) return Headless.Run(args);
        if (args.Length >= 2 && args[0] == "--demo") return DemoReports.Write(args[1]);
        if (args.Length >= 2 && args[0] == "--exemples") return DemoReports.WriteExamples(args[1]);
        if (args.Length >= 2 && args[0] == "--captures") return WindowShots.Write(args[1]);
        if (args.Length >= 1 && args[0] is "--help" or "-h" or "/?") return Help();

        if (args is [UpdateHelper.Apply or UpdateHelper.Restore, _]) return UpdateProgram.Helper(args[0], args[1]);
        // Option inconnue ou incomplète : aide et code 2, pas de fenêtre. Un script mal écrit ne doit pas rester bloqué sur une interface.
        if (args.Length > 0 && args[0].StartsWith('-') && args[0] is not ("--restart" or UpdateHelper.After)) { Console.Error.WriteLine($"Option inconnue ou incomplète : {args[0]}"); Help(); return Headless.Invalid; }
        if (UpdateHelper.Home(Installation.Current.Dir) is { } home) return UpdateProgram.Rescue(home);
        // Version que l'auxiliaire vient de lancer : elle seule porte l'identifiant de la mise à jour.
        string? after = args is [UpdateHelper.After, var id] ? id : null;

        using var mutex = new Mutex(true, "Saumon-TestHardware-UI", out bool first);
        if (!first && !args.Contains("--restart") && after == null) return 0;
        if (UpdateProgram.BeforeWindow(after) is { } code) return code;
        using var updates = UpdateProgram.Service();
        var app = new App();
        app.InitializeComponent();
#if RECETTE
        return app.Run(Recette.Window(updates, after));
#else
        return app.Run(new MainWindow(updates: updates, after: after));
#endif
    }

    /// Aide intégrée : mêmes commandes et mêmes limites que le README.
    static int Help()
    {
        using var o = new StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false));
        o.Write("""
            Saumon-TestHardware : cherche les composants instables d'un PC.

            Sans argument : ouvre l'interface.
              --report fichier.html          rapport sans ouvrir l'interface, page web
              --report fichier.json          le même en JSON, pour un outil ou une IA
              --report-both dossier          les deux, dans un nouveau sous-dossier ; un ancien rapport n'est jamais remplacé
                                             codes : 0 écrit, 2 demande refusée, 5 rapport non écrit
              --no-gui --config fichier.json ACTION
                                             campagne sans interface : --validate, --dry-run, --run ou --recover-only ; détail avec --no-gui --help
              --demo dossier                 rapports de démonstration sur données fictives
              --exemples dossier             deux rapports d'exemple, page et JSON : test terminé, puis test coupé avec une preuve
              --captures dossier             images de la fenêtre sur données fictives
              --selftest [regles|programmes|maintenant|periode|incidents|disque|campagnes|carte-mere|processus|demos|ram|charge|preuves|identite|durees|guides|reprise|trace|rapports|cli|fenetre|sauvegardes|parcours|maj|fenetre-maj|cpu|gpu]
                                             recette simulée, sans charge réelle ; sans nom, tout
              --worker cpu|ram|gpu|disk ...  un test seul, dans ce processus

            Disques (aucune écriture sans votre choix ; vos fichiers ne servent jamais de jeu d'essai) :
              --worker disk path=F:\ sizegb=1 seconds=30 standalone inject
                fichier temporaire neuf sur F:, relu et comparé, erreur volontaire à retrouver
              Options : folder=F:\Essais  maxgb=8  pattern=v1|v2  seed=0x5EED5EED5EED5EED  depth=1|4  rest=60  mode=replay
              Plafond d'écriture selon la durée : 2 Gio (1 min), 8 Gio (3 min), 24 Gio au plus.
              Refusé : chemin réseau, relatif ou de périphérique ; taille hors de 0 à 24 Gio ; option inconnue ;
                disque en alerte critique ou en lecture seule ; autre essai en cours sur ce disque.

            Carte mère et interconnexions : depuis l'interface (analyse passive, ou 2, 8, 30, 60 min).
            Un fichier temporaire (2 Gio au plus) est préparé avant, à part ; chaque chemin est repris seul à la fin.
              --worker gpu mode=link seconds=30 standalone
                la charge graphique du parcours : transferts vérifiés et calcul alternés
            Aucune mesure de tension, d'étage d'alimentation ou de piste.

            Mémoire vive :
              --worker ram seconds=720 standalone      étapes fixées avant le départ, zone vraiment vérifiée dans le bilan
              Options : maxgb=8  share=0.8  seed=42  mode=full|load|board  inject

            Codes de sortie d'un test : 0 complet sans erreur, 2 erreurs trouvées, 3 non concluant ou refusé.
            """);
        return 0;
    }
}
