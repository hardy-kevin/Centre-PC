# Vérification des calculs de place occupée et de dernière utilisation (« Gérer les applications », vue « Par taille »).
# 1. Centre PC (version installée sur ce PC) mesure ses applications et écrit ses résultats, puis se ferme.
# 2. Ce script refait chaque mesure par d'autres moyens et compare :
#    - taille d'un dossier : robocopy en simulation (/L, rien n'est copié), liens et jonctions exclus comme dans Centre PC ;
#    - applications du Store : dossier du paquet donné par Get-AppxPackage + dossier de données (%LOCALAPPDATA%\Packages) ;
#    - taille déclarée : valeur EstimatedSize relue dans le Registre ;
#    - dernière utilisation : date relue et décodée directement dans le Registre (UserAssist), dossiers connus résolus par Windows.
# Lecture seule : aucun réglage ni fichier du PC n'est modifié. Résultat local (ignoré par git) : Retours\Stockage\verification.md
param([int]$Minutes = 45)
$ErrorActionPreference = 'Continue'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$racine = Split-Path $PSScriptRoot -Parent
$exe = Join-Path $env:LOCALAPPDATA 'Programs\CentrePC\CentrePC.exe'
$cache = Join-Path $env:LOCALAPPDATA 'CentrePC\Cache'
$csv = Join-Path $cache 'VerificationStockage\centre-pc.csv'
$dest = Join-Path $racine 'Retours\Stockage'

if (-not (Test-Path $exe)) { Write-Host "  Centre PC n'est pas installé sur ce PC (lancer d'abord « Installer la version de travail »)." -ForegroundColor Red; exit 1 }

# ---------- 1. Mesures de Centre PC ----------
$ouvert = Get-Process CentrePC -ErrorAction SilentlyContinue
if ($ouvert) {
    Write-Host "  Fermeture de Centre PC (il sera relancé à la fin)..." -ForegroundColor Cyan
    $ouvert | ForEach-Object { [void]$_.CloseMainWindow() }
    Start-Sleep -Seconds 3
    Get-Process CentrePC -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Seconds 1
}
New-Item -ItemType Directory -Path $cache -Force | Out-Null
Remove-Item $csv -ErrorAction SilentlyContinue
Remove-Item (Join-Path $cache 'VerificationStockage\categories.csv') -ErrorAction SilentlyContinue
Remove-Item (Join-Path $cache 'VerificationStockage\pistes.csv') -ErrorAction SilentlyContinue
Remove-Item (Join-Path $cache 'VerificationStockage\temporaires.csv') -ErrorAction SilentlyContinue
Remove-Item (Join-Path $cache 'VerificationStockage\installateurs.csv') -ErrorAction SilentlyContinue
Remove-Item (Join-Path $cache 'VerificationStockage\doublons.csv') -ErrorAction SilentlyContinue
Set-Content -Path (Join-Path $cache 'verifier-stockage') -Value 'oui' -Encoding ASCII
Write-Host "  Centre PC mesure ses applications (n'utilisez pas Centre PC pendant ce temps ; $Minutes minutes au plus)..." -ForegroundColor Cyan
Start-Process $exe
$fin = (Get-Date).AddMinutes($Minutes)
while ((Get-Date) -lt $fin -and -not (Test-Path $csv)) { Start-Sleep -Seconds 5 }
if (-not (Test-Path $csv)) {
    Remove-Item (Join-Path $cache 'verifier-stockage') -ErrorAction SilentlyContinue
    Write-Host "  Pas de résultat après $Minutes minutes (version installée trop ancienne ?). Journal : Réglages › Journal de Centre PC." -ForegroundColor Red
    exit 1
}
Start-Sleep -Seconds 2
$lignes = Get-Content $csv -Encoding UTF8
$erreurs = $lignes | Where-Object { $_ -like '#*' }
$rows = $lignes | Where-Object { $_ -notlike '#*' } | ConvertFrom-Csv -Delimiter ';'
Write-Host "  $($rows.Count) lignes mesurées par Centre PC. Contre-vérification..." -ForegroundColor Cyan

# ---------- 2. Contre-mesures ----------
function Taille-Robocopy([string]$dossier, [string[]]$exclus = @(), [switch]$SansNuage) {
    if (-not $dossier -or -not (Test-Path -LiteralPath $dossier)) { return $null }
    $vide = Join-Path $env:TEMP ('verif-' + [guid]::NewGuid().ToString('N'))
    $options = @('/L', '/S', '/XJ', '/NJH', '/NFL', '/NDL', '/BYTES', '/R:0', '/W:0', '/NP')
    if ($SansNuage) { $options += '/XA:O' }   # fichiers gardés seulement dans le nuage : pas sur le disque
    $exclus = @($exclus | Where-Object { $_ })
    if ($exclus.Count) { $options += '/XD'; $options += $exclus }
    $sortie = & robocopy.exe $dossier $vide @options 2>$null
    # Tableau final (langue de Windows) : répertoires, fichiers, octets — la 3e ligne chiffrée est celle des octets
    $chiffres = @($sortie | Where-Object { $_ -match '^\s*[^:]+:\s+(\d+)\s+\d+' } | ForEach-Object { [int64]($_ -replace '^\s*[^:]+:\s+(\d+).*$', '$1') })
    if ($chiffres.Count -ge 3) { return $chiffres[2] } else { return $null }
}

$estimees = @{}
foreach ($base in 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall', 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall') {
    Get-ChildItem $base -ErrorAction SilentlyContinue | ForEach-Object {
        $p = Get-ItemProperty $_.PSPath -ErrorAction SilentlyContinue
        if ($p.DisplayName -and $p.EstimatedSize -gt 0) { $estimees[$p.DisplayName.Trim()] = [int64]$p.EstimatedSize * 1024 }
    }
}

$paquets = @{}
try { Get-AppxPackage -ErrorAction Stop | ForEach-Object { if (-not $paquets.ContainsKey($_.PackageFamilyName)) { $paquets[$_.PackageFamilyName] = $_.InstallLocation } } } catch { }

# Dossiers connus résolus par Windows lui-même (SHGetKnownFolderPath)
Add-Type -Namespace Verif -Name Shell -MemberDefinition @'
[DllImport("shell32.dll", CharSet = CharSet.Unicode)]
public static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out string path);
'@
function Dossier-Connu([string]$nom) {
    if ($nom -match '^\{([0-9A-Fa-f-]{36})\}(.*)$') {
        $chemin = $null
        if ([Verif.Shell]::SHGetKnownFolderPath([guid]$matches[1], 0, [IntPtr]::Zero, [ref]$chemin) -eq 0 -and $chemin) { return $chemin.TrimEnd('\') + $matches[2] }
    }
    return $nom
}
function Rot13([string]$s) {
    -join ($s.ToCharArray() | ForEach-Object {
        $c = [int]$_
        if ($c -ge 97 -and $c -le 122) { [char](97 + ($c - 97 + 13) % 26) }
        elseif ($c -ge 65 -and $c -le 90) { [char](65 + ($c - 65 + 13) % 26) }
        else { $_ } })
}
$usages = @{}
Get-ChildItem 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist' -ErrorAction SilentlyContinue | ForEach-Object {
    $cle = Get-Item (Join-Path $_.PSPath 'Count') -ErrorAction SilentlyContinue
    if (-not $cle) { return }
    foreach ($v in $cle.GetValueNames()) {
        $d = $cle.GetValue($v)
        if ($d -isnot [byte[]] -or $d.Length -lt 68) { continue }
        $ft = [BitConverter]::ToInt64($d, 60)
        if ($ft -le 0) { continue }
        $date = [DateTime]::FromFileTimeUtc($ft).ToLocalTime()
        $nom = (Dossier-Connu (Rot13 $v)).ToLowerInvariant()
        if (-not $usages.ContainsKey($nom) -or $usages[$nom] -lt $date) { $usages[$nom] = $date }
    }
}

function Lisible($o) {
    if ($null -eq $o) { return '—' }
    $o = [double]$o
    if ($o -ge 1GB) { return '{0:0.##} Go' -f ($o / 1GB) }
    if ($o -ge 1MB) { return '{0:0} Mo' -f ($o / 1MB) }
    return '{0:0} Ko' -f ($o / 1KB)
}
function Conforme([int64]$a, $b) {
    if ($null -eq $b) { return $false }
    $ecart = [math]::Abs($a - [int64]$b)
    return $ecart -le [math]::Max([double]1MB, [math]::Abs([double]$a) * 0.005)   # fichiers qui changent entre les deux mesures (journaux, caches)
}

# Applications installées dans le dossier d'une autre (jeux dans la bibliothèque d'un lanceur) : comptées à part.
# Le dossier entier est vérifié tel quel, puis la taille affichée = dossier entier - dossiers imbriqués (recalculés ici).
function Sous-Dossier([string]$dedans, [string]$dehors) {
    $dehors = $dehors.TrimEnd('\') + '\'
    return $dedans.Length -gt $dehors.Length -and $dedans.StartsWith($dehors, [StringComparison]::OrdinalIgnoreCase)
}
$verifDossier = @{}
$resultats = foreach ($r in $rows) {
    $o = if ($r.OctetsDossier) { [int64]$r.OctetsDossier } else { $null }
    $verif = $null; $methode = ''
    if ($null -ne $o) {
        if ($r.Estimee -eq '1') {
            $methode = 'Registre (EstimatedSize)'; $verif = $estimees[$r.Programme]
        } elseif ($r.Type -eq 'Store' -and $r.Paquet) {
            $methode = 'Get-AppxPackage + données'
            $app = Taille-Robocopy $paquets[$r.Paquet]
            $don = Taille-Robocopy (Join-Path $env:LOCALAPPDATA ('Packages\' + $r.Paquet))
            if ($null -ne $app -or $null -ne $don) { $verif = [int64]$app + [int64]$don }
        } else {
            $methode = 'robocopy'; $verif = Taille-Robocopy $r.Dossier
        }
    }
    if ($r.Estimee -ne '1' -and $r.Dossier -and $null -ne $verif) { $verifDossier[$r.Dossier.TrimEnd('\')] = [int64]$verif }
    $statutTaille = if ($null -eq $o) { 'non mesurée' } elseif (Conforme $o $verif) { 'OK' } else { 'ÉCART' }
    $dateCpc = $r.DerniereUtilisation
    $dateVerif = if ($r.CleUtilisation) { $usages[$r.CleUtilisation.ToLowerInvariant()] } else { $null }
    $statutDate = if (-not $dateCpc) { 'inconnue' } elseif ($dateVerif -and $dateVerif.ToString('yyyy-MM-dd HH:mm:ss') -eq $dateCpc) { 'OK' } else { 'ÉCART' }
    [pscustomobject]@{ Nom = $r.Nom; CentrePC = $o; Verif = $verif; Methode = $methode; Taille = $statutTaille
                       Affichee = $(if ($r.Octets) { [int64]$r.Octets } else { $null }); Imbriquees = $(if ($r.Imbriquees) { [int64]$r.Imbriquees } else { 0 })
                       Date = $dateCpc; DateVerif = $(if ($dateVerif) { $dateVerif.ToString('yyyy-MM-dd HH:mm:ss') } else { '' }); StatutDate = $statutDate
                       Dossier = $r.Dossier; Affiche = $r.Affiche }
}

# Taille affichée des dossiers qui contiennent d'autres applications : dossier vérifié - dossiers imbriqués vérifiés
$imbrications = foreach ($x in $resultats | Where-Object { $_.Imbriquees -gt 0 }) {
    $dehors = $x.Dossier.TrimEnd('\')
    $dedans = @($verifDossier.Keys | Where-Object { Sous-Dossier $_ $dehors })
    $hauts = @($dedans | Where-Object { $k = $_; -not ($dedans | Where-Object { Sous-Dossier $k $_ }) })
    $somme = [int64]0; foreach ($k in $hauts) { $somme += $verifDossier[$k] }
    $attendu = if ($null -ne $x.Verif) { [int64]$x.Verif - $somme } else { $null }
    $statut = if (Conforme $x.Affichee $attendu) { 'OK' } else { 'ÉCART' }
    if ($statut -ne 'OK') { $x.Taille = 'ÉCART (imbriquées)' }
    [pscustomobject]@{ Nom = $x.Nom; Dossier = $x.Verif; Imbriquees = $somme; Hauts = $hauts.Count; Affichee = $x.Affichee; Attendue = $attendu; Statut = $statut }
}

# Vue d'ensemble du disque de Windows (« Libérer de l'espace ») : chaque dossier remesuré avec les mêmes dossiers sautés
$categoriesCsv = Join-Path $cache 'VerificationStockage\categories.csv'
$categories = @()
if (Test-Path $categoriesCsv) {
    $cats = Get-Content $categoriesCsv -Encoding UTF8 | ConvertFrom-Csv -Delimiter ';'
    $utilise = [int64](($cats | Where-Object Part -eq 'Used').Octets)
    $somme = [int64]0
    $categories = @(foreach ($c in $cats | Where-Object { $_.Part -notin 'Used', 'System', 'Free' }) {
        $cp = [int64]$c.Octets; $somme += $cp
        if (-not $c.Dossier) { continue }
        $v = Taille-Robocopy $c.Dossier ($c.Exclus -split '\|') -SansNuage
        [pscustomobject]@{ Part = $c.Part; Libelle = $c.Libelle; Dossier = $c.Dossier; CentrePC = $cp; Verif = $v; Statut = $(if (Conforme $cp $v) { 'OK' } else { 'ÉCART' }) }
    })
    $systeme = [int64](($cats | Where-Object Part -eq 'System').Octets)
    $attendu = [math]::Max([int64]0, $utilise - $somme)
    $categories += [pscustomobject]@{ Part = 'System'; Libelle = 'Windows et système (reste)'; Dossier = 'espace utilisé - parts mesurées'; CentrePC = $systeme; Verif = $attendu
                                      Statut = $(if (Conforme $systeme $attendu) { 'OK' } else { 'ÉCART' }) }
}
$ecartsCategories = @($categories | Where-Object { $_.Statut -ne 'OK' })

# Pistes « Fichiers de Windows » et « Déplacer » : chaque dossier remesuré (fichiers seulement en ligne non comptés)
$pistesCsv = Join-Path $cache 'VerificationStockage\pistes.csv'
$pistes = @()
if (Test-Path $pistesCsv) {
    $pistes = @(foreach ($p in Get-Content $pistesCsv -Encoding UTF8 | ConvertFrom-Csv -Delimiter ';') {
        $cp = [int64]$p.Octets
        $v = Taille-Robocopy $p.Dossier @() -SansNuage
        [pscustomobject]@{ Piste = $p.Piste; Dossier = $p.Dossier; CentrePC = $cp; Verif = $v; Statut = $(if (Conforme $cp $v) { 'OK' } else { 'ÉCART' }) }
    })
}
$ecartsPistes = @($pistes | Where-Object { $_.Statut -ne 'OK' })

# Fichiers temporaires sans utilité : même règle d'âge (date la plus récente entre création et modification), liens exclus
$tempCsv = Join-Path $cache 'VerificationStockage\temporaires.csv'
$temporaires = @()
if (Test-Path $tempCsv) {
    $temporaires = @(foreach ($t in Get-Content $tempCsv -Encoding UTF8 | ConvertFrom-Csv -Delimiter ';') {
        $instant = [datetime]::ParseExact($t.Instant, 'yyyy-MM-dd HH:mm:ss', [Globalization.CultureInfo]::InvariantCulture)
        $limite = $instant.AddDays(-[double]::Parse($t.AgeJours, [Globalization.CultureInfo]::InvariantCulture))
        $somme = [int64]0; $nb = 0
        if (Test-Path -LiteralPath $t.Dossier) {
            Get-ChildItem -LiteralPath $t.Dossier -Recurse -File -Force -Attributes !ReparsePoint -ErrorAction SilentlyContinue | ForEach-Object {
                $d = if ($_.LastWriteTime -gt $_.CreationTime) { $_.LastWriteTime } else { $_.CreationTime }
                if ($d -le $limite) { $somme += $_.Length; $nb++ }
            }
        }
        [pscustomobject]@{ Cle = $t.Cle; Dossier = $t.Dossier; CentrePC = [int64]$t.Octets; Verif = $somme; Fichiers = "$($t.Fichiers) / $nb"
                           Statut = $(if (Conforme ([int64]$t.Octets) $somme) { 'OK' } else { 'ÉCART' }) }
    })
}
$ecartsTemp = @($temporaires | Where-Object { $_.Statut -ne 'OK' })

# Programmes d'installation déjà utilisés : fichier présent, taille identique, application bien inscrite dans le Registre
$noms = @{}
foreach ($base in 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall', 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall') {
    Get-ChildItem $base -ErrorAction SilentlyContinue | ForEach-Object { $n = (Get-ItemProperty $_.PSPath -ErrorAction SilentlyContinue).DisplayName; if ($n) { $noms[$n.Trim()] = $true } }
}
$instCsv = Join-Path $cache 'VerificationStockage\installateurs.csv'
$installateurs = @()
if (Test-Path $instCsv) {
    $installateurs = @(foreach ($i in Get-Content $instCsv -Encoding UTF8 | ConvertFrom-Csv -Delimiter ';') {
        $f = Get-Item -LiteralPath $i.Chemin -ErrorAction SilentlyContinue
        $ok = $f -and $f.Length -eq [int64]$i.Octets -and $noms.ContainsKey($i.Installe)
        [pscustomobject]@{ Fichier = $i.Chemin; Octets = [int64]$i.Octets; Installe = $i.Installe; Statut = $(if ($ok) { 'OK' } else { 'ÉCART' }) }
    })
}
$ecartsInst = @($installateurs | Where-Object { $_.Statut -ne 'OK' })

# Fichiers en double : empreinte SHA-256 recalculée par Windows (Get-FileHash) pour chaque exemplaire
$dupCsv = Join-Path $cache 'VerificationStockage\doublons.csv'
$doublons = @()
if (Test-Path $dupCsv) {
    $doublons = @(foreach ($g in Get-Content $dupCsv -Encoding UTF8 | ConvertFrom-Csv -Delimiter ';' | Group-Object Groupe) {
        $empreintes = @($g.Group | ForEach-Object { (Get-FileHash -LiteralPath $_.Chemin -Algorithm SHA256 -ErrorAction SilentlyContinue).Hash })
        $tailles = @($g.Group | ForEach-Object { (Get-Item -LiteralPath $_.Chemin -ErrorAction SilentlyContinue).Length })
        $attendue = $g.Group[0].Empreinte
        $ok = ($empreintes | Where-Object { $_ -ne $attendue }).Count -eq 0 -and ($tailles | Where-Object { $_ -ne [int64]$g.Group[0].Octets }).Count -eq 0 -and $g.Count -ge 2
        [pscustomobject]@{ Groupe = $g.Name; Fichier = (Split-Path $g.Group[0].Chemin -Leaf); Exemplaires = $g.Count; Octets = [int64]$g.Group[0].Octets
                           Chemins = ($g.Group.Chemin -join ' ; '); Statut = $(if ($ok) { 'OK' } else { 'ÉCART' }) }
    })
}
$ecartsDup = @($doublons | Where-Object { $_.Statut -ne 'OK' })

# ---------- 3. Rapport ----------
New-Item -ItemType Directory -Path $dest -Force | Out-Null
Copy-Item $csv (Join-Path $dest 'centre-pc.csv') -Force
$md = New-Object System.Text.StringBuilder
$mesurees = @($resultats | Where-Object { $null -ne $_.CentrePC })
$ok = @($mesurees | Where-Object { $_.Taille -eq 'OK' }).Count
$ecarts = @($mesurees | Where-Object { $_.Taille -like 'ÉCART*' })
$datesOk = @($resultats | Where-Object { $_.StatutDate -eq 'OK' }).Count
$datesEcart = @($resultats | Where-Object { $_.StatutDate -eq 'ÉCART' })
[void]$md.AppendLine("# Vérification des calculs de place occupée — $(Get-Date -Format 'yyyy-MM-dd HH:mm')")
[void]$md.AppendLine('')
[void]$md.AppendLine("- Tailles : $ok conformes, $($ecarts.Count) écarts, $($rows.Count - $mesurees.Count) lignes sans taille (Centre PC n'affiche rien pour elles).")
[void]$md.AppendLine("- Dernière utilisation : $datesOk conformes, $($datesEcart.Count) écarts, $(@($resultats | Where-Object { $_.StatutDate -eq 'inconnue' }).Count) inconnues de Windows (rien d'affiché).")
[void]$md.AppendLine("- Tolérance des tailles : 1 Mo ou 0,5 % (fichiers modifiés entre les deux mesures).")
if ($pistes) { [void]$md.AppendLine("- Pistes « Fichiers de Windows » et « Déplacer » : $(@($pistes).Count - $ecartsPistes.Count) dossiers conformes, $($ecartsPistes.Count) écarts" + $(if ($ecartsPistes.Count) { ' : ' + (($ecartsPistes | ForEach-Object { "$($_.Piste) $($_.Dossier) (Centre PC $(Lisible $_.CentrePC), vérification $(Lisible $_.Verif))" }) -join ' ; ') } else { '.' })) }
if ($categories) { [void]$md.AppendLine("- Vue d'ensemble du disque de Windows : $(@($categories).Count - $ecartsCategories.Count) parts conformes, $($ecartsCategories.Count) écarts (OneDrive : un écart peut venir des fichiers gardés seulement en ligne).") }
if ($temporaires) { [void]$md.AppendLine("- Fichiers temporaires inutiles : $(@($temporaires).Count - $ecartsTemp.Count) dossiers conformes, $($ecartsTemp.Count) écarts (des fichiers peuvent apparaître ou disparaître entre les deux mesures).") }
[void]$md.AppendLine("- Programmes d'installation déjà utilisés : $(@($installateurs).Count - $ecartsInst.Count) conformes, $($ecartsInst.Count) écarts. Vérifiez aussi à l'œil que chaque correspondance est juste.")
[void]$md.AppendLine("- Fichiers en double : $(@($doublons).Count - $ecartsDup.Count) groupes confirmés à l'identique par Get-FileHash, $($ecartsDup.Count) écarts.")
foreach ($e in $erreurs) { [void]$md.AppendLine("- Centre PC : $e") }
if ($installateurs) {
    [void]$md.AppendLine('')
    [void]$md.AppendLine("## Programmes d'installation déjà utilisés (rien n'est supprimé ici)")
    [void]$md.AppendLine('')
    [void]$md.AppendLine('| Fichier | Taille | Application installée reconnue | Statut |')
    [void]$md.AppendLine('|---|---|---|---|')
    foreach ($i in $installateurs) { [void]$md.AppendLine("| $(Split-Path $i.Fichier -Leaf) | $(Lisible $i.Octets) | $($i.Installe) | $($i.Statut) |") }
}
if ($doublons) {
    [void]$md.AppendLine('')
    [void]$md.AppendLine('## Fichiers en double (rien n''est supprimé ici)')
    [void]$md.AppendLine('')
    [void]$md.AppendLine('| Fichier | Exemplaires | Taille | Emplacements | Statut |')
    [void]$md.AppendLine('|---|---|---|---|---|')
    foreach ($d in $doublons) { [void]$md.AppendLine("| $($d.Fichier) | $($d.Exemplaires) | $(Lisible $d.Octets) | $($d.Chemins) | $($d.Statut) |") }
}
if ($temporaires) {
    [void]$md.AppendLine('')
    [void]$md.AppendLine('## Fichiers temporaires inutiles (ce que Centre PC retirerait, rien n''est supprimé ici)')
    [void]$md.AppendLine('')
    [void]$md.AppendLine('| Groupe | Dossier | Centre PC | Vérification | Fichiers (Centre PC / vérif.) | Statut |')
    [void]$md.AppendLine('|---|---|---|---|---|---|')
    foreach ($t in $temporaires) { [void]$md.AppendLine("| $($t.Cle) | $($t.Dossier) | $(Lisible $t.CentrePC) | $(Lisible $t.Verif) | $($t.Fichiers) | $($t.Statut) |") }
}
if ($categories) {
    [void]$md.AppendLine('')
    [void]$md.AppendLine("## Vue d'ensemble du disque de Windows (« Libérer de l'espace »)")
    [void]$md.AppendLine('')
    [void]$md.AppendLine('| Part | Dossier | Centre PC | Vérification | Statut |')
    [void]$md.AppendLine('|---|---|---|---|---|')
    foreach ($c in $categories) { [void]$md.AppendLine("| $($c.Part) $($c.Libelle) | $($c.Dossier) | $(Lisible $c.CentrePC) | $(Lisible $c.Verif) | $($c.Statut) |") }
}
if ($imbrications) {
    [void]$md.AppendLine('')
    [void]$md.AppendLine('## Dossiers qui contiennent d''autres applications (comptées à part)')
    [void]$md.AppendLine('')
    [void]$md.AppendLine('| Application | Dossier entier | Applications imbriquées | Affiché par Centre PC | Attendu | Statut |')
    [void]$md.AppendLine('|---|---|---|---|---|---|')
    foreach ($i in $imbrications) { [void]$md.AppendLine("| $($i.Nom) | $(Lisible $i.Dossier) | $(Lisible $i.Imbriquees) ($($i.Hauts) dossiers) | $(Lisible $i.Affichee) | $(Lisible $i.Attendue) | $($i.Statut) |") }
}
[void]$md.AppendLine('')
[void]$md.AppendLine('')
[void]$md.AppendLine('## Toutes les applications (taille du dossier entier)')
[void]$md.AppendLine('')
[void]$md.AppendLine('| Application | Centre PC | Vérification | Méthode | Taille | Dernière utilisation (Centre PC) | Relue | Date | Affiché |')
[void]$md.AppendLine('|---|---|---|---|---|---|---|---|---|')
foreach ($x in $resultats) {
    [void]$md.AppendLine("| $($x.Nom -replace '\|','/') | $(Lisible $x.CentrePC) | $(Lisible $x.Verif) | $($x.Methode) | $($x.Taille) | $($x.Date) | $($x.DateVerif) | $($x.StatutDate) | $($x.Affiche -replace '\|','/') |")
}
[void]$md.AppendLine('')
[void]$md.AppendLine('Dossiers mesurés : voir centre-pc.csv (colonne Dossier) — à comparer au besoin avec Propriétés dans l''Explorateur.')
$rapport = Join-Path $dest 'verification.md'
[IO.File]::WriteAllText($rapport, $md.ToString(), (New-Object System.Text.UTF8Encoding($true)))

Write-Host ""
Write-Host "  Tailles : $ok conformes, $($ecarts.Count) écarts. Dates : $datesOk conformes, $($datesEcart.Count) écarts. Vue d'ensemble : $(@($categories).Count - $ecartsCategories.Count) conformes, $($ecartsCategories.Count) écarts. Temporaires : $(@($temporaires).Count - $ecartsTemp.Count) conformes, $($ecartsTemp.Count) écarts. Installateurs : $(@($installateurs).Count - $ecartsInst.Count) conformes, $($ecartsInst.Count) écarts. Doublons : $(@($doublons).Count - $ecartsDup.Count) confirmés, $($ecartsDup.Count) écarts." -ForegroundColor $(if ($ecarts.Count -or $datesEcart.Count -or $ecartsCategories.Count -or $ecartsTemp.Count -or $ecartsInst.Count -or $ecartsDup.Count -or $ecartsPistes.Count) { 'Yellow' } else { 'Green' })
foreach ($e in $ecartsPistes) { Write-Host ("  Écart : {0} {1} — Centre PC {2}, vérification {3}" -f $e.Piste, $e.Dossier, (Lisible $e.CentrePC), (Lisible $e.Verif)) }
foreach ($e in $ecartsCategories) { Write-Host ("  Écart : {0} {1} — Centre PC {2}, vérification {3}" -f $e.Part, $e.Dossier, (Lisible $e.CentrePC), (Lisible $e.Verif)) }
foreach ($e in $ecarts | Select-Object -First 15) { Write-Host ("  Écart : {0} — Centre PC {1}, vérification {2} ({3})" -f $e.Nom, (Lisible $e.CentrePC), (Lisible $e.Verif), $e.Methode) }
Write-Host "`n  Rapport : $rapport" -ForegroundColor Green

if ($ouvert -and -not (Get-Process CentrePC -ErrorAction SilentlyContinue)) {
    Start-Sleep -Seconds 2
    Start-Process $exe -ArgumentList '--tray'
}
# robocopy rend 1 quand il a trouvé des fichiers : ce n'est pas une erreur de la vérification
exit $(if ($ecarts.Count -or $datesEcart.Count -or $ecartsCategories.Count -or $ecartsTemp.Count -or $ecartsInst.Count -or $ecartsDup.Count -or $ecartsPistes.Count) { 2 } else { 0 })
