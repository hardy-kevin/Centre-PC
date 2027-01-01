# Vérification complète de Centre PC, préparée pour la revue qualité hebdomadaire (tâche Claude « Revue qualité Centre PC ») :
#  1. compilation, tests automatiques et filtres de confidentialité (code du projet) ;
#  2. photographie de tous les écrans de Centre PC installé sur ce PC, en français (complet) puis en anglais.
# Résultats (locaux, ignorés par git) : Retours\Verification\resume.md et tests.log ; captures dans Retours\Ecrans et Retours\Ecrans-en.
# Lancé depuis l'Atelier, ou chaque semaine par la tâche Windows créée par verification-hebdo-programmer.ps1
# (seulement quand le PC n'est pas utilisé). Rien n'est installé, publié ni envoyé.
param([switch]$SansEcrans)
$ErrorActionPreference = 'Continue'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$racine = Split-Path $PSScriptRoot -Parent
Set-Location $racine
$sortie = Join-Path $racine 'Retours\Verification'
New-Item -ItemType Directory -Path $sortie -Force | Out-Null
$resume = Join-Path $sortie 'resume.md'
$journal = Join-Path $sortie 'tests.log'
$debut = Get-Date
$lignes = New-Object System.Collections.Generic.List[string]
function Ecrire([string]$etat) {
    $texte = @("# Vérification de Centre PC", "", "- Démarrée le $($debut.ToString('dd/MM/yyyy à HH:mm'))", "- État : $etat", "") + $lignes
    [IO.File]::WriteAllLines($resume, [string[]]$texte, (New-Object Text.UTF8Encoding($true)))
}
Ecrire "en cours"

# Versions : projet et version installée (celle qui est photographiée)
$csproj = Get-Content (Join-Path $racine 'CentrePC.csproj') -Raw -Encoding UTF8
$versionProjet = if ($csproj -match '<Version>([^<]+)</Version>') { $Matches[1] } else { '?' }
$exe = Join-Path $env:LOCALAPPDATA 'Programs\CentrePC\CentrePC.exe'
$versionInstallee = if (Test-Path $exe) { (Get-Item $exe).VersionInfo.ProductVersion } else { 'non installée' }
$lignes.Add("## Versions"); $lignes.Add("- Projet : $versionProjet"); $lignes.Add("- Installée (photographiée) : $versionInstallee"); $lignes.Add("")

# 1. Code : compilation, tests, filtres
Write-Host "  Compilation et tests..." -ForegroundColor Cyan
Remove-Item $journal -ErrorAction SilentlyContinue
& dotnet build CentrePC.csproj -c Release -v q --nologo *>> $journal
$build = $LASTEXITCODE
$tests = -1; $filtres = -1
if ($build -eq 0) {
    & dotnet test Tests\CentrePC.Tests\CentrePC.Tests.csproj -c Release --nologo *>> $journal
    $tests = $LASTEXITCODE
    if (Get-Command node -ErrorAction SilentlyContinue) { & node Outils\verifier-filtres.mjs *>> $journal; $filtres = $LASTEXITCODE }
}
$log = if (Test-Path $journal) { Get-Content $journal -Encoding UTF8 } else { @() }
$lignes.Add("## Code")
$lignes.Add("- Compilation : " + $(if ($build -eq 0) { "réussie" } else { "ÉCHEC (code $build)" }))
$bilan = $log | Where-Object { $_ -match '(Passed!|Failed!|Réussi|Échec).*(Failed|Passed|Total|échec|réussi)' } | Select-Object -Last 1
$lignes.Add("- Tests : " + $(if ($tests -eq 0) { "réussis" } elseif ($tests -lt 0) { "non lancés" } else { "ÉCHEC (code $tests)" }) + $(if ($bilan) { " — " + $bilan.Trim() } else { "" }))
$echecs = $log | Where-Object { $_ -match '\[FAIL\]|error CS\d+' } | Select-Object -First 15
foreach ($e in $echecs) { $lignes.Add("  - " + $e.Trim()) }
$lignes.Add("- Filtres de confidentialité : " + $(if ($filtres -eq 0) { "réussis" } elseif ($filtres -lt 0) { "non lancés" } else { "ÉCHEC (code $filtres)" }))
$avert = @($log | Where-Object { $_ -match 'warning CS\d+' } | ForEach-Object { ($_ -replace '^.*(warning CS\d+[^\[]*).*$', '$1').Trim() } | Sort-Object -Unique)
$lignes.Add("- Avertissements du compilateur : $($avert.Count)")
foreach ($a in ($avert | Select-Object -First 10)) { $lignes.Add("  - $a") }
$lignes.Add("")
Ecrire "en cours (écrans)"

# 2. Écrans de la version installée : français complet, puis anglais
if (-not $SansEcrans) {
    $lignes.Add("## Écrans")
    foreach ($passe in @(
        @{ Nom = 'français (complet)'; Args = @('-Complet', '-SansGalerie'); Dossier = 'Retours\Ecrans' },
        @{ Nom = 'anglais'; Args = @('-Langue', 'en', '-Dossier', 'Retours\Ecrans-en', '-SansGalerie'); Dossier = 'Retours\Ecrans-en' })) {
        Write-Host "  Écrans en $($passe.Nom)..." -ForegroundColor Cyan
        $script = Join-Path $PSScriptRoot 'capture-ecrans.ps1'
        $argsPasse = $passe.Args
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $script @argsPasse *> $null
        $releve = Join-Path $racine (Join-Path $passe.Dossier 'ecrans.txt')
        if ((Test-Path $releve) -and (Get-Item $releve).LastWriteTime -gt $debut) {
            $n = @(Get-ChildItem (Join-Path $racine $passe.Dossier) -Filter *.png -File).Count
            $pb = @(Get-Content $releve -Encoding UTF8 | Where-Object { $_ -match 'texte coupé|non photographié|non affiché|introuvable|Erreur' })
            $lignes.Add("- $($passe.Nom) : $n captures, $($pb.Count) problème(s) relevé(s) — $($passe.Dossier)")
            foreach ($p in ($pb | Select-Object -First 15)) { $lignes.Add("  - " + $p.Trim()) }
        }
        else { $lignes.Add("- $($passe.Nom) : pas de relevé (photographie interrompue ou version installée trop ancienne)") }
        Ecrire "en cours (écrans)"
    }
    $lignes.Add("")
}

$lignes.Add("Durée : $([int]((Get-Date) - $debut).TotalMinutes) minutes.")
Ecrire "terminée le $((Get-Date).ToString('dd/MM/yyyy à HH:mm'))"
Write-Host "  Résumé : $resume" -ForegroundColor Green
