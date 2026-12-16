# Publie Centre PC sur GitHub : envoie le code, puis crée la version (GitHub fabrique CentrePC.exe tout seul)
# -SansStore : GitHub et signature seulement ; le paquet Store se prépare ensuite à la main (store-soumettre.ps1 -Manuel)
param([switch]$SansStore)
$ErrorActionPreference = 'Continue'
Set-Location $PSScriptRoot
$repoUrl = 'https://github.com/hardy-kevin/Centre-PC.git'
$page = 'https://github.com/hardy-kevin/Centre-PC'
# Lancé depuis l'Atelier (entrée redirigée) : la confirmation est donnée dans l'Atelier, et une pause attendrait une
# touche qu'aucune fenêtre ne peut recevoir. Lancé par Publier.bat : confirmation et pauses comme avant.
$script:DepuisAtelier = [Console]::IsInputRedirected
function Wait-Entree([string]$texte) { if (-not $script:DepuisAtelier) { Read-Host $texte | Out-Null } }
function Stop-WithError($msg) { Write-Host "`n  $msg" -ForegroundColor Red; Wait-Entree "`n  Entrée pour fermer"; exit 1 }

# Envoi vers GitHub, réponse de git toujours affichée. Depuis l'Atelier (sans fenêtre), git ne peut pas montrer la
# connexion à GitHub quand elle est à renouveler : en cas de refus, nouvel essai dans une fenêtre normale, où elle s'ouvre.
function Invoke-GitPush([string[]]$gitArgs) {
    $sortie = & git @gitArgs 2>&1 | ForEach-Object { "$_" }
    $code = $LASTEXITCODE
    foreach ($ligne in $sortie) { if ($ligne.Trim()) { Write-Host "  $ligne" } }
    if ($code -eq 0) { return $true }
    if ($script:DepuisAtelier) {
        Write-Host "  Nouvel essai dans une fenêtre à part (connexion à GitHub si elle est demandée)..." -ForegroundColor Yellow
        $p = Start-Process git -ArgumentList $gitArgs -WorkingDirectory $PSScriptRoot -Wait -PassThru
        if ($p.ExitCode -eq 0) { Write-Host "  Envoi réussi." -ForegroundColor Green; return $true }
    }
    return $false
}

# Git
if (-not (Get-Command git -ErrorAction SilentlyContinue)) {
    Write-Host "Installation de Git (une seule fois)..." -ForegroundColor Cyan
    winget install --id Git.Git --exact --silent --accept-package-agreements --accept-source-agreements
    $env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')
    if (-not (Get-Command git -ErrorAction SilentlyContinue)) { Stop-WithError "Git n'a pas pu être installé." }
}

# Construction automatique sur GitHub (fichier placé ici car il ne peut pas être copié directement dans .github)
New-Item -ItemType Directory -Path '.github\workflows' -Force | Out-Null
Copy-Item 'Outils\release.yml' '.github\workflows\release.yml' -Force
Copy-Item 'Outils\tests.yml' '.github\workflows\tests.yml' -Force   # tests automatiques à chaque envoi
Remove-Item 'Outils\README-depot-public.md' -ErrorAction SilentlyContinue

if (-not (Test-Path .git)) { git init -b main | Out-Null }
if (-not (git config user.name))  { git config user.name 'Kevin Hardy' }
if (-not (git config user.email)) { git config user.email 'hardy-kevin@users.noreply.github.com' }
if (git remote) { git remote set-url origin $repoUrl } else { git remote add origin $repoUrl }

# Version : celle du projet, augmentée automatiquement si elle est déjà publiée
$proj = Get-Content CentrePC.csproj -Raw -Encoding UTF8   # sans -Encoding, PowerShell 5.1 lit en ANSI et abîme les accents
if ($proj -notmatch '<Version>(\d+)\.(\d+)\.(\d+)</Version>') { Stop-WithError "Version introuvable dans CentrePC.csproj." }
$maj = [int]$Matches[1]; $min = [int]$Matches[2]; $pat = [int]$Matches[3]
Write-Host "Connexion à GitHub (une fenêtre de connexion peut s'ouvrir la première fois)..." -ForegroundColor Cyan
$tags = (git ls-remote --tags origin) -join "`n"
if ($LASTEXITCODE -ne 0) { Stop-WithError "Impossible de joindre GitHub. Vérifie la connexion internet et ton accès au dépôt." }

# Publication interrompue après son commit (envoi refusé, fenêtre fermée…) : elle est reprise telle quelle, avec ses
# nouveautés déjà écrites dans NOTES_VERSION.md, au lieu d'en créer une nouvelle (qui partirait sans nouveautés).
$reprise = $false
$dernierCommit = git log -1 --format=%s 2>$null
if ($dernierCommit -match '^Centre PC (\d+\.\d+\.\d+)$') {
    $enCours = $Matches[1]
    if ($tags -notmatch "refs/tags/v$([regex]::Escape($enCours))(\^\{\})?(\n|$)") { $reprise = $true; $ver = $enCours }
}

$notesStore = $null
if ($reprise) {
    Write-Host "`n  Reprise de la publication de Centre PC $ver (interrompue avant l'envoi sur GitHub)" -ForegroundColor Green
    Write-Host "  Nouveautés : celles déjà préparées dans NOTES_VERSION.md." -ForegroundColor Cyan
}
else {
while ($tags -match "refs/tags/v$maj\.$min\.$pat(\^\{\})?(\n|$)") { $pat++ }
$ver = "$maj.$min.$pat"
$proj = $proj -replace '<Version>\d+\.\d+\.\d+</Version>', "<Version>$ver</Version>"
[IO.File]::WriteAllText((Join-Path $PSScriptRoot 'CentrePC.csproj'), $proj, [Text.UTF8Encoding]::new($false))

Write-Host "`n  Publication de Centre PC $ver" -ForegroundColor Green

# Nouveautés : rédigées au fil des modifications dans NOUVEAUTES.md, vérifiées (rien de sensible sur le dépôt ni le Store)
. (Join-Path $PSScriptRoot 'Outils\nouveautes.ps1')
$tri = Split-Nouveautes (Get-Nouveautes)
$notesStore = Format-NotesStore $ver (Select-Langue $tri.Publiables 'fr') 'fr'
Write-Host "`n  Nouveautés publiées (GitHub et Microsoft Store, en français et en anglais) :" -ForegroundColor Cyan
if ($tri.Publiables.Count -eq 0) { Write-Host "   - Améliorations et corrections. / Improvements and fixes." }
foreach ($n in $tri.Publiables) {
    Write-Host "   - $($n.Fr -replace '\*\*', '')"
    if ($n.En) { Write-Host "     $($n.En -replace '\*\*', '')" -ForegroundColor Gray }
}
foreach ($r in $tri.Retirees) { Write-Host "   Retirée ($($r.Raison)) : $($r.Texte)" -ForegroundColor Yellow }
# Sans traduction : absente des notes anglaises (« Improvements and fixes. » si aucune n'est traduite)
foreach ($t in $tri.SansAnglais) { Write-Host "   Sans traduction anglaise : $t" -ForegroundColor Yellow }
if ($script:DepuisAtelier) { Write-Host "`n  Publication confirmée dans l'Atelier." -ForegroundColor Cyan }
else { Wait-Entree "`n  Entrée pour publier (fermer la fenêtre pour annuler)" }
[IO.File]::WriteAllText((Join-Path $PSScriptRoot 'NOTES_VERSION.md'), (Format-NotesGitHub $ver $tri.Publiables), [Text.UTF8Encoding]::new($false))
Clear-Nouveautes   # la liste repart vide pour la version suivante (dans le même envoi)

# Journaux de travail publiés par erreur dans d'anciennes versions : retirés du dépôt (gardés sur ce PC)
git rm -r --cached --quiet --ignore-unmatch -- '*.log' | Out-Null
git add -A
git commit -m "Centre PC $ver" | Out-Null
}

# Service des retours (Cloudflare) : redéployé s'il a changé, avant que la version qui s'en sert ne parte
Write-Host "`n  Service des retours..." -ForegroundColor Cyan
try { & (Join-Path $PSScriptRoot 'Outils\service-deployer.ps1') }
catch { Stop-WithError "$($_.Exception.Message) Rien n'est publié : relancez la publication après correction, elle reprendra la version $ver." }

# Si le dépôt GitHub contient déjà des fichiers (README créé sur le site…), on les fusionne en gardant les nôtres
if (git ls-remote --heads origin main) {
    git pull origin main --no-rebase --allow-unrelated-histories -X ours --no-edit
}
if (-not (Invoke-GitPush @('push', '-u', 'origin', 'main'))) {
    Stop-WithError "L'envoi du code a échoué (réponse de GitHub ci-dessus). Rien n'est perdu : relancez la publication, elle reprendra la version $ver là où elle s'est arrêtée."
}

if (-not (git tag -l "v$ver")) { git tag -a "v$ver" -m "Centre PC $ver" }
if (-not (Invoke-GitPush @('push', 'origin', "v$ver"))) {
    Stop-WithError "La création de la version a échoué (réponse de GitHub ci-dessus). Relancez la publication : elle reprendra la version $ver."
}

Write-Host "`n  C'est envoyé ! GitHub teste et fabrique la version (environ 5 minutes) : gardez cette fenêtre ouverte." -ForegroundColor Green

# Suivi de la fabrication sur GitHub (lecture publique, sans compte) : arrêt net si un test échoue
function Wait-Fabrication([string]$tag, [int]$minutes = 30) {
    $fin = (Get-Date).AddMinutes($minutes)
    $etat = ''
    while ((Get-Date) -lt $fin) {
        try {
            $runs = Invoke-RestMethod -Uri 'https://api.github.com/repos/hardy-kevin/Centre-PC/actions/runs?event=push&per_page=20' -TimeoutSec 20
            $run = @($runs.workflow_runs | Where-Object { $_.head_branch -eq $tag -and $_.name -eq 'Publier une version' })[0]
            if ($run) {
                $libelle = if ($run.status -eq 'completed') { $run.conclusion } else { $run.status }
                if ($libelle -ne $etat) {
                    $etat = $libelle
                    $texte = @{ queued = 'en attente'; in_progress = 'tests et fabrication en cours'; success = 'terminée'; failure = 'échec'; cancelled = 'annulée' }[$libelle]
                    Write-Host ("  [{0:HH:mm}] Fabrication : {1}" -f (Get-Date), $(if ($texte) { $texte } else { $libelle }))
                }
                if ($run.status -eq 'completed') {
                    if ($run.conclusion -eq 'success') { return $true }
                    Start-Process $run.html_url
                    return $false
                }
            }
        } catch { }
        Start-Sleep -Seconds 20
    }
    Write-Host "  Fabrication toujours en cours après $minutes minutes : $page/actions" -ForegroundColor Yellow
    return $false
}

if (-not (Wait-Fabrication "v$ver")) {
    Stop-WithError "La version $ver n'a pas été publiée (détail ouvert dans le navigateur). Après correction, relancez Publier.bat."
}

# Signature de l'empreinte avec la clé de l'auteur : sans elle, Centre PC ne propose pas cette version aux utilisateurs
Write-Host "`n  Signature de la version..." -ForegroundColor Cyan
try { & (Join-Path $PSScriptRoot 'Outils\signer-version.ps1') -Version $ver }
catch { Write-Host "`n  $($_.Exception.Message)" -ForegroundColor Red; Write-Host "  À relancer : .\Outils\signer-version.ps1 -Version $ver" -ForegroundColor Yellow }

# Microsoft Store : paquet et nouveautés envoyés, certification lancée (ou étapes manuelles préparées)
if ($SansStore) {
    Write-Host "`n  Microsoft Store : rien n'est envoyé (publication sur GitHub seulement)." -ForegroundColor Cyan
    Write-Host "  Paquet à préparer à la main : .\Outils\store-soumettre.ps1 -Version $ver -Manuel"
    Wait-Entree "`n  Entrée pour fermer"
    exit 0
}
Write-Host "`n  Microsoft Store..." -ForegroundColor Cyan
try {
    # Les nouveautés (français et anglais) sont relues dans NOTES_VERSION.md, écrit plus haut
    & (Join-Path $PSScriptRoot 'Outils\store-soumettre.ps1') -Version $ver
}
catch { Write-Host "`n  $($_.Exception.Message)" -ForegroundColor Red; Write-Host "  À relancer : .\Outils\store-soumettre.ps1 -Version $ver" -ForegroundColor Yellow }
Wait-Entree "`n  Entrée pour fermer"
