# Saumon-TestHardware

Application Windows qui cherche les composants instables d'un PC. Elle croise deux sources :

- **l'historique de Windows** sur 60 jours : écrans bleus, arrêts brutaux, erreurs WHEA, disques, carte graphique ;
- **des tests de charge vérifiés** : chaque calcul, motif mémoire ou bloc disque est comparé à la valeur attendue.

| Composant | Test |
|---|---|
| Processeur | Neuf familles de calculs, cœur par cœur puis ensemble, avec échanges, à-coups et retour au calme |
| Mémoire vive | Six motifs et leurs inverses, sur 80 % de la mémoire libre (4 Go laissés à Windows) |
| Carte graphique | Transferts PCIe, mémoire vidéo, calcul intensif (OpenCL) |
| Disques | Fichier temporaire écrit sans cache, relu et comparé ; blocages de plus de 3 s signalés |
| Alimentation, carte mère | Processeur, carte graphique et mémoire ensemble |

Chaque test tourne dans un processus séparé. L'étape en cours est écrite sur le disque : après un écran bleu,
rouvrez l'application, elle dira quel test tournait.

## Installer

1. Téléchargez le fichier `.zip` de la [dernière version](https://github.com/creepysaumon/Saumon-TestHardware/releases/latest) et décompressez-le.
2. Ouvrez `Saumon-TestHardware.exe`. Rien d'autre à installer (Windows 10 ou 11, 64 bits).

L'application n'est pas signée : si SmartScreen s'affiche, cliquez sur **Informations complémentaires** puis **Exécuter quand même**.

> **Attention :** les tests poussent le PC à fond. Un composant instable peut provoquer un écran bleu.
> Sauvegardez vos données et enregistrez votre travail avant de commencer.

## Test du processeur

La liste sous la ligne « Processeur » choisit sa durée sans toucher aux autres tests. « Selon le profil » suit le choix général.

| Phase | Rapide, 2 min | Standard, 12 min | Étendu, 30 min | Approfondi, 60 min |
|---|---|---|---|---|
| Préparation et contrôles connus | 3 s | 6 s | 8 s | 12 s |
| Un cœur à la fois | 33 s | 180 s | 450 s | 900 s |
| Un fil par cœur | 16 s | 90 s | 210 s | 420 s |
| Tous les fils | 30 s | 180 s | 480 s | 960 s |
| Caches, échanges, charges mixtes | 10 s | 72 s | 180 s | 360 s |
| Transitions entre charge et repos | 18 s | 120 s | 300 s | 600 s |
| Retour à un seul cœur | 10 s | 72 s | 172 s | 348 s |

Les calculs portent sur les entiers, les nombres à virgule (32 et 64 bits, AVX2 et FMA si le processeur les a), les matrices,
les instructions vectorielles, la compression, SHA-256, le tri, les caches et les échanges entre cœurs. Chaque résultat est
comparé à une valeur connue ou à ses données d'origine. `tools/vecteurs.pl` recalcule ces valeurs connues sans le code de l'application.

**Lire le résultat**

- **Réussi** : aucune erreur, et tout ce qui était prévu a été vérifié. Seul ce cas fait avancer l'état de santé, de la durée prévue.
- **Erreurs trouvées** : le rapport donne le cœur, la phase, les valeurs attendue et obtenue, puis le résultat du même calcul refait
  sur ce cœur et sur un autre. Le bouton « Refaire ce calcul » relance les mêmes données au même endroit, sans changer le diagnostic.
- **Non concluant** : un cœur refusé par Windows, une phase manquante ou un incident matériel relevé par Windows pendant le test.

Une erreur située sur un cœur ne désigne pas toujours ce cœur : la mémoire, l'alimentation ou les réglages du BIOS peuvent donner le même effet.
Un calcul refait avec succès n'efface pas l'erreur : il montre qu'elle est intermittente.

## Comment le diagnostic évolue

Chaque signe est daté. Les tests réussis **après** lui l'atténuent puis le lèvent ; un nouvel incident remet le compteur à zéro.

| Composant | Soupçon atténué | Sain d'après les tests |
|---|---|---|
| Processeur | 12 min | 60 min |
| Mémoire vive | 12 min | 90 min |
| Carte graphique | 8 min | 30 min |
| Disque | 3 min | 24 min |
| Alimentation, carte mère | 6 min | 30 min |

- Les durées se cumulent. Un test arrêté en route, même une seconde avant la fin, ne compte pas.
- Le test « Alimentation » ne compte que pour l'alimentation, même s'il fait travailler le processeur.
- Une erreur constatée en test ne s'efface jamais entièrement : le composant reste à surveiller jusqu'à sa réparation.
- Un signe de plus de 30 jours sans récidive ne rend plus suspect, seulement à surveiller.
- La mauvaise santé annoncée par un disque ne s'efface pas par un test.
- « J'ai réparé ou remplacé ce composant » fait ignorer tout ce qui précède.

## Construire

```powershell
dotnet publish src -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist
```

Il faut le SDK .NET 9. Le script `tools/icone.ps1` redessine l'icône.

## Vérifier

- `--selftest` contrôle le diagnostic et le test du processeur, avec des processeurs et une horloge simulés. Aucune charge longue.
- `--worker cpu|ram|gpu|disk seconds=12 inject standalone` lance un test avec une erreur volontaire, qui doit être trouvée.
  Pour `disk`, ajouter `path=F:\`.
- `--report fichier.html` écrit le rapport sans ouvrir l'interface.

Codes de sortie d'un test : `0` complet et sans erreur, `2` erreurs trouvées, `3` non concluant ou arguments refusés.

Options du test processeur :

| Option | Effet |
|---|---|
| `seconds=1800` | Durée ; 120, 720, 1800 et 3600 sont les profils de l'application. En dessous de 120, essai technique sans valeur pour la santé |
| `mode=all` | Charge soutenue seulement, comme dans le test de l'alimentation |
| `cores=0,1` | Essai limité à ces cœurs, sans valeur pour la santé |
| `seed=42` | Données choisies, pour les retrouver à l'identique |
| `mode=replay …` | Refait un calcul. La commande complète figure dans le rapport |

Exemple de rejeu :

```powershell
.\Saumon-TestHardware.exe --worker cpu mode=replay group=0 logical=6 kernel=int64-v1 path=scalaire seed=42 block=17 seconds=12 standalone
```

## Limites

- Un test réussi ne prouve pas qu'un composant est sain.
- Un rejeu reproduit les données et le cœur, pas la fréquence, la température ni l'état électrique d'origine.
- Le test du processeur ne règle ni tension, ni fréquence, et n'utilise pas AVX-512.
- La température du processeur n'est pas mesurée (il faudrait un pilote noyau). Les mesures en direct de la carte
  graphique ne concernent que NVIDIA.
- L'usage mémoire de Windows lui-même ne peut pas être testé : MemTest86 complète ce point.

## Licence

Copyright (C) 2026 CreepySaumon. Logiciel libre sous licence GNU GPL version 3 (`GPL-3.0-only`), sans aucune garantie. Texte complet : [LICENSE](LICENSE).
