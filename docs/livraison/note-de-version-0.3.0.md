# Saumon-TestHardware 0.3.0

Si le PC s'arrête pendant un test, l'application retrouve ce qui a été relevé avant l'arrêt. Les rapports existent aussi en JSON, et les tests peuvent se lancer sans ouvrir la fenêtre. Les tests, leurs durées et leurs seuils ne changent pas. Vos résultats sont gardés.

## Après un écran bleu ou un arrêt brutal

- **Une erreur trouvée n'est plus perdue** : elle est écrite sur le disque dès qu'elle est reçue. Si le PC s'arrête quelques secondes plus tard, elle est toujours là.
- **À la réouverture**, l'application dit quel test tournait, sa dernière étape enregistrée, les erreurs retrouvées et ce qui manque. Un bouton enregistre le rapport.
- **Rien ne redémarre tout seul**, et le test coupé reste incomplet. Un arrêt seul ne prouve pas une panne. Une erreur gardée ne dit pas à elle seule quelle pièce est en cause.

## Rapports

- **Une page web, un fichier JSON, ou les deux en une fois.** Le JSON contient les mêmes faits, pour un outil ou une IA. Les deux portent le même identifiant.
- Ni numéro de série, ni nom de compte ou de PC, ni chemin personnel.
- Rien n'est envoyé : les rapports restent sur votre PC.

## Lancer des tests sans la fenêtre

- Un fichier décrit les tests à lancer, par exemple 30 minutes de processeur. L'application les lance, puis écrit les rapports.
- `--dry-run` montre ce qui serait lancé, sans rien lancer.
- Écrire sur un disque et charger plusieurs composants à la fois restent interdits tant que le fichier ne l'autorise pas précisément.
- [Mode d'emploi](https://github.com/creepysaumon/Saumon-TestHardware/blob/v0.3.0/docs/sans-interface.md), avec des exemples pour PowerShell et le Planificateur de tâches.

## Ce qui change dans vos habitudes

- Une option de ligne de commande inconnue affiche l'aide et rend le code 2. Avant, la fenêtre s'ouvrait.
- Deux fenêtres ou programmes ne peuvent plus lancer des tests en même temps avec le même historique : le second refuse et l'explique.

## Installer cette version

- **Depuis la 0.2.1 ou plus récent** : ouvrez « Mises à jour », puis « Vérifier maintenant ». L'application télécharge et installe la nouvelle version avec votre accord.
- **Depuis la 0.2.0 ou plus ancien** : fermez l'application, téléchargez le `.zip` ci-dessous et décompressez-le par-dessus l'ancien dossier. Vos résultats sont retrouvés.

## À savoir

- La reprise a été essayée en arrêtant vraiment le programme pendant un faux test, pas avec un vrai écran bleu. Ce qui arrive juste avant l'arrêt du PC peut manquer : le rapport le dit.
- Le mode sans interface n'a pas encore été essayé pendant un vrai test long.
- Le test de la mémoire, réécrit dans la 0.2.4, n'a pas encore été vérifié pendant un long essai sur un vrai PC. Enregistrez votre travail et commencez par le profil Rapide.
- Le test de la carte graphique vérifie des calculs, pas l'affichage 3D, la vidéo ni les prises d'écran.
- L'application n'a pas de signature Windows : SmartScreen peut s'afficher. Cliquez sur **Informations complémentaires**, puis **Exécuter quand même**.
