# Photographie de tous les écrans de Centre PC, à deux tailles d'écran, sans toucher à l'écran du PC :
# Centre PC (version installée sur ce PC) parcourt lui-même ses pages, fenêtres, tests et le lanceur, puis se ferme.
# -Complet : lance aussi la recherche des mises à jour (rien n'est installé), les mesures du disque et d'Internet
#            et un bilan Express (rapport rangé avec les autres bilans), pour photographier progression et résultats.
# -Langue en|qps : affiche Centre PC dans cette langue pour la séance (qps = pseudo-langue), sans changer le réglage.
# Résultat : Retours\Ecrans (local, ignoré par git) : images, galerie index.html, relevé ecrans.txt (textes coupés).
# -Dossier : autre dossier de résultat dans le projet (ex. Retours\Ecrans-en) ; -SansGalerie : la galerie n'est pas ouverte
# (vérification lancée sans personne devant l'écran).
param([switch]$Complet, [string]$Langue, [string]$Dossier, [switch]$SansGalerie)
$ErrorActionPreference = 'Continue'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$racine = Split-Path $PSScriptRoot -Parent
$exe = Join-Path $env:LOCALAPPDATA 'Programs\CentrePC\CentrePC.exe'
$cache = Join-Path $env:LOCALAPPDATA 'CentrePC\Cache'
$sortie = Join-Path $cache 'CapturesEcrans'
$releve = Join-Path $sortie 'ecrans.txt'
$dest = Join-Path $racine 'Retours\Ecrans'
if ($Dossier) {
    if ($Dossier -notmatch '^Retours\\[\w\-\\]+$') { Write-Host "  Dossier invalide : $Dossier (ex. Retours\Ecrans-en)." -ForegroundColor Red; exit 1 }
    $dest = Join-Path $racine $Dossier
}

if (-not (Test-Path $exe)) { Write-Host "  Centre PC n'est pas installé sur ce PC (lancer d'abord « Installer la version de travail »)." -ForegroundColor Red; exit 1 }

# Centre PC déjà ouvert : fermé, car la photographie se fait au lancement ; relancé près de l'horloge à la fin
$ouvert = Get-Process CentrePC -ErrorAction SilentlyContinue
if ($ouvert) {
    Write-Host "  Fermeture de Centre PC (il sera relancé à la fin)..." -ForegroundColor Cyan
    $ouvert | ForEach-Object { [void]$_.CloseMainWindow() }
    Start-Sleep -Seconds 3
    Get-Process CentrePC -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Seconds 1
}

New-Item -ItemType Directory -Path $cache -Force | Out-Null
Remove-Item $releve -ErrorAction SilentlyContinue
$mode = if ($Complet) { 'complet' } else { 'rapide' }
if ($Langue) {
    if ($Langue -notmatch '^[a-z]{2,3}$') { Write-Host "  Langue invalide : $Langue (ex. en, qps)." -ForegroundColor Red; exit 1 }
    $mode = "$mode $Langue"
}
Set-Content -Path (Join-Path $cache 'capture-ecrans') -Value $mode -Encoding ASCII
$minutes = if ($Complet) { 50 } else { 10 }
Write-Host "  Lancement de Centre PC, photographie $mode (n'utilisez pas Centre PC pendant ce temps ; $minutes minutes au plus)..." -ForegroundColor Cyan
Start-Process $exe

$fin = (Get-Date).AddMinutes($minutes)
while ((Get-Date) -lt $fin -and -not (Test-Path $releve)) { Start-Sleep -Seconds 5 }
if (-not (Test-Path $releve)) {
    Remove-Item (Join-Path $cache 'capture-ecrans') -ErrorAction SilentlyContinue
    Write-Host "  Pas de relevé après $minutes minutes (version installée trop ancienne ?). Journal : Réglages › Journal de Centre PC." -ForegroundColor Red
    exit 1
}
Start-Sleep -Seconds 2

if (Test-Path $dest) { Get-ChildItem $dest -File | Remove-Item -ErrorAction SilentlyContinue }
New-Item -ItemType Directory -Path $dest -Force | Out-Null
Copy-Item (Join-Path $sortie '*') $dest -Force
Write-Host ""
Get-Content (Join-Path $dest 'ecrans.txt') -Encoding UTF8 | Where-Object { $_ -match '^==|texte coupé|non photographié|non affiché|introuvable|Erreur' } | ForEach-Object { Write-Host "  $_" }
Write-Host "`n  Galerie : $(Join-Path $dest 'index.html')" -ForegroundColor Green
if (-not $SansGalerie) { Start-Process (Join-Path $dest 'index.html') }

if ($ouvert -and -not (Get-Process CentrePC -ErrorAction SilentlyContinue)) {
    Start-Sleep -Seconds 2
    Start-Process $exe -ArgumentList '--tray'
}
