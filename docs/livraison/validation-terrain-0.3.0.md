# Validation terrain de la 0.3.0

Essais réels que les contrôles automatiques ne remplacent pas. **Aucun n'a été exécuté.** Cochez vous-même, un essai à la fois.

## Avant de commencer

- Enregistrez votre travail et sauvegardez vos fichiers importants.
- Choisissez un PC stable. Sur un PC qui plante déjà, un arrêt ne dira rien du logiciel.
- Aucun réglage du BIOS, de tension, de fréquence ou de ventilation n'est à changer. Ne cherchez pas à provoquer une panne.
- Gardez les disques sur « Consulter l'état » : aucun de ces essais n'écrit de fichier de test.

| À noter | Valeur |
|---|---|
| Date | |
| Version affichée et SHA-256 du programme | |
| Processeur, BIOS | |
| Mémoire : barrettes, fréquence, XMP ou EXPO | |
| Carte graphique et pilote | |
| Windows | |

**Arrêtez tout de suite** si le PC se fige, redémarre, affiche un écran bleu ou des défauts d'image, chauffe anormalement, ou si l'application signale un écart. Notez l'heure et l'étape, puis ne lancez pas l'essai suivant.

## 1. Mémoire vive

### 1a. Rapide, 1 min

- [x] Non exécuté
- [ ] Conforme
- [ ] Non conforme ou arrêté, motif :

### 1b. Standard, 12 min, seulement si 1a est conforme

- [x] Non exécuté
- [ ] Conforme
- [ ] Non conforme ou arrêté, motif :

| Mesure | Où la lire | Attendu | 1a | 1b |
|---|---|---|---|---|
| Mémoire réservée | Historique, détails du test | 80 % au plus de la mémoire libre, au moins 4 Gio laissés à Windows | | |
| Mémoire vérifiée pour toutes les étapes | Même endroit | Égale à la mémoire réservée | | |
| Mémoire vérifiée en partie | Guides, ligne « Mémoire vive » | Non citée | | |
| Étapes terminées sur étapes prévues | Rapport, détail du test | Toutes | | |
| Durée réelle | Historique | Proche de 1 min, puis de 12 min | | |
| Durée validée | Guides, ligne « Mémoire vive » | 1 min, puis 12 min | | |
| PC utilisable pendant l'essai | Souris, menu Démarrer, « Arrêter » | Réponse en moins de 2 s environ | | |

Si la zone ne peut pas être vérifiée en entier, l'attendu est « Essai non concluant », aucune minute validée et aucune coche. C'est un résultat honnête, pas une panne de la mémoire.

## 2. Charge combinée Standard, 6 min

Seulement si 1b est conforme. Choisissez une carte graphique précise, pas « Toutes les cartes ».

- [x] Non exécuté
- [ ] Conforme
- [ ] Non conforme ou arrêté, motif :

| Mesure | Détails du test | Onglet Guides | Fiche HTML |
|---|---|---|---|
| Durée du test | | | |
| Temps passé vraiment ensemble | | | |
| Minimum prévu (attendu : 4 min 48 s) | | | |
| Carte annoncée et carte qui a calculé | | sans objet | sans objet |
| Conclusion et coche | | | |

**Attendu** : les trois colonnes donnent les mêmes durées. À partir de 4 min 48 s ensemble, sans écart ni incident, la charge est menée au bout et porte une coche. En dessous, elle est incomplète, sans coche, et ne désigne aucune pièce. Dans les deux cas, aucun volume de mémoire n'apparaît sur cette ligne.

## 3. Ancien historique de la 0.2.3

Contrôle de lecture seulement, **pas un essai de mise à jour**. Il n'utilise qu'une copie.

- [x] Non exécuté
- [ ] Conforme
- [ ] Non conforme ou arrêté, motif :

1. Fermez l'application. Copiez le dossier `%LOCALAPPDATA%\Saumon-TestHardware` dans un dossier neuf, par exemple `D:\Essai-023\donnees`.
2. Dans PowerShell, ouvrez la 0.3.0 sur cette copie :

   ```powershell
   $env:SAUMON_DATA = 'D:\Essai-023\donnees'; & 'D:\Essai-023\Saumon-TestHardware.exe'
   ```

3. Fermez PowerShell ensuite : ce réglage ne vaut que pour cette fenêtre.

| Mesure | Attendu | Observé |
|---|---|---|
| Nombre de résultats dans l'historique | Identique à la 0.2.3 | |
| Dates, durées et résultats | Identiques | |
| Anciennes charges combinées, dans les guides | « Travail commun inconnu », aucune coche | |
| Anciens tests sans relevé des pièces | Décrits, limite dite, aucune coche | |
| Dossier d'origine | Inchangé | |

Une vraie mise à jour depuis la 0.2.3 (« Mises à jour », puis « Vérifier maintenant ») reste un essai à part :

- [x] Non exécuté
- [ ] Conforme
- [ ] Non conforme, motif :

## 4. Rapport et mode sans interface

Essai réel du processeur, 30 min, seulement si 1b est conforme. Enregistrez votre travail avant.

- [x] Non exécuté
- [ ] Conforme
- [ ] Non conforme ou arrêté, motif :

1. Copiez `exemples\cpu-30min.json` dans un dossier neuf.
2. Lancez-le avec `--dry-run`, puis avec `--run`, comme dans [sans-interface.md](../sans-interface.md).

| Mesure | Attendu | Observé |
|---|---|---|
| Plan de `--dry-run` | Un seul test, processeur, 1 800 s ; rien de lancé, aucun fichier créé | |
| Fenêtre pendant `--run` | Aucune | |
| Code de sortie | 0 sans écart ; 1 si un écart est vérifié | |
| Rapports | Une page web et un JSON, même identifiant | |
| Durée validée | 30 min si tout est vérifié, sinon moins, et la raison | |
| Historique dans la fenêtre | Le même test, la même conclusion | |

La reprise après un arrêt brutal ne s'essaie pas exprès sur un vrai PC : ne provoquez ni écran bleu, ni coupure. Si un arrêt arrive pendant un essai, rouvrez l'application et notez ce qu'elle retrouve.

## Bilan

| Question | Réponse |
|---|---|
| Le moteur mémoire peut-il être recommandé sans réserve ? | Pas avant 1a et 1b conformes, sur plusieurs PC si possible |
| La charge combinée est-elle fidèle dans la fiche ? | Vérifié sur données fictives ; essai 2 pour le confirmer en vrai |
