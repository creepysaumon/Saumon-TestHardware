# Saumon-TestHardware

Application Windows qui cherche les composants instables d'un PC. Elle croise deux sources :

- **l'historique de Windows** sur 60 jours : écrans bleus, arrêts brutaux, erreurs WHEA, disques, carte graphique ;
- **des tests de charge vérifiés** : chaque calcul, motif mémoire ou bloc disque est comparé à la valeur attendue.

| Composant | Test |
|---|---|
| Processeur | Neuf familles de calculs, cœur par cœur puis ensemble, avec échanges, à-coups et retour au calme |
| Mémoire vive | Six motifs et leurs inverses, sur 80 % de la mémoire libre (4 Go laissés à Windows) |
| Cartes graphiques | Une carte après l'autre : transferts, mémoire de la carte, calculs vérifiés par le processeur, alternances de charge (OpenCL) |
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

## Test de la carte graphique

Chaque carte est testée à part, l'une après l'autre : un succès sur une carte ne vaut rien pour une autre. Au-dessus des lignes
« Carte graphique », une liste choisit **la carte** (ou toutes) et une autre **la durée par carte**, sans toucher aux autres tests.
« Selon le profil » donne 1, 8 ou 30 min selon le choix général. Avec « Toutes », la durée totale affichée est le nombre de cartes
multiplié par cette durée. Une carte que Windows voit mais qu'OpenCL ne voit pas reste listée, avec la raison.

| Phase | Rapide, 1 min | Standard, 8 min | Étendu, 30 min | Approfondi, 60 min |
|---|---|---|---|---|
| Contrôles connus et calibrage | 4 s | 12 s | 20 s | 30 s |
| Transferts hôte ↔ carte | 8 s | 48 s | 150 s | 300 s |
| Mémoire de la carte | 18 s | 150 s | 600 s | 1200 s |
| Calcul vérifié soutenu | 14 s | 120 s | 450 s | 900 s |
| Calcul et mémoire ensemble | 8 s | 84 s | 300 s | 600 s |
| Alternances de charge et de repos | 5 s | 48 s | 210 s | 420 s |
| Contrôle final | 3 s | 18 s | 70 s | 150 s |

Ce qui est vérifié :

- **Transferts** : de 1 octet à 64 Mio, à des décalages variés, entourés de sentinelles, puis copies entre deux zones de la carte.
  Sur une carte intégrée, on parle d'« échanges hôte ↔ GPU » : rien n'y désigne un bus PCIe.
- **Mémoire** : la quantité visée part du budget que Windows accorde au processus, moins une marge ; sinon le test est prudent
  (la moitié de la mémoire annoncée, présentée comme un plafond, pas comme une mesure). Une carte à mémoire partagée est aussi
  bornée par la mémoire vive libre. Motifs : adresse et graine, aléatoire, adresse, 0/1, damier, bit mobile, bandes, parcours permuté,
  chacun suivi de son inverse ; une partie est relue par le processeur avant le contrôle de la carte.
- **Calculs** : entiers, FP32 (fma scalaire et vectorielle, produit puis somme séparés), matrices en mémoire locale, FP64 si la carte
  l'a, charge soutenue. Chaque résultat est comparé à une valeur calculée par le processeur. Cette valeur est calculée deux fois, avec une autre répartition entre les cœurs : si le processeur se contredit, la valeur trouvée deux fois est gardée et c'est compté contre le processeur, jamais contre la carte. Cinq exécutions identiques sur la carte
  ne servent qu'à mesurer la répétabilité : si elles sont d'accord entre elles mais pas avec le processeur, c'est un écart.
- `tools/vecteurs-gpu.pl` recalcule les valeurs connues des motifs et des calculs sans le code de l'application.

**Lire le résultat**

- **Réussi** : le plan complet de ce profil a tourné sans écart. Seul ce cas compte pour l'état de santé de cette carte, de la durée prévue.
- **Écarts relevés** : chaque preuve donne la carte, la phase, l'instant, le motif ou le calcul, l'attendu, le lu, le XOR et la commande
  pour le rejouer. Les boutons « Refaire ce motif », « Refaire ce calcul » et « Copier la commande » sont dans l'historique.
  Un rejeu se fait dans une nouvelle allocation : il ne garantit pas les mêmes cellules et n'efface rien.
- **Non concluant** : arrêt, phase incomplète, mémoire introuvable, compilation refusée, carte bloquée, ou réinitialisation du pilote.
  Une réinitialisation du pilote sans résultat faux est un **incident** : elle est signalée telle quelle, sans inventer d'erreur de calcul.

Un décalage dans la mémoire de la carte ne désigne ni une adresse physique stable, ni une puce : le test ne localise pas une puce.
Le test ne modifie jamais les réglages TDR, tensions, fréquences ou ventilateurs. Les mesures en direct (température, puissance,
fréquence) ne viennent que de `nvidia-smi` pour la carte NVIDIA de même UUID ; sinon elles sont « indisponibles », jamais 0 °C.

## Comment le diagnostic évolue

Chaque signe est daté. Les tests réussis **après** lui l'atténuent puis le lèvent ; un nouvel incident remet le compteur à zéro.

| Composant | Soupçon atténué | Sain d'après les tests |
|---|---|---|
| Processeur | 12 min | 60 min |
| Mémoire vive | 12 min | 90 min |
| Chaque carte graphique | 8 min | 30 min |
| Disque | 3 min | 24 min |
| Alimentation, carte mère | 6 min | 30 min |

- Les durées se cumulent. Un test arrêté en route, même une seconde avant la fin, ne compte pas.
- Le test « Alimentation » ne compte que pour l'alimentation, même s'il fait travailler le processeur.
- Les cartes graphiques se comptent chacune à part ; le « système graphique » (signes de Windows qui ne désignent aucune carte) ne s'atténue jamais plus que la carte la moins testée ; les tests de la version 0.1.1, sans carte précise, ne comptent que pour lui. Une carte sans UUID matériel a une identité non garantie : ses sessions ne se cumulent pas.
- Une erreur constatée en test ne s'efface jamais entièrement : le composant reste à surveiller jusqu'à sa réparation.
- Un signe de plus de 30 jours sans récidive ne rend plus suspect, seulement à surveiller.
- La mauvaise santé annoncée par un disque ne s'efface pas par un test.
- « J'ai réparé ou remplacé ce composant » fait ignorer tout ce qui précède.

### Réinitialiser, « J'ai réparé », « Tout effacer »

| Bouton | Ce qu'il fait | Ce qu'il ne fait pas |
|---|---|---|
| **Réinitialiser toutes les alertes matérielles** | Ouvre une nouvelle période pour tout le matériel. Les anciens incidents et tests restent consultables, mais seuls les nouveaux résultats comptent. Les composants passent à « À tester depuis la réinitialisation » tant que rien de récent ne permet de conclure. | Ni réparation, ni validation : rien ne devient vert. Aucun journal de Windows n'est effacé, aucun test n'est supprimé. |
| **J'ai réparé ou remplacé ce composant** | Même effet, pour un seul composant. | Ne touche pas aux autres composants. |
| **Tout effacer** (dans l'historique) | Supprime définitivement les résultats de test et les réparations déclarées. | N'efface pas le journal de Windows et laisse la réinitialisation en place : rien d'archivé ne revient sans le dire. |

Détail des règles de la réinitialisation :

- La limite est fixée au moment de la confirmation, enregistrée en UTC dans `periode.json` (fichier distinct de `reparations.json`), et affichée en heure locale. Tout ce qui est daté **au plus tard** à la limite est archivé, ce qui la suit compte ; deux éléments à la même heure ont le même sort.
- Dates : une date UTC est prise telle quelle, une date locale (résultats, journal de Windows) est convertie par le fuseau de Windows, une date sans fuseau (anciens fichiers) est lue comme une heure locale. Les comparaisons se font en UTC : le changement d'heure n'a pas d'effet.
- Pour chaque composant, la limite la plus récente l'emporte : réinitialisation globale ou réparation déclarée. Les observations sont filtrées avant de compter les récidives et les tests réussis : un ancien et un nouvel écran bleu au même endroit ne forment pas une récidive, et les compteurs de tests repartent de zéro.
- Les copies d'événements gardées avec un test suivent la date de l'événement : une copie antérieure à la limite ne ressurgit pas, même après redémarrage ou relecture. Un événement écrit par Windows après la limite compte, même s'il peut décrire un incident un peu antérieur : il vaut mieux l'afficher que le cacher.
- Restent affichés : l'état actuel des composants (alerte critique NVMe, réserve épuisée, mauvaise santé déclarée par Windows), les alertes logicielles autonomes (par exemple un écran bleu 0x9F de gestion d'énergie d'un pilote). Une hypothèse logicielle tirée seulement d'anciens incidents matériels part dans l'archive avec eux.
- Compteur d'erreurs d'intégrité d'un disque NVMe : la valeur totale reste visible comme contexte. Avec un relevé fiable du même disque au moment de la réinitialisation, 12 → 13 donne « 1 nouvelle erreur d'intégrité depuis la réinitialisation », 12 → 12 ne donne rien de nouveau. Disque sans numéro de série, remplacé, compteur plus bas ou relevé absent : « évolution inconnue », jamais une réparation ni une bonne santé.
- « Annuler la dernière réinitialisation », dans l'historique, rétablit la précédente (ou aucune). Ce qui a été observé entre-temps reste pris en compte.
- Le bouton est indisponible pendant les tests, un rejeu, la lecture de l'historique et un enregistrement. Le nouveau diagnostic n'apparaît qu'après un enregistrement réussi ; en cas d'échec, rien ne change et la raison est affichée.
- Fichier `periode.json` illisible ou d'une version plus récente : il est gardé tel quel (une copie `periode.illisible-….json` est faite avant tout remplacement), les alertes s'affichent comme sans réinitialisation, et un message le dit. Une limite postérieure à l'heure du PC (horloge reculée) est ignorée et signalée, pour ne jamais masquer un incident récent.

### Incidents : des symptômes liés ne comptent pas comme plusieurs pannes

Un même problème laisse souvent plusieurs traces : arrêt du PC pendant un test, redémarrage noté par Windows, écran bleu, disque relancé, erreur NTFS. Le diagnostic distingue :

- les **observations** (chaque trace, avec sa source et son heure) ;
- les **incidents** (observations rapprochées, comptées une seule fois) ;
- les **conclusions fiables** (un calcul faux vérifié, reproduit sur ce chemin de test) ;
- ce qu'il faut **vérifier en premier**.

Le regroupement est fait par une seule fonction, déterministe, partagée par la fenêtre, le rapport HTML et `--report` :

- Doublons retirés d'abord (même source et même numéro d'enregistrement à la même seconde, ou même contenu à la même heure) ; l'ordre de lecture ne change rien.
- Chaque observation est comparée à la **première** de l'incident, jamais à la dernière : A proche de B et B proche de C ne relie pas A à C. Un lien seulement possible (proches dans le temps, démarrage suivant inconnu) est affiché comme tel, sans regrouper.
- Liens retenus : même session de test ; pendant la session ; même redémarrage (démarrage suivant l'arrêt) ; même code d'écran bleu, enregistré par deux sources dans les 10 minutes ; même composant et même famille d'événements à moins de 1 minute (2 minutes pour le stockage) ; identifiants concordants (port de stockage, disque, lettre de volume).
- Les signes d'un même incident ne s'additionnent pas dans le score : seul le plus fort compte. Les conseils d'un composant touché seulement par un incident partagé renvoient à l'encadré de l'incident.
- Trois comptes séparés : incidents, comparaisons fausses vérifiées, sessions de test concernées. Aucun pourcentage.

Libellés de solidité : « Écart reproduit sur ce chemin de test » (preuve), « Piste à vérifier », « Effet secondaire possible », « Cause indéterminée ».

Règles particulières :

| Situation | Lecture |
|---|---|
| Référence du processeur indécidable pendant un test graphique | Étape non concluante, aucun crédit pour la carte ; processeur et mémoire vive en pistes. |
| Désaccord du processeur résolu par vote | Carte non accusée, désaccord signalé sur le processeur. |
| Écart de la carte avant une panne de référence | L'écart déjà vérifié reste une preuve. |
| Lecture mémoire fausse sur un seul cœur | Piste processeur seulement si l'écart touche au moins 3 positions et 2 motifs ; sinon relecture croisée conseillée. |
| Carte graphique intégrée, écart de sa mémoire | Mémoire vive partagée en piste, pas de mémoire vidéo dédiée inventée. |
| Réinitialisation du pilote graphique puis test interrompu | Un incident, piste graphique, pas de panne sans calcul faux. |
| Arrêt du PC pendant la charge combinée | « Instabilité sous charge combinée, cause à isoler ». |
| Arrêt brutal isolé (Kernel-Power 41 sans écran bleu) | Cause indéterminée, à surveiller. Piste alimentation à partir de 3 redémarrages distincts, jamais une preuve. |
| Écran bleu 0x124, premier paramètre 0x4 | Erreur PCI Express non corrigée : liaison à localiser. Autre valeur : non localisé. Jamais le processeur par défaut. |
| WHEA 17 | Erreur corrigée d'une liaison ou d'un périphérique (identifiant VEN:DEV quand il est donné). |
| Port de stockage partagé par plusieurs disques | Aucun disque accusé : « impossible de savoir lequel ». |
| Disque figé plus de 3 s | Ralentissement, pas une corruption : compté à part. |
| Plusieurs types d'écrans bleus, ou un module cité | Piste à vérifier, pas une preuve de pilote. |
| Deux cartes graphiques | Un incident de Windows ne dit pas laquelle : chaque carte se teste seule. |
| Erreur du processeur et alerte NVMe | Deux alertes indépendantes, gardées séparées. |

Pendant une campagne, un incident grave (plantage du test, calcul faux vérifié, erreurs, incident de Windows pendant le test) arrête proprement les tests suivants, avec une explication : ce n'est pas une erreur de calcul en soi, et rien n'est relancé automatiquement. Une référence indécidable ou un simple ralentissement de disque n'arrête pas la campagne.

Trois rapports de démonstration, sur données fictives, sont dans `docs/demo` (régénérés par `Saumon-TestHardware.exe --demo docs/demo`).

## Construire

```powershell
dotnet publish src -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist
```

Il faut le SDK .NET 9. Le script `tools/icone.ps1` redessine l'icône.

## Vérifier

- `--selftest` contrôle le diagnostic, le test du processeur et le test graphique, avec des processeurs, des cartes graphiques et une horloge simulés. Aucune carte réelle n'est sollicitée, aucune charge longue.
  `--selftest periode` ne vérifie que la réinitialisation, dans un dossier temporaire ; `--selftest incidents` que le regroupement des incidents et les règles de lecture ; `--selftest gpu` que le test graphique.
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

Options du test de carte graphique (`--worker gpu`) :

| Option | Effet |
|---|---|
| `seconds=1800` | Durée par carte ; 60, 480, 1800 et 3600 sont les profils. Toute autre durée est un essai technique, sans valeur pour la santé |
| `device=0` ou `device=u1234abcd56` | Une seule carte : par son rang dans cette session ou par son repère local (montré dans le rapport). `device=all` : toutes, l'une après l'autre |
| `mode=list` | Liste les cartes vues, avec la raison de celles qui ne sont pas testables |
| `mode=burn` | Charge de calcul seule, comme dans le test de l'alimentation : ni grande réservation de mémoire, ni crédit de santé |
| `maxmb=2048` | Plafond de mémoire de la carte, en Mio : essai technique |
| `seed=42` | Données choisies, pour les retrouver à l'identique |
| `inject` ou `inject=memory,transfer,int,fp32,gold,burn` | Modifie réellement des données en cours de test ; chaque modification doit être retrouvée, sinon le test est non concluant |
| `mode=replay …` | Refait un motif, un transfert ou un calcul (20 s dans la commande générée, 120 s au plus). La commande complète figure dans le rapport |

Exemple : essai court et borné de la première carte, avec erreurs volontaires.

```powershell
.\Saumon-TestHardware.exe --worker gpu device=0 seconds=12 maxmb=1024 inject=all standalone
```

## Limites

- Un test réussi ne prouve pas qu'un composant est sain.
- Un rejeu reproduit les données et le cœur, pas la fréquence, la température ni l'état électrique d'origine.
- Le test du processeur ne règle ni tension, ni fréquence, et n'utilise pas AVX-512.
- La température du processeur n'est pas mesurée (il faudrait un pilote noyau). Les mesures en direct de la carte
  graphique ne concernent que NVIDIA.
- L'usage mémoire de Windows lui-même ne peut pas être testé : MemTest86 complète ce point.
- Le regroupement des incidents repose sur l'heure, la session, le redémarrage et les identifiants que Windows donne. Il ne désigne jamais une cause : un incident « cause à isoler » se lève par des tests séparés, pas par le texte du rapport.
- Les résultats et copies d'événements des versions précédentes n'ont pas toujours le démarrage suivant ni la source : leurs liens restent « possibles » et la couverture est dite limitée.
- Le contenu détaillé de l'événement WHEA 17 (bus, périphérique, fonction) n'est pas décodé : seul l'identifiant VEN:DEV est repris quand il est présent.

## Licence

Copyright (C) 2026 CreepySaumon. Logiciel libre sous licence GNU GPL version 3 (`GPL-3.0-only`), sans aucune garantie. Texte complet : [LICENSE](LICENSE).
