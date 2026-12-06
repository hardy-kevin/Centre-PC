# Veille Centre PC : icône discrète dans la barre des tâches, lancée avec Windows sans fenêtre (Outils\veille-installer.bat).
# Une fois par heure, et sur demande :
#   - GitHub : dernière version signée ? workflow en échec ? proposition de catalogue à relire ?
#   - Microsoft Store : état de la soumission (si l'outil msstore est configuré, voir store-configurer.ps1) ;
#   - une fois par jour : rapport des retours d'expérience (Retours\rapport.md, local) et nouveautés depuis le précédent.
# Elle prévient par une notification ; elle ne signe et ne publie jamais rien d'elle-même : signer une version que l'on n'a pas
# publiée soi-même annulerait la protection de la signature (compte GitHub piraté = version piégée signée).
$ErrorActionPreference = 'Continue'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

# Une seule veille à la fois
$mutex = New-Object Threading.Mutex($false, 'Local\CentrePC-Veille')
if (-not $mutex.WaitOne(0)) { exit 0 }

$Racine = Split-Path $PSScriptRoot -Parent
$Depot = 'hardy-kevin/Centre-PC'
$Api = "https://api.github.com/repos/$Depot"
$ProduitStore = '9PP71HDT2X5S'
# Dans Retours\ (ignoré par git, jamais publié) : état, journal
$Donnees = Join-Path $Racine 'Retours\Veille'
New-Item -ItemType Directory -Path $Donnees -Force | Out-Null
$FichierEtat = Join-Path $Donnees 'etat.json'
$Journal = Join-Path $Donnees 'veille.log'

function Write-Journal([string]$m) {
    try {
        Add-Content -Path $Journal -Value ("{0:yyyy-MM-dd HH:mm:ss} {1}" -f (Get-Date), $m) -Encoding UTF8
        if ((Get-Item $Journal).Length -gt 512KB) { Move-Item $Journal "$Journal.ancien" -Force }
    } catch { }
}

# ------------------------------------------------------------------ état (ce qui a déjà été signalé)
function Read-Etat {
    $e = $null
    try { if (Test-Path $FichierEtat) { $e = Get-Content $FichierEtat -Raw -Encoding UTF8 | ConvertFrom-Json } } catch { }
    if (-not $e) { $e = [pscustomobject]@{} }
    foreach ($p in 'DernierRun', 'PropositionsVues', 'EtatStore', 'DernierRapport', 'ErreursRapport', 'NonReconnues', 'NonSigneeSignalee') {
        if (-not ($e.PSObject.Properties.Name -contains $p)) { $e | Add-Member -NotePropertyName $p -NotePropertyValue $null }
    }
    return $e
}
function Save-Etat { try { $script:Etat | ConvertTo-Json -Depth 5 | Set-Content -Path $FichierEtat -Encoding UTF8 } catch { } }
$script:Etat = Read-Etat

# ------------------------------------------------------------------ icône et menu
$icone = New-Object Windows.Forms.NotifyIcon
$ico = Join-Path $Racine 'app.ico'
$icone.Icon = if (Test-Path $ico) { New-Object Drawing.Icon($ico) } else { [Drawing.SystemIcons]::Information }
$icone.Text = 'Centre PC - veille'
$icone.Visible = $true
$script:LienNotification = $null

function Show-Notification([string]$titre, [string]$texte, [string]$lien, [Windows.Forms.ToolTipIcon]$type = 'Info') {
    # Windows refuse une info-bulle sans texte
    if ([string]::IsNullOrWhiteSpace($texte)) { $texte = $titre }
    $script:LienNotification = $lien
    $icone.ShowBalloonTip(10000, $titre, $texte, $type)
    Write-Journal "Notification : $titre - $texte"
}
$icone.add_BalloonTipClicked({ if ($script:LienNotification) { Start-Process $script:LienNotification } })

$menu = New-Object Windows.Forms.ContextMenuStrip
function Add-Entree([string]$texte, [scriptblock]$action) {
    $e = New-Object Windows.Forms.ToolStripMenuItem($texte)
    $e.add_Click($action)
    [void]$menu.Items.Add($e)
    return $e
}
$entreeEtat = Add-Entree 'Aucune vérification pour l''instant' { }
$entreeEtat.Enabled = $false
[void]$menu.Items.Add((New-Object Windows.Forms.ToolStripSeparator))
[void](Add-Entree 'Vérifier maintenant' { Invoke-Verifications -Force })
[void](Add-Entree 'Rapport des retours' {
    $r = Join-Path $Racine 'Retours\rapport.md'
    if (Test-Path $r) { Start-Process notepad.exe "`"$r`"" } else { Start-Rapport }
})
$entreeSigner = Add-Entree 'Signer la dernière version' {
    if ($script:VersionNonSignee) {
        Start-Process powershell.exe "-NoProfile -ExecutionPolicy Bypass -NoExit -File `"$(Join-Path $PSScriptRoot 'signer-version.ps1')`" -Version $script:VersionNonSignee"
    }
}
$entreeSigner.Enabled = $false
[void](Add-Entree 'Versions sur GitHub' { Start-Process "https://github.com/$Depot/releases" })
[void](Add-Entree 'Espace partenaires (Store)' { Start-Process "https://partner.microsoft.com/fr-fr/dashboard/products/$ProduitStore/overview" })
[void](Add-Entree 'Journal de la veille' { if (Test-Path $Journal) { Start-Process notepad.exe "`"$Journal`"" } })
[void]$menu.Items.Add((New-Object Windows.Forms.ToolStripSeparator))
[void](Add-Entree 'Quitter la veille' { $icone.Visible = $false; [Windows.Forms.Application]::Exit() })
$icone.ContextMenuStrip = $menu
$icone.add_DoubleClick({ Invoke-Verifications -Force })

# ------------------------------------------------------------------ vérifications GitHub (lecture publique, sans compte)
function Get-Json([string]$url) { Invoke-RestMethod -Uri $url -TimeoutSec 20 -Headers @{ Accept = 'application/vnd.github+json' } }

$script:VersionNonSignee = $null
function Test-Signature {
    $rel = Get-Json "$Api/releases/latest"
    $v = "$($rel.tag_name)".TrimStart('v')
    if ($v -notmatch '^\d+\.\d+\.\d+$') { return }
    $signee = $true
    try { Invoke-WebRequest -Uri "https://raw.githubusercontent.com/$Depot/main/Catalogue/versions/$v.sig" -UseBasicParsing -TimeoutSec 20 -Method Head | Out-Null }
    catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 404) { $signee = $false } }
    # Publiée il y a moins de 40 minutes : Publier.bat est sans doute encore en train de la signer
    if (-not $signee -and ((Get-Date) - [datetime]$rel.published_at).TotalMinutes -gt 40) {
        $script:VersionNonSignee = $v
        $entreeSigner.Text = "Signer la version $v"
        $entreeSigner.Enabled = $true
        if ($script:Etat.NonSigneeSignalee -ne $v) {
            Show-Notification "Version $v non signée" "Les installations GitHub ne la reçoivent pas. Menu de la veille : « Signer la version $v »." "https://github.com/$Depot/releases/tag/v$v" 'Warning'
            $script:Etat.NonSigneeSignalee = $v
        }
    }
    else { $script:VersionNonSignee = $null; $entreeSigner.Text = 'Signer la dernière version'; $entreeSigner.Enabled = $false }
}

function Test-Workflows {
    $runs = @((Get-Json "$Api/actions/runs?per_page=15").workflow_runs | Where-Object { $_.status -eq 'completed' })
    if ($runs.Count -eq 0) { return }
    $dernier = ($runs | Measure-Object id -Maximum).Maximum
    if ($script:Etat.DernierRun) {
        $echecs = @($runs | Where-Object { $_.id -gt $script:Etat.DernierRun -and $_.conclusion -in 'failure', 'timed_out' })
        foreach ($r in $echecs | Select-Object -First 3) {
            Show-Notification "Échec sur GitHub : $($r.name)" "Branche ou version $($r.head_branch). Cliquez pour voir le détail." $r.html_url 'Error'
        }
    }
    $script:Etat.DernierRun = $dernier
}

function Test-Propositions {
    # Aucune proposition ouverte : Windows PowerShell 5.1 renvoie un tableau vide « emballé », sans numéro : ignoré
    $pulls = @(Get-Json "$Api/pulls?state=open&per_page=20" | ForEach-Object { $_ } | Where-Object { $_ -and $_.number })
    $vues = @($script:Etat.PropositionsVues)
    foreach ($p in $pulls) {
        if ($vues -notcontains $p.number) {
            Show-Notification 'Proposition à relire' "$($p.title)" $p.html_url
            $vues += $p.number
        }
    }
    $script:Etat.PropositionsVues = @($vues | Select-Object -Last 50)
}

# ------------------------------------------------------------------ Microsoft Store (si msstore est configuré)
function Test-Store {
    if (-not (Get-Command msstore -ErrorAction SilentlyContinue)) { return }
    $sortie = (& msstore submission status $ProduitStore 2>&1 | Out-String)
    if ($LASTEXITCODE -ne 0) { Write-Journal "Store : état illisible ($($sortie.Trim()))"; return }
    $etat = ($sortie -split "`r?`n" | Where-Object { $_ -match '\S' } | Select-Object -Last 3) -join ' '
    $etat = ($etat -replace '\s+', ' ').Trim()
    if ($etat -and $etat -ne $script:Etat.EtatStore) {
        if ($script:Etat.EtatStore) {
            $type = if ($etat -match 'fail|échec|error|erreur') { 'Error' } else { 'Info' }
            Show-Notification 'Microsoft Store' $etat "https://partner.microsoft.com/fr-fr/dashboard/products/$ProduitStore/overview" $type
        }
        $script:Etat.EtatStore = $etat
    }
}

# ------------------------------------------------------------------ retours d'expérience (une fois par jour)
$script:ProcessusRapport = $null
function Start-Rapport {
    if ($script:ProcessusRapport -and -not $script:ProcessusRapport.HasExited) { return }
    $script:ProcessusRapport = Start-Process powershell.exe -WindowStyle Hidden -PassThru -WorkingDirectory $Racine `
        -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$(Join-Path $PSScriptRoot 'rapport-retours.ps1')`""
    Write-Journal 'Rapport des retours lancé'
}

function Read-Rapport {
    $r = Join-Path $Racine 'Retours\rapport.md'
    if (-not (Test-Path $r)) { return }
    $texte = Get-Content $r -Raw -Encoding UTF8
    $erreurs = 0
    if ($texte -match '\|\s*erreur\s*\|\s*(\d+)\s*\|') { $erreurs = [int]$Matches[1] }
    # Applications restées sans catégorie : lignes du tableau de la section correspondante
    $section = [regex]::Match($texte, '### Applications restées sans catégorie(.*?)(\n## |\z)', 'Singleline').Groups[1].Value
    $apps = @([regex]::Matches($section, '(?m)^\|\s*([^|\-][^|]*?)\s*\|') | ForEach-Object { $_.Groups[1].Value } | Where-Object { $_ -ne 'Application' })
    $nouvellesApps = @($apps | Where-Object { @($script:Etat.NonReconnues) -notcontains $_ })
    $nouvellesErreurs = [Math]::Max(0, $erreurs - [int]$script:Etat.ErreursRapport)
    if ($null -ne $script:Etat.ErreursRapport -and ($nouvellesErreurs -gt 0 -or $nouvellesApps.Count -gt 0)) {
        $parts = @()
        if ($nouvellesErreurs -gt 0) { $parts += "$nouvellesErreurs nouvelle(s) erreur(s)" }
        if ($nouvellesApps.Count -gt 0) { $parts += "$($nouvellesApps.Count) application(s) sans catégorie : $(($nouvellesApps | Select-Object -First 3) -join ', ')" }
        Show-Notification 'Nouveaux retours d''expérience' ($parts -join ' ; ') $r 'Warning'
    }
    $script:Etat.ErreursRapport = $erreurs
    $script:Etat.NonReconnues = @($apps)
    $script:Etat.DernierRapport = (Get-Date).ToString('s')
    Save-Etat
}

# ------------------------------------------------------------------ boucle
function Invoke-Verifications([switch]$Force) {
    foreach ($verif in 'Test-Signature', 'Test-Workflows', 'Test-Propositions', 'Test-Store') {
        try { & $verif } catch { Write-Journal "$verif : $($_.Exception.Message)" }
    }
    $dernier = if ($script:Etat.DernierRapport) { [datetime]$script:Etat.DernierRapport } else { [datetime]::MinValue }
    if ($Force -or ((Get-Date) - $dernier).TotalHours -ge 24) { Start-Rapport }
    Save-Etat
    $entreeEtat.Text = "Dernière vérification : {0:HH:mm}" -f (Get-Date)
}

# Script modifié (mise à jour de la veille) : elle se relance d'elle-même avec la nouvelle version
$script:VersionScript = (Get-Item $PSCommandPath).LastWriteTimeUtc
function Test-NouvelleVersion {
    try {
        if ((Get-Item $PSCommandPath).LastWriteTimeUtc -ne $script:VersionScript) {
            Write-Journal 'Nouvelle version de la veille : redémarrage'
            $icone.Visible = $false
            try { $mutex.ReleaseMutex() } catch { }
            Start-Process -FilePath (Join-Path $env:WINDIR 'System32\wscript.exe') -ArgumentList "`"$(Join-Path $PSScriptRoot 'veille.vbs')`""
            [Windows.Forms.Application]::Exit()
        }
    } catch { }
}

$minuteur = New-Object Windows.Forms.Timer
$minuteur.Interval = 120000   # premier passage 2 minutes après l'ouverture de session (réseau prêt)
$minuteur.add_Tick({ $minuteur.Interval = 3600000; Invoke-Verifications })
$minuteur.Start()

# Fin du rapport des retours (lancé à part pour ne jamais figer l'icône)
$suivi = New-Object Windows.Forms.Timer
$suivi.Interval = 30000
$suivi.add_Tick({
    Test-NouvelleVersion
    if ($script:ProcessusRapport -and $script:ProcessusRapport.HasExited) {
        $code = $script:ProcessusRapport.ExitCode
        $script:ProcessusRapport = $null
        if ($code -eq 0) { try { Read-Rapport } catch { Write-Journal "Rapport : $($_.Exception.Message)" } }
        else { Write-Journal "Rapport des retours en échec (code $code) : connexion Wrangler ?" }
    }
})
$suivi.Start()

Write-Journal 'Veille démarrée'
[Windows.Forms.Application]::Run()
$icone.Dispose()
try { $mutex.ReleaseMutex() } catch { }
