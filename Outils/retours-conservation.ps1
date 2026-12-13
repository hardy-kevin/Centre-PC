# Durées de conservation des copies locales des retours (dossier Retours\, sur ce PC seulement, ignoré par git).
# Les sauvegardes de la base contiennent ce que les filtres ont retiré depuis : elles ne servent qu'à revenir en
# arrière juste après une opération, puis sont supprimées.
#   - Retours\Sauvegardes\*.sql : seule la plus récente est gardée, et 7 jours au plus ;
#   - Retours\Sauvegardes\lignes-*.json : copies brutes laissées par un nettoyage interrompu, supprimées ;
#   - Retours\rapport-AAAA-MM-JJ.md : 90 jours au plus (durée annoncée aux utilisateurs). Retours\rapport.md reste.
# Utilisé par nettoyer-retours.ps1 et rapport-retours.ps1 ; lancé seul : .\Outils\retours-conservation.ps1

function Limiter-RetoursLocaux([string]$Racine) {
    $retours = Join-Path $Racine 'Retours'
    $sauvegardes = Join-Path $retours 'Sauvegardes'
    $n = 0
    if (Test-Path $sauvegardes) {
        $copies = @(Get-ChildItem $sauvegardes -File -Filter '*.sql' | Sort-Object LastWriteTime -Descending)
        $limite = (Get-Date).AddDays(-7)
        for ($i = 0; $i -lt $copies.Count; $i++) {
            if ($i -gt 0 -or $copies[$i].LastWriteTime -lt $limite) { Remove-Item -LiteralPath $copies[$i].FullName -Force; $n++ }
        }
        foreach ($f in @(Get-ChildItem $sauvegardes -File -Filter 'lignes-*.json')) { Remove-Item -LiteralPath $f.FullName -Force; $n++ }
    }
    if (Test-Path $retours) {
        $limite = (Get-Date).AddDays(-90)
        foreach ($f in @(Get-ChildItem $retours -File -Filter 'rapport-*.md')) {
            if ($f.Name -match '^rapport-\d{4}-\d{2}-\d{2}\.md$' -and $f.LastWriteTime -lt $limite) { Remove-Item -LiteralPath $f.FullName -Force; $n++ }
        }
    }
    if ($n -gt 0) { Write-Host "  Conservation : $n copie(s) locale(s) ancienne(s) des retours supprimée(s)." }
}

if ($MyInvocation.InvocationName -ne '.') { Limiter-RetoursLocaux (Split-Path $PSScriptRoot -Parent) }
