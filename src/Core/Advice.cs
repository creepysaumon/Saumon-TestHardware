// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 CreepySaumon

namespace Saumon.Core;

public enum FixKind
{
    /// Ouvre une page web, un réglage de Windows ou un dossier.
    Open,
    /// Lance une commande dans une console administrateur qui reste ouverte à la fin.
    AdminConsole,
    /// Lance un programme en administrateur, sans console.
    AdminProgram,
    /// Prépare un test précis de l'application (Target = identifiant du test) : rien ne démarre avant un second clic.
    RunTest,
}

/// Action proposée par un bouton. Confirm : but, portée et effet, présentés avant d'agir hors de l'application avec des droits d'administrateur.
public sealed record Fix(string Label, FixKind Kind, string Target, string Args = "", string? Confirm = null);

public sealed record Advice(string Text, params Fix[] Fixes)
{
    /// Le libellé vient du plan qui sera lancé : durée et opération ne peuvent pas diverger.
    static Fix[] Test(SystemInfo sys, string id) => Targeted.For(sys, id) is { } t ? [new(t.Label, FixKind.RunTest, id)] : [];

    static readonly Fix Bios = new("Redémarrer dans le BIOS", FixKind.AdminProgram, "shutdown.exe", "/r /fw /t 5",
        "Le PC va s'éteindre dans 5 secondes, puis redémarrer dans les réglages de la carte mère (BIOS). Enregistrez votre travail et notez ce que vous voulez y changer : cette aide ne sera plus affichée.");

    public static IEnumerable<Advice> For(ComponentReport c, SystemInfo sys)
    {
        switch (c.Key.Split(':')[0])
        {
            case "cpu":
                yield return new("Testez longuement le processeur seul : une erreur qui revient sur le même cœur renforce cette piste, sans exclure la mémoire, l'alimentation ou un réglage du BIOS.", Test(sys, "cpu"));
                yield return new("Dans le BIOS, revenez aux réglages par défaut (chez Intel : « Intel Default Settings »).", Bios);
                yield return new("Installez le dernier BIOS de la carte mère.",
                    new Fix("Chercher le dernier BIOS", FixKind.Open, "https://www.google.com/search?q=" + Uri.EscapeDataString($"{sys.Board} BIOS support")));
                if (sys.CpuModel is 0xB7 or 0xBF)
                    yield return new("Si l'erreur revient avec les réglages d'origine du BIOS et une mémoire testée sans erreur, contactez Intel : la garantie de ces modèles a été prolongée de 2 ans.",
                        new Fix("Ouvrir l'assistance Intel", FixKind.Open, "https://www.intel.com/content/www/us/en/support.html"));
                break;

            case "ram":
                yield return new("Testez longuement la mémoire.", Test(sys, "ram"));
                yield return new("Si le test trouve des erreurs, désactivez XMP/EXPO dans le BIOS puis recommencez.", Bios);
                yield return new("Testez ensuite une barrette à la fois, dans le même emplacement : cela départage les barrettes et l'emplacement.");
                yield return new("Windows garde une partie de la mémoire : un test au démarrage complète celui-ci.",
                    new Fix("Diagnostic mémoire de Windows", FixKind.AdminProgram, "mdsched.exe", "", "Windows va proposer de redémarrer le PC pour tester la mémoire avant son démarrage. Rien n'est modifié sur le PC. Enregistrez votre travail avant d'accepter le redémarrage."),
                    new Fix("Site de MemTest86", FixKind.Open, "https://www.memtest86.com/"));
                break;

            case "gpu":
                yield return new(c.Key == "gpu" ? "Testez longuement chaque carte graphique : un incident de Windows ne dit pas laquelle est en cause." : "Testez longuement cette carte graphique.", Test(sys, c.Key));
                string names = string.Join(" ", sys.Gpus);
                string url = names.Contains("NVIDIA") ? "https://www.nvidia.com/fr-fr/drivers/"
                    : names.Contains("AMD") || names.Contains("Radeon") ? "https://www.amd.com/fr/support/download/drivers.html"
                    : "https://www.intel.com/content/www/us/en/support.html";
                yield return new("Retirez tout overclocking, puis réinstallez proprement le pilote graphique.", new Fix("Télécharger le pilote", FixKind.Open, url));
                yield return new("Vérifiez que le câble d'alimentation de la carte est enfoncé à fond et n'a pas chauffé.");
                break;

            case "disk":
                if (sys.Disks.FirstOrDefault(d => d.Key == c.Key) is not { } disk) break;
                yield return new("Sauvegardez dès maintenant vos fichiers importants sur un autre disque.",
                    disk.Letters.Select(l => new Fix($"Ouvrir {l}:", FixKind.Open, $@"{l}:\")).ToArray());
                // /scan examine le volume sans le démonter ; Windows peut corriger en ligne de petites anomalies (Microsoft Learn, chkdsk).
                yield return new("Vérifiez le système de fichiers.",
                    disk.Letters.Select(l => new Fix($"Vérifier {l}:", FixKind.AdminConsole, $"chkdsk {l}: /scan", "", $"Windows va examiner le système de fichiers du disque {l}: sans l'arrêter. Il peut corriger lui-même de petites anomalies de classement : faites d'abord vos sauvegardes. Le résultat s'affichera dans une fenêtre noire qui reste ouverte.")).ToArray());
                yield return new("Une fois vos fichiers en sécurité, testez l'intégrité de ce disque.", Test(sys, c.Key));
                string? tool = disk.Model.Contains("KINGSTON", StringComparison.OrdinalIgnoreCase) ? "https://www.kingston.com/ssdmanager"
                    : disk.Model.StartsWith("CT") || disk.Model.Contains("Crucial", StringComparison.OrdinalIgnoreCase) ? "https://www.crucial.fr/support/storage-executive" : null;
                yield return new("Mettez à jour son micrologiciel.", tool == null ? [] : [new Fix("Outil du fabricant", FixKind.Open, tool)]);
                yield return new("Si les erreurs reviennent, essayez un autre emplacement M.2 ou un autre câble avant d'envisager un remplacement : cela départage le disque et sa liaison.");
                break;

            case "power":
                yield return new("Vérifiez les connecteurs d'alimentation (24 broches, processeur, carte graphique) et branchez le PC sur une autre prise.");
                yield return new("Sollicitez tout le PC à la fois. S'il s'éteint alors que les tests séparés passent, essayez une autre alimentation.",
                    Test(sys, "power"));
                break;

            case "software":
                yield return new("Contrôlez et réparez les fichiers de Windows.", new Fix("Réparer Windows (sfc)", FixKind.AdminConsole, "sfc /scannow", "", "Windows va contrôler ses propres fichiers et remplacer ceux qui sont abîmés. Vos documents ne sont pas touchés. Comptez environ 15 minutes ; le résultat s'affichera dans une fenêtre noire qui reste ouverte."));
                yield return new("Si sfc n'a pas pu tout réparer, réparez l'image de Windows, puis relancez sfc.",
                    new Fix("Réparer l'image (DISM)", FixKind.AdminConsole, "dism /Online /Cleanup-Image /RestoreHealth", "", "Windows va réparer la réserve de fichiers dont il se sert pour se réparer lui-même, en les téléchargeant si besoin depuis Windows Update. Vos documents ne sont pas touchés. Cela peut durer plus de 20 minutes."));
                yield return new("Installez les mises à jour de Windows et des pilotes.", new Fix("Windows Update", FixKind.Open, "ms-settings:windowsupdate"));
                yield return new("Mettez à jour ou désinstallez temporairement l'antivirus, le VPN et les outils de sauvegarde, un par un.",
                    new Fix("Applications installées", FixKind.Open, "ms-settings:appsfeatures"));
                break;
        }
    }
}
