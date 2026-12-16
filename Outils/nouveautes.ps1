# Nouveautés de la prochaine version : lues dans NOUVEAUTES.md (rédigé au fil des modifications), vérifiées, puis mises en forme
# pour GitHub (NOTES_VERSION.md) et pour le Microsoft Store (« Nouveautés de cette version »), en français et en anglais.
#
# Dans NOUVEAUTES.md, chaque nouveauté « - texte » est suivie de sa traduction anglaise sur la ligne suivante, en retrait :
#   - Centre PC parle aussi anglais…
#     EN: Centre PC now speaks English…
# NOTES_VERSION.md porte les deux langues, séparées par la marque « <!-- en --> » : l'application montre la partie de sa
# langue, le Store reçoit chaque partie dans sa fiche (française, anglaise).
#
# Utilisé par publier.ps1 :   . .\Outils\nouveautes.ps1
#
# Le dépôt et le Store sont publics : une nouveauté qui décrit une faille, un contournement, un chemin de fichier, une adresse
# ou un nom de machine n'est jamais publiée. Elle est retirée et signalée ; le reste est publié normalement.

$script:FichierNouveautes = Join-Path (Split-Path $PSScriptRoot -Parent) 'NOUVEAUTES.md'

$script:EnTeteNouveautes = @'
# Nouveautés de la prochaine version

Rédigé au fil des modifications. Publier.bat s'en sert pour GitHub et le Microsoft Store, retire ce qui serait sensible, puis vide la liste.
Une nouveauté par ligne, commençant par « - », écrite pour l'utilisateur : ce qui change pour lui, pas comment c'est fait.
Juste en dessous, en retrait, sa traduction anglaise (anglais américain) : « EN: … ».

'@

$script:MarqueAnglais = '<!-- en -->'

# Motifs jamais publiés (insensibles à la casse) : sécurité détaillée, secrets, chemins, adresses, noms de machine
$script:MotifsSensibles = @(
    @{ Motif = 's[ée]curit|faille|vuln[ée]rab|exploit|contourn|injection|\bCVE-|piratage|attaqu|malveillan|[ée]l[ée]vation|administrat|\bbypass|\bhack|malicious|privilege'; Raison = 'détail de sécurité' }
    @{ Motif = 'jeton|token|secret|mot de passe|password|cl[ée] priv[ée]e|private key|identifiant de connexion|credential'; Raison = 'secret ou identifiant' }
    @{ Motif = '[A-Za-z]:\\|\\\\|%[A-Z_]+%|\\Users\\|\\Utilisateurs\\|/home/|AppData'; Raison = 'chemin de fichier' }
    @{ Motif = '[\w.+-]+@[\w-]+\.[\w.]+'; Raison = 'adresse e-mail' }
    @{ Motif = '\b\d{1,3}(\.\d{1,3}){3}\b'; Raison = 'adresse réseau' }
    @{ Motif = '\bDESKTOP-[A-Z0-9]+\b|\bLAPTOP-[A-Z0-9]+\b'; Raison = 'nom de machine' }
    @{ Motif = 'https?://(?!github\.com/hardy-kevin/Centre-PC|apps\.microsoft\.com/detail/9PP71HDT2X5S)'; Raison = 'lien externe' }
)

function Get-RaisonSensible([string]$ligne) {
    foreach ($m in $script:MotifsSensibles) {
        if ($ligne -match $m.Motif) { return $m.Raison }
    }
    return $null
}

# Nouveautés en attente : lignes « - … » de NOUVEAUTES.md, chacune avec sa traduction « EN: … » (le reste est de l'explication)
# Résultat : objets { Fr ; En } (En vide si la traduction manque)
function Get-Nouveautes {
    if (-not (Test-Path $script:FichierNouveautes)) { return @() }
    $lignes = [IO.File]::ReadAllLines($script:FichierNouveautes, [Text.Encoding]::UTF8)
    $liste = New-Object Collections.Generic.List[object]
    foreach ($l in $lignes) {
        if ($l -match '^\s*-\s+\S') { $liste.Add([pscustomobject]@{ Fr = ($l -replace '^\s*-\s+', '').Trim(); En = '' }) }
        elseif ($l -match '^\s+EN\s*:\s*(\S.*)$' -and $liste.Count -gt 0) { $liste[$liste.Count - 1].En = $Matches[1].Trim() }
    }
    return [object[]]$liste.ToArray()
}

# Sépare ce qui peut être publié de ce qui doit être retiré (le français et l'anglais sont vérifiés tous les deux)
function Split-Nouveautes([object[]]$nouveautes) {
    $ok = New-Object Collections.Generic.List[object]
    $retirees = New-Object Collections.Generic.List[object]
    foreach ($n in $nouveautes) {
        # Texte seul (ancien format, ou nouveautés relues dans NOTES_VERSION.md) : sans traduction
        if ($n -is [string]) { $n = [pscustomobject]@{ Fr = $n; En = '' } }
        $raison = Get-RaisonSensible ($n.Fr + ' ' + $n.En)
        if ($raison) { $retirees.Add([pscustomobject]@{ Texte = $n.Fr; Raison = $raison }) } else { $ok.Add($n) }
    }
    # .ToArray() : Windows PowerShell 5.1 refuse @() sur une liste générique (« les types des arguments ne correspondent pas »)
    return [pscustomobject]@{
        Publiables = [object[]]$ok.ToArray()
        Retirees = [object[]]$retirees.ToArray()
        SansAnglais = [string[]]@($ok | Where-Object { -not $_.En } | ForEach-Object { $_.Fr })
    }
}

# Textes d'une langue (« fr » ou « en ») ; en anglais, seules les nouveautés traduites
function Select-Langue([object[]]$nouveautes, [string]$langue) {
    if ($langue -eq 'en') { return [string[]]@($nouveautes | Where-Object { $_.En } | ForEach-Object { $_.En }) }
    return [string[]]@($nouveautes | ForEach-Object { $_.Fr })
}

function Get-TexteParDefaut([string]$langue) { if ($langue -eq 'en') { 'Improvements and fixes.' } else { 'Améliorations et corrections.' } }

# GitHub (Markdown) : titre de version et liste à puces, gras conservé ; puis la traduction anglaise après la marque
function Format-NotesGitHub([string]$version, [object[]]$nouveautes) {
    $fr = Select-Langue $nouveautes 'fr'; if ($fr.Count -eq 0) { $fr = @(Get-TexteParDefaut 'fr') }
    $en = Select-Langue $nouveautes 'en'; if ($en.Count -eq 0) { $en = @(Get-TexteParDefaut 'en') }
    return "## Centre PC $version`n`n" + (($fr | ForEach-Object { "- $_" }) -join "`n") + "`n`n" +
           "$script:MarqueAnglais`n### English`n`n" + (($en | ForEach-Object { "- $_" }) -join "`n") + "`n"
}

# Nouveautés d'une langue relues dans NOTES_VERSION.md (reprise d'une publication)
function Read-NotesVersion([string]$fichier, [string]$langue) {
    $texte = [IO.File]::ReadAllText($fichier, [Text.Encoding]::UTF8)
    $i = $texte.IndexOf($script:MarqueAnglais)
    $partie = if ($i -lt 0) { if ($langue -eq 'en') { '' } else { $texte } }
              elseif ($langue -eq 'en') { $texte.Substring($i) } else { $texte.Substring(0, $i) }
    return [string[]]@($partie -split "`r?`n" | Where-Object { $_ -match '^\s*-\s+\S' } | ForEach-Object { ($_ -replace '^\s*-\s+', '').Trim() })
}

# Microsoft Store (texte brut, 1 500 caractères au plus) : puces « • », sans balises Markdown
function Format-NotesStore([string]$version, [string[]]$nouveautes, [string]$langue = 'fr') {
    if (-not $nouveautes -or $nouveautes.Count -eq 0) { $nouveautes = @(Get-TexteParDefaut $langue) }
    $lignes = @("Version $version") + @($nouveautes | ForEach-Object { '• ' + ($_ -replace '\*\*|__|`', '') })
    $texte = ''
    foreach ($l in $lignes) {
        $suivant = if ($texte) { "$texte`r`n$l" } else { $l }
        if ($suivant.Length -gt 1500) { break }
        $texte = $suivant
    }
    return $texte
}

# Après publication : la liste repart vide (l'en-tête explicatif est gardé)
function Clear-Nouveautes {
    [IO.File]::WriteAllText($script:FichierNouveautes, $script:EnTeteNouveautes, (New-Object Text.UTF8Encoding($false)))
}
