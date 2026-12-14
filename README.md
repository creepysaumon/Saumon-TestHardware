# Saumon-TestHardware

Application Windows qui cherche les composants instables d'un PC. Elle croise deux sources :

- **l'historique de Windows** sur 60 jours : écrans bleus, arrêts brutaux, erreurs WHEA, disques, carte graphique ;
- **des tests de charge vérifiés** : chaque calcul, motif mémoire ou bloc disque est comparé à la valeur attendue.

| Composant | Test |
|---|---|
| Processeur | Chaque cœur seul, tous ensemble, puis à-coups de charge |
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

## Comment le diagnostic évolue

Chaque signe est daté. Les tests réussis **après** lui l'atténuent puis le lèvent ; un nouvel incident remet le compteur à zéro.

| Composant | Soupçon atténué | Sain d'après les tests |
|---|---|---|
| Processeur | 12 min | 60 min |
| Mémoire vive | 12 min | 90 min |
| Carte graphique | 8 min | 30 min |
| Disque | 3 min | 24 min |
| Alimentation, carte mère | 6 min | 30 min |

- Les durées se cumulent. Un test arrêté en route ne compte pas.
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

- `--selftest` contrôle les règles de diagnostic.
- `--worker cpu|ram|gpu|disk seconds=12 inject standalone` lance un test avec une erreur volontaire, qui doit être trouvée
  (code de sortie 2). Pour `disk`, ajouter `path=F:\`. Sans `inject`, le code attendu est 0.
- `--report fichier.html` écrit le rapport sans ouvrir l'interface.

## Limites

- Un test réussi ne prouve pas qu'un composant est sain.
- La température du processeur n'est pas mesurée (il faudrait un pilote noyau). Les mesures en direct de la carte
  graphique ne concernent que NVIDIA.
- L'usage mémoire de Windows lui-même ne peut pas être testé : MemTest86 complète ce point.

## Licence

Copyright (C) 2026 CreepySaumon. Logiciel libre sous licence GNU GPL version 3 (`GPL-3.0-only`), sans aucune garantie. Texte complet : [LICENSE](LICENSE).
