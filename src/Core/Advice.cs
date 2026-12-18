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
    /// Lance un test de l'application en durée Approfondi (Target = identifiant du test).
    RunTest,
}

/// Action proposée par un bouton. Confirm : question posée avant d'agir, si l'effet est gênant.
public sealed record Fix(string Label, FixKind Kind, string Target, string Args = "", string? Confirm = null);

public sealed record Advice(string Text, params Fix[] Fixes)
{
    static Fix Test(string id, string label) => new(label, FixKind.RunTest, id);

    static readonly Fix Bios = new("Redémarrer dans le BIOS", FixKind.AdminProgram, "shutdown.exe", "/r /fw /t 5",
        "Le PC va redémarrer et ouvrir le BIOS. Enregistrez d'abord votre travail.");

    public static IEnumerable<Advice> For(ComponentReport c, SystemInfo sys)
    {
        switch (c.Key.Split(':')[0])
        {
            case "cpu":
                yield return new("Testez longuement le processeur : une erreur sur un seul cœur est une preuve nette.", Test("cpu", "Lancer le test approfondi (1 h)"));
                yield return new("Dans le BIOS, revenez aux réglages par défaut (chez Intel : « Intel Default Settings »).", Bios);
                yield return new("Installez le dernier BIOS de la carte mère.",
                    new Fix("Chercher le dernier BIOS", FixKind.Open, "https://www.google.com/search?q=" + Uri.EscapeDataString($"{sys.Board} BIOS support")));
                if (sys.CpuModel is 0xB7 or 0xBF)
                    yield return new("Si une erreur est confirmée, faites jouer la garantie : Intel l'a prolongée de 2 ans pour ces modèles.",
                        new Fix("Ouvrir l'assistance Intel", FixKind.Open, "https://www.intel.com/content/www/us/en/support.html"));
                break;

            case "ram":
                yield return new("Testez longuement la mémoire.", Test("ram", "Lancer le test approfondi (1 h 30)"));
                yield return new("Si le test trouve des erreurs, désactivez XMP/EXPO dans le BIOS puis recommencez.", Bios);
                yield return new("Testez ensuite une barrette à la fois, dans le même emplacement, pour trouver la fautive.");
                yield return new("Windows garde une partie de la mémoire : un test au démarrage complète celui-ci.",
                    new Fix("Diagnostic mémoire de Windows", FixKind.AdminProgram, "mdsched.exe"),
                    new Fix("Site de MemTest86", FixKind.Open, "https://www.memtest86.com/"));
                break;

            case "gpu":
                yield return new(c.Key == "gpu" ? "Testez longuement chaque carte graphique : un incident de Windows ne dit pas laquelle est en cause." : "Testez longuement cette carte graphique.", Test(c.Key, c.Key == "gpu" ? "Tester toutes les cartes (30 min chacune)" : "Lancer le test étendu (30 min)"));
                string names = string.Join(" ", sys.Gpus);
                string url = names.Contains("NVIDIA") ? "https://www.nvidia.com/fr-fr/drivers/"
                    : names.Contains("AMD") || names.Contains("Radeon") ? "https://www.amd.com/fr/support/download/drivers.html"
                    : "https://www.intel.com/content/www/us/en/support.html";
                yield return new("Retirez tout overclocking, puis réinstallez proprement le pilote graphique.", new Fix("Télécharger le pilote", FixKind.Open, url));
                yield return new("Vérifiez que le câble d'alimentation de la carte est enfoncé à fond et n'a pas chauffé.");
                break;

            case "disk":
                if (sys.Disks.FirstOrDefault(d => d.Key == c.Key) is not { } disk) break;
                yield return new("Sauvegardez dès maintenant les données importantes de ce disque.",
                    disk.Letters.Select(l => new Fix($"Ouvrir {l}:", FixKind.Open, $@"{l}:\")).ToArray());
                // /scan examine le volume sans le démonter ni rien y réparer.
                yield return new("Vérifiez le système de fichiers.",
                    disk.Letters.Select(l => new Fix($"Vérifier {l}:", FixKind.AdminConsole, $"chkdsk {l}: /scan")).ToArray());
                yield return new("Testez longuement ce disque.", Test(c.Key, "Lancer le test approfondi (12 min)"));
                string? tool = disk.Model.Contains("KINGSTON", StringComparison.OrdinalIgnoreCase) ? "https://www.kingston.com/ssdmanager"
                    : disk.Model.StartsWith("CT") || disk.Model.Contains("Crucial", StringComparison.OrdinalIgnoreCase) ? "https://www.crucial.fr/support/storage-executive" : null;
                yield return new("Mettez à jour son micrologiciel.", tool == null ? [] : [new Fix("Outil du fabricant", FixKind.Open, tool)]);
                yield return new("Si les erreurs reviennent, essayez un autre emplacement M.2 ou un autre câble, puis remplacez-le.");
                break;

            case "power":
                yield return new("Vérifiez les connecteurs d'alimentation (24 broches, processeur, carte graphique) et branchez le PC sur une autre prise.");
                yield return new("Sollicitez tout le PC à la fois. S'il s'éteint alors que les tests séparés passent, essayez une autre alimentation.",
                    Test("power", "Lancer le test combiné (30 min)"));
                break;

            case "software":
                yield return new("Contrôlez et réparez les fichiers de Windows.", new Fix("Réparer Windows (sfc)", FixKind.AdminConsole, "sfc /scannow"));
                yield return new("Si sfc n'a pas pu tout réparer, réparez l'image de Windows, puis relancez sfc.",
                    new Fix("Réparer l'image (DISM)", FixKind.AdminConsole, "dism /Online /Cleanup-Image /RestoreHealth"));
                yield return new("Installez les mises à jour de Windows et des pilotes.", new Fix("Windows Update", FixKind.Open, "ms-settings:windowsupdate"));
                yield return new("Mettez à jour ou désinstallez temporairement l'antivirus, le VPN et les outils de sauvegarde, un par un.",
                    new Fix("Applications installées", FixKind.Open, "ms-settings:appsfeatures"));
                break;
        }
    }
}
