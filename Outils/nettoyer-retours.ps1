# Applique les filtres de confidentialité actuels aux retours déjà stockés sur le service (Cloudflare D1).
#   1. Sauvegarde complète de la base (Retours\Sauvegardes, local, ignoré par git).
#   2. Lecture des retours, calcul des corrections (Outils\nettoyer-retours.mjs, mêmes filtres que le service).
#   3. Application en une fois (annulée entièrement par Cloudflare en cas d'échec).
# Retour en arrière : .\Outils\service-migrer-ue.ps1 -Restaurer <sauvegarde> (recrée la base depuis la sauvegarde).
# Rapport : Retours\nettoyage.md (nombres et natures des corrections, jamais le contenu retiré).
# Ensuite, seule la sauvegarde la plus récente est gardée (7 jours au plus) : voir retours-conservation.ps1.
$ErrorActionPreference = 'Continue'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$racine = Split-Path $PSScriptRoot -Parent
$serveur = Join-Path $racine 'Serveur'
$base = 'centre-pc-retours'
$dossier = Join-Path $racine 'Retours\Sauvegardes'
New-Item -ItemType Directory -Path $dossier -Force | Out-Null
$date = '{0:yyyy-MM-dd-HHmm}' -f (Get-Date)
$sauvegarde = Join-Path $dossier "avant-nettoyage-$date.sql"
$lignes = Join-Path $dossier "lignes-$date.json"
$sql = Join-Path $dossier "nettoyage-$date.sql"
$rapport = Join-Path $racine 'Retours\nettoyage.md'
. (Join-Path $PSScriptRoot 'retours-conservation.ps1')

function Wrangler([string[]]$arguments, [switch]$Muet) {
    Push-Location $serveur
    try { $sortie = & npx --yes wrangler @arguments 2>&1 | ForEach-Object { "$_" }; $code = $LASTEXITCODE } finally { Pop-Location }
    if (-not $Muet) { foreach ($l in $sortie) { if ($l.Trim()) { Write-Host "    $l" } } }
    return [pscustomobject]@{ Ok = ($code -eq 0); Texte = ($sortie -join "`n") }
}
function Stop-Nettoyage([string]$msg) { Remove-Item $lignes -ErrorAction SilentlyContinue; Write-Host "`n  $msg" -ForegroundColor Red; exit 1 }

if (-not (Get-Command node -ErrorAction SilentlyContinue)) { Stop-Nettoyage "Node.js est introuvable." }

Write-Host "  Sauvegarde de la base..." -ForegroundColor Cyan
if (-not (Wrangler @('d1', 'export', $base, '--remote', "--output=$sauvegarde") -Muet).Ok -or -not (Test-Path $sauvegarde)) {
    Stop-Nettoyage "La sauvegarde a échoué (connexion à Cloudflare : « npx wrangler login » ?). Rien n'a été modifié."
}
Write-Host "  Sauvegarde : $sauvegarde" -ForegroundColor Green

Write-Host "  Lecture des retours..." -ForegroundColor Cyan
$r = Wrangler @('d1', 'execute', $base, '--remote', '--json', '--command', 'SELECT rowid AS id, type, donnees FROM retours') -Muet
if (-not $r.Ok) { Stop-Nettoyage "Lecture impossible. Rien n'a été modifié." }
[IO.File]::WriteAllText($lignes, $r.Texte, [Text.UTF8Encoding]::new($false))

Write-Host "  Calcul des corrections..." -ForegroundColor Cyan
& node (Join-Path $PSScriptRoot 'nettoyer-retours.mjs') $lignes $sql $rapport | ForEach-Object { Write-Host "  $_" }
if ($LASTEXITCODE -ne 0) { Stop-Nettoyage "Calcul impossible. Rien n'a été modifié." }
Remove-Item $lignes -ErrorAction SilentlyContinue   # copie brute des retours : seule la sauvegarde complète est gardée

if ((Get-Item $sql).Length -eq 0) {
    Write-Host "`n  Rien à corriger : les retours stockés respectent déjà les filtres actuels." -ForegroundColor Green
    Remove-Item $sql
    Limiter-RetoursLocaux $racine
    exit 0
}
Write-Host "`n  Application des corrections..." -ForegroundColor Cyan
if (-not (Wrangler @('d1', 'execute', $base, '--remote', "--file=$sql", '--yes') -Muet).Ok) {
    Stop-Nettoyage "L'application a échoué : Cloudflare a annulé l'ensemble, la base est inchangée. Sauvegarde : $sauvegarde"
}
Remove-Item $sql -ErrorAction SilentlyContinue
Write-Host "  Corrections appliquées. Rapport : $rapport" -ForegroundColor Green
Limiter-RetoursLocaux $racine
