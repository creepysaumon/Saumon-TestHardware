# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 CreepySaumon
#
# Essai réel des mises à jour sur ce PC, sans Internet et sans publication :
#   powershell -ExecutionPolicy Bypass -File tools\recette-maj.ps1
# Compile deux versions de recette (0.2.1 et 0.2.2), les signe avec une clé jetable, puis joue la mise à jour et ses pannes.
# Tout se passe dans dist\recette-maj. Aucun composant du PC n'est testé, vos résultats et votre installation ne sont pas lus.
param(
    [switch]$Garder,                       # réutilise les deux versions déjà compilées
    [string]$Seulement = ''                # nom d'un seul scénario
)
$ErrorActionPreference = 'Stop'
$depot = Split-Path $PSScriptRoot -Parent
$base = Join-Path $depot 'dist\recette-maj'
$echecs = 0
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$utf8 = New-Object Text.UTF8Encoding $false

function Write-Check([string]$nom, [bool]$ok) { if ($ok) { Write-Host "OK     $nom" } else { Write-Host "ECHEC  $nom" -ForegroundColor Red; $script:echecs++ } }
function Invoke-Tool([string[]]$arguments, [string]$entree = '') {
    $avant = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    $sortie = if ($entree) { $entree | & "$base\outil\livraison.exe" @arguments 2>&1 | Out-String } else { & "$base\outil\livraison.exe" @arguments 2>&1 | Out-String }
    $script:codeOutil = $LASTEXITCODE; $ErrorActionPreference = $avant
    $sortie
}

# ---- Compilation et signature

if (-not $Garder) {
    if (Test-Path $base) { Remove-Item $base -Recurse -Force -Confirm:$false }
    New-Item -ItemType Directory $base | Out-Null
    [Console]::OutputEncoding = $utf8
    $OutputEncoding = $utf8
    dotnet build "$depot\tools\livraison" -c Release -v q -nologo -o "$base\outil" | Out-Null
    if ($LASTEXITCODE) { throw "L'outil de livraison ne compile pas." }
    # Clé jetable, hors du dépôt comme une vraie, supprimée dès les paquets signés. La phrase passe par l'entrée standard.
    $coffre = Join-Path ([IO.Path]::GetTempPath()) ('saumon-cle-jetable-' + [Guid]::NewGuid().ToString('N'))
    $phrase = [Guid]::NewGuid().ToString('N')
    try {
        $texte = Invoke-Tool @('creer-cle', $coffre) $phrase
        if ($codeOutil) { throw $texte }
        $publique = [regex]::Match($texte, '-----BEGIN PUBLIC KEY-----[\s\S]+?-----END PUBLIC KEY-----').Value
        [IO.File]::WriteAllText("$base\cles-recette.pem", $publique + "`n", $utf8)
        Invoke-Tool @('creer-cle', "$base\cle-refusee") $phrase | Out-Null
        Write-Check 'Outil : une clé privée dans le dépôt est refusée' ($codeOutil -ne 0 -and -not (Test-Path "$base\cle-refusee"))
        foreach ($v in '0.2.1', '0.2.2') {
            Write-Host "Compilation de la recette $v..."
            dotnet publish "$depot\src" -c Release -r win-x64 --self-contained true -v q -nologo -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
                -p:Version=$v -p:Recette=true "-p:ClesPubliques=$base\cles-recette.pem" -o "$base\versions\$v" | Out-Host
            if ($LASTEXITCODE) { throw "La version $v ne compile pas. Sur un PC instable, relancez avant de chercher une erreur dans le code." }
            $pub = "$base\publication\$v"; New-Item -ItemType Directory $pub | Out-Null
            $zip = "$pub\Saumon-TestHardware-v$v-win-x64.zip"
            $z = [IO.Compression.ZipFile]::Open($zip, 'Create')
            foreach ($n in 'LICENSE', 'Saumon-TestHardware.exe') { [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($z, "$base\versions\$v\$n", $n) | Out-Null }
            $z.Dispose()
            $r = Invoke-Tool @('manifeste', $zip); if ($codeOutil) { throw $r }
            $r = Invoke-Tool @('signer', "$pub\Saumon-TestHardware-v$v-win-x64.manifest.json", (Get-ChildItem $coffre)[0].FullName) $phrase; if ($codeOutil) { throw $r }
        }
        $r = Invoke-Tool @('verifier', "$base\publication\0.2.2", "$base\cles-recette.pem")
        Write-Check 'Outil : signature et contenu acceptés, mais version de recette refusée à la publication' ($codeOutil -ne 0 -and $r -match 'OK +contenu' -and $r -match 'recette')
    }
    finally { if (Test-Path $coffre) { Remove-Item $coffre -Recurse -Force -Confirm:$false } }
}

# ---- Scénarios

function Get-Prints([string]$dir, [string[]]$sauf) {
    $t = @{}
    Get-ChildItem -LiteralPath $dir -Recurse -File -Force | Where-Object { $n = $_.FullName.Substring($dir.Length + 1); -not ($sauf | Where-Object { $n -like $_ }) } |
        ForEach-Object { $t[$_.FullName.Substring($dir.Length + 1)] = (Get-FileHash -LiteralPath $_.FullName).Hash + ' ' + $_.LastWriteTimeUtc.Ticks }
    $t
}
function Test-Same($a, $b) { $a.Count -eq $b.Count -and -not ($a.Keys | Where-Object { $a[$_] -ne $b[$_] }) }

# Dossier de téléchargements ordinaire : espaces, accents, et des fichiers qui n'ont rien à voir.
function New-Install([string]$nom, [bool]$licenceEtrangere = $false) {
    $verrou = $null
    if ([Threading.Mutex]::TryOpenExisting('Saumon-TestHardware-UI', [ref]$verrou)) { $verrou.Dispose(); throw "Une fenêtre de Saumon-TestHardware est déjà ouverte. Fermez-le, puis relancez cette recette avec -Garder." }
    $script:lieu = "$base\essais\$nom"
    if (Test-Path -LiteralPath $lieu) { Remove-Item -LiteralPath $lieu -Recurse -Force -Confirm:$false }
    $script:dossier = "$lieu\Mes téléchargements d'été"
    New-Item -ItemType Directory "$dossier\Photos (2019)", "$lieu\donnees" | Out-Null
    [IO.File]::WriteAllText("$dossier\Photos (2019)\plage.jpg", 'photo')
    [IO.File]::WriteAllText("$dossier\déclaration 2025.pdf", 'papiers')
    [IO.File]::WriteAllText("$dossier\Saumon-TestHardware.txt", 'mes notes')
    [IO.File]::WriteAllText("$dossier\nouveau.dll", 'autre programme')
    Copy-Item "$base\versions\0.2.1\*" $dossier
    if ($licenceEtrangere) { [IO.File]::WriteAllText("$dossier\LICENSE", "licence d'un autre logiciel") }
    # Anciens résultats, réglages et rapport : ils doivent ressortir identiques.
    [IO.File]::WriteAllText("$lieu\donnees\resultats.json", '[{"Id":"ram","Title":"Mémoire vive","Key":"ram","Status":0,"Start":"2026-01-02T10:00:00","Seconds":60,"LastStep":"","Errors":[],"Notes":[]},{"Id":"cpu","Title":"Processeur","Key":"cpu","Status":5,"Start":"2026-01-03T10:00:00","Seconds":5,"LastStep":"","Errors":[],"Notes":[]}]', $utf8)
    [IO.File]::WriteAllText("$lieu\donnees\reparations.json", '{"ram":"2026-01-01T00:00:00"}', $utf8)
    [IO.File]::WriteAllText("$lieu\donnees\mon rapport.html", '<p>rapport</p>', $utf8)
    $env:SAUMON_DATA = "$lieu\donnees"; $env:RECETTE_JOURNAL = "$lieu\journal.txt"
    $env:RECETTE_PUBLICATION = "$base\publication\0.2.2"; $env:RECETTE_AUTO = 'installer'; $env:RECETTE_PANNE = ''
    $script:avantFichiers = Get-Prints $dossier @('Saumon-TestHardware.exe', 'LICENSE', 'Saumon-TestHardware-mise-a-jour*')
    $script:avantDonnees = Get-Prints "$lieu\donnees" @('mises-a-jour.json*', 'machine-fictive*')
}
function Get-Mine { Get-Process -Name 'Saumon-TestHardware' -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($dossier) } }
# Attend la fin de tous les processus lancés depuis ce dossier d'essai ; n'en arrête aucun.
function Wait-Quiet([int]$max = 150) {
    $calme = 0
    for ($i = 0; $i -lt $max * 4; $i++) { if (Get-Mine) { $calme = 0 } elseif (++$calme -ge 8) { return $true }; Start-Sleep -Milliseconds 250 }
    $false
}
function Start-App([string]$exe = "$dossier\Saumon-TestHardware.exe") { Start-Process -FilePath $exe -WorkingDirectory $lieu; Start-Sleep -Milliseconds 700 }
function Get-Installed { (Get-Item -LiteralPath "$dossier\Saumon-TestHardware.exe").VersionInfo.FileVersion }
function Get-Log { if (Test-Path -LiteralPath "$lieu\journal.txt") { [IO.File]::ReadAllText("$lieu\journal.txt") } else { '' } }
function Test-Kept([string]$quoi) {
    Write-Check "$quoi : fichiers voisins identiques" (Test-Same $avantFichiers (Get-Prints $dossier @('Saumon-TestHardware.exe', 'LICENSE', 'Saumon-TestHardware-mise-a-jour*')))
    Write-Check "$quoi : résultats, réparations et rapport identiques" (Test-Same $avantDonnees (Get-Prints "$lieu\donnees" @('mises-a-jour.json*', 'machine-fictive*')))
}
function Test-Version([string]$quoi, [string]$v) { Write-Check "$quoi : exécutable $v, identique octet pour octet" ((Get-Installed) -eq "$v.0" -and (Get-FileHash -LiteralPath "$dossier\Saumon-TestHardware.exe").Hash -eq (Get-FileHash "$base\versions\$v\Saumon-TestHardware.exe").Hash) }
function Test-Clean([string]$quoi) { Write-Check "$quoi : dossier de travail supprimé" (-not (Test-Path -LiteralPath "$dossier\Saumon-TestHardware-mise-a-jour")) }

$scenarios = [ordered]@{
    'mise-a-jour' = {
        New-Install 'mise-a-jour'
        Start-App
        Write-Check 'Mise à jour : terminée' (Wait-Quiet)
        Test-Version 'Mise à jour' '0.2.2'; Test-Kept 'Mise à jour'; Test-Clean 'Mise à jour'
        Write-Check 'Mise à jour : la fenêtre 0.2.2 confirme et retrouve les deux anciens résultats' ((Get-Log) -match '0\.2\.2 .*prête ; 2 résultat\(s\) lisible\(s\) ; message : .*Version 0\.2\.2 installée')
        # Hors ligne ensuite : plus aucune publication joignable.
        $env:RECETTE_PUBLICATION = "$lieu\nulle-part"; $env:RECETTE_AUTO = ''
        Start-App
        Write-Check 'Hors ligne après la mise à jour : la fenêtre s''ouvre et relit les données' ((Wait-Quiet) -and ([regex]::Matches((Get-Log), '0\.2\.2 .*prête ; 2 résultat').Count -eq 2))
    }
    'licence-etrangere' = {
        New-Install 'licence-etrangere' $true
        Start-App; [void](Wait-Quiet)
        Test-Version 'LICENSE d''un autre logiciel' '0.2.2'; Test-Clean 'LICENSE d''un autre logiciel'
        Write-Check 'LICENSE d''un autre logiciel : conservée' ([IO.File]::ReadAllText("$dossier\LICENSE") -eq "licence d'un autre logiciel")
    }
    'fermeture' = {
        New-Install 'fermeture'; $env:RECETTE_PANNE = '0.2.2:fermeture'
        Start-App; [void](Wait-Quiet)
        Test-Version 'Fermeture avant confirmation' '0.2.1'; Test-Kept 'Fermeture avant confirmation'; Test-Clean 'Fermeture avant confirmation'
        Write-Check 'Fermeture avant confirmation : la fenêtre 0.2.1 explique le retour' ((Get-Log) -match '0\.2\.1 .*prête .*message : .*La version 0\.2\.1 a été rétablie')
        Write-Check 'Fermeture avant confirmation : la version 0.2.2 n''est plus proposée d''elle-même' ([IO.File]::ReadAllText("$lieu\donnees\mises-a-jour.json") -match '"Faulty":\s*"0\.2\.2"')
    }
    'muette' = {
        New-Install 'muette'; $env:RECETTE_PANNE = '0.2.2:muette'
        Start-App; [void](Wait-Quiet)
        Test-Version 'Délai de confirmation dépassé' '0.2.1'; Test-Kept 'Délai de confirmation dépassé'; Test-Clean 'Délai de confirmation dépassé'
        Write-Check 'Délai de confirmation dépassé : expliqué' ((Get-Log) -match "0\.2\.1 .*message : .*n'a pas confirmé son démarrage")
    }
    'figee' = {
        New-Install 'figee'; $env:RECETTE_PANNE = '0.2.2:figee'
        Start-App; [void](Wait-Quiet)
        $sauve = "$dossier\Saumon-TestHardware-mise-a-jour\ancien\Saumon-TestHardware.exe"
        Write-Check 'Version figée : rien n''est forcé, sauvegarde intacte et journal gardés' ((Get-Log) -match 'fermeture demandée, refusée' -and (Get-FileHash -LiteralPath $sauve).Hash -eq (Get-FileHash "$base\versions\0.2.1\Saumon-TestHardware.exe").Hash -and [IO.File]::ReadAllText("$dossier\Saumon-TestHardware-mise-a-jour\journal.json") -match '"Restoring"')
        $env:RECETTE_PANNE = ''; $env:RECETTE_AUTO = ''
        Start-App; [void](Wait-Quiet)
        Test-Version 'Version figée puis réouverture' '0.2.1'; Test-Kept 'Version figée puis réouverture'; Test-Clean 'Version figée puis réouverture'
    }
    'coupure' = {
        New-Install 'coupure'; $env:RECETTE_PANNE = '0.2.1:coupure'
        Start-App; [void](Wait-Quiet)
        Write-Check 'Coupure pendant le remplacement : la nouvelle version est en place, sans confirmation' ((Get-Installed) -eq '0.2.2.0' -and (Test-Path -LiteralPath "$dossier\Saumon-TestHardware-mise-a-jour\ancien\Saumon-TestHardware.exe"))
        $env:RECETTE_PANNE = ''; $env:RECETTE_AUTO = ''
        Start-App; [void](Wait-Quiet)
        Test-Version 'Coupure puis réouverture' '0.2.1'; Test-Kept 'Coupure puis réouverture'; Test-Clean 'Coupure puis réouverture'
    }
    'secours' = {
        New-Install 'secours'; $env:RECETTE_PANNE = '0.2.1:coupure'
        Start-App; [void](Wait-Quiet)
        # Le programme principal ne démarre plus du tout : l'utilisateur ouvre la copie de l'ancienne version.
        Remove-Item -LiteralPath "$dossier\Saumon-TestHardware.exe" -Force -Confirm:$false
        $env:RECETTE_PANNE = ''; $env:RECETTE_AUTO = 'secours'
        Start-App "$dossier\Saumon-TestHardware-mise-a-jour\ancien\Saumon-TestHardware.exe"; [void](Wait-Quiet)
        Test-Version 'Restauration à la main' '0.2.1'; Test-Kept 'Restauration à la main'; Test-Clean 'Restauration à la main'
    }
    'occupee' = {
        New-Install 'occupee'
        # Processus factice, sans aucune charge, lancé depuis le même exécutable : ses fichiers ne doivent pas être remplacés.
        [IO.File]::WriteAllText("$lieu\factice.json", ('{"Script":{"DoneAt":"' + [DateTime]::UtcNow.AddSeconds(35).ToString('o') + '","IgnoreStop":true}}'), $utf8)
        Start-Process -FilePath "$dossier\Saumon-TestHardware.exe" -ArgumentList '--faux-worker', "`"$lieu\factice.json`"", 'ram' -WindowStyle Hidden
        Start-App; [void](Wait-Quiet 90)
        Test-Version 'Exécutable utilisé ailleurs' '0.2.1'; Test-Kept 'Exécutable utilisé ailleurs'
        Write-Check 'Exécutable utilisé ailleurs : reporté, le paquet vérifié est gardé' ((Get-Log) -match 'Rien n''a été remplacé' -and [IO.File]::ReadAllText("$dossier\Saumon-TestHardware-mise-a-jour\journal.json") -match '"Ready"')
    }
}
if ($Seulement -and -not $scenarios.Contains($Seulement)) { throw "Scénarios : $($scenarios.Keys -join ', ')" }
try { foreach ($s in $scenarios.Keys) { if (-not $Seulement -or $s -eq $Seulement) { Write-Host "`n[$s]"; & $scenarios[$s] } } }
finally { Remove-Item Env:SAUMON_DATA, Env:RECETTE_JOURNAL, Env:RECETTE_PUBLICATION, Env:RECETTE_AUTO, Env:RECETTE_PANNE -ErrorAction SilentlyContinue }
Write-Host ''
if ($echecs) { Write-Host "$echecs contrôle(s) en échec. Journaux : $base\essais\*\journal.txt"; exit 1 }
Write-Host "Tout est bon. Journaux : $base\essais\*\journal.txt"
