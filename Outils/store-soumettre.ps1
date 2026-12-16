# Envoie une version publiée sur GitHub au Microsoft Store : paquet .msix + « Nouveautés de cette version », puis certification.
# Lancé par publier.ps1 ; à la main :   .\Outils\store-soumettre.ps1 -Version 1.2.14 -Notes "…"
# Paquet déjà envoyé mais soumission inachevée :   .\Outils\store-soumettre.ps1 -Version 1.2.14 -Reprendre
#
# Automatique si l'outil officiel de Microsoft (msstore) est installé et relié au compte Partner Center
# (une fois : .\Outils\store-configurer.ps1). Ses identifiants restent sur ce PC, jamais sur GitHub.
# Sinon : le paquet est téléchargé et montré dans l'Explorateur, les nouveautés copiées, la page du Partner Center ouverte.
# Nouveautés : lues dans NOTES_VERSION.md (français, puis anglais après « <!-- en --> ») ; -Notes remplace le texte français.
# -Manuel : paquet téléchargé et vérifié, montré dans l'Explorateur, nouveautés copiées ; rien n'est envoyé par l'outil msstore
param([Parameter(Mandatory)][string]$Version, [string]$Notes = '', [string]$NotesEn = '', [switch]$Reprendre, [switch]$Manuel)
$ErrorActionPreference = 'Stop'
# msstore écrit en UTF-8 : sans cela, Windows PowerShell lit « é » comme « ├® » et renverrait la fiche du Store abîmée
[Console]::OutputEncoding = New-Object Text.UTF8Encoding($false)
$OutputEncoding = [Console]::OutputEncoding
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$ProduitStore = '9PP71HDT2X5S'
$Depot = 'hardy-kevin/Centre-PC'
$PagePartner = "https://partner.microsoft.com/fr-fr/dashboard/products/$ProduitStore/overview"
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Numéro de version attendu : 1.2.14" }
# Nouveautés reprises de NOTES_VERSION.md si elles concernent cette version : français et anglais
$fichierNotes = Join-Path (Split-Path $PSScriptRoot -Parent) 'NOTES_VERSION.md'
if ((Test-Path $fichierNotes) -and ((Get-Content $fichierNotes -Raw -Encoding UTF8) -match "Centre PC $([regex]::Escape($Version))\b")) {
    . (Join-Path $PSScriptRoot 'nouveautes.ps1')
    if (-not $Notes) { $Notes = Format-NotesStore $Version (Select-Langue (Split-Nouveautes (Read-NotesVersion $fichierNotes 'fr')).Publiables 'fr') 'fr' }
    if (-not $NotesEn) {
        $en = Read-NotesVersion $fichierNotes 'en'
        if ($en.Count -gt 0) { $NotesEn = Format-NotesStore $Version (Select-Langue (Split-Nouveautes $en).Publiables 'fr') 'en' }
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
# msstore écrit aussi sur le flux d'erreur (titres, progression) : avec ErrorActionPreference = Stop,
# Windows PowerShell 5.1 en fait une erreur bloquante (« Current Config »). Seul le code de sortie fait foi.
# Sortie gardée dans Outils\store-soumettre.log (ignoré par git) pour comprendre un échec. Aucun secret n'y passe.
$JournalStore = Join-Path $PSScriptRoot 'store-soumettre.log'
function Invoke-Msstore {
    $ancien = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        Add-Content -Path $JournalStore -Encoding UTF8 -Value ("`n=== " + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss') + " msstore " + $args[0] + " " + $args[1])
        & msstore @args 2>&1 | ForEach-Object { $ligne = "$_"; Add-Content -Path $JournalStore -Encoding UTF8 -Value $ligne; $ligne }
        Add-Content -Path $JournalStore -Encoding UTF8 -Value ("=== code " + $LASTEXITCODE)
    }
    finally { $ErrorActionPreference = $ancien }
}

# Le JSON renvoyé peut être précédé d'une ligne d'état : on garde du premier « { » au dernier « } »
function Get-JsonSeul([string]$texte) {
    $debut = $texte.IndexOf('{'); $fin = $texte.LastIndexOf('}')
    if ($debut -lt 0 -or $fin -le $debut) { return $null }
    return $texte.Substring($debut, $fin - $debut + 1)
}

function Test-Msstore {
    if (-not (Get-Command msstore -ErrorAction SilentlyContinue)) { return $false }
    $info = (Invoke-Msstore info | Out-String)
    return ($LASTEXITCODE -eq 0 -and $info -match 'Seller|Tenant|Vendeur')
}

function Send-Automatique {
    if (-not $Reprendre) {
        Write-Host "Création de la soumission et envoi du paquet (outil msstore)..." -ForegroundColor Cyan
        # Le paquet se donne directement en argument : --inputFile sert à chercher un paquet dans un projet à fabriquer
        Invoke-Msstore publish $msix --appId $ProduitStore --noCommit | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "msstore n'a pas pu créer la soumission." }
    }
    else { Write-Host "Reprise de la soumission en brouillon (paquet déjà envoyé)..." -ForegroundColor Cyan }
    $script:Brouillon = $true

    if ($Notes) {
        $json = Get-JsonSeul (Invoke-Msstore submission get $ProduitStore | Out-String)
        if ($LASTEXITCODE -ne 0 -or -not $json) { throw "Lecture de la soumission impossible." }
        # Accents mal lus : ne jamais renvoyer une fiche abîmée au Store
        if ($json -match '├|Ã[©¨ ª§]') { throw "Texte de la fiche mal décodé : rien n'est modifié." }
        $sub = $json | ConvertFrom-Json
        $langues = @($sub.Listings.PSObject.Properties | Where-Object { $_.Name -like 'fr*' })
        if ($langues.Count -eq 0) { throw "Aucune fiche en français dans la soumission." }
        foreach ($l in $langues) { $l.Value.BaseListing.ReleaseNotes = $Notes }
        # Fiche anglaise (créée une fois à la main dans l'Espace partenaires) : nouveautés en anglais
        $anglais = @($sub.Listings.PSObject.Properties | Where-Object { $_.Name -like 'en*' })
        if ($NotesEn -and $anglais.Count -gt 0) { foreach ($l in $anglais) { $l.Value.BaseListing.ReleaseNotes = $NotesEn } }
        elseif ($NotesEn) { Write-Host "Pas de fiche en anglais dans le Store : nouveautés anglaises non envoyées (fiche à créer une fois dans l'Espace partenaires)." -ForegroundColor Yellow }
        if (-not $sub.Pricing.PriceId) { $sub.Pricing.PriceId = 'Free' }   # exigé par l'outil pour une mise à jour
        $nouveau = $sub | ConvertTo-Json -Depth 50 -Compress
        # Fiche transmise par un fichier (--payload) : trop longue et pleine d'espaces pour une ligne de commande.
        # Fichier effacé aussitôt : il contient l'adresse temporaire d'envoi du paquet.
        $charge = Join-Path $dossier "soumission-$Version.json"
        try {
            [IO.File]::WriteAllText($charge, $nouveau, (New-Object Text.UTF8Encoding($false)))
            Invoke-Msstore submission update $ProduitStore --payload $charge | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Les nouveautés n'ont pas pu être ajoutées à la soumission." }
        }
        finally { Remove-Item $charge -Force -ErrorAction SilentlyContinue }
        Write-Host "Nouveautés ajoutées à la fiche." -ForegroundColor Green
    }

    Invoke-Msstore submission publish $ProduitStore | Out-Host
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
    if ($NotesEn) { Write-Host "      English › « What's new in this version » :"; Write-Host $NotesEn -ForegroundColor Gray }
    Write-Host "   3. « Soumettre pour certification »."
}

if (-not $Manuel -and (Test-Msstore)) {
    try {
        Send-Automatique
        Write-Host "`n  Centre PC $Version est en certification sur le Microsoft Store (quelques heures à 3 jours)." -ForegroundColor Green
        Write-Host "  La veille Centre PC vous préviendra dès qu'elle est publiée."
        exit 0
    }
    catch {
        if ($script:Brouillon) {
            # Brouillon créé par l'outil : il doit être terminé par l'outil (le modifier dans l'Espace partenaires bloquerait l'envoi)
            Write-Host "`n  Envoi automatique interrompu : $($_.Exception.Message)" -ForegroundColor Yellow
            Write-Host "  Le paquet est envoyé, la soumission attend en brouillon. Ne la modifiez pas dans l'Espace partenaires ;"
            Write-Host "  une fois le problème réglé :   .\Outils\store-soumettre.ps1 -Version $Version -Reprendre" -ForegroundColor Cyan
            Write-Host "  Détail : Outils\store-soumettre.log"
            exit 1
        }
        Show-Manuel ("Envoi automatique interrompu : " + $_.Exception.Message)
    }
}
else { Show-Manuel "" }
