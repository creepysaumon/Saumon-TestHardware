# Diagnostics défendables : rapport de livraison

Rapport écrit avant publication, sur la branche `feature/diagnostics-defendables`. Le mainteneur a ensuite décidé de publier en 0.2.4, sans attendre les essais réels conseillés en section 6 ; la note de version le dit. Aucun test de charge, aucun fichier d'essai et aucun réglage n'ont touché le PC de développement.

## 1. Point de départ et constats

- **Version étudiée** : `b347b3b` (0.2.3 publiée). La branche `release/0.2.3` (`1de7e04`) y est entièrement fusionnée.
- **Travail repris** : le commit local `73fa9d1` (référence du processeur arbitrée), jamais poussé, est devenu `99d581c`.
- **Reproduits sur la version publiée**, avec un petit programme d'essai resté hors du dépôt :

| # | Ce que faisait la 0.2.3 | Maintenant |
|---|---|---|
| 1 | Test mémoire terminé sans aucune mesure : « réussi », 90 min acquises | Non concluant, aucune minute |
| 2 | Ce même résultat levait un vrai soupçon sur la mémoire | Le soupçon reste |
| 3 | 90 essais de 1 min valaient un essai de 90 min | Il faut un seul passage de 90 min, complet |
| 4 | Carte B choisie, charge combinée lancée sans préciser la carte | Carte B, ou refus expliqué |
| 5 | Charge combinée validée sans mesurer le travail simultané | Seul le temps commun mesuré compte |
| 6 | Disque bloqué annoncé comme une panne du pilote graphique | Le message parle du disque |
| 7 | Écart vu une fois et non retrouvé, dit « reproduit » | « Vérifié une fois, non reproduit à la relecture » |
| 8 | Deux écarts dans un essai, une seule preuve gardée | Une preuve par pièce visée |
| 9 | Donnée de disque fausse, mais « aucun calcul faux vérifié » | La preuve est dite, la sauvegarde passe d'abord |
| 10 | Disque sans numéro de série remplacé : réussite transmise au nouveau | Rien n'est transmis |
| 11 | Deux disques au même numéro de série : même résultat | Deux identités séparées |

- **Hypothèse en partie infirmée** : les numéros de série en double étaient déjà écartés à la lecture. Le vrai défaut était le repli sur le numéro donné par Windows, qui change d'un démarrage à l'autre.
- **Trouvé pendant la recette** : un bilan de mémoire privé d'une étape entière gardait ses minutes. L'application recalcule maintenant le plan attendu au lieu de croire le bilan.

## 2. Ce qui a changé, lot par lot

| Lot | Changement | Preuve | Limite |
|---|---|---|---|
| Référence du processeur (`99d581c`) | Un calcul de contrôle contesté est arbitré à 4 voix sur 7 | `gpu` | Une erreur commune à toutes les voix resterait invisible |
| P0.1, P0.2, P1.1 Mémoire (`5166877`) | Étapes et zone fixées d'avance ; réservé, écrit et comparé comptés à part ; relecture par un autre cœur ; bits mobiles, ordre mêlé, repos | `ram` : R01 à R10 | Tourne dans Windows ; ne nomme jamais une barrette |
| P0.3 Charge combinée (`5166877`) | Temps commun mesuré par le travail terminé ; carte exacte | `charge` : C01 à C04 | N'explique pas une coupure et ne mesure pas l'alimentation |
| P0.4 Preuves (`5166877`) | Un seul endroit décide ce qu'une erreur prouve | `preuves` : D01 à D03, U01 | Les anciens fichiers gardent leurs textes d'origine |
| P0.5, P1.3 Identité et journal (`1c60301`) | Repère local des pièces ; champs du journal lus seulement s'ils sont déclarés valides | `identite` : D04, D07 | Voir la section 6 |
| P1.2, P1.4, P1.5 et machine d'occasion (`7b56809`, `13d2c8f`) | Onglet « Guides » ; disque à plateaux ménagé ; latences phase par phase | `guides`, `fenetre` : D08, D09 | Les conclusions dépendent des essais vraiment faits |
| Exemples et documentation (`6f50f47`, `903682e`) | Exemples 10 à 14, README, aide, lots P2 | `preuves` | Données fictives |

**Fichiers** : 27 ajoutés et 54 modifiés, avant ce rapport. Liste complète : `git diff --name-status b347b3b HEAD`.

## 3. Contrôles exécutés

| Commande | Résultat |
|---|---|
| `dotnet build src -c Release` | 0 erreur |
| `dotnet publish …`, deux fois dans deux dossiers neufs | Fichiers identiques, SHA-256 `82810daa…9eba7ff` |
| `--selftest`, chaque groupe lancé séparément sur ce fichier | 22 lancements sur 22 au code 0, 1 664 contrôles réussis |
| `--demo` | 16 pages ; 2, 3, 5b, 7, 8 et 9 comparées à l'ancienne version. Seul changement de fond : le conseil des 90 min |
| `--captures` | Onglet « Guides » regardé en taille normale et sur petit écran |

Les 16 groupes d'origine sont gardés. Cinq s'ajoutent : `ram`, `charge`, `preuves`, `identite`, `guides`. Le cas C05 est dans `ram`, D05 dans `charge`, D06 dans `campagnes` (9 Gio libres : 2 Gio annoncés, 2 Gio écrits, dans les deux ordres).

**Fautes volontaires**, sur des copies temporaires seulement :

| Faute introduite | Contrôles qui échouent |
|---|---|
| Minutes données à la simple réservation de mémoire | 3, puis arrêt du groupe `ram` |
| Durée la plus longue au lieu du temps commun | 5 dans `charge` |
| Écart unique dit « reproduit » | 2 dans `preuves` |
| Réussite transmise au disque de remplacement | 1 dans `identite` |

**Coût** : un essai de mémoire occupe 7,3 Kio dans l'historique au lieu de 0,2 ; 200 essais tiennent en 1,4 Mio. Le suivi de la charge prend 0,09 µs par signe de vie et ne grossit pas avec le temps.

**Ce que ces contrôles sont vraiment**

| Nature | Quoi |
|---|---|
| Logique simulée | Diagnostic, cartes graphiques, disques, journal de Windows, horloges |
| Vrais calculs sur petits tampons | Mémoire (chemins vectoriels compris), processeur |
| Vraie fenêtre, dessinée hors de l'écran | Onglets, préparation, tailles, contraste |
| **Matériel réel** | **Rien** : interdit par la mission |

**Non faits** : essai mémoire de 1, 12 ou 90 min ; charge combinée avec une vraie carte ; disque à plateaux réel ; vrai événement matériel de Windows ; Narrateur ; essai réel du passage de la 0.2.3 à cette version.

## 4. Exemple de rapport

Page complète : `docs/demo/14-fiche-de-reception.html`.

> **14 points restent à vérifier.**
> Mémoire vive : 40 Gio alloués, 32 Gio comparés à toutes les étapes prévues, 8 Gio partiels. Essai non concluant, aucune minute validée.
> Disque D: : aucune donnée écrite, vous n'avez pas autorisé d'écriture.
> Charge combinée : 6 min, dont 2 min 25 s vraiment en même temps. Aucun composant désigné.
> Prises USB arrière : non essayé, reste à vérifier.

Pour contester une conclusion, un technicien ouvre `docs/demo/11-memoire-lecture-croisee.html` : valeur attendue, valeur obtenue, bit différent, place dans la zone, cœur lecteur, cœur témoin, graine et étapes.

## 5. Ce qui reste

Les dix lots P2 (rendu 3D, vidéo, écran, clavier, USB, batterie, audio, réseau, Bluetooth, refroidissement) sont décrits dans [lots-p2.md](../lots-p2.md), avec valeur, risque, matériel, coût et recette. Neuf sont **conçus**, la vidéo est **à étudier** ; aucun n'est simulé, implémenté ni vérifié sur matériel.

## 6. Recommandation

**Ne pas publier tout de suite.** Aucun des motifs de blocage de la mission n'a été trouvé : pas d'écriture sans accord, pas de réussite tirée d'un essai incomplet, pas de preuve perdue, pas de simulation comptée comme réelle. Mais le test mémoire est entièrement réécrit et n'a jamais tourné sur une vraie machine.

Avant de publier, dans cet ordre, sur un PC stable et sauvegardé :

1. Mémoire vive en Rapide, puis en Standard : l'essai doit finir complet et le PC rester utilisable.
2. Charge combinée Standard avec la vraie carte : temps commun d'au moins 4 min 48 s.
3. Mise à jour depuis la 0.2.3, historique retrouvé.

## Question finale

*Si je me servais du rapport pour décider quelle pièce garder dans un PC destiné à quelqu'un d'autre, qu'est-ce qui pourrait encore me faire prendre une mauvaise décision ?*

1. **Croire qu'une pièce sans écart est saine.** Un défaut rare, à chaud ou au démarrage peut ne pas s'être montré.
2. **Garder une carte graphique sur la foi des calculs.** Le rendu 3D, la vidéo et les prises d'écran ne sont pas testés.
3. **Jeter une barrette alors que le processeur ou un réglage du BIOS est en cause.** Il faut l'échanger et refaire le même essai.
4. **Garder un disque dont seul un fichier d'essai a été relu.** Le reste de sa surface n'a pas été vérifié.
5. **Accuser ou innocenter l'alimentation.** Elle n'est jamais mesurée.
6. **Attribuer un ancien résultat au mauvais disque.** Un disque sans numéro de série, échangé contre un modèle identique avec le démarrage rapide de Windows actif, peut passer inaperçu.
7. **Se fier à un PC de test instable.** Un processeur défaillant peut fausser le contrôle des autres pièces, même si ses contradictions sont signalées.

## Reprise

| Lot | Derniers contrôles | Suite |
|---|---|---|
| P0, P1, machine d'occasion | 1 664 réussis | Essais réels de la section 6 |
| P2 | Aucun code | P2.2a (écran), puis P2.2b (clavier, souris, manette) |

## Complément : durées annoncées

Ajouté après ce rapport, à la demande de l'utilisateur (`0dbe0e6`).

| Avant | Maintenant |
|---|---|
| Parcours carte mère de 2 min annoncé 2 min, même sans SSD ; deux parcours réels ont duré 78 et 82 s | 1 min 20 s, avec la raison |
| 5 s par consultation de disque, alors qu'elle est presque immédiate | Moins de 5 s |
| Préparation du fichier annoncée à part, à sa limite de 3 min | Comprise dans le total, 30 s puis temps observé ; la limite reste écrite |
| Mise en route et lecture finale ignorées | Comprises, puis ajustées sur les cinq derniers tests réussis |

**Contrôles** : 23 lancements sur 23 au code 0, 1 683 réussis, sur deux fabrications identiques (SHA-256 `0b789a5b…f005d95`). Ils remplacent les chiffres de la section 3.

**Limite** : la mise en route du processeur, de la mémoire, des cartes graphiques et des disques, et les 30 s de préparation, sont des valeurs de départ. Elles deviennent mesurées après un premier test réussi.
