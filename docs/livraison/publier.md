# Publier une version

Pour le mainteneur. Rien ici n'est automatique : aucun de ces outils n'accède à Internet ni ne publie.

Une version publiée contient trois fichiers, joints à la release `vX.Y.Z` :

| Fichier | Rôle |
|---|---|
| `Saumon-TestHardware-vX.Y.Z-win-x64.zip` | `LICENSE` et `Saumon-TestHardware.exe`, rien d'autre. Sert aussi à l'installation manuelle |
| `Saumon-TestHardware-vX.Y.Z-win-x64.manifest.json` | Taille et empreinte du ZIP et de chaque fichier |
| `Saumon-TestHardware-vX.Y.Z-win-x64.manifest.json.sig` | Signature du manifeste |

S'il manque le manifeste, la signature ou la clé, la version est annoncée, mais l'application renvoie vers l'installation manuelle.

## Une seule fois : créer la clé

1. Branchez un support chiffré, hors du dépôt (ici `E:\cles`).
2. Créez la clé. L'outil demande une phrase de passe de 16 caractères au moins, au clavier :

   ```powershell
   dotnet run --project tools/livraison -- creer-cle E:\cles
   ```

3. Collez le bloc `PUBLIC KEY` affiché dans `src/cles-publiques.pem`, puis faites relire et enregistrez cette modification. La clé publique n'est pas un secret.
4. Copiez `saumon-signature-….prive.pem` sur un deuxième support hors ligne. Rangez la phrase de passe ailleurs, dans un gestionnaire de mots de passe.

La clé privée n'entre jamais dans le dépôt, un secret GitHub, une commande, un message ou un journal. L'outil refuse une clé rangée dans un dépôt Git ou non chiffrée.
**Clé perdue** : les versions déjà installées n'accepteront plus de mise à jour intégrée. Il faudra une installation manuelle.

## À chaque version

1. Branche `release/x.y.z` : changez `<Version>` dans `src/Saumon-TestHardware.csproj`. La version doit dépasser la précédente (`0.2.10` est après `0.2.9`). Pas de suffixe.
2. Compilez dans un dossier neuf. Sur le PC de développement actuel, instable, compilez deux fois et comparez les empreintes.

   ```powershell
   dotnet publish src -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist\vX.Y.Z\app
   ```

3. Contrôlez : `--selftest` complet, puis `tools\recette-maj.ps1`. La dernière ligne de `--selftest maj` montre le repère des clés publiques embarquées : il doit être celui de votre clé.
4. Faites le ZIP, puis le manifeste à partir de ce ZIP **définitif**. Un ZIP refait demande un nouveau manifeste et une nouvelle signature.

   ```powershell
   dotnet run --project tools/livraison -- empaqueter dist\vX.Y.Z\app dist\vX.Y.Z\release
   ```
   ```powershell
   dotnet run --project tools/livraison -- manifeste dist\vX.Y.Z\release\Saumon-TestHardware-vX.Y.Z-win-x64.zip
   ```

5. Signez, clé branchée, puis débranchez-la.

   ```powershell
   dotnet run --project tools/livraison -- signer dist\vX.Y.Z\release\Saumon-TestHardware-vX.Y.Z-win-x64.manifest.json E:\cles\saumon-signature-XXXX.prive.pem
   ```

6. Dernier contrôle. Il doit finir par « Prêt à publier ».

   ```powershell
   dotnet run --project tools/livraison -- verifier dist\vX.Y.Z\release
   ```

7. Sur GitHub, créez la release en **brouillon** avec l'étiquette `vX.Y.Z`, joignez les trois fichiers sans les renommer, puis téléchargez-les depuis le brouillon dans un dossier neuf et relancez `verifier` dessus.
8. Publiez, sans cocher « pre-release ». Ne remplacez jamais un fichier d'une version publiée : publiez la version suivante.
9. Depuis la version précédente installée, faites une vraie mise à jour.

Une version défaillante : repassez-la en brouillon, puis publiez une version corrigée avec un numéro **plus grand**. L'application ne revient jamais à un numéro plus petit.

## Changer de clé

1. Créez la nouvelle clé. Ajoutez son bloc `PUBLIC KEY` **sous l'ancien** dans `src/cles-publiques.pem`.
2. Publiez au moins une version qui contient les deux clés, signée avec **l'ancienne**. Laissez-la en ligne assez longtemps.
3. Signez les versions suivantes avec la nouvelle.
4. Retirez l'ancien bloc plus tard. Un PC resté sur une version sans la nouvelle clé devra passer par l'installation manuelle.

Une nouvelle clé ne vient jamais d'une release seule : elle est acceptée parce qu'elle était dans une version déjà installée.
**Clé volée** : il n'existe pas de révocation à distance. Publiez aussitôt une version sans cette clé, signée avec l'autre clé si deux coexistent, et prévenez les utilisateurs de l'installer à la main depuis la page officielle.

## Formats

**Manifeste, schéma 1.** JSON en UTF-8 sans marque d'encodage. Exemple d'essai, avec sa signature et sa clé publique jetable : [exemple](exemple).

| Champ | Valeur |
|---|---|
| `schema` | `1` |
| `product`, `platform` | `Saumon-TestHardware`, `win-x64` |
| `version` | `X.Y.Z`, sans `v` |
| `archive` | `name` exact, `size` en octets, `sha256` en minuscules |
| `files` | Un `name`, `size`, `sha256` par fichier : exactement `LICENSE` et `Saumon-TestHardware.exe` |

Un champ inconnu ou absent fait refuser le manifeste. Plafonds : manifeste 64 Kio, ZIP 256 Mio, contenu décompressé 512 Mio.
Une version qui aurait besoin d'un autre fichier ne pourra pas être installée par les versions actuelles : elle demandera une installation manuelle.

**Signature.** ECDSA P-256 et SHA-256, sur les octets exacts du manifeste. Fichier de 64 octets bruts : `r` puis `s`, 32 octets chacun, gros-boutistes (IEEE P1363). Ni base64, ni saut de ligne.
Elle prouve l'origine du paquet. Ce n'est pas une signature Windows Authenticode.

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
