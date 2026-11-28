# Envoie une version publiée sur GitHub au Microsoft Store : paquet .msix + « Nouveautés de cette version », puis certification.
# Lancé par publier.ps1 ; à la main :   .\Outils\store-soumettre.ps1 -Version 1.2.14 -Notes "…"
#
# Automatique si l'outil officiel de Microsoft (msstore) est installé et relié au compte Partner Center
# (une fois : .\Outils\store-configurer.ps1). Ses identifiants restent sur ce PC, jamais sur GitHub.
# Sinon : le paquet est téléchargé et montré dans l'Explorateur, les nouveautés copiées, la page du Partner Center ouverte.
param([Parameter(Mandatory)][string]$Version, [string]$Notes = '')
$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$ProduitStore = '9PP71HDT2X5S'
$Depot = 'hardy-kevin/Centre-PC'
$PagePartner = "https://partner.microsoft.com/fr-fr/dashboard/products/$ProduitStore/overview"
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Numéro de version attendu : 1.2.14" }
# Relance à la main sans -Notes : nouveautés reprises de NOTES_VERSION.md si elles concernent cette version
if (-not $Notes) {
    $fichierNotes = Join-Path (Split-Path $PSScriptRoot -Parent) 'NOTES_VERSION.md'
    if ((Test-Path $fichierNotes) -and ((Get-Content $fichierNotes -Raw -Encoding UTF8) -match "Centre PC $([regex]::Escape($Version))\b")) {
        . (Join-Path $PSScriptRoot 'nouveautes.ps1')
        $lignes = @(Get-Content $fichierNotes -Encoding UTF8 | Where-Object { $_ -match '^\s*-\s+\S' } | ForEach-Object { ($_ -replace '^\s*-\s+', '').Trim() })
        $Notes = Format-NotesStore $Version (Split-Nouveautes $lignes).Publiables
    }
}

# ------------------------------------------------------------------ 1. paquet de la version GitHub, vérifié
$release = Invoke-RestMethod -Uri "https://api.github.com/repos/$Depot/releases/tags/v$Version" -TimeoutSec 30
$asset = @($release.assets | Where-Object { $_.name -eq "CentrePC-$Version.msix" })[0]
if (-not $asset) { throw "La version $Version n'a pas de paquet .msix (variables STORE_* du dépôt GitHub ?)." }
$dossier = Join-Path ([Environment]::GetFolderPath('UserProfile')) 'Downloads\Centre PC Store'
New-Item -ItemType Directory -Path $dossier -Force | Out-Null
$msix = Join-Path $dossier "CentrePC-$Version.msix"
Write-Host "Téléchargement du paquet $($asset.name)..." -ForegroundColor Cyan
Invoke-WebRequest -Uri $asset.browser_download_url -OutFile $msix -UseBasicParsing -TimeoutSec 300
if ((Get-Item $msix).Length -ne $asset.size) { Remove-Item $msix -Force; throw "Paquet incomplet : téléchargement interrompu." }
# Empreinte publiée par GitHub pour ce fichier : le paquet envoyé au Store est exactement celui fabriqué par GitHub
if ("$($asset.digest)" -match '^sha256:([0-9a-f]{64})$') {
    $attendu = $Matches[1]
    $obtenu = (Get-FileHash $msix -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($obtenu -ne $attendu) { Remove-Item $msix -Force; throw "Le paquet téléchargé ne correspond pas à celui de GitHub : rien n'est envoyé." }
    Write-Host "Paquet vérifié (empreinte identique à celle de GitHub)." -ForegroundColor Green
}

# ------------------------------------------------------------------ 2. envoi automatique (msstore)
# Argument pour un programme Windows : guillemets et barres obliques inverses échappés (Windows PowerShell 5.1 ne le fait pas)
function ConvertTo-ArgumentNatif([string]$s) {
    $s = [regex]::Replace($s, '(\\*)"', { param($m) ($m.Groups[1].Value * 2) + '\"' })
    $s = [regex]::Replace($s, '(\\+)$', { param($m) $m.Groups[1].Value * 2 })
    return '"' + $s + '"'
}

function Test-Msstore {
    if (-not (Get-Command msstore -ErrorAction SilentlyContinue)) { return $false }
    $info = (& msstore info 2>&1 | Out-String)
    return ($LASTEXITCODE -eq 0 -and $info -match 'Seller|Tenant|Vendeur')
}

function Send-Automatique {
    Write-Host "Création de la soumission et envoi du paquet (outil msstore)..." -ForegroundColor Cyan
    & msstore publish $dossier --inputFile $msix --appId $ProduitStore --noCommit
    if ($LASTEXITCODE -ne 0) { throw "msstore n'a pas pu créer la soumission." }

    if ($Notes) {
        $json = (& msstore submission get $ProduitStore | Out-String)
        if ($LASTEXITCODE -ne 0 -or -not $json.Trim().StartsWith('{')) { throw "Lecture de la soumission impossible." }
        $sub = $json | ConvertFrom-Json
        $langues = @($sub.Listings.PSObject.Properties | Where-Object { $_.Name -like 'fr*' })
        if ($langues.Count -eq 0) { throw "Aucune fiche en français dans la soumission." }
        foreach ($l in $langues) { $l.Value.BaseListing.ReleaseNotes = $Notes }
        if (-not $sub.Pricing.PriceId) { $sub.Pricing.PriceId = 'Free' }   # exigé par l'outil pour une mise à jour
        $nouveau = $sub | ConvertTo-Json -Depth 50 -Compress
        & msstore submission update $ProduitStore (ConvertTo-ArgumentNatif $nouveau)
        if ($LASTEXITCODE -ne 0) { throw "Les nouveautés n'ont pas pu être ajoutées à la soumission." }
        Write-Host "Nouveautés ajoutées à la fiche." -ForegroundColor Green
    }

    & msstore submission publish $ProduitStore
    if ($LASTEXITCODE -ne 0) { throw "La soumission n'a pas pu être envoyée en certification." }
}

function Show-Manuel([string]$pourquoi) {
    if ($pourquoi) { Write-Host "`n  $pourquoi" -ForegroundColor Yellow }
    if ($Notes) { Set-Clipboard -Value $Notes }
    Start-Process explorer.exe "/select,`"$msix`""
    Start-Process $PagePartner
    Write-Host "`n  À terminer dans l'Espace partenaires (page ouverte) :" -ForegroundColor Cyan
    Write-Host "   1. « Démarrer la mise à jour » (ou ouvrir le brouillon), puis Packages : glisser CentrePC-$Version.msix (fenêtre ouverte)."
    if ($Notes) { Write-Host "   2. Descriptions dans le Store › Français › « Nouveautés de cette version » : Ctrl+V (texte déjà copié)." }
    Write-Host "   3. « Soumettre pour certification »."
}

if (Test-Msstore) {
    try {
        Send-Automatique
        Write-Host "`n  Centre PC $Version est en certification sur le Microsoft Store (quelques heures à 3 jours)." -ForegroundColor Green
        Write-Host "  La veille Centre PC vous préviendra dès qu'elle est publiée."
        exit 0
    }
    catch { Show-Manuel ("Envoi automatique interrompu : " + $_.Exception.Message + " La soumission est peut-être restée en brouillon.") }
}
else { Show-Manuel "" }
