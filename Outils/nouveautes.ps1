# Nouveautés de la prochaine version : lues dans NOUVEAUTES.md (rédigé au fil des modifications), vérifiées, puis mises en forme
# pour GitHub (NOTES_VERSION.md) et pour le Microsoft Store (« Nouveautés de cette version »).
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

'@

# Motifs jamais publiés (insensibles à la casse) : sécurité détaillée, secrets, chemins, adresses, noms de machine
$script:MotifsSensibles = @(
    @{ Motif = 's[ée]curit|faille|vuln[ée]rab|exploit|contourn|injection|\bCVE-|piratage|attaqu|malveillan|[ée]l[ée]vation|administrateur'; Raison = 'détail de sécurité' }
    @{ Motif = 'jeton|token|secret|mot de passe|password|cl[ée] priv[ée]e|identifiant de connexion|credential'; Raison = 'secret ou identifiant' }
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

# Nouveautés en attente : lignes « - … » de NOUVEAUTES.md (le reste est de l'explication)
function Get-Nouveautes {
    if (-not (Test-Path $script:FichierNouveautes)) { return @() }
    $lignes = [IO.File]::ReadAllLines($script:FichierNouveautes, [Text.Encoding]::UTF8)
    return @($lignes | Where-Object { $_ -match '^\s*-\s+\S' } | ForEach-Object { ($_ -replace '^\s*-\s+', '').Trim() })
}

# Sépare ce qui peut être publié de ce qui doit être retiré
function Split-Nouveautes([string[]]$nouveautes) {
    $ok = New-Object Collections.Generic.List[string]
    $retirees = New-Object Collections.Generic.List[object]
    foreach ($n in $nouveautes) {
        $raison = Get-RaisonSensible $n
        if ($raison) { $retirees.Add([pscustomobject]@{ Texte = $n; Raison = $raison }) } else { $ok.Add($n) }
    }
    # .ToArray() : Windows PowerShell 5.1 refuse @() sur une liste générique (« les types des arguments ne correspondent pas »)
    return [pscustomobject]@{ Publiables = [string[]]$ok.ToArray(); Retirees = [object[]]$retirees.ToArray() }
}

# GitHub (Markdown) : titre de version et liste à puces, gras conservé
function Format-NotesGitHub([string]$version, [string[]]$nouveautes) {
    if (-not $nouveautes -or $nouveautes.Count -eq 0) { $nouveautes = @('Améliorations et corrections.') }
    return "## Centre PC $version`n`n" + (($nouveautes | ForEach-Object { "- $_" }) -join "`n") + "`n"
}

# Microsoft Store (texte brut, 1 500 caractères au plus) : puces « • », sans balises Markdown
function Format-NotesStore([string]$version, [string[]]$nouveautes) {
    if (-not $nouveautes -or $nouveautes.Count -eq 0) { $nouveautes = @('Améliorations et corrections.') }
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
