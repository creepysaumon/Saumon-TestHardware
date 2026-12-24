# Lots P2 : ce que l'application n'exerce pas encore

Aucun de ces lots n'est livré. Tant qu'ils ne le sont pas, l'onglet « Guides » les propose comme vérifications à l'œil, notées par vous dans la fiche de réception.

## Règles communes

**États.** Chaque module affiche un seul de ces six états, jamais un simple « OK » :

| État | Ce qu'il veut dire |
|---|---|
| Détecté | Windows voit l'appareil. Rien n'a été essayé. |
| Communication vérifiée | Des données ont fait l'aller-retour et ont été comparées. |
| Fonction vérifiée | L'application a elle-même contrôlé le résultat attendu. |
| Confirmé par l'utilisateur | Une personne a regardé, écouté ou touché, et l'a dit. |
| Indisponible | L'information ou l'appareil n'existe pas sur ce PC. |
| Non testé | Personne n'a essayé. |

**Bilan.** Un module absent, refusé ou non testé ne change pas l'état des autres pièces. Il ne donne aucune durée au processeur, à la mémoire, aux disques ou à la carte graphique.

**Sécurité.** Aucun pilote ajouté, aucun service, aucun droit d'administrateur demandé automatiquement, aucune destination Internet. Tout essai s'arrête par le bouton Arrêter ou par Échap.

**Recette.** Les appareils sont simulés derrière une interface, comme `RunnerHost` et `FakeWorker` aujourd'hui. Une simulation prouve la décision du logiciel, pas la détection d'une vraie panne. Celle-ci demande le matériel indiqué dans chaque lot.

## Vue d'ensemble

| Lot | Valeur | Risque | Coût relatif | Matériel pour la vraie vérification | État |
|---|---|---|---|---|---|
| P2.1a Rendu 3D hors écran | Forte : pannes visibles en jeu, pas en calcul | Moyen : charge graphique, pilote | 5 | Une carte NVIDIA, une AMD, une Intel | Conçu |
| P2.1b Vidéo matérielle | Moyenne | Moyen : codecs et pilotes très variés | 4 | Les mêmes cartes | À étudier |
| P2.2a Écran | Forte en reconditionnement | Faible | 1 | Un écran, puis deux | Conçu |
| P2.2b Clavier, souris, manette | Forte | Faible | 2 | Un clavier, une souris, une manette | Conçu |
| P2.2c USB et façade | Forte | Faible sans écriture | 2 | Un petit appareil USB témoin | Conçu |
| P2.2d Batterie et secteur | Forte sur portable | Faible | 2 | Un portable, si possible à deux batteries | Conçu |
| P2.2e Audio | Moyenne | Faible : niveau sonore | 2 | Haut-parleurs ou casque | Conçu |
| P2.2f Ethernet et Wi-Fi | Moyenne | Faible en lecture seule | 2, puis 4 avec un second PC | Un réseau local, un second PC volontaire | Conçu |
| P2.2g Bluetooth | Faible | Faible | 2 | Un appareil déjà associé | Conçu |
| P2.2h Refroidissement | Moyenne | Faible | 3 | Cartes et PC de marques différentes | Conçu |

Coût relatif : 1 est le plus petit lot, 5 le plus grand. « Conçu » : décrit ici, sans code. Aucun lot n'est simulé, implémenté ni vérifié sur matériel.

Ordre conseillé : P2.2a, P2.2b, P2.2c et P2.2d d'abord (peu de code, utiles à chaque machine reçue), puis P2.1a.

## P2.1a · Rendu 3D hors écran (Direct3D 11)

- **Panne visée.** Image fausse, texture abîmée, carte qui disparaît en jeu alors que le calcul OpenCL réussit.
- **Partie automatique.** Un processus séparé `--worker render` crée un périphérique Direct3D 11 sur un adaptateur DXGI choisi explicitement, avec le type de pilote `UNKNOWN`. Étapes, dans cet ordre : effacement, copie et relecture de texture, triangles simples, texture sans filtrage, profondeur, rendu vers texture, retour en mémoire du PC.
- **Pixels attendus.** Calculés par le processeur, sans passer par la carte. Couleurs entières, sommets au centre des pixels, une marge ignorée le long des bords. Aucune synchronisation avec l'écran, aucun effet variable, aucune égalité sur un nombre à virgule issu d'un filtrage.
- **Validation humaine.** Aucune pendant l'essai. Une seule question avant : quelle carte, si deux adaptateurs portent le même nom et que rien ne les distingue.
- **Coût.** 1 min en premier tri, 8 min en standard. Mémoire bornée à 512 Mio.
- **Prérequis.** Windows 10, niveau de fonctionnalité 11_0, correspondance entre la carte OpenCL et l'adaptateur DXGI par LUID, sinon par place PCI.
- **Refus.** Rendu logiciel (adaptateur marqué `SOFTWARE`, WARP), autre carte que celle demandée, correspondance ambiguë sans réponse, carte en alerte. Jamais de repli silencieux.
- **Échecs séparés.** Image différente ; périphérique perdu, avec la raison donnée par Windows ; refus du pilote ; référence du processeur incohérente ; blocage. Aucun réglage de Windows sur le délai de réponse du pilote n'est modifié.
- **Preuve de succès.** Nombre d'images et de pixels comparés, adaptateur réellement utilisé, étapes toutes terminées. En cas d'écart : zone, nombre de pixels, valeur attendue et obtenue du premier. Aucune capture du bureau.
- **Recette.** Images calculées puis modifiées d'un pixel (premier, dernier, bord ignoré, bord compté) ; adaptateur logiciel proposé ; carte A présente quand B est demandée ; perte simulée à chaque étape ; référence volontairement fausse ; processus muet. La recette ne lance aucune charge.
- **Limites.** Ne vérifie ni câble, ni écran, ni Vulkan, ni Direct3D 12, ni lancer de rayons. Le résultat porte sa propre ligne : il ne s'ajoute pas aux minutes de calcul de la carte.

## P2.1b · Décodage et encodage vidéo

- **Panne visée.** Vidéo verte, figée ou découpée en blocs alors que calcul et rendu réussissent.
- **Partie automatique.** Une courte séquence synthétique fabriquée sur place, encodée puis décodée par le circuit de la carte choisie.
- **À trancher avant de coder.** Comment prouver que le circuit matériel a servi, et non le logiciel. Sans cette preuve, l'essai rend « Indisponible ».
- **Preuve de succès.** Écart moyen et écart maximal par image sous un seuil fixé d'avance, après la même conversion de couleur des deux côtés. Jamais d'égalité octet par octet entre la source et une image compressée.
- **Validation humaine.** Aucune. **Coût.** 1 min. **Prérequis.** P2.1a livré, codec présent.
- **Refus.** Repli logiciel, codec absent, carte non identifiée.
- **Recette.** Images décalées, couleurs inversées, bloc abîmé, repli logiciel simulé.
- **Limites.** Un codec vérifié ne dit rien des autres.

## P2.2a · Écran et prises vidéo

- **Panne visée.** Pixel mort, bande, tache, coupure d'image.
- **Partie automatique.** Liste des écrans et du mode actif de chacun. Rien d'autre : une capture ne montre pas les pixels physiques.
- **Validation humaine.** Aplats fixes noir, blanc, rouge, vert, bleu, gris, puis un dégradé, écran par écran. Trois réponses : rien vu, défaut vu, non essayé.
- **Coût.** 1 min par écran. **Prérequis.** Aucun.
- **Refus et sorties.** Échap quitte tout de suite. Aucun clignotement, aucun changement de fréquence ni de HDR.
- **Preuve de succès.** « Confirmé par l'utilisateur », avec l'écran, la date et les aplats réellement affichés.
- **Recette.** Fenêtre hors écran : ordre des aplats, Échap à chaque étape, écran débranché en cours, réponse manquante gardée en « Non testé ».
- **Limites.** Ne départage pas la dalle, le câble et la carte.

## P2.2b · Clavier, souris et manette

- **Panne visée.** Touche morte ou répétée, bouton muet, manche qui dérive.
- **Partie automatique.** Une fenêtre au premier plan montre les touches et boutons reçus, les axes et leur dérive au repos pendant 10 s.
- **Validation humaine.** La personne appuie sur chaque touche et dit si une touche ne répond pas. Windows ne connaît pas toujours la disposition réelle du clavier.
- **Coût.** 2 min. **Prérequis.** Fenêtre active ; XInput pour la manette.
- **Refus.** Aucune écoute en arrière-plan. Aucun texte ni ordre des touches gardé : seul le nombre de touches vues est enregistré.
- **Preuve de succès.** « Fonction vérifiée » pour chaque touche reçue ; le reste est nommé « Non testé ».
- **Recette.** Suite de touches simulées, perte du premier plan, touche bloquée, manette retirée, fichier d'historique relu pour prouver l'absence de texte saisi.
- **Limites.** Une touche qui marche une fois peut rater ensuite.

## P2.2c · USB et prises en façade

- **Panne visée.** Prise morte, prise qui décroche.
- **Partie automatique.** Un appareil témoin est choisi. Son arrivée, son départ et sa vitesse sont suivis sur le chemin exact du port pendant 30 s.
- **Validation humaine.** La personne le branche dans chaque prise et nomme la prise : devant, derrière, ou un nom libre.
- **Coût.** 1 min par prise. **Prérequis.** Un appareil USB quelconque.
- **Refus.** Appareil témoin contenant le système ou un essai en cours. L'essai de données passe par le test de disque existant, avec le même accord d'écriture, le même plafond et la même réserve.
- **Preuve de succès.** « Communication vérifiée » pour cette prise et cette vitesse, sans départ non demandé. Un retrait annoncé n'est jamais une panne.
- **Recette.** Arrivées et départs simulés, deux ports sous un même concentrateur, appareil sans numéro de série, vitesse plus basse que prévu, retrait annoncé ou non.
- **Limites.** Aucune mesure électrique. Une prise essayée ne valide pas les autres.

## P2.2d · Batterie et secteur

- **Panne visée.** Batterie usée, chargeur non reconnu.
- **Partie automatique.** Capacité d'origine, capacité à pleine charge, nombre de cycles, état du secteur. Usure calculée seulement si les deux capacités ont la même unité et sont plausibles.
- **Validation humaine.** Brancher puis débrancher le chargeur quand l'application le propose.
- **Coût.** 1 min. **Prérequis.** Un portable. **Refus.** Aucune décharge forcée.
- **Preuve de succès.** « Fonction vérifiée » pour le passage secteur et batterie ; l'usure reste une « estimation ».
- **Recette.** Deux batteries, valeurs absentes, capacité relative, cycles à zéro, capacité supérieure à celle d'origine, PC fixe.
- **Limites.** L'usure estimée n'est ni l'autonomie, ni la preuve d'une panne.

## P2.2e · Audio

- **Panne visée.** Un côté muet, sortie absente, grésillement.
- **Partie automatique.** Liste des sorties. En option, une boucle numérique sur un signal fabriqué, comparé à ce qui a été envoyé.
- **Validation humaine.** Après accord, un son doux d'un côté, puis de l'autre. Réponses : entendu, déformé, rien.
- **Coût.** 1 min par sortie. **Prérequis.** Une sortie active.
- **Refus.** Aucun micro activé, aucun son gardé, volume du PC jamais augmenté.
- **Preuve de succès.** « Confirmé par l'utilisateur » pour l'écoute ; « Communication vérifiée » pour la boucle numérique, qui ne valide ni prise ni haut-parleur.
- **Recette.** Sortie retirée, son coupé, boucle décalée, silence, refus de l'accord.
- **Limites.** Un léger grésillement dépend de l'oreille.

## P2.2f · Ethernet et Wi-Fi

- **Panne visée.** Câble ou prise qui perd des paquets, lien qui décroche.
- **Partie automatique.** État du lien, vitesse, erreurs et abandons relevés au début et à la fin sur la même interface (LUID).
- **Validation humaine.** Aucune en lecture seule. Avec l'option, accepter l'échange sur un second PC volontaire du même réseau.
- **Coût.** 1 min en lecture, 3 min avec un second PC. **Prérequis.** Un lien actif.
- **Refus.** Adresse hors du réseau local, balayage, changement du pare-feu, partage de connexion facturé.
- **Preuve de succès.** Lecture seule : « Détecté », avec la hausse des compteurs. Échange comparé avec le second PC : « Communication vérifiée ».
- **Recette.** Compteurs remis à zéro, interface remplacée, lien perdu puis revenu, adresse Internet proposée, second PC muet.
- **Limites.** Un échange avec soi-même ne passe ni par le câble ni par la radio. Une perte peut venir du câble, de la box ou du voisinage radio.

## P2.2g · Bluetooth

- **Panne visée.** Radio absente ou qui décroche.
- **Partie automatique.** Présence de la radio, présence et reconnexions d'un appareil déjà associé pendant 2 min.
- **Validation humaine.** La personne se sert de l'appareil et dit s'il a répondu.
- **Coût.** 2 min. **Prérequis.** Un appareil déjà associé. **Refus.** Aucune association automatique.
- **Preuve de succès.** « Confirmé par l'utilisateur » ; la présence seule reste « Détecté ».
- **Recette.** Appareil en veille, hors de portée, radio coupée, deux appareils du même nom.
- **Limites.** Une disparition peut venir de la veille ou de la distance.

## P2.2h · Refroidissement et ventilateurs

- **Panne visée.** Refroidissement insuffisant, ventilateur arrêté.
- **Partie automatique.** Températures et vitesses déjà données par le pilote de la carte graphique ou par le disque, au repos puis pendant un test que vous avez lancé.
- **Validation humaine.** Dire si chaque ventilateur tourne et si un bruit est anormal.
- **Coût.** Aucun temps en plus : le relevé accompagne un test existant. **Prérequis.** Au moins une sonde fiable.
- **Refus.** Aucune sonde devinée, aucun ventilateur commandé, aucun pilote installé.
- **Preuve de succès.** « Fonction vérifiée » seulement si la vitesse monte entre repos et charge sur la même sonde. Un ventilateur arrêté au repos reste normal pour une carte semi-passive.
- **Recette.** Sonde absente, valeur figée, valeur impossible, carte semi-passive, montée tardive.
- **Limites.** La température du processeur reste « Indisponible » : la lire demanderait un pilote.
