# Service des retours (Cloudflare) : redéployé seulement s'il a changé depuis le dernier déploiement réussi.
#   - schema.sql modifié          → appliqué à la base (wrangler d1 execute, idempotent : CREATE … IF NOT EXISTS)
#   - service, listes ou réglages → wrangler deploy
# Empreintes du dernier déploiement : Serveur\.wrangler\deploiement.json (local, ignoré par git).
# Appelé par publier.ps1 avant l'envoi sur GitHub : une version qui a besoin du nouveau service ne part pas sans lui.
#   .\Outils\service-deployer.ps1            déploie si nécessaire
#   .\Outils\service-deployer.ps1 -Force     déploie dans tous les cas
param([switch]$Force)
$ErrorActionPreference = 'Continue'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$serveur = Join-Path (Split-Path $PSScriptRoot -Parent) 'Serveur'
$etatPath = Join-Path $serveur '.wrangler\deploiement.json'
$base = 'centre-pc-retours'

function Get-Empreinte([string[]]$fichiers) {
    $sha = [Security.Cryptography.SHA256]::Create()
    $tout = foreach ($f in $fichiers) {
        $p = Join-Path $serveur $f
        if (Test-Path $p) { [BitConverter]::ToString($sha.ComputeHash([IO.File]::ReadAllBytes($p))) } else { 'absent' }
    }
    return ($tout -join '|')
}

# Commande wrangler, sortie affichée ; renvoie vrai si elle a réussi
function Invoke-Wrangler([string[]]$arguments) {
    Push-Location $serveur
    try {
        $sortie = & npx --yes wrangler @arguments 2>&1 | ForEach-Object { "$_" }
        $code = $LASTEXITCODE
    } finally { Pop-Location }
    foreach ($l in $sortie) { if ($l.Trim()) { Write-Host "    $l" } }
    return ($code -eq 0)
}

if (-not (Get-Command npx -ErrorAction SilentlyContinue)) { throw "Node.js (npx) est introuvable : impossible de déployer le service des retours." }

$schema = Get-Empreinte @('schema.sql')
$service = Get-Empreinte @('retours-worker.js', 'filtres.js', 'noms-donnees.js', 'lieux-donnees.js', 'wrangler.toml')
$etat = $null
if (Test-Path $etatPath) { try { $etat = Get-Content $etatPath -Raw -Encoding UTF8 | ConvertFrom-Json } catch { } }

$schemaChange = $Force -or -not $etat -or $etat.Schema -ne $schema
$serviceChange = $Force -or -not $etat -or $etat.Service -ne $service
if (-not $schemaChange -and -not $serviceChange) {
    Write-Host "  Service des retours : inchangé depuis le dernier déploiement ($($etat.Date))." -ForegroundColor Green
    exit 0
}

if ($schemaChange) {
    Write-Host "  Service des retours : application de schema.sql à la base..." -ForegroundColor Cyan
    if (-not (Invoke-Wrangler @('d1', 'execute', $base, '--remote', '--file=schema.sql', '--yes'))) {
        throw "schema.sql n'a pas pu être appliqué (connexion à Cloudflare : « npx wrangler login » ?)."
    }
}
if ($serviceChange) {
    Write-Host "  Service des retours : déploiement..." -ForegroundColor Cyan
    if (-not (Invoke-Wrangler @('deploy'))) { throw "Le déploiement du service a échoué (connexion à Cloudflare : « npx wrangler login » ?)." }
}

New-Item -ItemType Directory -Path (Split-Path $etatPath) -Force | Out-Null
$nouvel = [ordered]@{ Schema = $schema; Service = $service; Date = (Get-Date).ToString('yyyy-MM-dd HH:mm') }
[IO.File]::WriteAllText($etatPath, ($nouvel | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
Write-Host "  Service des retours : à jour." -ForegroundColor Green
