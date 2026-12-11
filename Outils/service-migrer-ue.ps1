# Une seule fois : déplace la base des retours dans une base D1 limitée à l'Union européenne (juridiction « eu »).
# La juridiction ne se choisit qu'à la création : la base est sauvegardée, recréée sous le même nom, puis rechargée.
#   1. Sauvegarde complète (Retours\Sauvegardes\, local, ignoré par git) et vérification du nombre de lignes.
#   2. Suppression de l'ancienne base, création de la nouvelle avec --jurisdiction=eu.
#   3. Rechargement de la sauvegarde, schema.sql (vues), vérification du nombre de lignes.
#   4. wrangler.toml mis à jour (copie de l'ancien : wrangler.toml.avant-ue), service redéployé.
# En cas d'échec après la suppression : relancer ce script avec -Reprendre (dernière sauvegarde de Retours\Sauvegardes)
# ou -Restaurer <fichier de sauvegarde>. Une base « eu » déjà créée et vide est réutilisée, jamais supprimée.
param([string]$Restaurer, [switch]$Reprendre)
$ErrorActionPreference = 'Continue'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$racine = Split-Path $PSScriptRoot -Parent
$serveur = Join-Path $racine 'Serveur'
$toml = Join-Path $serveur 'wrangler.toml'
$base = 'centre-pc-retours'

function Wrangler([string[]]$arguments, [switch]$Muet) {
    Push-Location $serveur
    try { $sortie = & npx --yes wrangler @arguments 2>&1 | ForEach-Object { "$_" }; $code = $LASTEXITCODE } finally { Pop-Location }
    if (-not $Muet) { foreach ($l in $sortie) { if ($l.Trim()) { Write-Host "    $l" } } }
    return [pscustomobject]@{ Ok = ($code -eq 0); Texte = ($sortie -join "`n") }
}
function Stop-Migration([string]$msg) { Write-Host "`n  $msg" -ForegroundColor Red; exit 1 }

function Get-Lignes {
    $r = Wrangler @('d1', 'execute', $base, '--remote', '--json', '--command', 'SELECT COUNT(*) AS n FROM retours') -Muet
    if (-not $r.Ok -or $r.Texte -notmatch '"n"\s*:\s*(\d+)') { return -1 }
    return [int]$Matches[1]
}

function Get-Bases {
    $r = Wrangler @('d1', 'list', '--json') -Muet
    if (-not $r.Ok) { return @() }
    $debut = $r.Texte.IndexOf('[')
    if ($debut -lt 0) { return @() }
    try { return @($r.Texte.Substring($debut) | ConvertFrom-Json) } catch { return @() }
}
function Get-Uuid([string]$texte) {
    if ($texte -and $texte -match 'database_id\W+([0-9a-f]{8}-[0-9a-f-]{27})') { return $Matches[1] }
    $b = @(Get-Bases | Where-Object { $_.name -eq $base })[0]
    if ($b) { return $b.uuid }
    return $null
}

# wrangler.toml désigne la base par son identifiant : mis à jour avant toute commande sur la nouvelle base
function Set-BaseToml([string]$uuid) {
    $texte = [IO.File]::ReadAllText($toml)
    if (-not (Test-Path "$toml.avant-ue")) { [IO.File]::WriteAllText("$toml.avant-ue", $texte, [Text.UTF8Encoding]::new($false)) }
    $texte = [regex]::Replace($texte, 'database_id\s*=\s*"[^"]*"', "database_id = `"$uuid`"")
    [IO.File]::WriteAllText($toml, $texte, [Text.UTF8Encoding]::new($false))
    Write-Host "  wrangler.toml : base $uuid (ancien fichier : wrangler.toml.avant-ue)" -ForegroundColor Green
}

# Nouvelle base « eu », rechargée depuis la sauvegarde, puis service redéployé
function New-BaseUe([string]$sauvegarde, [int]$attendu, [string]$existante) {
    $uuid = $existante
    if (-not $uuid) {
        Write-Host "`n  Création de la base dans l'Union européenne..." -ForegroundColor Cyan
        $r = Wrangler @('d1', 'create', $base, '--jurisdiction=eu')
        if (-not $r.Ok) { Stop-Migration "Création impossible. Sauvegarde intacte : $sauvegarde. Relancez avec -Reprendre." }
        $uuid = Get-Uuid $r.Texte
        if (-not $uuid) { Stop-Migration "Identifiant de la nouvelle base introuvable. Sauvegarde : $sauvegarde. Relancez avec -Reprendre." }
    }
    Set-BaseToml $uuid

    Write-Host "`n  Rechargement des retours..." -ForegroundColor Cyan
    if (-not (Wrangler @('d1', 'execute', $base, '--remote', "--file=$sauvegarde", '--yes')).Ok) {
        Stop-Migration "Rechargement impossible. Relancez avec -Restaurer `"$sauvegarde`" (la nouvelle base vide sera recréée)."
    }
    if (-not (Wrangler @('d1', 'execute', $base, '--remote', '--file=schema.sql', '--yes')).Ok) { Stop-Migration "schema.sql n'a pas pu être appliqué." }
    $n = Get-Lignes
    if ($attendu -ge 0 -and $n -ne $attendu) { Stop-Migration "Nombre de retours différent après rechargement ($n au lieu de $attendu). Sauvegarde : $sauvegarde." }
    Write-Host "  $n retour(s) rechargé(s)." -ForegroundColor Green

    & (Join-Path $PSScriptRoot 'service-deployer.ps1') -Force
    Write-Host "`n  Terminé : la base des retours est désormais limitée à l'Union européenne." -ForegroundColor Green
    Write-Host "  À publier avec la prochaine version : Serveur\wrangler.toml (nouvel identifiant de base)." -ForegroundColor Cyan
}

if (-not (Get-Command npx -ErrorAction SilentlyContinue)) { Stop-Migration "Node.js (npx) est introuvable." }

if ($Reprendre -and -not $Restaurer) {
    $derniere = Get-ChildItem (Join-Path $racine 'Retours\Sauvegardes') -Filter 'retours-*.sql' -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $derniere) { Stop-Migration "Aucune sauvegarde dans Retours\Sauvegardes." }
    $Restaurer = $derniere.FullName
}
if ($Restaurer) {
    if (-not (Test-Path $Restaurer)) { Stop-Migration "Sauvegarde introuvable : $Restaurer" }
    $attendu = ([regex]::Matches([IO.File]::ReadAllText($Restaurer), '(?m)^INSERT INTO "?retours"?')).Count
    Write-Host "  Reprise depuis la sauvegarde $Restaurer ($attendu retours)." -ForegroundColor Cyan
    $existante = @(Get-Bases | Where-Object { $_.name -eq $base })[0]
    if ($existante) {
        # Base déjà créée par le premier passage : réutilisée si elle est vide (jamais de suppression d'une base remplie)
        Set-BaseToml $existante.uuid
        $n = Get-Lignes
        if ($n -gt 0) { Stop-Migration "La base $base contient déjà $n retour(s) : rien n'est modifié. Vérifiez-la avant de recommencer." }
        Write-Host "  Base existante réutilisée : $($existante.uuid)" -ForegroundColor Green
        New-BaseUe (Resolve-Path $Restaurer).Path $attendu $existante.uuid
    }
    else { New-BaseUe (Resolve-Path $Restaurer).Path $attendu }
    exit 0
}

# 0. Déjà fait ?
$info = Wrangler @('d1', 'info', $base, '--json') -Muet
if ($info.Texte -match '"jurisdiction"\s*:\s*"eu"') { Write-Host "  La base est déjà limitée à l'Union européenne : rien à faire." -ForegroundColor Green; exit 0 }

# 1. Sauvegarde
$dossier = Join-Path $racine 'Retours\Sauvegardes'
New-Item -ItemType Directory -Path $dossier -Force | Out-Null
$sauvegarde = Join-Path $dossier ("retours-{0:yyyy-MM-dd-HHmm}.sql" -f (Get-Date))
Write-Host "  Sauvegarde de la base..." -ForegroundColor Cyan
$avant = Get-Lignes
if ($avant -lt 0) { Stop-Migration "Lecture de la base impossible (connexion à Cloudflare : « npx wrangler login » ?). Rien n'a été modifié." }
if (-not (Wrangler @('d1', 'export', $base, '--remote', "--output=$sauvegarde")).Ok -or -not (Test-Path $sauvegarde)) {
    Stop-Migration "La sauvegarde a échoué. Rien n'a été modifié."
}
$exportees = ([regex]::Matches([IO.File]::ReadAllText($sauvegarde), '(?m)^INSERT INTO "?retours"?')).Count
if ($exportees -ne $avant) { Stop-Migration "Sauvegarde incomplète ($exportees lignes sur $avant). Rien n'a été modifié." }
Write-Host "  $avant retour(s) sauvegardé(s) : $sauvegarde" -ForegroundColor Green

# 2. Suppression de l'ancienne base (la sauvegarde est vérifiée)
Write-Host "`n  Suppression de l'ancienne base..." -ForegroundColor Cyan
if (-not (Wrangler @('d1', 'delete', $base, '-y')).Ok) { Stop-Migration "Suppression impossible. Rien n'a été modifié." }

# 3 et 4
New-BaseUe $sauvegarde $avant
