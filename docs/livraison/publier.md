# Publier une version

Pour le mainteneur. Rien ici n'est automatique : aucun de ces outils n'accède à Internet ni ne publie.

Une version publiée contient un seul fichier, joint à la release `vX.Y.Z` : `Saumon-TestHardware-vX.Y.Z-win-x64.zip`, avec `LICENSE` et `Saumon-TestHardware.exe`, rien d'autre. Il sert à l'installation manuelle comme à la mise à jour intégrée.

GitHub calcule lui-même l'empreinte SHA-256 de chaque fichier joint. L'application l'exige : le `.zip` reçu doit y correspondre exactement. Il n'y a ni clé, ni signature.
**Limite** : quelqu'un qui prendrait le contrôle du compte GitHub pourrait publier un faux `.zip` avec une empreinte correcte. Protégez ce compte par une double authentification.

## À chaque version

1. Branche `release/x.y.z` : changez `<Version>` dans `src/Saumon-TestHardware.csproj`. La version doit dépasser la précédente (`0.2.10` est après `0.2.9`). Pas de suffixe.
2. Compilez dans un dossier neuf. Sur le PC de développement actuel, instable, compilez deux fois et comparez les empreintes.

   ```powershell
   dotnet publish src -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist\vX.Y.Z\app
   ```

3. Contrôlez : `--selftest` complet, puis `tools\recette-maj.ps1`.
4. Faites le ZIP.

   ```powershell
   dotnet run --project tools/livraison -- empaqueter dist\vX.Y.Z\app dist\vX.Y.Z\release
   ```

5. Dernier contrôle. Il doit finir par « Prêt à publier » et donne l'empreinte à recopier dans le texte de la version.

   ```powershell
   dotnet run --project tools/livraison -- verifier dist\vX.Y.Z\release
   ```

6. Sur GitHub, créez la release en **brouillon** avec l'étiquette `vX.Y.Z`, joignez le ZIP sans le renommer, puis téléchargez-le depuis le brouillon dans un dossier neuf et relancez `verifier` dessus : même empreinte.
7. Publiez, sans cocher « pre-release ». Ne remplacez jamais un fichier d'une version publiée : publiez la version suivante.
8. Depuis la version précédente installée, faites une vraie mise à jour.

Une version défaillante : repassez-la en brouillon, puis publiez une version corrigée avec un numéro **plus grand**. L'application ne revient jamais à un numéro plus petit.

## Ce que l'application accepte

- Le ZIP au nom exact, présent une seule fois, avec l'empreinte `sha256:` de GitHub. Sinon, la version est annoncée, mais l'application renvoie vers l'installation manuelle.
- ZIP de 256 Mio au plus, contenu décompressé de 512 Mio au plus, exactement `LICENSE` et `Saumon-TestHardware.exe`.
- Un exécutable dont le produit est `Saumon-TestHardware` et dont le numéro est celui de l'étiquette.

Une version qui aurait besoin d'un autre fichier ne pourra pas être installée par les versions actuelles : elle demandera une installation manuelle.

## Contrat entre deux versions

L'ancienne version installe la nouvelle : ces points ne changent pas sans une version de transition.

- La nouvelle version est lancée avec `--apres-maj <identifiant>`. Une fois la fenêtre utilisable et les données relues, elle écrit `confirmation.json` dans `Saumon-TestHardware-mise-a-jour` : `Id`, `Version`, `Pid`, `Results` (nombre de résultats lisibles, au moins autant qu'avant). Sans cela dans les 3 minutes, l'ancienne revient.
- `journal.json`, les noms de ce dossier et les verrous `Global\Saumon-TestHardware-…` sont lus par les deux versions.
- **Aucune migration irréversible des données avant la confirmation.** L'ancienne version doit pouvoir relire tout ce que la nouvelle a écrit. Sinon, reportez la migration à l'ouverture suivante.

## Ce qui arrive en cas de coupure

| Coupure | À l'ouverture suivante |
|---|---|
| Téléchargement | Fichiers partiels supprimés |
| Paquet prêt | Toujours proposé, contrôlé de nouveau avant l'installation |
| Après l'accord, avant tout remplacement | Rien n'a changé, l'installation est abandonnée |
| Pendant le remplacement, ou avant la confirmation | Ancienne version rétablie |
| Après la confirmation | Nouvelle version gardée |
| Pendant la restauration | Restauration reprise |
| Fichier inconnu à la place du programme, ou sauvegarde abîmée | Rien n'est écrasé ; marche à suivre affichée |
