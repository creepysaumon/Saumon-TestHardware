# Lancer une campagne sans interface

Le même programme peut lancer des tests décrits dans un fichier JSON : aucune fenêtre, aucune question, aucun accès à Internet, aucune demande de droits d'administrateur. Il écrit ensuite un rapport en page web, en JSON, ou les deux.

Ces tests poussent le PC à fond, comme depuis la fenêtre. Sauvegardez votre travail avant.

## Les quatre actions

```text
Saumon-TestHardware.exe --no-gui --config "campagne.json" ACTION
```

| Action | Ce qu'elle fait | Ce qu'elle ne fait pas |
|---|---|---|
| `--validate` | Contrôle le fichier seul : forme, version, bornes, options qui se contredisent | Ne lit pas le matériel, n'écrit rien |
| `--dry-run` | Lit les composants, montre le plan exact, les cibles, les durées, les protections et le dossier des rapports | Aucun test, aucun fichier, aucune récupération |
| `--run` | Contrôle tout de nouveau, lance les tests dans l'ordre, écrit les rapports | N'ouvre pas le navigateur, ne relance jamais un test |
| `--recover-only` | Range le test interrompu par un arrêt brutal et écrit son rapport partiel | Ne lance aucun test ; du fichier donné, seule la partie `report` sert |

Il faut un seul fichier et une seule action. Sinon : l'aide, et le code 2.

## Exemple : processeur, 30 minutes

[`exemples/cpu-30min.json`](../exemples/cpu-30min.json) lance un seul test, le profil « Étendu » du processeur. Aucune écriture sur un disque, aucune charge combinée.

```json
{
  "schemaVersion": 1,
  "tests": [ { "kind": "cpu", "profile": "extended" } ],
  "execution": { "stopOnVerifiedError": true, "timeoutSeconds": 2400 },
  "safety": { "allowDiskTestWrites": false, "allowCombinedLoad": false },
  "report": { "scope": "session", "formats": [ "html", "json" ], "directory": "./rapports" }
}
```

[`exemples/multi-tests.json`](../exemples/multi-tests.json) enchaîne l'état des disques, l'inventaire de la carte mère, le processeur, la mémoire vive et les cartes graphiques.

### Depuis PowerShell

Windows n'attend pas la fin d'un programme à fenêtre lancé directement. `Start-Process -Wait` attend, et donne le code de sortie :

```powershell
$exe    = "C:\Outils\Saumon-TestHardware.exe"
$config = "C:\Campagnes\cpu-30min.json"
$p = Start-Process -FilePath $exe -ArgumentList '--no-gui', '--config', "`"$config`"", '--run' -NoNewWindow -Wait -PassThru -RedirectStandardOutput "C:\Campagnes\evenements.jsonl" -RedirectStandardError "C:\Campagnes\messages.txt"
"Code de sortie : $($p.ExitCode)"
```

Lire le dernier événement :

```powershell
Get-Content "C:\Campagnes\evenements.jsonl" -Encoding UTF8 | ForEach-Object { $_ | ConvertFrom-Json } | Where-Object type -eq 'final'
```

Ctrl+C dans cette console arrête proprement les tests, puis écrit un rapport partiel (code 4).

### Avec le Planificateur de tâches

Exemple à adapter, puis à lancer vous-même. L'application ne crée jamais de tâche.

```powershell
$action   = New-ScheduledTaskAction -Execute "C:\Outils\Saumon-TestHardware.exe" -Argument '--no-gui --config "C:\Campagnes\cpu-30min.json" --run'
$quand    = New-ScheduledTaskTrigger -Once -At "2027-01-15 22:00"
$reglages = New-ScheduledTaskSettingsSet -ExecutionTimeLimit (New-TimeSpan -Hours 1) -MultipleInstances IgnoreNew
Register-ScheduledTask -TaskName "Saumon processeur 30 min" -Action $action -Trigger $quand -Settings $reglages
```

- La limite de la tâche doit dépasser `timeoutSeconds` d'au moins 10 minutes. Au-delà, Windows ferme le programme sans prévenir : le rapport n'est pas écrit, mais `--recover-only` le retrouve.
- « Terminer » dans le Planificateur a le même effet.
- Le code de sortie est la colonne « Résultat de la dernière exécution ».
- La tâche doit utiliser votre compte : l'historique des tests est propre à chaque compte Windows.

## Codes de sortie

| Code | Sens |
|---|---|
| 0 | L'action a réussi. Pour `--run` : tous les tests sont allés au bout, sans écart vérifié sur la partie testée |
| 1 | Au moins un écart vérifié. Il ne désigne pas à lui seul une pièce |
| 2 | Arguments ou fichier invalides |
| 3 | Lancement refusé : cible absente, historique déjà utilisé, test interrompu à récupérer, condition de sécurité non remplie |
| 4 | Campagne incomplète, annulée, interrompue ou hors délai, sans écart vérifié |
| 5 | Erreur interne, ou résultat ou rapport impossible à enregistrer |

Si plusieurs s'appliquent après le début d'un test, l'ordre est 5, 1, 4, 0. Le dernier événement garde toujours tous les faits. Une récupération réussie rend 1 ou 4, jamais 0 : le test coupé reste incomplet. Sans rien à récupérer, elle rend 0 avec l'état `nothingToRecover`, ce qui ne dit rien de l'état du PC.

Un code 0 de `--validate` ou de `--dry-run` n'est pas un test réussi. Un arrêt brutal du PC ou du programme ne laisse ni code, ni dernier événement.

## Le fichier de campagne

Le schéma complet est dans [`schemas/config.schema.json`](../schemas/config.schema.json). Une clé inconnue ou répétée, un mauvais type ou une valeur hors bornes est refusée avant toute charge, avec son emplacement (`$.tests[0].profile`). Ni commentaire, ni virgule finale. 1 Mio au plus.

### `tests` : 1 à 32, lancés dans l'ordre

| `kind` | `profile` et durée de charge | Autres champs |
|---|---|---|
| `cpu` | `quick` 120 s, `standard` 720 s, `extended` 1 800 s, `deep` 3 600 s | |
| `ram` | `quick` 60 s, `standard` 720 s, `deep` 5 400 s | |
| `gpu` | `quick` 60 s, `standard` 480 s, `extended` 1 800 s, `deep` 3 600 s, par carte | `target` |
| `disk-state` | sans profil ; lecture seule | `target` |
| `disk-write` | `quick` 60 s, `standard` 180 s, `deep` 720 s, `extended` 1 800 s, `long` 3 600 s | `write`, avec `allowDiskTestWrites` |
| `board-inventory` | sans profil ; lecture seule | |
| `board` | `quick` 120 s, `standard` 480 s, `extended` 1 800 s, `deep` 3 600 s | `gpuTarget` et `write` facultatifs, avec `allowCombinedLoad` |
| `combined-load` | `quick` 60 s, `standard` 360 s, `deep` 1 800 s | `gpuTarget` facultatif, avec `allowCombinedLoad` |

Un même test ne peut pas être demandé deux fois sur la même pièce.

**Cibles.** `all`, ou le repère donné par `--dry-run` (`disk-…`, `gpu-…`). Un repère est une empreinte : il ne contient pas le numéro de série. Une pièce absente n'est jamais remplacée par une autre : la campagne est refusée (code 3).

### `execution`

| Champ | Défaut | Sens |
|---|---|---|
| `stopOnVerifiedError` | `true` | Un écart vérifié met fin au test en cours, une fois ses relectures faites. `false` : ce test va au bout. Dans les deux cas, les protections restent actives et les tests suivants ne sont pas lancés après un écart |
| `timeoutSeconds` | durée prévue + 25 % + 300 | Durée maximale en secondes, préparation comprise, de 60 à 172 800. Au moins la durée prévue des tests. L'arrêt des processus et l'écriture du rapport viennent après, eux aussi dans un temps limité |

### `safety` : tout est interdit par défaut

| Champ | Défaut | Sens |
|---|---|---|
| `allowDiskTestWrites` | `false` | Nécessaire pour écrire un fichier de test, mais jamais suffisant |
| `allowCombinedLoad` | `false` | Nécessaire pour `combined-load` et `board` |

Pour écrire sur un disque, il faut en plus dire exactement où et combien, dans le test :

```json
{ "kind": "disk-write", "profile": "standard",
  "write": { "target": "disk-0123456789", "volume": "D:", "maxBytes": 2147483648 } }
```

- `target` et `volume` doivent désigner le même disque.
- `maxBytes` va de 256 Mio à 24 Gio. Le plafond du profil et l'espace libre peuvent le réduire, jamais l'augmenter.
- `folder`, facultatif : un dossier existant de ce volume, si sa racine est refusée.
- Les contrôles de la fenêtre s'appliquent : santé du disque, volume, espace gardé libre.
- Si une donnée fausse a déjà été relue sur ce disque, il faut confirmer vos sauvegardes. Un fichier ne peut pas le faire à votre place : la campagne est refusée et renvoie vers la fenêtre.

L'enregistrement des résultats et des rapports n'est pas concerné : il reste toujours permis.

### `report`

| Champ | Défaut | Sens |
|---|---|---|
| `scope` | `session` | `session` : cette campagne seulement. `full` : tout l'historique |
| `formats` | `["html", "json"]` | L'un, l'autre ou les deux |
| `directory` | `./rapports` | Un chemin relatif part du dossier du fichier JSON, pas du dossier courant |

Chaque export va dans un nouveau sous-dossier. Un ancien rapport n'est jamais remplacé. Les deux formats portent le même identifiant et les mêmes faits. Le JSON suit [`schemas/report.schema.json`](../schemas/report.schema.json).

## Ce que le programme écrit

**Sortie standard** : un événement JSON par ligne, en UTF-8. **Flux d'erreur** : des phrases pour une personne. Ce flux d'événements n'est pas le rapport JSON, qui est un fichier à part.

| `type` | Quand |
|---|---|
| `started` | Fichier accepté |
| `validated`, `plan` | Contrôle du fichier, plan résolu |
| `test-started`, `test-finished` | Chaque test, avec ses durées prévue, observée et validée |
| `progress` | Toutes les 5 s environ. Seul le plus récent est envoyé |
| `mismatch-saved` | Un écart vérifié est écrit sur le disque : il survivra à un arrêt brutal |
| `recovered` | Test interrompu retrouvé |
| `warning`, `error` | Avec un `code` stable, et le chemin dans le fichier s'il y en a un |
| `report` | Rapports vraiment publiés |
| `final` | Une seule fois, en dernier : `state`, `exitCode`, bilan, `reportId`, chemins des rapports |

`seq` numérote les lignes sans trou. Un script qui ne lit pas la sortie ne ralentit pas les tests.

## Après un écran bleu ou un arrêt brutal

Rien ne redémarre tout seul. Deux possibilités :

- rouvrir la fenêtre : elle retrouve le test et propose d'enregistrer le rapport ;
- lancer `--recover-only` avec le même fichier de campagne.

Tant que ce n'est pas fait, `--run` refuse de partir (code 3) et garde la trace intacte.

Le rapport dit le test, la dernière étape enregistrée, l'écart si son écriture était terminée, et ce qui manque. Un arrêt seul ne prouve aucune panne. Un écart gardé ne désigne pas à lui seul la pièce en cause.

## Limites

- Ce qui se passe entre la dernière écriture et l'arrêt du PC est perdu. Un écart est écrit dès sa réception ; l'avancement ordinaire, toutes les 5 s environ.
- Une fenêtre et une campagne sans interface ne peuvent pas tester en même temps avec le même historique : la seconde refuse.
- Sans droits d'administrateur, une partie de l'état des disques peut rester inconnue. Le programme ne demande jamais ces droits.
