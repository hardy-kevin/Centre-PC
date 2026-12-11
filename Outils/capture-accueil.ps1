# Contrôle visuel de l'écran des réglages de l'accueil, à plusieurs tailles d'écran, sans toucher à l'écran du PC :
# Centre PC (version installée sur ce PC) photographie lui-même cet écran puis le remet comme avant.
# Résultat : Retours\Captures (local, ignoré par git) : une image par taille et accueil.txt (place, défilement, bouton).
$ErrorActionPreference = 'Continue'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$racine = Split-Path $PSScriptRoot -Parent
$exe = Join-Path $env:LOCALAPPDATA 'Programs\CentrePC\CentrePC.exe'
$cache = Join-Path $env:LOCALAPPDATA 'CentrePC\Cache'
$sortie = Join-Path $cache 'Captures'
$dest = Join-Path $racine 'Retours\Captures'

if (-not (Test-Path $exe)) { Write-Host "  Centre PC n'est pas installé sur ce PC (lancer d'abord « Installer la version de travail »)." -ForegroundColor Red; exit 1 }

# Centre PC déjà ouvert : fermé, car la capture se fait au lancement
$ouvert = Get-Process CentrePC -ErrorAction SilentlyContinue
if ($ouvert) {
    Write-Host "  Fermeture de Centre PC (il sera relancé)..." -ForegroundColor Cyan
    $ouvert | ForEach-Object { [void]$_.CloseMainWindow() }
    Start-Sleep -Seconds 3
    Get-Process CentrePC -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Seconds 1
}

New-Item -ItemType Directory -Path $cache -Force | Out-Null
Remove-Item (Join-Path $sortie 'accueil.txt') -ErrorAction SilentlyContinue
Set-Content -Path (Join-Path $cache 'capture-accueil') -Value 'capture' -Encoding ASCII
Write-Host "  Lancement de Centre PC et capture (environ 15 secondes)..." -ForegroundColor Cyan
Start-Process $exe

$fin = (Get-Date).AddSeconds(90)
while ((Get-Date) -lt $fin -and -not (Test-Path (Join-Path $sortie 'accueil.txt'))) { Start-Sleep -Seconds 2 }
if (-not (Test-Path (Join-Path $sortie 'accueil.txt'))) {
    Remove-Item (Join-Path $cache 'capture-accueil') -ErrorAction SilentlyContinue
    Write-Host "  Aucune capture après 90 secondes (version installée trop ancienne ?)." -ForegroundColor Red; exit 1
}

New-Item -ItemType Directory -Path $dest -Force | Out-Null
Get-ChildItem $dest -File | Remove-Item -ErrorAction SilentlyContinue
Copy-Item (Join-Path $sortie '*') $dest -Force
Write-Host ""
Get-Content (Join-Path $dest 'accueil.txt') -Encoding UTF8 | ForEach-Object { Write-Host "  $_" }
Write-Host "`n  Images : $dest" -ForegroundColor Green
