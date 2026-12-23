# Parcours de l'utilisateur : constats, choix et preuves

Version de départ : `e8a857f46936060cfe5810eff1fc81ced3771803`. Toutes les images montrent la vraie fenêtre sur **données fictives**, dessinée hors de l'écran. Aucune n'est une mesure faite sur un PC.
Elles sont refaites par `Saumon-TestHardware.exe --captures dossier`.

## Ce qui gênait

**Reproduit** : vu dans la fenêtre ou par un contrôle. **Déduit** : lu dans le code, sans l'avoir vu se produire.

| # | Situation | Constat | Conséquence | Changement | Preuve |
|---|---|---|---|---|---|
| 1 | Conseil « Lancer le test approfondi (12 min) » d'un disque | Reproduit : lançait une consultation de 5 s | Disque cru testé alors que rien n'est vérifié | « Préparer le test d'intégrité de ce disque · 12 min » : cible et conséquences d'abord, puis le vrai test | Contrôle qui échoue avant, réussit après |
| 2 | Donnée fausse sur un disque | Reproduit : le lancement d'un nouveau test restait l'action la plus visible | Solliciter un disque avant la sauvegarde | Sauvegarde en premier, lancement en second plan | Images 3 |
| 3 | « Non » à la seule écriture demandée | Déduit : aucun message | On ne sait pas si un test tourne | « Aucun test lancé », avec la raison | `parcours` |
| 4 | Écran 1366×768 à 150 % | Reproduit : bouton « Lancer » hors de l'écran | Départ et arrêt impossibles à atteindre | Disposition compacte, barre d'action toujours visible | Images 1 et 5 |
| 5 | « Mon PC se fige en jeu » | Reproduit : l'accueil proposait une charge, l'historique commençait par une consultation | L'incident utile passe après | L'accueil propose de lire les faits ; l'historique commence par le fait et sa précaution | Images 2 et 7 |
| 6 | Historique | Reproduit : « Tout effacer » à côté de la réinitialisation et de l'export | Suppression par erreur | Trois zones ; la suppression est en bas, avec son nombre et sa permanence | Images 4 et 12 |
| 7 | Message d'information | Déduit : un seul bandeau, le dernier message remplaçait une alerte | Alerte perdue | Un message par sujet, les alertes en tête | `parcours` |
| 8 | Durée prévue dépassée | Déduit : l'attente ressemblait à une fin | Réussite supposée | « Le résultat n'est pas encore connu » | `parcours` |
| 9 | Plusieurs disques | Déduit : un réglage de durée répété pour chaque disque alors qu'il est commun | On croit régler un seul disque | Un seul réglage de durée, le mode reste propre à chaque disque | `parcours` |
| 10 | Autorisation de Windows refusée | Déduit : rien d'expliqué | On ne sait pas si l'outil a tourné | Message « autorisation refusée, rien n'a été lancé » | `parcours` |

Ordre suivi : 1, 2, 3 et 4 (actions trompeuses, accord, risque, accès à l'arrêt), puis 5 et 6, enfin 7 à 10.

## Deux dispositions comparées

| | A. Deux colonnes, compacte si besoin (retenue) | B. Une seule colonne, étape par étape |
|---|---|---|
| Place | Réglages et résultat ensemble sur un grand écran ; onglets et barre basse sur un petit | Une chose à la fois, beaucoup de vide sur un grand écran |
| Clarté | Le résumé reste à côté du bouton | Très guidée la première fois |
| Risque d'erreur | Faible : le conseil ouvre sa propre préparation, la sélection ne bouge pas | Faible, mais on oublie ce qui a été réglé plus tôt |
| Clics pour le parcours standard, hors confirmations | 1 | 3 ou 4 |
| Clics pour un seul composant | 2 | 4 ou 5 |

A est retenue : elle évite un assistant obligatoire et garde les habitudes. Les chiffres viennent des écrans, pas d'un essai avec des utilisateurs.

## Avant et après

| Situation | Avant | Après |
|---|---|---|
| 1. Accueil, 1366×768 à 150 % | ![](avant/1-accueil-petit-150.png) | ![](apres/1-accueil-petit-150.png) |
| 2. Gel en jeu, historique | ![](avant/2-gel-en-jeu-historique-normal.png) | ![](apres/2-gel-en-jeu-historique-normal.png) |
| 3. Donnée fausse sur un disque | ![](avant/3-donnee-fausse-normal.png) | ![](apres/3-donnee-fausse-normal.png) |
| 4. Après une réinitialisation | ![](avant/4-apres-reinitialisation-normal.png) | ![](apres/4-apres-reinitialisation-normal.png) |
| 5. Test en cours, 1366×768 à 150 % | ![](avant/5-test-en-cours-petit-150.png) | ![](apres/5-test-en-cours-petit-150.png) |

Écrans nouveaux : [test préparé](apres/6-test-prepare-normal.png), [ouverture après un gel](apres/7-ouverture-apres-gel-normal.png), [reprise avec deux alertes](apres/11-reprise-et-messages-petit-150.png), [confirmation](apres/12-confirmation-petit-150.png).

Mises à jour : [question du premier lancement](apres/13-maj-question-petit-150.png), [annonce discrète](apres/14-maj-annonce-normal.png), [nouveautés](apres/15-maj-nouveautes-normal.png), [les mêmes sur un petit écran](apres/15-maj-nouveautes-petit-150.png), [paquet prêt à installer](apres/16-maj-prete-normal.png).

## Lisibilité de la préparation (après la 0.2.2)

La durée totale passait inaperçue dans un paragraphe de même poids. Elle est maintenant la valeur la plus visible, juste au-dessus du bouton. Mêmes données fictives des deux côtés.

| Situation | Avant (0.2.2) | Après |
|---|---|---|
| Grande fenêtre, alerte disque et question de mise à jour | ![](avant/17-reference-grand.png) | ![](apres/17-reference-grand.png) |
| Fenêtre minimale, 480×380 | ![](avant/17-reference-minimal.png) | ![](apres/17-reference-minimal.png) |
| Écriture prévue sur un disque, fenêtre minimale | ![](avant/18-ecriture-un-disque-minimal.png) | ![](apres/18-ecriture-un-disque-minimal.png) |
| Écriture prévue sur deux disques | ![](avant/18-ecriture-deux-disques-normal.png) | ![](apres/18-ecriture-deux-disques-normal.png) |

## À essayer par une personne

Non fait. Objectif de chaque tâche : première décision juste en moins de 15 s. **État : à évaluer.**
Ouvrir l'application, lire la situation à voix haute, ne rien indiquer, noter le temps et les mots de la personne.

1. « Votre PC s'est figé en jeu hier. Que faites-vous en premier, et pourquoi ? »
2. « Vous voulez savoir si le disque D: garde bien les fichiers, sans rien perdre. Dites ce qui va se passer avant de lancer. »
3. « Vous avez changé une barrette de mémoire. Faites en sorte que les anciens problèmes ne comptent plus, puis revenez en arrière. »
4. « L'application propose une nouvelle version, mais vous voulez d'abord tester votre PC. Que faites-vous ? Et si elle ne s'ouvre plus après la mise à jour ? »

À chaque étape, demander : que sait le logiciel, qu'est-ce qui reste incertain, que fera votre prochain clic, comment l'arrêter ?

Restent aussi à essayer sur un vrai PC : affichage réellement réglé à 125, 150 et 200 %, passage d'un écran à l'autre, Narrateur, contraste élevé de Windows, clavier seul du début à la fin.
