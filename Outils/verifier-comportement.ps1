# Vérification des calculs du « Comportement du PC » : Centre PC note chaque mesure brute pendant quelques minutes, ce
# script refait les résumés (nombre de mesures, durées, moyennes, maximums, bridage, goulots, alimentation, et palier des
# sessions de 10 minutes ou plus) à partir de ces mesures et les compare
# à ce que Centre PC a enregistré pour les mêmes minutes. Lecture seule : aucun réglage modifié.
# Utilisation : lancer une première fois (démarre l'enregistrement), utiliser le PC quelques minutes, relancer (compare).
$ErrorActionPreference = 'Continue'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$racine = Split-Path $PSScriptRoot -Parent
$cache = Join-Path $env:LOCALAPPDATA 'CentrePC\Cache'
$drapeau = Join-Path $cache 'verifier-comportement'
$dossier = Join-Path $cache 'VerificationComportement'
$csv = Join-Path $dossier 'echantillons.csv'
$avant = Join-Path $dossier 'avant.json'
$apres = Join-Path $dossier 'apres.json'
$dest = Join-Path $racine 'Retours\Comportement'

if (-not (Test-Path $drapeau)) {
    if (-not (Test-Path $apres)) {
        New-Item -ItemType Directory -Path $cache -Force | Out-Null
        Remove-Item $dossier -Recurse -Force -ErrorAction SilentlyContinue
        Set-Content -Path $drapeau -Value 'oui' -Encoding ASCII
        Write-Host "  Enregistrement des mesures brutes lancé." -ForegroundColor Cyan
        Write-Host "  Centre PC doit être ouvert avec la surveillance active (Périphériques › Comportement du PC)."
        Write-Host "  Utilisez le PC normalement au moins 5 minutes (jeu, compilation, vidéo…) ; pour vérifier aussi le palier, gardez la même activité au moins 12 minutes puis passez à autre chose pendant 2 minutes. Relancez ensuite cette action pour comparer."
        exit 0
    }
} else {
    if (-not (Test-Path $csv)) {
        Write-Host "  Aucune mesure brute encore notée : la surveillance est-elle active dans Centre PC ? Relancez dans quelques minutes." -ForegroundColor Yellow
        exit 1
    }
    Remove-Item $drapeau -Force
    Write-Host "  Fin de l'enregistrement, attente du résumé de Centre PC..." -ForegroundColor Cyan
    $fin = (Get-Date).AddSeconds(30)
    while ((Get-Date) -lt $fin -and -not (Test-Path $apres)) { Start-Sleep -Seconds 1 }
    if (-not (Test-Path $apres)) { Write-Host "  Centre PC n'a pas écrit son résumé (fermé ?)." -ForegroundColor Red; exit 1 }
}

$inv = [Globalization.CultureInfo]::InvariantCulture
function Nombre($v) { if ([string]::IsNullOrEmpty($v)) { $null } else { [double]::Parse($v, $inv) } }
$lignes = Get-Content $csv -Encoding UTF8 | ConvertFrom-Csv -Delimiter ';'
$jAvant = Get-Content $avant -Raw -Encoding UTF8 | ConvertFrom-Json
$jApres = Get-Content $apres -Raw -Encoding UTF8 | ConvertFrom-Json

function Resume-Csv($groupe, $champ) {
    $v = @($groupe | ForEach-Object { Nombre $_.$champ } | Where-Object { $null -ne $_ })
    [pscustomobject]@{ N = $v.Count; Sum = ($v | Measure-Object -Sum).Sum; Max = $(if ($v.Count) { ($v | Measure-Object -Maximum).Maximum } else { $null }) }
}
function Agg($jour, $act, $nom) { $a = $jour.Activities.$act; if ($a) { $a.$nom } else { $null } }
function Proche($x, $y) { [math]::Abs([double]$x - [double]$y) -le [math]::Max(1e-6, [math]::Abs([double]$x) * 1e-9) }

$champs = @(@('CpuTemp', 'CpuTemp'), @('GpuTemp', 'GpuTemp'), @('PointChaud', 'GpuHotspot'), @('CpuCharge', 'CpuUsage'), @('GpuCharge', 'GpuUsage'), @('VentMax', 'FanMax'), @('VentMoy', 'FanAvg'),
            @('CoeurMax', 'CpuMaxCore'), @('Memoire', 'MemUsed'), @('LecturesEchange', 'PageReads'), @('DisqueActif', 'DiskActive'), @('Lecture', 'DiskRead'),
            @('Ecriture', 'DiskWrite'), @('Pilotes', 'DriverLatency'), @('MemoireVideo', 'Vram'), @('DisqueTemp', 'DriveTemp'))

# Goulots : mêmes seuils que Centre PC, recalculés ici à partir des valeurs brutes
function Seuil($v, $min) { $null -ne $v -and $v -ge $min }
function Limites($l) {
    $cpu = Nombre $l.CpuCharge; $gpu = Nombre $l.GpuCharge; $coeur = Nombre $l.CoeurMax; $mem = Nombre $l.Memoire; $lect = Nombre $l.LecturesEchange
    $disque = Nombre $l.DisqueActif; $file = Nombre $l.FileDisque; $pil = Nombre $l.Pilotes; $vram = Nombre $l.MemoireVideo
    $res = @()
    if (Seuil $gpu 95) { $res += 'gpu' }
    if ((Seuil $coeur 95) -and $(if ($null -eq $gpu) { 0 } else { $gpu }) -lt 80 -and $(if ($null -eq $cpu) { 100 } else { $cpu }) -lt 70) { $res += 'cputhread' }
    if (Seuil $cpu 90) { $res += 'cpuall' }
    if ((Seuil $lect 100) -and (Seuil $mem 85)) { $res += 'paging' }
    if (Seuil $vram 95) { $res += 'vram' }
    if ((Seuil $disque 90) -and (Seuil $file 2)) { $res += 'disk' }
    if (Seuil $pil 15) { $res += 'drivers' }
    if (Seuil (Nombre $l.DisqueTemp) 70) { $res += 'ssdhot' }
    $res
}
function Dico($jour, $act, $nom, $cle) { $a = $jour.Activities.$act; if ($a -and $a.$nom -and $null -ne $a.$nom.$cle) { [long]$a.$nom.$cle } else { 0 } }
$resultats = foreach ($g in $lignes | Group-Object Activite) {
    $act = $g.Name
    $ecarts = @()
    $nAv = [long](Agg $jAvant $act 'Samples'); $nAp = [long](Agg $jApres $act 'Samples')
    if ($nAp - $nAv -ne $g.Count) { $ecarts += "mesures : Centre PC $($nAp - $nAv), brutes $($g.Count)" }
    $secCsv = ($g.Group | ForEach-Object { Nombre $_.Secondes } | Measure-Object -Sum).Sum
    $secCpc = [double](Agg $jApres $act 'Seconds') - [double](Agg $jAvant $act 'Seconds')
    if (-not (Proche $secCpc $secCsv)) { $ecarts += "durée : Centre PC $([math]::Round($secCpc,1)) s, brutes $([math]::Round($secCsv,1)) s" }
    foreach ($c in $champs) {
        $r = Resume-Csv $g.Group $c[0]
        $av = Agg $jAvant $act $c[1]; $ap = Agg $jApres $act $c[1]
        $n = [long]$ap.N - [long]$av.N; $s = [double]$ap.Sum - [double]$av.Sum
        if ($n -ne $r.N) { $ecarts += "$($c[1]) : $n valeurs contre $($r.N)" }
        elseif ($r.N -gt 0 -and -not (Proche $s $r.Sum)) { $ecarts += "$($c[1]) : somme $s contre $($r.Sum)" }
        if ($r.N -gt 0 -and [double]$ap.Max -lt $r.Max) { $ecarts += "$($c[1]) : maximum $($ap.Max) sous la valeur brute $($r.Max)" }
        if ($r.N -gt 0 -and [long]$av.N -eq 0 -and -not (Proche $ap.Max $r.Max)) { $ecarts += "$($c[1]) : maximum $($ap.Max) contre $($r.Max)" }
    }
    $bride = @($g.Group | Where-Object { $_.CpuLimite -and (Nombre $_.CpuLimite) -lt 95 }).Count
    $brideCpc = [long](Agg $jApres $act 'CpuThrottled') - [long](Agg $jAvant $act 'CpuThrottled')
    if ($bride -ne $brideCpc) { $ecarts += "bridage processeur : Centre PC $brideCpc, brutes $bride" }
    $brideG = @($g.Group | Where-Object { $_.GpuBride -eq '1' }).Count
    $brideGCpc = [long](Agg $jApres $act 'GpuThrottled') - [long](Agg $jAvant $act 'GpuThrottled')
    if ($brideG -ne $brideGCpc) { $ecarts += "bridage carte graphique : Centre PC $brideGCpc, brutes $brideG" }
    foreach ($tache in 'updates', 'antivirus', 'indexing', 'sync') {
        $brut = @($g.Group | Where-Object { $_.ArrierePlan -and ($_.ArrierePlan.Split(',') -contains $tache) }).Count
        $cpc = (Dico $jApres $act 'Background' $tache) - (Dico $jAvant $act 'Background' $tache)
        if ($brut -ne $cpc) { $ecarts += "arrière-plan $tache : Centre PC $cpc, brutes $brut" }
    }
    foreach ($lim in 'gpu', 'cputhread', 'cpuall', 'paging', 'vram', 'disk', 'drivers', 'ssdhot') {
        $brut = @($g.Group | Where-Object { (Limites $_) -contains $lim }).Count
        $cpc = (Dico $jApres $act 'Limits' $lim) - (Dico $jAvant $act 'Limits' $lim)
        if ($brut -ne $cpc) { $ecarts += "goulot $lim : Centre PC $cpc, brutes $brut" }
    }
    foreach ($ctx in @($g.Group | Where-Object { $_.Alimentation } | Group-Object Alimentation)) {
        $cpc = (Dico $jApres $act 'Power' $ctx.Name) - (Dico $jAvant $act 'Power' $ctx.Name)
        if ($ctx.Count -ne $cpc) { $ecarts += "alimentation $($ctx.Name) : Centre PC $cpc, brutes $($ctx.Count)" }
    }
    $cpu = Resume-Csv $g.Group 'CpuTemp'
    [pscustomobject]@{ Activite = $act; Mesures = $g.Count; Duree = [math]::Round($secCsv / 60, 1)
                       CpuMoy = $(if ($cpu.N) { [math]::Round($cpu.Sum / $cpu.N, 1) } else { '—' }); CpuMax = $(if ($cpu.N) { $cpu.Max } else { '—' })
                       Statut = $(if ($ecarts.Count) { 'ÉCART' } else { 'OK' }); Details = ($ecarts -join ' ; ') }
}

# Tenue en température : chaque session close pendant l'enregistrement est recalculée ici (même méthode, code indépendant)
function Mediane($v) { $t = @($v | Sort-Object); if ($t.Count -eq 0) { return $null }; if ($t.Count % 2) { $t[[int][math]::Floor($t.Count / 2)] } else { ($t[$t.Count / 2 - 1] + $t[$t.Count / 2]) / 2 } }
$fichierPaliers = Join-Path $dossier 'paliers.csv'
$paliers = foreach ($p in $(if (Test-Path $fichierPaliers) { Get-Content $fichierPaliers -Encoding UTF8 | ConvertFrom-Csv -Delimiter ';' } else { @() })) {
    $debut = Nombre $p.Debut; $fin = Nombre $p.Fin
    $premier = ($lignes | ForEach-Object { Nombre $_.Temps } | Where-Object { $null -ne $_ } | Measure-Object -Minimum).Minimum
    if ($null -eq $premier -or $debut -lt $premier) {
        [pscustomobject]@{ Activite = $p.Activite; Palier = $p.Palier; Statut = 'non vérifiable'; Details = "session commencée avant l'enregistrement" }; continue
    }
    $pts = @($lignes | Where-Object { $_.Activite -eq $p.Activite -and (Nombre $_.Temps) -ge $debut -and (Nombre $_.Temps) -le $fin } | ForEach-Object {
        $c = Nombre $_.CpuTemp; $gt = Nombre $_.GpuTemp
        $h = if ($null -ne $c -and $null -ne $gt) { [math]::Max($c, $gt) } elseif ($null -ne $c) { $c } else { $gt }
        if ($null -ne $h) { [pscustomobject]@{ T = Nombre $_.Temps; H = $h } } })
    $t0 = $debut
    $duree = $fin - $t0
    $lisse = for ($i = 0; $i -lt $pts.Count; $i++) { $ti = $pts[$i].T; ($pts | Where-Object { $_.T -ge $ti - 30 -and $_.T -le $ti + 30 } | Measure-Object -Property H -Average).Average }
    $queue = 0; while ($queue -lt $pts.Count -and $pts[$queue].T -lt $t0 + $duree * 0.6) { $queue++ }
    $niveau = Mediane ($pts[$queue..($pts.Count - 1)] | ForEach-Object { $_.H })
    $depuis = 0; $montee = $null
    if ($lisse[0] -lt $niveau - 3) {
        $depuis = -1; for ($i = 0; $i -lt $lisse.Count; $i++) { if ($lisse[$i] -ge $niveau - 2) { $depuis = $i; break } }
        if ($depuis -lt 0) { $depuis = $queue }
        $montee = $pts[$depuis].T - $t0
    }
    $palier = Mediane ($pts[$depuis..($pts.Count - 1)] | ForEach-Object { $_.H })
    $ec = @()
    if ([math]::Abs($palier - (Nombre $p.Palier)) -gt 0.01) { $ec += "palier : Centre PC $($p.Palier) °C, recalculé $([math]::Round($palier, 2)) °C" }
    $mCpc = Nombre $p.Montee
    if (($null -eq $mCpc) -ne ($null -eq $montee) -or ($null -ne $montee -and [math]::Abs($montee - $mCpc) -gt 0.01)) { $ec += "montée : Centre PC $($p.Montee) s, recalculée $montee s" }
    [pscustomobject]@{ Activite = $p.Activite; Palier = [math]::Round($palier, 1); Statut = $(if ($ec.Count) { 'ÉCART' } else { 'OK' }); Details = ($ec -join ' ; ') }
}
$ko = @($resultats | Where-Object { $_.Statut -ne 'OK' })
$ko += @($paliers | Where-Object { $_.Statut -eq 'ÉCART' } | ForEach-Object { [pscustomobject]@{ Activite = "$($_.Activite) (palier)"; Details = $_.Details } })

# Frise : chaque point de 10 secondes recalculé à partir des mesures brutes de sa fenêtre
$dossierComportement = Join-Path $env:LOCALAPPDATA 'CentrePC\Comportement'
function Moy($rows, $champ) { $v = @($rows | ForEach-Object { Nombre $_.$champ } | Where-Object { $null -ne $_ }); if ($v.Count) { [math]::Round(($v | Measure-Object -Average).Average, 1) } else { $null } }
$frise = @()
$fenetre = @(); $precedent = $null; $premierVu = $false
foreach ($l in $lignes) {
    if ($null -eq $l.Horloge) { break }
    $h = [datetime]::ParseExact($l.Horloge, 'yyyy-MM-dd HH:mm:ss', $inv)
    if ($precedent -and ($h - $precedent).TotalSeconds -gt 30) { $fenetre = @() }
    $precedent = $h
    $fenetre += $l
    if ($l.Point -ne '1') { continue }
    # Premier point : sa fenêtre a commencé avant l'enregistrement des mesures brutes
    if (-not $premierVu) { $premierVu = $true; $fenetre = @(); continue }
    $fichier = Join-Path $dossierComportement ('frise-' + $h.ToString('yyyy-MM-dd') + '.csv')
    $ligne = if (Test-Path $fichier) { Get-Content $fichier -Encoding UTF8 | Where-Object { $_.StartsWith($h.ToString('HH:mm:ss') + ';') } | Select-Object -Last 1 }
    $ec = @()
    if (-not $ligne) { $ec += 'point absent de la frise' }
    else {
        $f = $ligne.Split(';')
        $cle = ($fenetre | Group-Object Activite | Sort-Object Count -Descending | Select-Object -First 1).Name
        $egalite = @($fenetre | Group-Object Activite | Where-Object { $_.Count -eq ($fenetre | Group-Object Activite | Measure-Object Count -Maximum).Maximum }).Count -gt 1
        if (-not $egalite -and $f[1] -ne $cle) { $ec += "activité : frise $($f[1]), brutes $cle" }
        foreach ($c in @(@(2, 'CpuTemp'), @(3, 'GpuTemp'), @(4, 'VentMoy'), @(6, 'CpuCharge'), @(7, 'GpuCharge'), @(8, 'PuissCpu'), @(9, 'PuissGpu'))) {
            $attendu = Moy $fenetre $c[1]; $lu = Nombre $f[$c[0]]
            if (($null -eq $attendu) -ne ($null -eq $lu) -or ($null -ne $attendu -and [math]::Abs($attendu - $lu) -gt 0.051)) { $ec += "$($c[1]) : frise $lu, brutes $attendu" }
        }
        $bride = @($fenetre | Where-Object { ($_.CpuLimite -and (Nombre $_.CpuLimite) -lt 95) -or $_.GpuBride -eq '1' }).Count -gt 0
        if ($bride -ne ($f[10] -eq '1')) { $ec += "bridage : frise $($f[10]), brutes $bride" }
    }
    $frise += [pscustomobject]@{ Heure = $h.ToString('HH:mm:ss'); Mesures = $fenetre.Count; Statut = $(if ($ec.Count) { 'ÉCART' } else { 'OK' }); Details = ($ec -join ' ; ') }
    $fenetre = @()
}
$ko += @($frise | Where-Object { $_.Statut -ne 'OK' } | ForEach-Object { [pscustomobject]@{ Activite = "frise $($_.Heure)"; Details = $_.Details } })

# Réponse du refroidissement : points stables, repère du repos et résistance par tranche de 200 tr/min, recalculés sur les frises
$reponse = @()
$fichierReponse = Join-Path $dossier 'reponse.csv'
if (Test-Path $fichierReponse) {
    $occupe = { param($k) $k -ne 'idle' -and $k -ne 'light' }
    $charges = @()
    foreach ($fichier in Get-ChildItem $dossierComportement -Filter 'frise-*.csv' -ErrorAction SilentlyContinue) {
        $jour = [datetime]::ParseExact($fichier.BaseName.Substring(6), 'yyyy-MM-dd', $inv)
        if (((Get-Date).Date - $jour).TotalDays -ge 60) { continue }
        $pts = @(Get-Content $fichier.FullName -Encoding UTF8 | ForEach-Object { $f = $_.Split(';'); if ($f.Count -ge 11) {
            [pscustomobject]@{ T = $jour.Add([timespan]::ParseExact($f[0], 'hh\:mm\:ss', $inv)); K = $f[1]; Cpu = Nombre $f[2]; Vent = Nombre $f[4]; P = Nombre $f[8] } } } | Sort-Object T)
        # Suites d'une même activité sans trou de plus de 30 s, fenêtres de 12 points
        $suites = @(); $suite = @()
        foreach ($p in $pts) {
            if ($suite.Count -and ($suite[-1].K -ne $p.K -or ($p.T - $suite[-1].T).TotalSeconds -gt 30)) { $suites += , $suite; $suite = @() }
            $suite += $p
        }
        if ($suite.Count) { $suites += , $suite }
        $stables = @()
        foreach ($s in $suites) {
            for ($i = 0; $i + 12 -le $s.Count; $i += 12) {
                $w = $s[$i..($i + 11)]
                if (@($w | Where-Object { $null -eq $_.Cpu -or $null -eq $_.P -or $null -eq $_.Vent }).Count) { continue }
                $mm = $w | Measure-Object Cpu -Minimum -Maximum
                if ($mm.Maximum - $mm.Minimum -gt 2) { continue }
                $stables += [pscustomobject]@{ K = $w[0].K; Cpu = Mediane ($w | ForEach-Object { $_.Cpu }); P = Mediane ($w | ForEach-Object { $_.P }); Vent = Mediane ($w | ForEach-Object { $_.Vent }) }
            }
        }
        $repos = @($stables | Where-Object { -not (& $occupe $_.K) })
        if ($repos.Count -lt 2) { continue }
        $tRef = Mediane ($repos | ForEach-Object { $_.Cpu }); $pRef = Mediane ($repos | ForEach-Object { $_.P })
        foreach ($s in $stables | Where-Object { & $occupe $_.K }) {
            $dp = $s.P - $pRef
            if ($dp -ge 15 -and $s.Cpu -gt $tRef) { $charges += [pscustomobject]@{ Tranche = [math]::Floor($s.Vent / 200) * 200; R = ($s.Cpu - $tRef) / $dp } }
        }
    }
    $attendus = @($charges | Group-Object Tranche | Where-Object { $_.Count -ge 3 } | ForEach-Object { [pscustomobject]@{ Tranche = [double]$_.Name; R = Mediane ($_.Group | ForEach-Object { $_.R }); N = $_.Count } } | Sort-Object Tranche)
    $calcules = @(Get-Content $fichierReponse -Encoding UTF8 | ConvertFrom-Csv -Delimiter ';')
    foreach ($a in $attendus) {
        $c = $calcules | Where-Object { (Nombre $_.Ventilation) -eq $a.Tranche }
        $ec = if (-not $c) { 'tranche absente chez Centre PC' } elseif ([math]::Abs((Nombre $c.Resistance) - $a.R) -gt 1e-9 -or [int]$c.Points -ne $a.N) { "Centre PC $([math]::Round((Nombre $c.Resistance), 4)) °C/W sur $($c.Points) points, recalculé $([math]::Round($a.R, 4)) sur $($a.N)" } else { '' }
        $reponse += [pscustomobject]@{ Tranche = $a.Tranche; R = [math]::Round($a.R, 3); N = $a.N; Statut = $(if ($ec) { 'ÉCART' } else { 'OK' }); Details = $ec }
    }
    foreach ($c in $calcules | Where-Object { $t = Nombre $_.Ventilation; -not ($attendus | Where-Object { $_.Tranche -eq $t }) }) {
        $reponse += [pscustomobject]@{ Tranche = $c.Ventilation; R = $c.Resistance; N = $c.Points; Statut = 'ÉCART'; Details = 'tranche en trop chez Centre PC' }
    }
}
$ko += @($reponse | Where-Object { $_.Statut -ne 'OK' } | ForEach-Object { [pscustomobject]@{ Activite = "refroidissement $($_.Tranche) tr/min"; Details = $_.Details } })

New-Item -ItemType Directory -Path $dest -Force | Out-Null
Copy-Item $csv (Join-Path $dest 'echantillons.csv') -Force
$md = New-Object System.Text.StringBuilder
[void]$md.AppendLine("# Vérification du comportement du PC — $(Get-Date -Format 'yyyy-MM-dd HH:mm')")
[void]$md.AppendLine('')
[void]$md.AppendLine("- $(@($lignes).Count) mesures brutes, $(@($resultats).Count) activités, $(@($paliers).Count) sessions de 10 minutes ou plus : $($ko.Count) écarts.")
[void]$md.AppendLine("- Contrôlé pour chaque activité : nombre de mesures, durée, nombre de valeurs, somme et maximum de chaque température, charge, vitesse de ventilation, goulot (processeur, mémoire, disque, pilotes, mémoire vidéo), temps de bridage, goulots et contexte d'alimentation.")
[void]$md.AppendLine("- Contrôlé pour chaque session close pendant l'enregistrement : palier et temps de montée, recalculés ici.")
[void]$md.AppendLine("- Contrôlé : chaque point de la frise (moyenne de 10 secondes) et la réponse du refroidissement (°C par watt selon la vitesse des ventilateurs), recalculés à partir des mesures et des frises.")
[void]$md.AppendLine('')
[void]$md.AppendLine('| Activité | Mesures | Durée (min) | Processeur moy. | Processeur max | Statut | Détails |')
[void]$md.AppendLine('|---|---|---|---|---|---|---|')
foreach ($r in $resultats) { [void]$md.AppendLine("| $($r.Activite) | $($r.Mesures) | $($r.Duree) | $($r.CpuMoy) | $($r.CpuMax) | $($r.Statut) | $($r.Details) |") }
if (@($frise).Count) {
    [void]$md.AppendLine('')
    [void]$md.AppendLine("Frise : $(@($frise).Count) points de 10 secondes recalculés, $(@($frise | Where-Object { $_.Statut -ne 'OK' }).Count) écarts.")
    foreach ($r in $frise | Where-Object { $_.Statut -ne 'OK' }) { [void]$md.AppendLine("- $($r.Heure) : $($r.Details)") }
}
if (@($reponse).Count) {
    [void]$md.AppendLine('')
    [void]$md.AppendLine('| Ventilation (tr/min) | °C par watt | Points | Statut | Détails |')
    [void]$md.AppendLine('|---|---|---|---|---|')
    foreach ($r in $reponse) { [void]$md.AppendLine("| $($r.Tranche) | $($r.R) | $($r.N) | $($r.Statut) | $($r.Details) |") }
}
if (@($paliers).Count) {
    [void]$md.AppendLine('')
    [void]$md.AppendLine('| Session | Palier (°C) | Statut | Détails |')
    [void]$md.AppendLine('|---|---|---|---|')
    foreach ($r in $paliers) { [void]$md.AppendLine("| $($r.Activite) | $($r.Palier) | $($r.Statut) | $($r.Details) |") }
}
$rapport = Join-Path $dest 'verification.md'
[IO.File]::WriteAllText($rapport, $md.ToString(), (New-Object System.Text.UTF8Encoding($true)))
Remove-Item $dossier -Recurse -Force -ErrorAction SilentlyContinue
Write-Host ""
Write-Host "  $(@($resultats).Count) activités et $(@($paliers).Count) sessions contrôlées : $($ko.Count) écarts." -ForegroundColor $(if ($ko.Count) { 'Yellow' } else { 'Green' })
foreach ($k in $ko) { Write-Host "  Écart : $($k.Activite) — $($k.Details)" }
Write-Host "`n  Rapport : $rapport" -ForegroundColor Green
exit $(if ($ko.Count) { 2 } else { 0 })
