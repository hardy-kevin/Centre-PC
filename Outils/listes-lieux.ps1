# Fabrique la liste des lieux qui protège les retours d'expérience et la recherche en ligne (voir Core\PlaceNames.cs) :
# une application « Nantes » ou « Mairie de Brest » dit où vit la personne.
#
#   .\Outils\listes-lieux.ps1                    télécharge les sources et regénère la liste
#   .\Outils\listes-lieux.ps1 -PopulationMin 100000   moins de villes étrangères (liste plus courte)
#
# Sources (téléchargées à chaque génération, rien n'est recopié dans le dépôt) :
#   - communes de France : geo.api.gouv.fr (données de l'Insee et de l'IGN, licence ouverte Etalab) ;
#   - villes et communes du monde d'au moins $PopulationMin habitants : Wikidata (CC0), via QLever, sous leur nom
#     anglais, français et dans les langues européennes courantes (« Milano », « München », « Sevilla », « Warszawa ») ;
#   - mots courants à retirer (« Orange », « Nice », « Bar »… sont aussi des communes) : dictionnaires anglais et français
#     de LibreOffice, plus Outils\lieux-exceptions.txt (marques et cas particuliers).
#
# Produit (seulement si le contenu a changé) :
#   - Catalogue\lieux.gz          embarqué dans Centre PC, et publié pour la mise à jour mensuelle (à signer :
#                                  .\Catalogue\signer.ps1 -Fichier lieux.gz)
#   - Serveur\lieux-donnees.js    même contenu pour le service des retours (puis : Outils\service-deployer.ps1)
#
# Format de lieux.gz (texte UTF-8 compressé) : « CentrePC-lieux 1 », « version=AAAAMMJJ », « sources=… », puis la section
# [lieux] : un lieu par ligne, en minuscules, sans accents, tout ce qui n'est ni lettre ni chiffre remplacé par une espace.
param(
    [string]$CommunesUrl = 'https://geo.api.gouv.fr/communes?fields=nom&format=json',
    [string]$WikidataApi = 'https://qlever.dev/api/wikidata',
    [int]$PopulationMin = 50000,
    [string]$DicoAnglaisUrl = 'https://raw.githubusercontent.com/LibreOffice/dictionaries/master/en/en_US.dic',
    [string]$DicoFrancaisUrl = 'https://raw.githubusercontent.com/LibreOffice/dictionaries/master/fr_FR/dictionaries/fr.dic'
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
Add-Type -AssemblyName System.IO.Compression
$racine = Split-Path $PSScriptRoot -Parent
$travail = Join-Path ([IO.Path]::GetTempPath()) "centrepc-lieux-$PID"
New-Item -ItemType Directory -Force $travail | Out-Null
$Agent = 'Mozilla/5.0 (compatible; CentrePC-listes-lieux; +https://github.com/hardy-kevin/Centre-PC)'

function Fold([string]$s) {
    $s = $s.Replace('Œ', 'OE').Replace('œ', 'oe').Replace('Æ', 'AE').Replace('æ', 'ae').Replace('ß', 'ss')
    $d = $s.Normalize([Text.NormalizationForm]::FormD)
    $sb = New-Object Text.StringBuilder
    foreach ($c in $d.ToCharArray()) {
        if ([Globalization.CharUnicodeInfo]::GetUnicodeCategory($c) -ne [Globalization.UnicodeCategory]::NonSpacingMark) { [void]$sb.Append($c) }
    }
    return $sb.ToString().ToLowerInvariant()
}
# Même forme que PlaceNames.Key : lettres et chiffres seulement, séparés par une espace
function Cle([string]$s) {
    $f = if ($s -match '^[\x00-\x7F]*$') { $s.ToLowerInvariant() } else { Fold $s }
    return ([regex]::Replace($f, '[^a-z0-9]+', ' ')).Trim()
}

function Telecharger([string]$url, [string]$nom) {
    $dest = Join-Path $travail $nom
    Write-Host "Téléchargement : $url"
    Invoke-WebRequest -Uri $url -OutFile $dest -UseBasicParsing -UserAgent $Agent -TimeoutSec 600
    return $dest
}
function Lire([string]$fichier) {
    $octets = [IO.File]::ReadAllBytes($fichier)
    try { return (New-Object Text.UTF8Encoding($false, $true)).GetString($octets) }
    catch { return [Text.Encoding]::GetEncoding(1252).GetString($octets) }
}

# ------------------------------------------------------------------ mots courants et exceptions
$courants = New-Object 'Collections.Generic.HashSet[string]'
$i = 0
foreach ($u in @($DicoAnglaisUrl, $DicoFrancaisUrl)) {
    $i++
    foreach ($l in (Lire (Telecharger $u "dico$i.dic")) -split "`r?`n") {
        $w = $l.Split('/')[0].Trim()
        if ($w -cmatch '^\p{Ll}') { [void]$courants.Add((Cle $w)) }   # minuscule initiale : nom commun
    }
}
if ($courants.Count -lt 50000) { throw "Dictionnaires anormalement courts ($($courants.Count) mots) : rien n'est écrit." }
$exceptions = New-Object 'Collections.Generic.HashSet[string]'
foreach ($l in Get-Content (Join-Path $PSScriptRoot 'lieux-exceptions.txt') -Encoding UTF8) {
    $t = $l.Trim()
    if ($t -and -not $t.StartsWith('#')) { [void]$exceptions.Add((Cle $t)) }
}

$lieux = New-Object 'Collections.Generic.HashSet[string]'
function Ajouter([string]$nom) {
    $k = Cle $nom
    if ($k.Length -lt 3 -or $k.Length -gt 80 -or $exceptions.Contains($k)) { return }
    if (-not $k.Contains(' ') -and $courants.Contains($k)) { return }   # un seul mot qui est aussi un nom commun
    [void]$lieux.Add($k)
}

# ------------------------------------------------------------------ communes de France
$communes = (Lire (Telecharger $CommunesUrl 'communes.json')) | ConvertFrom-Json
foreach ($c in $communes) { Ajouter $c.nom }
$nCommunes = $lieux.Count
Write-Host "Communes de France : $(@($communes).Count) communes, $nCommunes noms retenus"
if (@($communes).Count -lt 30000) { throw "Liste des communes anormalement courte : source changée ? Rien n'est écrit." }

# ------------------------------------------------------------------ villes du monde (Wikidata)
# Lieux habités (Q486972 : villes, communes, municipalités ; Madrid ou Bologne n'ont pas toujours la classe « ville »),
# sous leurs noms dans ces langues (alphabet latin : les autres écritures ne sont pas comparées aux lieux)
$langues = (@('en', 'mul', 'fr', 'de', 'es', 'it', 'pt', 'nl', 'pl', 'sv', 'da', 'nb', 'fi', 'cs', 'ro', 'hu', 'tr') | ForEach-Object { "`"$_`"" }) -join ', '
$q = "PREFIX wd: <http://www.wikidata.org/entity/> PREFIX wdt: <http://www.wikidata.org/prop/direct/> PREFIX rdfs: <http://www.w3.org/2000/01/rdf-schema#> " +
     "SELECT DISTINCT ?l WHERE { ?v wdt:P31/wdt:P279* wd:Q486972 . ?v wdt:P1082 ?pop . FILTER(?pop >= $PopulationMin) " +
     "?v rdfs:label ?l . FILTER(LANG(?l) IN ($langues)) }"
$dest = Join-Path $travail 'villes.tsv'
Write-Host "Wikidata (villes d'au moins $PopulationMin habitants) : interrogation de QLever..."
Invoke-WebRequest -Uri ("$WikidataApi" + '?query=' + [Uri]::EscapeDataString($q)) -Headers @{ Accept = 'text/tab-separated-values' } `
    -OutFile $dest -UseBasicParsing -UserAgent $Agent -TimeoutSec 900
$texte = Lire $dest
if (-not $texte.StartsWith('?l')) { throw "Réponse inattendue de Wikidata : $($texte.Substring(0, [Math]::Min(120, $texte.Length)))" }
$villes = 0
foreach ($l in $texte -split "`r?`n" | Select-Object -Skip 1) {
    if ($l -match '^"(.*)"@') { $villes++; Ajouter $Matches[1] }
}
Write-Host "Villes du monde : $villes noms, $($lieux.Count - $nCommunes) ajoutés"
if ($villes -lt 5000) { throw "Liste des villes anormalement courte ($villes) : source changée ? Rien n'est écrit." }

# ------------------------------------------------------------------ écriture (seulement si le contenu change)
$tri = [string[]]@($lieux); [Array]::Sort($tri, [StringComparer]::Ordinal)
$corps = "[lieux]`n" + ($tri -join "`n") + "`n"
$gz = Join-Path $racine 'Catalogue\lieux.gz'
if (Test-Path $gz) {
    $in = [IO.File]::OpenRead($gz)
    try { $ancien = (New-Object IO.StreamReader((New-Object IO.Compression.GZipStream($in, [IO.Compression.CompressionMode]::Decompress)), [Text.Encoding]::UTF8)).ReadToEnd() }
    finally { $in.Dispose() }
    $j = $ancien.IndexOf('[lieux]')
    if ($j -ge 0 -and $ancien.Substring($j) -ceq $corps) { Write-Host 'Liste inchangée : rien à écrire.'; Remove-Item $travail -Recurse -Force; exit 0 }
}
$texte = "CentrePC-lieux 1`nversion=$(Get-Date -Format 'yyyyMMdd')`nsources=geo.api.gouv.fr(licence-ouverte) wikidata(CC0)`n" + $corps
$octets = (New-Object Text.UTF8Encoding($false)).GetBytes($texte)
$ms = New-Object IO.MemoryStream
$z = New-Object IO.Compression.GZipStream($ms, [IO.Compression.CompressionLevel]::Optimal)
$z.Write($octets, 0, $octets.Length); $z.Dispose()
$compresse = $ms.ToArray()
if ($compresse.Length -gt 1MB) { throw "Liste trop volumineuse ($([math]::Round($compresse.Length / 1KB)) Ko) : augmenter -PopulationMin. Rien n'est écrit." }
[IO.File]::WriteAllBytes($gz, $compresse)
if (Test-Path "$gz.sig") { Remove-Item "$gz.sig" }   # l'ancienne signature ne correspond plus
$js = "// Fichier produit par Outils\listes-lieux.ps1 : ne pas modifier à la main.`n// Même contenu que Catalogue\lieux.gz (communes de France, grandes villes du monde), compressé puis encodé en base64.`nexport default `"" + [Convert]::ToBase64String($compresse) + "`";`n"
[IO.File]::WriteAllText((Join-Path $racine 'Serveur\lieux-donnees.js'), $js, (New-Object Text.UTF8Encoding($false)))
Remove-Item $travail -Recurse -Force
Write-Host "Lieux : $($lieux.Count) au total."
Write-Host "Écrit : Catalogue\lieux.gz ($([math]::Round($compresse.Length / 1KB)) Ko) et Serveur\lieux-donnees.js."
Write-Host 'Ensuite : signer la liste des lieux, puis déployer le service des retours.'
