# Saumon-TestHardware

Application Windows qui cherche les composants instables d'un PC. Elle croise deux sources :

- **l'historique de Windows** sur 60 jours : écrans bleus, arrêts brutaux, erreurs WHEA, disques, carte graphique, plantages de programmes ;
- **des tests de charge vérifiés** : chaque calcul, motif mémoire ou bloc disque est comparé à la valeur attendue.

| Composant | Test |
|---|---|
| Processeur | Neuf familles de calculs, cœur par cœur puis ensemble, avec échanges, à-coups et retour au calme |
| Mémoire vive | Étapes fixées avant le départ, sur 80 % au plus de la mémoire libre (4 Go laissés à Windows) ; seules les zones relues et comparées comptent |
| Cartes graphiques | Une carte après l'autre : transferts, mémoire de la carte, calculs vérifiés par le processeur, alternances de charge (OpenCL) |
| Disques et SSD | État du support sans écriture par défaut ; sur votre choix, fichier temporaire écrit sans cache, relu et comparé, latences et couverture réelle |
| Alimentation et stabilité sous charge combinée | Processeur, carte graphique et mémoire ensemble ; seul le temps vraiment commun compte |
| Carte mère et interconnexions | Inventaire passif des liaisons ; sur votre choix, chemins sollicités séparément puis ensemble |

Chaque test tourne dans un processus séparé. L'étape en cours est écrite sur le disque : après un écran bleu,
rouvrez l'application, elle dira quel test tournait.

## Installer

1. Téléchargez le fichier `.zip` de la [dernière version](https://github.com/creepysaumon/Saumon-TestHardware/releases/latest) et décompressez-le.
2. Ouvrez `Saumon-TestHardware.exe`. Rien d'autre à installer (Windows 10 ou 11, 64 bits).

L'application n'a pas de signature Windows : si SmartScreen s'affiche, cliquez sur **Informations complémentaires** puis **Exécuter quand même**.

> **Attention :** les tests poussent le PC à fond. Un composant instable peut provoquer un écran bleu.
> Sauvegardez vos données et enregistrez votre travail avant de commencer.

## Utiliser

1. **Regardez d'abord ce que l'écran dit.** Si des faits demandent votre attention (disque qui a cessé de répondre, donnée fausse, risque pour vos fichiers), l'application propose de les lire avant de lancer une charge. Sinon, le parcours Standard est prêt.
2. **Choisissez.** Un profil de durée, ou un seul composant avec « Choisir ce test seul ». Juste au-dessus du bouton, la durée totale estimée se lit en premier, puis le nombre de tests et de consultations, si un fichier de test sera écrit (sur quel disque, combien au plus) et s'il y a une charge combinée. Consulter l'état d'un disque prend moins de 5 s et n'écrit aucun fichier de test ; tester son intégrité écrit un fichier temporaire.
3. **Lancez, arrêtez quand vous voulez.** L'écran montre le composant, l'étape, le rang du test et le temps restant quand il est connu. Une durée écoulée n'est jamais présentée comme un résultat. Si vous remontez dans le journal, il cesse de défiler ; « Revenir au direct » reprend la suite.
4. **Lisez le résultat dans l'ordre** : le fait le plus important, la première précaution, les autres risques, puis quatre lignes distinctes.

| Ligne | Ce qu'elle dit |
|---|---|
| Exécution | Ce qui a tourné, été arrêté ou été coupé |
| Couverture | Ce qui a été testé jusqu'au bout, en partie, ou pas du tout |
| Preuve | Ce qui a été vérifié par une comparaison, et ce qui n'est qu'une piste |
| Portée | Les dates et les tests réellement pris en compte |

**Durées annoncées.** Elles comptent ce qui aura vraiment lieu, du lancement au résultat : charge, mise en route, préparation éventuelle d'un fichier et lecture finale. Un parcours carte mère sans SSD saute deux phases et l'annonce : environ 1 min 20 s au lieu de 2 min. Après chaque test réussi, l'application ajuste la mise en route à votre PC (médiane des cinq derniers). La durée de charge d'un test, elle, ne change jamais. Vos réponses aux questions et un arrêt de sécurité ne sont pas prévisibles.

**Conseils.** « Préparer le test… » montre la cible exacte, l'opération, la durée et les conséquences. Rien n'est lancé ni autorisé à ce moment ; « Retour » ou Échap vous ramène où vous étiez, avec la même sélection. Si le test n'est pas possible, la raison est donnée et une simple consultation est proposée.

**Refus.** « Non » à une écriture l'exclut pour ce disque, parcours carte mère compris. S'il ne reste rien à faire, l'application écrit « Aucun test lancé » et pourquoi.

**Petit écran ou affichage agrandi.** Quand deux colonnes ne tiennent pas, la préparation devient l'onglet « Préparer » et la barre de lancement reste visible en bas. Les couleurs de Windows remplacent celles de l'application si le contraste élevé est actif.

## Mises à jour

Tous les tests marchent sans Internet. L'application ne cherche une nouvelle version que si vous le voulez.

- **La première fois**, elle demande : « Rechercher automatiquement les mises à jour sur GitHub ? » Tant que vous n'avez pas répondu oui, elle ne contacte personne. Vous changez d'avis quand vous voulez dans **Mises à jour**, en bas de la colonne de gauche (onglet « Préparer » sur un petit écran).
- **Recherche automatique** : une demande par 24 heures au plus, même si elle échoue, et jamais pendant un test. **Vérifier maintenant** marche à tout moment en dehors des tests.
- **Une nouvelle version est annoncée**, rien de plus. Vous pouvez lire les nouveautés, choisir « Plus tard » (rappel dans une semaine) ou « Ignorer cette version ».
- **Télécharger**, puis **Installer et redémarrer** : deux accords séparés. Fermer la fenêtre n'installe jamais rien.
- **Pendant l'installation** (quelques secondes), l'application se ferme, remplace ses fichiers et se rouvre. Le remplacement lui-même ne s'annule pas.
- **Si la nouvelle version ne démarre pas**, l'ancienne revient toute seule et vous dit pourquoi.
- **Un test passe toujours avant** : le lancer pendant un téléchargement arrête le téléchargement et supprime ses fichiers.

La version 0.2.0 et les précédentes n'ont pas cette fonction : installez la suivante à la main, comme la première fois.

### Installer une version à la main

Fermez l'application, puis décompressez le nouveau `.zip` par-dessus l'ancien dossier (ou ailleurs). Vos résultats et réglages sont rangés à part et sont retrouvés.
C'est aussi la solution quand l'installation intégrée n'est pas possible : dossier protégé ou en réseau, clé USB en FAT32 ou exFAT, application ouverte depuis le `.zip` ou en administrateur, programme renommé. L'application le dit alors avant de télécharger.

### L'application ne s'ouvre plus après une mise à jour

1. Fermez toutes les fenêtres de Saumon-TestHardware, puis rouvrez l'application : une mise à jour interrompue est reconnue et l'ancienne version est rétablie.
2. Si rien ne s'ouvre, entrez dans le dossier `Saumon-TestHardware-mise-a-jour`, puis `ancien`, ouvrez `Saumon-TestHardware.exe` et choisissez **Restaurer l'ancienne version**.
3. Sinon, décompressez de nouveau le `.zip` de la version voulue.

### Ce que GitHub reçoit, ce qui reste sur le PC

| Quand | Ce qui part |
|---|---|
| Recherche (accord automatique, ou « Vérifier maintenant ») | Une demande Internet ordinaire à `api.github.com` : votre adresse IP et la version de l'application |
| « Télécharger » | La même chose, plus le téléchargement du `.zip` depuis le stockage de GitHub |
| « Ouvrir la page de téléchargement » | Votre navigateur ouvre la page GitHub |

Ni compte, ni identifiant du PC, ni résultat, rapport, numéro de série, chemin ou événement Windows. Aucun contact pendant un test, avec `--worker`, `--selftest`, `--report`, `--no-gui`, `--demo`, `--captures`, ni pendant une restauration.

| Où | Quoi |
|---|---|
| `%LOCALAPPDATA%\Saumon-TestHardware\mises-a-jour.json` | Votre choix, dates du dernier essai et du dernier contrôle réussi, version reportée ou ignorée. Fichier illisible : la recherche automatique est désactivée |
| `Saumon-TestHardware-mise-a-jour`, à côté du programme | Nouvelle version vérifiée et sauvegarde de l'ancienne. Supprimé à la fin ; jamais d'autres fichiers du dossier |
| `%LOCALAPPDATA%\Saumon-TestHardware` (le reste) | Résultats, réparations, période, chronologie : jamais modifiés par une mise à jour |

### Ce qui est vérifié, et les limites

- Le `.zip` reçu doit avoir exactement la taille et l'empreinte SHA-256 données par GitHub, contenir seulement `LICENSE` et `Saumon-TestHardware.exe`, et le programme doit porter le numéro annoncé. Les fichiers sont contrôlés de nouveau juste avant l'installation. Une version sans empreinte n'est jamais installée.
- L'empreinte détecte un fichier abîmé ou différent de celui publié. Elle ne protège pas contre un piratage du compte GitHub du projet : les versions ne sont pas signées.
- Il n'y a pas non plus de signature Windows (Authenticode) : SmartScreen peut réapparaître à la première ouverture d'une nouvelle version.
- L'installation intégrée demande un disque NTFS ou ReFS de ce PC, un dossier que vous pouvez modifier et environ 450 Mo libres.
- L'ancienne version est gardée sur le même disque. Une panne de ce disque, ou une coupure de courant qui abîme aussi la sauvegarde, peut empêcher le retour automatique : il reste l'installation à la main.
- Tant que la nouvelle version n'a pas confirmé qu'elle fonctionne, aucun test ne peut commencer.

## Test du processeur

La liste sous la ligne « Processeur » choisit sa durée sans toucher aux autres tests. « Durée du profil » suit le choix général.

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
« Durée du profil » donne 1, 8 ou 30 min selon le choix général. Avec « Toutes », la durée totale affichée est le nombre de cartes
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
  l'a, charge soutenue. Chaque résultat est comparé à une valeur calculée par le processeur. Cette valeur est calculée deux fois, avec une autre répartition entre les cœurs.
  Si le processeur se contredit, le calcul est refait jusqu'à cinq fois de plus : une valeur n'est retenue que si elle sort 4 fois sur ces 7 calculs au plus,
  et le calcul s'arrête dès qu'aucune valeur ne peut plus y arriver. Le résultat de la carte ne vote jamais. Le désaccord est compté contre le processeur, jamais contre la carte,
  et le rapport dit combien de calculs ont été faits. Sans majorité possible, les comparaisons qui dépendent de cette valeur s'arrêtent : le test est non concluant, sans accuser la carte.
  Une majorité mesure seulement la répétabilité du processeur : elle ne prouve ni que le calcul est juste, ni une panne précise. Cinq exécutions identiques sur la carte
  ne servent qu'à mesurer la répétabilité : si elles sont d'accord entre elles mais pas avec le processeur, c'est un écart.
- `tools/vecteurs-gpu.pl` recalcule les valeurs connues des motifs et des calculs sans le code de l'application.

**Lire le résultat**

- **Réussi** : le plan complet de ce profil a tourné sans écart. Seul ce cas compte pour l'état de santé de cette carte, de la durée prévue.
- **Écarts relevés** : chaque preuve donne la carte, la phase, l'instant, le motif ou le calcul, l'attendu, le lu, le XOR et la commande
  pour le rejouer. Les boutons « Refaire ce motif », « Refaire ce calcul » et « Copier la commande » sont dans l'historique.
  Un rejeu se fait dans une nouvelle allocation : il ne garantit pas les mêmes cellules et n'efface rien.
- **Non concluant** : arrêt, phase incomplète, mémoire introuvable, compilation refusée, carte bloquée, référence du processeur sans majorité, ou réinitialisation du pilote.
  Un écart vérifié avant que la référence du processeur ne devienne inutilisable reste une preuve ; le rapport dit aussi que la suite du test n'a pas été jugée.
  Une réinitialisation du pilote sans résultat faux est un **incident** : elle est signalée telle quelle, sans inventer d'erreur de calcul.

Un décalage dans la mémoire de la carte ne désigne ni une adresse physique stable, ni une puce : le test ne localise pas une puce.
Le test ne modifie jamais les réglages TDR, tensions, fréquences ou ventilateurs. Les mesures en direct (température, puissance,
fréquence) ne viennent que de `nvidia-smi` pour la carte NVIDIA de même UUID ; sinon elles sont « indisponibles », jamais 0 °C.

## Test de la mémoire vive

Réserver de la mémoire, l'écrire et la vérifier sont trois choses différentes. Le rapport les donne séparément, et seule la troisième compte.

| Profil | Durée | Étapes obligatoires |
|---|---|---|
| Rapide | 1 min | Trois motifs et leurs inverses : un premier tri, qui n'atténue aucun soupçon |
| Standard | 12 min | Six motifs dans les deux sens, relecture par un autre cœur, 64 positions de bit |
| Approfondi | 90 min | Les mêmes, plus un ordre mêlé, des déplacements de blocs et deux repos de 60 s avant relecture |

- L'application mesure la vitesse, puis fixe la zone qu'elle pourra vérifier en entier. Si le temps manque, l'essai est **non concluant** et aucune minute n'est validée.
- 90 essais de 1 min ne remplacent pas un essai de 90 min.
- Un écart est relu deux fois : par le même cœur, puis par un autre. Si l'autre cœur lit la bonne valeur, la piste va vers le premier cœur. Aucune barrette n'est jamais désignée par ce seul test.
- La mémoire occupée par Windows n'est pas vue. Un test au démarrage du PC (diagnostic de Windows ou MemTest86) complète celui-ci.

## Charge combinée

Le test ne vaut que par le temps où le processeur, la mémoire et **chaque carte choisie** ont vraiment travaillé ensemble. Si une carte démarre tard ou s'arrête, ce temps ne compte pas.
Il faut 4 min 48 s communes sur un essai de 6 min. En dessous, le résultat est « Charge combinée incomplète ». Une carte absente n'est jamais remplacée par une autre.

## Disques et SSD

Vos fichiers ne servent jamais de jeu d'essai. Rien n'est écrit sur un disque sans votre choix explicite, disque par disque.

**Trois niveaux d'intervention**

| Niveau | Ce qui se passe | Écrit sur le disque ? |
|---|---|---|
| **État du support** (par défaut) | Santé déclarée par le disque (journal NVMe) ou par Windows, journal de Windows | Non, aucun fichier |
| **Test d'intégrité sur fichier temporaire** | Un fichier neuf est écrit, relu dans plusieurs ordres et comparé, puis supprimé | Oui, dans la limite annoncée |
| **Relecture sous charge croisée** | Dans le parcours « Carte mère et interconnexions », relectures vérifiées pendant que la carte graphique travaille | Oui, au plus 2 Gio, dans le même budget |

Avant un test sur fichier, l'application rappelle la cible, la durée, le maximum d'octets écrits et l'espace laissé libre ; il faut accepter, disque par disque.
Une consultation de l'état n'est jamais présentée comme un test d'intégrité.

| Profil SSD | Durée | Plafond d'écriture (par support et par campagne) |
|---|---|---|
| Rapide | 1 min | 2 Gio |
| Standard | 3 min | 8 Gio |
| Approfondi | 12 min | 24 Gio |
| Étendu | 30 min | 24 Gio |
| Long | 60 min | 24 Gio (relectures en plus, le fichier n'est pas réécrit) |

Le plafond est une limite, jamais un objectif. Le test SSD et le parcours carte mère sur un même support partagent un seul budget.
Une écriture dont l'issue est inconnue reste décomptée. Supprimer le fichier d'essai ne rend rien au budget.

**Votre accord**

- Une question par disque annonce l'emplacement, la durée et le nombre maximum d'octets écrits, préparation du parcours carte mère comprise. « Non » est la réponse par défaut ; « Annuler » abandonne toute la campagne.
- Ce nombre est calculé une seule fois : la plus petite valeur entre le plafond du profil et la moitié de l'espace libre au-delà de la réserve. C'est lui qui est appliqué. Si de la place se libère ensuite, il ne remonte pas ; s'il en manque, l'essai est réduit ou refusé.
- Exemple avec 9 Gio libres, 5 Gio de réserve et un profil Standard : 2 Gio au plus en tout, soit 1,5 Gio pour le test SSD et 512 Mio pour le parcours carte mère.
- « Non » ferme l'écriture sur ce disque pour toute la campagne. Le parcours carte mère continue alors sans lui.
- Espace illisible, volume non identifiable ou moins de 256 Mio possibles : aucune écriture n'est proposée, et la raison est donnée.
- Une donnée fausse déjà relevée sur ce disque demande en plus de confirmer vos sauvegardes. Refaire un motif demande son propre accord, limité à 256 Mio.

**Garde-fous**

- Aucune écriture brute sur un disque, un volume ou un secteur ; rien sur les partitions, le micrologiciel, le TRIM, le chiffrement ou le système de fichiers ; aucune réparation automatique.
- Fichier au nom aléatoire, créé en exclusivité dans un dossier dédié, ouvert sans partage et supprimé à la fermeture. Le volume est vérifié avant l'ouverture et sur le fichier ouvert ; une redirection ou un changement de lettre arrête l'essai.
- Espace libre : 5 Gio gardés (15 Gio sur le disque de Windows), le fichier ne prend pas plus de la moitié du reste, et l'espace est recontrôlé pendant l'écriture.
- Avant chaque écriture, l'application vérifie que la lettre désigne toujours le disque et le volume que vous avez autorisés. Un seul essai à la fois par disque.
- Dossier refusé par Windows : des boutons proposent le dossier temporaire ou un autre dossier du **même** disque. Jamais de bascule vers un autre disque, jamais de demande de droits.
- Écritures refusées si le disque signale une alerte critique, passe en lecture seule, disparaît ou montre de nouvelles erreurs d'intégrité. Une information de santé absente est « inconnue », jamais « saine ».
- Après un plantage, seul un fichier dont l'appartenance à une session terminée est prouvée (volume, identité du fichier, processus) est supprimé. Un fichier sentinelle, un dossier existant, un lien redirigé ou le fichier d'une autre instance restent en place. Aucun lecteur n'est parcouru.

**Ce qui est vérifié** : chaque bloc dépend de sa position, d'une graine et de son numéro (motif v2 avec un repère par page de 4 Kio, motif v1 conservé).
Relectures dans l'ordre, à l'envers et permutées, lectures aléatoires de 4 Kio, 64 Kio et 1 Mio, franchissements de frontières, relecture différée, files de 1 puis 4 requêtes réellement en vol.
Chaque lecture est contrôlée sur la longueur reçue : une lecture courte est signalée à part, jamais comptée comme une preuve.

**Lire le résultat**

- La couverture réelle est donnée, par exemple « 8 Gio distincts vérifiés, 56 Gio de lectures cumulées, 7 passes ». Un fichier ne certifie pas tout le support.
- Débits, accès par seconde et latences (médiane, p95, p99, max) par taille et profondeur de file. Un accès de plus de 3 s est un retard, pas une corruption. Il n'y a pas de seuil de débit générique.
- Une donnée relue fausse arrête les écritures et donne la position, l'attendu, le lu, le XOR et une relecture indépendante, avec la marche à suivre : sauvegarder avant tout.
- « Refaire ce motif » écrit un fichier neuf, après un nouvel accord ; il n'efface pas l'écart et ne donne aucune durée acquise.
- Le cache interne du SSD n'est jamais présenté comme contourné.
- La température est jugée avec les limites annoncées par le SSD lui-même. S'il n'en annonce pas, 75 °C sert seulement de repère.
- Si un même contrôleur NVMe sert plusieurs volumes, son alerte est comptée une seule fois et rappelée sur les autres.
- Le calcul des données est refait avant chaque écriture et avant d'accuser le disque. Si le processeur ou la mémoire se contredit, l'essai s'arrête sans mettre le disque en cause.
- Des erreurs du même disque à plusieurs emplacements renforcent la piste du disque ; plusieurs disques en erreur au même emplacement renforcent celle de l'emplacement, du câble ou de la carte mère. L'emplacement est gardé sous forme de repère haché.

## Carte mère et interconnexions

L'ancien test « Alimentation et carte mère » s'appelle maintenant **Alimentation et stabilité sous charge combinée** : il ne localise pas un défaut de carte mère et son crédit n'est pas transféré.
La carte **Carte mère et interconnexions** décrit les chemins observables et peut les solliciter séparément, puis ensemble. Elle ne mesure ni tension, ni étage d'alimentation, ni piste.

- **Analyse passive** (par défaut) : modèle et révision de la carte mère, version du BIOS (son âge n'est pas un défaut), contrôleurs, cartes graphiques, liaisons PCI Express (vitesse et largeur négociées et maximales), contrôleurs USB, réseau et audio, d'après l'arbre des périphériques. Une liaison négociée en dessous du maximum n'est pas une panne. Un ancêtre commun lointain ne prouve aucune dépendance. Aucun numéro d'emplacement M.2 n'est inventé. Un périphérique déjà signalé en erreur par Windows est cité.
- **Parcours de 2, 8, 30 ou 60 min** :

| Phase | 2 min | 8 min | 30 min | 60 min |
|---|---|---|---|---|
| Repos initial | 10 s | 30 s | 90 s | 180 s |
| Processeur et mémoire | 20 s | 75 s | 300 s | 600 s |
| Carte graphique : transferts et calcul | 20 s | 75 s | 300 s | 600 s |
| Relectures du SSD | 20 s | 75 s | 300 s | 600 s |
| Carte graphique et SSD ensemble | 25 s | 120 s | 450 s | 900 s |
| Alternances | 15 s | 75 s | 270 s | 540 s |
| Contrôle final, chaque chemin séparément | 10 s | 30 s | 90 s | 180 s |

Le fichier temporaire du SSD (2 Gio au plus) est préparé avant ces phases, en 3 min au plus ; ce temps est compris dans la durée annoncée. S'il n'est pas prêt, le SSD n'est pas exercé et le reste continue.
La carte graphique échange vraiment des données vérifiées avec l'ordinateur, puis calcule. Au contrôle final, SSD, processeur et carte graphique sont repris l'un après l'autre : le débit est comparé seul, ensemble, puis seul à nouveau. Si la carte tarde à démarrer, ce contrôle peut durer jusqu'à 10 s de plus.
Pour chaque phase, le rapport donne l'heure et le travail réellement fait par chaque chemin.

Le SSD n'est sollicité que sur un disque pour lequel vous avez choisi le test sur fichier temporaire ; la carte graphique, seulement si OpenCL la voit. Sinon, la phase est exclue avec sa raison.
Le temps « réellement ensemble » ne compte que lorsque chaque chemin a terminé du travail : un processus qui compile encore ne compte pas.
Une donnée fausse, une alerte critique, un support disparu, un incident matériel noté par Windows ou une référence de calcul invalide arrêtent les phases suivantes : retour au repos, aucun processus laissé derrière.
Pendant le parcours, l'application relève aussi la vitesse des liaisons sous charge et les périphériques USB, réseau ou audio disparus ou passés en erreur. Une erreur PCI Express corrigée empêche le meilleur constat ; répétée sous charge, elle renforce la piste sans désigner de composant.
Un processus de test qui s'arrête sans qu'on le lui demande, même une fraction de seconde avant la fin d'une phase, ou qui se termine avec un code anormal, empêche tout constat favorable. Le rapport donne alors son code de sortie. Cela seul ne prouve aucune panne de composant. Un processus qui ne répond pas à la demande d'arrêt est fermé de force et signalé comme tel.
La trace d'un essai n'est retirée qu'une fois son résultat enregistré. Si l'enregistrement échoue (disque plein, accès refusé), l'application le dit, garde la trace et ne lance aucun autre test qui l'écraserait. Un même essai n'est jamais compté deux fois.
Une chronologie locale et bornée (`chronologie.jsonl`, à côté de l'historique) note les lancements, les demandes d'arrêt et les fins de processus, sans chemin, numéro de série ni contenu de mémoire. Elle reste sur ce PC.
Après un arrêt du PC ou de l'application, la réouverture donne la dernière étape et celles qui étaient vraiment finies. Aucune écriture n'est reprise.
Le meilleur constat possible est « Aucune anomalie observée sur les chemins testés ». Aucun composant ne reçoit de crédit de ce parcours.

## Comment le diagnostic évolue

Chaque signe est daté. Les tests réussis **après** lui l'atténuent puis le lèvent ; un nouvel incident remet le compteur à zéro.

| Composant | Soupçon atténué | Repère de durée atteint |
|---|---|---|
| Processeur | 12 min | 60 min |
| Mémoire vive | 12 min | 90 min |
| Chaque carte graphique | 8 min | 30 min |
| Disque | 3 min | 24 min |
| Alimentation et stabilité sous charge combinée | 6 min | 30 min |

La carte mère n'a pas de repère : ni l'inventaire, ni le parcours sous charge ne lui donnent de minutes, et ils n'effacent aucun soupçon.

- **Processeur, carte graphique, disque** : les durées des tests complets se cumulent.
- **Mémoire vive et charge combinée** : le cumul peut atténuer un soupçon, mais seul un passage complet d'au moins 90 min (mémoire) ou 30 min (charge combinée) atteint le repère. Pour la mémoire, le test rapide n'atténue rien, même répété.
- Un test arrêté en route, même une seconde avant la fin, ne compte pas. Une durée écrite dans un fichier ne suffit pas : l'état, les erreurs et le bilan de l'essai doivent dire la même chose.
- Consulter un disque ou la carte mère n'est pas un essai : aucune minute, aucune coche.
- **Processeur** : la fiche et le rapport donnent séparément le cumul validé, la plus longue session complète et ce qui a été couvert (phases, cœurs, calculs) depuis le dernier incident. Trente tests de 2 min atteignent le repère de 60 min cumulées, mais seul un passage complet de 60 min donne « Profil approfondi réussi ».
- « Non testé » : aucun test ne l'a vérifié. « Non pris en charge » : ce processeur n'a pas ce jeu d'instructions. « Historique incomplet » : un test d'une ancienne version, ou trop ancien pour être gardé, ne permet pas de le savoir.
- Le test « Alimentation » ne compte que pour l'alimentation, même s'il fait travailler le processeur.
- Les cartes graphiques se comptent chacune à part ; le « système graphique » (signes de Windows qui ne désignent aucune carte) ne s'atténue jamais plus que la carte la moins testée ; les tests de la version 0.1.1, sans carte précise, ne comptent que pour lui. Une carte sans UUID matériel a une identité non garantie : ses sessions ne se cumulent pas.
- Une erreur constatée en test ne s'efface jamais entièrement : le composant reste à surveiller jusqu'à sa réparation.
- Un signe de plus de 30 jours sans récidive ne rend plus suspect, seulement à surveiller.
- La mauvaise santé annoncée par un disque ne s'efface pas par un test.
- « J'ai réparé ou remplacé ce composant » fait ignorer tout ce qui précède.
- **Pièce changée sans le dire** : chaque résultat garde un repère local des pièces présentes. Si le disque, le processeur ou les barrettes ont changé, ni les réussites ni les erreurs de l'ancienne pièce ne passent à la nouvelle. Une charge combinée décrit un ensemble : processeur, barrettes, fréquence de la mémoire ou cartes graphiques changés, elle ne compte plus. Dans le doute, rien n'est transmis et le rapport le dit ; la question sur vos sauvegardes, elle, reste posée.
- L'historique garde les 200 derniers essais. Un écart de données relevé sur un disque y reste au-delà tant qu'aucun essai complet réussi ne l'a suivi : un seul par disque, pour que la question sur vos sauvegardes ne disparaisse pas.

**Cinq mots à ne pas confondre**

| Mot | Ce qu'il veut dire |
|---|---|
| Test terminé | L'essai est allé à son terme. Cela ne dit rien de ce qu'il a vérifié. |
| Couverture suffisante | Toutes les étapes promises ont été faites sur toute la zone promise. |
| Écart observé | Une valeur attendue et une valeur obtenue diffèrent, une fois. |
| Écart reproduit | La même différence a été revue par une seconde observation comparable. |
| Pièce en cause | Jamais affirmée par un test seul. Il faut un essai croisé ou un échange de pièce. |

## Guides : l'onglet pour décider

- **Vérifier une machine d'occasion** : une fiche de réception, à garder en fichier HTML. Elle sépare ce que l'application a vérifié, ce que vous avez constaté et ce que personne n'a essayé. Chaque ligne décrit le dernier essai de la pièce présente ; ✓ seulement s'il est allé au bout. Une charge combinée y montre le temps passé vraiment ensemble et le minimum prévu. Ni note, ni certificat.
- **Isoler l'origine d'un problème** : un seul essai proposé à la fois, à durée égale, avec ce que chaque réponse permettrait de dire. Aucune charge plus forte n'est proposée après un arrêt du PC, un écart établi ou des données en danger.
- **Comparer avant et après** : deux campagnes côte à côte. Elle sépare ce qui a changé dans le PC, ce qu'on ne sait pas et ce qui diffère entre les essais. Une piste n'est proposée que si une seule chose a changé et que les essais se valent ; ce n'est jamais la preuve d'une réparation.
- **Départager deux barrettes** : l'ordre des échanges à faire PC éteint, et la conclusion permise par vos réponses.

Un essai proposé ne part jamais seul : il ouvre la préparation habituelle, avec les mêmes accords.

Ce qui reste à construire (rendu 3D, prises, écran, son, batterie…) est décrit dans [docs/lots-p2.md](docs/lots-p2.md).

### Deux onglets : « Maintenant » et « Historique »

- **Maintenant** ne parle que du présent : les tests lancés depuis l'ouverture de l'application, les alertes de Windows survenues depuis, et l'état actuel
  des composants (par exemple un SSD en alerte critique). Les anciennes erreurs ne changent pas ses fiches. À l'ouverture, l'écran dit « Prêt à tester », ou directement le fait relevé et la première précaution, sous « À lire avant de tester »
  si l'historique contient un fait à lire avant une nouvelle charge ;
  les compteurs que les disques gardent depuis leur mise en service restent un simple contexte, seule leur hausse compte.
- Si le PC ou l'application s'est arrêté pendant un test, la campagne coupée reste dans « Maintenant » à la réouverture, dans les 24 heures.
  Application laissée ouverte : une campagne lancée plus de 12 heures après le dernier test repart d'un écran vierge.
- **Historique** garde tout le reste : anciens tests, incidents de Windows sur 60 jours, réparations, réinitialisations, et le bilan par composant qui en découle.
  Les règles ci-dessus (minutes cumulées, soupçons atténués) et ci-dessous ne concernent que cet onglet et le rapport complet.
- Chaque onglet a son rapport : « Exporter la session » pour les tests en cours, « Exporter le rapport complet » pour l'historique. Même fait, même priorité et mêmes réserves que l'écran, avec leurs dates. Un rapport reste sur ce PC tant que vous ne le partagez pas.
- L'historique montre les 30 éléments les plus récents ; les plus anciens s'affichent à la demande.

### Rapports : une page web, un fichier JSON, ou les deux

- La **page web** se lit dans un navigateur, sans Internet. Le **JSON** contient les mêmes faits pour un outil ou une IA. Exportés ensemble, ils portent le même identifiant.
- Ni numéro de série, ni nom de compte ou de PC, ni chemin personnel, ni contenu de mémoire.
- Un ancien rapport n'est jamais remplacé quand les deux formats sont enregistrés ensemble : chaque export a son dossier.
- Le format du JSON est décrit dans [`schemas/report.schema.json`](schemas/report.schema.json). Exemples fictifs, chacun dans les deux formats, dans [`exemples`](exemples).

### Si le PC ou l'application s'arrête pendant un test

À la réouverture, l'application retrouve le test, la dernière étape enregistrée et les écarts déjà écrits sur le disque, puis dit ce qui manque. Un bouton enregistre le rapport.

- Un écart est écrit dès sa réception. Ce qui arrive juste avant l'arrêt peut manquer.
- Le test reste incomplet : ni durée acquise, ni réussite. Aucun test ne repart tout seul.
- L'arrêt seul ne prouve pas une panne. Un écart gardé ne désigne pas à lui seul la pièce en cause.

### Sans interface : un fichier décrit les tests

```text
Saumon-TestHardware.exe --no-gui --config "exemples\cpu-30min.json" --dry-run
```

`--validate` contrôle le fichier, `--dry-run` montre ce qui serait lancé, `--run` lance les tests et écrit les rapports, `--recover-only` récupère un test interrompu. Écritures sur disque et charge combinée sont interdites tant que le fichier ne les autorise pas précisément.

Champs, codes de sortie, exemples pour PowerShell et le Planificateur de tâches : [docs/sans-interface.md](docs/sans-interface.md).

### Réinitialiser, « J'ai réparé », « Supprimer les tests et réparations »

| Bouton | Ce qu'il fait | Ce qu'il ne fait pas |
|---|---|---|
| **Réinitialiser toutes les alertes matérielles** | Ouvre une nouvelle période pour tout le matériel. Les anciens incidents et tests restent consultables, mais seuls les nouveaux résultats comptent. Les composants passent à « À tester depuis la réinitialisation » tant que rien de récent ne permet de conclure. | Ni réparation, ni validation : rien ne devient vert. Aucun journal de Windows n'est effacé, aucun test n'est supprimé. |
| **J'ai réparé ou remplacé ce composant** | Même effet, pour un seul composant. La date retenue est annoncée avant ; « Annuler cette réparation » revient en arrière. | Ne touche pas aux autres composants. |
| **Supprimer les tests et réparations** (en bas de l'historique) | Supprime définitivement les résultats de test et les réparations déclarées. | N'efface pas le journal de Windows et laisse la réinitialisation en place : rien d'archivé ne revient sans le dire. |

**Fichiers abîmés ou inaccessibles** (historique, carnet, réparations) :

- Un enregistrement refusé ne change rien à l'écran : le dernier état enregistré reste partout, et « Réessayer » refait l'action.
- Fichier vide, coupé ou d'un format inconnu : l'original est copié (`….illisible-….json`) avant tout remplacement. Si la copie échoue, il n'est pas remplacé.
- Fichier que Windows refuse de lire pour l'instant : il n'est ni remplacé, ni supprimé, et aucun test ne démarre. Une fois l'accès rendu, « Réessayer » le retrouve en entier.
- Si une partie de l'historique est perdue, une donnée fausse ancienne peut manquer : l'application demande si vos fichiers sont sauvegardés avant d'écrire sur un disque.

Détail des règles de la réinitialisation :

- La limite est fixée au moment de la confirmation, enregistrée en UTC dans `periode.json` (fichier distinct de `reparations.json`), et affichée en heure locale. Tout ce qui est daté **au plus tard** à la limite est archivé, ce qui la suit compte ; deux éléments à la même heure ont le même sort.
- Dates : une date UTC est prise telle quelle, une date locale (résultats, journal de Windows) est convertie par le fuseau de Windows, une date sans fuseau (anciens fichiers) est lue comme une heure locale. Les comparaisons se font en UTC : le changement d'heure n'a pas d'effet.
- Pour chaque composant, la limite la plus récente l'emporte : réinitialisation globale ou réparation déclarée. Les observations sont filtrées avant de compter les récidives et les tests réussis : un ancien et un nouvel écran bleu au même endroit ne forment pas une récidive, et les compteurs de tests repartent de zéro.
- Les copies d'événements gardées avec un test suivent la date de l'événement : une copie antérieure à la limite ne ressurgit pas, même après redémarrage ou relecture. Un événement écrit par Windows après la limite compte, même s'il peut décrire un incident un peu antérieur : il vaut mieux l'afficher que le cacher.
- Restent affichés : l'état actuel des composants (alerte critique NVMe, réserve épuisée, mauvaise santé déclarée par Windows), les alertes logicielles autonomes (par exemple un écran bleu 0x9F de gestion d'énergie d'un pilote). Une hypothèse logicielle tirée seulement d'anciens incidents matériels part dans l'archive avec eux.
- Compteur d'erreurs d'intégrité d'un disque NVMe : la valeur totale reste visible comme contexte. Avec un relevé fiable du même disque au moment de la réinitialisation, 12 → 13 donne « 1 nouvelle erreur d'intégrité depuis la réinitialisation », 12 → 12 ne donne rien de nouveau. Disque sans numéro de série, remplacé, compteur plus bas ou relevé absent : « évolution inconnue », jamais une réparation ni une bonne santé.
- « Annuler cette réinitialisation », à côté de la période affichée, rétablit la précédente (ou aucune). Ce qui a été observé entre-temps reste pris en compte.
- Le bouton est indisponible pendant les tests, un rejeu, la lecture de l'historique et un enregistrement. Le nouveau diagnostic n'apparaît qu'après un enregistrement réussi ; en cas d'échec, rien ne change et la raison est affichée.
- Fichier `periode.json` illisible ou d'une version plus récente : il est gardé tel quel (une copie `periode.illisible-….json` est faite avant tout remplacement), les alertes s'affichent comme sans réinitialisation, et un message le dit. Une limite postérieure à l'heure du PC (horloge reculée) est ignorée et signalée, pour ne jamais masquer un incident récent.

### Incidents : des symptômes liés ne comptent pas comme plusieurs pannes

Un même problème laisse souvent plusieurs traces : arrêt du PC pendant un test, redémarrage noté par Windows, écran bleu, disque relancé, erreur NTFS. Le diagnostic distingue :

- les **observations** (chaque trace, avec sa source et son heure) ;
- les **incidents** (observations rapprochées, comptées une seule fois) ;
- les **conclusions fiables** (un calcul faux vérifié, reproduit sur ce chemin de test) ;
- le **risque pour vos données** : élevé, possible, indirect, limité ou sans signe ;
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
| L'application s'arrête seule pendant un test, sans redémarrage de Windows | Trace gardée avec l'étape en cours, sans accuser de composant. Refaire le même test. |
| Arrêt brutal isolé (Kernel-Power 41 sans écran bleu) | Cause indéterminée, à surveiller. Piste alimentation à partir de 3 redémarrages distincts, jamais une preuve. |
| Écran bleu 0x124, premier paramètre 0x4 | Erreur PCI Express non corrigée : liaison à localiser. Autre valeur : non localisé. Jamais le processeur par défaut. |
| WHEA 17 | Erreur corrigée d'une liaison ou d'un périphérique (identifiant VEN:DEV quand il est donné). Revenue au moins 2 fois pendant des tests : piste renforcée, aucun composant désigné. |
| Port de stockage partagé par plusieurs disques | Aucun disque accusé : « impossible de savoir lequel ». |
| Disque figé plus de 3 s | Ralentissement, pas une corruption : compté à part. |
| Plusieurs types d'écrans bleus, ou un module cité | Piste à vérifier, pas une preuve de pilote. |
| Plantages de programmes sans rapport entre eux, à des endroits variés, en moins de 30 jours | Processeur et mémoire vive : à surveiller dès 3 programmes, suspects à partir de 5, ou de 3 avec des écrans bleus variés. Jamais une preuve. |
| Même programme, même éditeur, ou même endroit du même module | Défaut probable du logiciel : rien contre le matériel. |
| Même module étranger dans 3 programmes ou plus (surcouche, antivirus, pilote) | Piste logicielle, matériel épargné. |
| Deux cartes graphiques | Un incident de Windows ne dit pas laquelle : chaque carte se teste seule. |
| Erreur du processeur et alerte NVMe | Deux alertes indépendantes, gardées séparées. |

Pendant une campagne, un incident grave (plantage du test, calcul faux vérifié, erreurs, incident de Windows pendant le test) arrête proprement les tests suivants, avec une explication : ce n'est pas une erreur de calcul en soi, et rien n'est relancé automatiquement. Une référence indécidable ou un simple ralentissement de disque n'arrête pas la campagne.

Les plantages de programmes viennent du journal Application de Windows. Seuls comptent les accès mémoire impossibles, les instructions invalides et les arrêts internes du moteur .NET ; ceux de l'application elle-même et de ses processus de test sont écartés, y compris pour un module partagé. Ce qui précède une réinitialisation, ou la réparation du composant concerné, est retiré avant toute comparaison ; deux plantages au même endroit à plus de 30 jours d'écart ne sont pas rapprochés. Le rapport cite le nom des programmes, jamais leur chemin, et masque le nom du compte Windows dans les dossiers.

Des rapports de démonstration, sur données fictives, sont dans `docs/demo` (régénérés par `Saumon-TestHardware.exe --demo docs/demo`).

## Construire

```powershell
dotnet publish src -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist
```

Il faut le SDK .NET 9. Le script `tools/icone.ps1` redessine l'icône. Préparer et publier une version : [docs/livraison/publier.md](docs/livraison/publier.md).

## Vérifier

- `--selftest` contrôle le diagnostic, le test du processeur et le test graphique, avec des processeurs, des cartes graphiques et une horloge simulés. Aucune carte réelle n'est sollicitée, aucune charge longue.
  Chaque partie peut être lancée seule : `--selftest regles` pour les règles de diagnostic, `--selftest cpu` pour le processeur ;
  `--selftest programmes` ne vérifie que la lecture des plantages d'autres programmes ; `--selftest maintenant` ne vérifie que l'onglet « Maintenant » ; `--selftest periode` que la réinitialisation, dans un dossier temporaire ; `--selftest incidents` que le regroupement des incidents et les règles de lecture ; `--selftest gpu` que le test graphique ;
  `--selftest disque` les disques (moteur simulé, nettoyage sur des fichiers d'un dossier temporaire privé) ; `--selftest campagnes` les campagnes entières, de votre accord aux octets soumis, avec des processus factices et des disques simulés ; `--selftest carte-mere` le parcours carte mère, avec des processus et une horloge simulés ; `--selftest processus` les plantages, blocages et arrêts, avec de vrais processus factices qui ne calculent rien ; `--selftest reprise` ce qui est retrouvé après un arrêt brutal, dans un dossier temporaire privé ; `--selftest trace` ce qui est écrit pendant un test et survit à la disparition de l'application ; `--selftest rapports` la page web et le JSON, leur accord, leur schéma et les exports ratés ; `--selftest cli` le mode sans interface, avec le vrai programme et des processus factices ; `--selftest fenetre` la vraie fenêtre, hors de l'écran, avec des supports et des processus factices ; `--selftest demos` la cohérence des machines et des essais fictifs montrés par `--demo` et `--captures` ; `--selftest ram` les étapes de la mémoire sur de petits tampons, erreurs volontaires comprises ; `--selftest charge` le temps commun de la charge combinée ; `--selftest preuves` ce que chaque erreur prouve et ne prouve pas ; `--selftest identite` les pièces remplacées et le journal de Windows ; `--selftest durees` les durées annoncées, comparées à des parcours réels ; `--selftest guides` l'isolement, la comparaison, les barrettes et la fiche de réception ; `--selftest parcours` les parcours de l'utilisateur dans cette fenêtre : préparation, refus, tailles d'écran, focus, contraste calculé, historique de 200 tests ; `--selftest maj` les mises à jour, sans Internet : GitHub, horloge et paquets simulés, coupure après chaque étape du remplacement et de la restauration ; `--selftest fenetre-maj` les mêmes choix dans la vraie fenêtre.
- `tools\recette-maj.ps1` compile deux versions d'essai (0.2.1 et 0.2.2) et joue de vraies mises à jour, pannes et restaurations dans `dist\recette-maj`. Ni Internet, ni test matériel, ni contact avec votre installation. Fermez l'application avant.
- `--demo dossier` écrit des rapports de démonstration sur données fictives, un par parcours (voir `docs/demo`).
- `--selftest sauvegardes` joue, dans la vraie fenêtre hors de l'écran, les enregistrements refusés et les fichiers abîmés ou inaccessibles.
- `--captures dossier` dessine la vraie fenêtre, hors de l'écran et sur les mêmes données fictives, en plusieurs tailles (voir `docs/ux`).
- Avec la variable d'environnement `SAUMON_GPU_EXAMPLE=exemple.html`, `--selftest gpu` écrit aussi un rapport d'exemple toujours identique : un écart de carte, puis une référence du processeur sans majorité.
- `--worker cpu|ram|gpu|disk seconds=12 inject standalone` lance un test avec une erreur volontaire, qui doit être trouvée.
  Pour `disk`, ajouter `path=F:\`.
- `--report fichier.html` ou `--report fichier.json` écrit le rapport complet sans ouvrir l'interface ; `--report-both dossier` écrit les deux dans un nouveau sous-dossier. Codes : `0` écrit, `2` demande refusée, `5` rapport non écrit.
- `--exemples dossier` écrit deux rapports fictifs, chacun en page web et en JSON (voir `exemples`) : un test terminé, un test coupé avec un écart.
- `--no-gui` lance une campagne décrite dans un fichier (voir [docs/sans-interface.md](docs/sans-interface.md)). `--help` rappelle les commandes et leurs limites.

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
| `mode=link` | Transferts vérifiés et calcul alternés, comme dans le parcours carte mère : aucun crédit de santé |
| `maxmb=2048` | Plafond de mémoire de la carte, en Mio : essai technique |
| `seed=42` | Données choisies, pour les retrouver à l'identique |
| `inject` ou `inject=memory,transfer,int,fp32,gold,burn` | Modifie réellement des données en cours de test ; chaque modification doit être retrouvée, sinon le test est non concluant |
| `mode=replay …` | Refait un motif, un transfert ou un calcul (20 s dans la commande générée, 120 s au plus). La commande complète figure dans le rapport |

Exemple : essai court et borné de la première carte, avec erreurs volontaires.

```powershell
.\Saumon-TestHardware.exe --worker gpu device=0 seconds=12 maxmb=1024 inject=all standalone
```

Options du test disque (`--worker disk`) :

| Option | Effet |
|---|---|
| `path=F:\` | Volume visé (lettre seule). Les chemins réseau, relatifs, de périphérique ou ambigus sont refusés |
| `folder=F:\Essais` | Dossier existant sur ce même volume, à la place du dossier par défaut |
| `sizegb=8` | Taille visée, plafond plutôt qu'objectif (au plus 24, et jamais plus que le plafond de la durée : 2 Gio pour 1 min, 8 Gio pour 3 min) ; `maxgb=8` borne les octets envoyés |
| `seconds=180` | Durée |
| `pattern=v1` ou `v2`, `seed=0x5EED5EED5EED5EED` | Motif et graine, pour retrouver les mêmes données |
| `depth=4`, `rest=60` | File de 4 lectures en vol ; relecture différée après ce repos, en secondes |
| `inject` | Modifie un mot du deuxième bloc après l'écriture : l'écart doit être retrouvé |
| `mode=replay` | Rejeu d'un motif : aucune durée acquise |

Exemple : essai court sur F:, avec erreur volontaire (exemple de recette : position 8 389 385, attendu 0x56, lu 0x52).

```powershell
.\Saumon-TestHardware.exe --worker disk path=F:\ sizegb=1 seconds=30 pattern=v1 standalone inject
```

## Limites

- Interface : les tailles d'écran, le focus et le contraste sont contrôlés sur une fenêtre dessinée hors de l'écran. Un vrai écran agrandi, Narrateur et le contraste élevé réel restent à essayer par une personne (voir `docs/ux`).
- Un test réussi ne prouve pas qu'un composant est sain.
- Un rejeu reproduit les données et le cœur, pas la fréquence, la température ni l'état électrique d'origine.
- Le test du processeur ne règle ni tension, ni fréquence, et n'utilise pas AVX-512.
- Quand le journal de Windows est illisible, un test réussi est affiché « Calculs réussis · incidents Windows non vérifiables ». Cet état est gardé avec le résultat ; pour un résultat d'une version précédente, il est dit non enregistré.
- La température du processeur n'est pas mesurée (il faudrait un pilote noyau) : chaque test du processeur l'écrit, sans supposer qu'elle était normale. Les mesures en direct de la carte
  graphique ne concernent que NVIDIA.
- Le test de la carte graphique vérifie des calculs, pas l'affichage 3D, la vidéo ni les prises d'écran.
- L'usage mémoire de Windows lui-même ne peut pas être testé : MemTest86 complète ce point.
- Le regroupement des incidents repose sur l'heure, la session, le redémarrage et les identifiants que Windows donne. Il ne désigne jamais une cause : un incident « cause à isoler » se lève par des tests séparés, pas par le texte du rapport.
- Les résultats et copies d'événements des versions précédentes n'ont pas toujours le démarrage suivant ni la source : leurs liens restent « possibles » et la couverture est dite limitée.
- Les événements matériels de Windows (WHEA) ne sont lus que dans leurs champs déclarés valides. Une barrette ou une carte n'est nommée que si Windows donne sa place ; une prise partagée reste une piste.
- Disque sans numéro de série échangé contre un modèle identique, avec le démarrage rapide de Windows actif : l'application peut ne pas voir l'échange. Utilisez « J'ai réparé ou remplacé ce composant ».
- Disques : le cache interne du SSD n'est pas contourné ; les compteurs SMART des disques SATA ne sont lus que par Windows, sans interprétation propre à un fabricant ; derrière un pont USB, un RAID ou un espace de stockage, le support physique peut rester inconnu et le test ciblé est alors refusé.
- Les compteurs de fiabilité de Windows et le journal NVMe sont souvent réservés à l'administrateur : sans eux, la santé est « inconnue ».
- Carte mère : aucune mesure de tension, d'étage d'alimentation ou de piste ; les contrôleurs USB, réseau et audio sont seulement observés. Une contention est une hypothèse à vérifier, pas une panne. Windows ne donne pas toujours la capacité du port de la carte mère : elle est alors dite « non fournie » et aucune liaison n'est jugée réduite.
- Ce qui se passe entre la dernière écriture sur le disque et un arrêt brutal est perdu. Le rapport le dit.
- Un incident noté par Windows arrête le parcours dans les 10 s environ, pas à l'instant même.

## Licence

Copyright (C) 2026 CreepySaumon. Logiciel libre sous licence GNU GPL version 3 (`GPL-3.0-only`), sans aucune garantie. Texte complet : [LICENSE](LICENSE).
