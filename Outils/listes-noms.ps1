# Fabrique la liste des prénoms et des noms de famille qui protège les retours d'expérience (voir Core\PersonNames.cs).
#
#   .\Outils\listes-noms.ps1            télécharge les fichiers de l'Insee et regénère les listes
#   .\Outils\listes-noms.ps1 -Dossier C:\insee     utilise des fichiers déjà téléchargés (zip ou csv/txt) dans ce dossier
#
# Sources (données ouvertes de l'Insee, licence ouverte Etalab) :
#   - Fichier des prénoms : « Liste des prénoms par sexe depuis 1900 » (prénoms donnés au moins 3 fois), publiée chaque
#     été. La page change chaque année : le script cherche la plus récente, sinon prend $PrenomsUrl.
#   - Fichier des noms (noms de famille donnés au moins 30 fois de 1891 à 2000) : fichier national, définitif.
#   - Outils\editeurs-connus.txt : marques et éditeurs à ne pas confondre avec une personne.
#   - Listes internationales (voir plus bas) : prénoms et noms américains (SSA, recensement) et du monde entier
#     (Wikidata), toutes sous licence CC0. -SansInternational : Insee seulement.
#   - Wikidata dans les autres écritures (cyrillique, grec, arabe, hébreu, écritures indiennes, chinois, japonais,
#     coréen…) : mots gardés dans leur écriture (« иван », « 김 », « 민준 »). -SansEcritures : alphabet latin seulement.
#
# Produit (seulement si le contenu a changé : pas de nouvelle version pour rien) :
#   - Catalogue\noms.gz          embarqué dans Centre PC, et publié pour la mise à jour mensuelle (à signer :
#                                 .\Catalogue\signer.ps1 -Fichier noms.gz)
#   - Serveur\noms-donnees.js    même contenu pour le service des retours (redéployer : wrangler deploy)
#
# Format de noms.gz (texte UTF-8 compressé) : une ligne d'en-tête « CentrePC-noms 1 », « version=AAAAMMJJ », puis les
# sections [prenoms], [noms], [editeurs] : un mot par ligne, en minuscules, sans accents (voir Fold plus bas) ; les mots
# des autres écritures gardent leurs lettres (signes diacritiques retirés de la même façon).
param(
    [string]$Dossier,
    [string]$PrenomsUrl = 'https://www.insee.fr/fr/statistiques/fichier/8595130/prenoms-2025-liste_csv.zip',
    [string]$NomsUrl = 'https://www.insee.fr/fr/statistiques/fichier/3536630/noms2008nat_txt.zip',
    [switch]$SansInternational,
    [switch]$SansEcritures,
    [string]$SsaUrl = 'https://www.ssa.gov/oact/babynames/names.zip',
    [string]$CensusUrl = 'https://www2.census.gov/topics/genealogy/2010surnames/names.zip',
    [string]$WikidataApi = 'https://qlever.dev/api/wikidata',   # anciennement qlever.cs.uni-freiburg.de (redirigé)
    [string]$DicoAnglaisUrl = 'https://raw.githubusercontent.com/LibreOffice/dictionaries/master/en/en_US.dic',
    [string]$DicoFrancaisUrl = 'https://raw.githubusercontent.com/LibreOffice/dictionaries/master/fr_FR/dictionaries/fr.dic',
    [int]$SsaMin = 1000,       # naissances depuis 1950
    [int]$CensusMin = 1000,    # porteurs en 2010
    [int]$WikidataMin = 10     # personnes connues de Wikidata portant ce nom
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$racine = Split-Path $PSScriptRoot -Parent
$travail = Join-Path ([IO.Path]::GetTempPath()) "centrepc-noms-$PID"
$Agent = 'Mozilla/5.0 (compatible; CentrePC-listes-noms; +https://github.com/hardy-kevin/Centre-PC)'
$sourcesInternationales = ''

New-Item -ItemType Directory -Force $travail | Out-Null

# ------------------------------------------------------------------ règles communes (identiques dans l'appli et le serveur)
# Particules et mots trop courts : jamais dans les listes, et ignorés entre un prénom et un nom (« Jean de La Fontaine »)
$Particules = @('de', 'du', 'des', 'la', 'le', 'les', 'van', 'von', 'der', 'den', 'del', 'della', 'dos', 'das', 'da', 'di', 'el', 'al', 'ben', 'bin', 'mac', 'mc', 'saint', 'sainte', 'st', 'ste')

function Fold([string]$s) {
    # Minuscules sans accents : « Éléonore » → « eleonore » ; « Œ » et « Æ » développés
    $s = $s.Replace('Œ', 'OE').Replace('œ', 'oe').Replace('Æ', 'AE').Replace('æ', 'ae').Replace('ß', 'ss')
    $d = $s.Normalize([Text.NormalizationForm]::FormD)
    $sb = New-Object Text.StringBuilder
    foreach ($c in $d.ToCharArray()) {
        if ([Globalization.CharUnicodeInfo]::GetUnicodeCategory($c) -ne [Globalization.UnicodeCategory]::NonSpacingMark) { [void]$sb.Append($c) }
    }
    # Recomposé ensuite (les syllabes coréennes, décomposées par la forme D, redeviennent un seul signe)
    # (sigma final grec ramené au sigma ordinaire, comme dans l'appli et le serveur)
    return $sb.ToString().ToLowerInvariant().Normalize([Text.NormalizationForm]::FormC).Replace([string][char]0x3C2, [string][char]0x3C3)
}

function Mots([string]$s) {
    # Mots d'au moins 3 lettres, particules retirées (« JEAN-PIERRE » → jean, pierre ; « DE LA FONTAINE » → fontaine)
    foreach ($m in [regex]::Matches((Fold $s), '[a-z]+')) {
        if ($m.Value.Length -ge 3 -and $Particules -notcontains $m.Value) { $m.Value }
    }
}

# ------------------------------------------------------------------ téléchargement
function Telecharger([string]$url) {
    $dest = Join-Path $travail ([IO.Path]::GetFileName(([Uri]$url).AbsolutePath))
    Write-Host "Téléchargement : $url"
    Invoke-WebRequest -Uri $url -OutFile $dest -UseBasicParsing -UserAgent $Agent
    return $dest
}

function Extraire([string]$fichier) {
    if ($fichier -notmatch '\.zip$') { return $fichier }
    $dir = Join-Path $travail ([IO.Path]::GetFileNameWithoutExtension($fichier))
    if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
    [IO.Compression.ZipFile]::ExtractToDirectory($fichier, $dir)
    $f = Get-ChildItem $dir -Recurse -File | Where-Object { $_.Extension -match '\.(csv|txt)$' } | Sort-Object Length -Descending | Select-Object -First 1
    if (-not $f) { throw "Aucun fichier csv ou txt dans $fichier" }
    return $f.FullName
}

function Lire([string]$fichier) {
    # UTF-8 si le fichier en est (fichiers récents), sinon l'encodage Windows habituel (fichiers anciens de l'Insee)
    $octets = [IO.File]::ReadAllBytes($fichier)
    try { return (New-Object Text.UTF8Encoding($false, $true)).GetString($octets) }
    catch { return [Text.Encoding]::GetEncoding(1252).GetString($octets) }
}

function TrouverPrenomsRecents {
    # La liste change de page chaque année : on suit les liens de la page de la source « Fichier des prénoms »
    try {
        $source = (Invoke-WebRequest -Uri 'https://www.insee.fr/fr/metadonnees/source/serie/s2236' -UseBasicParsing).Content
        $pages = [regex]::Matches($source, '/fr/statistiques/(\d{6,8})') | ForEach-Object { $_.Groups[1].Value } | Select-Object -Unique -First 12
        $meilleur = $null; $annee = 0
        foreach ($p in $pages) {
            try {
                $html = (Invoke-WebRequest -Uri "https://www.insee.fr/fr/statistiques/$p" -UseBasicParsing).Content
                foreach ($m in [regex]::Matches($html, '/fr/statistiques/fichier/\d+/prenoms-(\d{4})-liste_csv\.zip')) {
                    if ([int]$m.Groups[1].Value -gt $annee) { $annee = [int]$m.Groups[1].Value; $meilleur = "https://www.insee.fr$($m.Value)" }
                }
            } catch { }
        }
        return $meilleur
    } catch { return $null }
}

function Source([string]$motif, [string]$url, [switch]$Prenoms) {
    if ($Dossier) {
        $f = Get-ChildItem $Dossier -File | Where-Object { $_.Name -match $motif } | Select-Object -First 1
        if (-not $f) { throw "Aucun fichier « $motif » dans $Dossier" }
        return Extraire $f.FullName
    }
    if ($Prenoms) {
        $recent = TrouverPrenomsRecents
        if ($recent -and $recent -ne $url) { Write-Host "Liste des prénoms plus récente trouvée : $recent"; $url = $recent }
    }
    return Extraire (Telecharger $url)
}

# ------------------------------------------------------------------ lecture des fichiers de l'Insee
function Colonne([string[]]$lignes, [string]$motif) {
    $sep = if ($lignes[0].Contains(';')) { ';' } elseif ($lignes[0].Contains("`t")) { "`t" } else { ',' }
    $entete = $lignes[0].Split($sep) | ForEach-Object { $_.Trim('"', ' ') }
    $i = [Array]::FindIndex([string[]]$entete, [Predicate[string]] { param($h) $h -match $motif })
    if ($i -lt 0) { $i = 0 }
    return @{ Sep = $sep; Index = $i }
}

$prenoms = New-Object 'Collections.Generic.HashSet[string]'
$fichierPrenoms = Source 'prenoms.*\.(zip|csv)$' $PrenomsUrl -Prenoms
$lignes = (Lire $fichierPrenoms) -split "`r?`n" | Where-Object { $_ }
$c = Colonne $lignes '(?i)^pr[eé]nom'
foreach ($l in $lignes | Select-Object -Skip 1) {
    $v = $l.Split($c.Sep)[$c.Index].Trim('"', ' ')
    if ($v -match '^_' -or $v -match '(?i)rares') { continue }
    foreach ($m in Mots $v) { [void]$prenoms.Add($m) }
}
Write-Host "Prénoms : $($prenoms.Count) mots ($([IO.Path]::GetFileName($fichierPrenoms)))"

$noms = New-Object 'Collections.Generic.HashSet[string]'
$fichierNoms = Source 'noms.*\.(zip|txt|csv)$' $NomsUrl
$lignes = (Lire $fichierNoms) -split "`r?`n" | Where-Object { $_ }
$c = Colonne $lignes '(?i)^nom'
foreach ($l in $lignes | Select-Object -Skip 1) {
    $v = $l.Split($c.Sep)[$c.Index].Trim('"', ' ')
    if ($v -match '(?i)autres noms') { continue }
    foreach ($m in Mots $v) { [void]$noms.Add($m) }
}
Write-Host "Noms de famille : $($noms.Count) mots ($([IO.Path]::GetFileName($fichierNoms)))"
if ($prenoms.Count -lt 5000 -or $noms.Count -lt 50000) { throw "Listes anormalement courtes : format des fichiers de l'Insee changé ? Rien n'est écrit." }

# ------------------------------------------------------------------ listes internationales
# Pour reconnaître aussi les noms de personnes non français (retours venus de partout, éditeurs du monde entier).
# Sources ouvertes, téléchargées à chaque génération (rien n'est recopié dans le dépôt) :
#   - prénoms de la Social Security Administration (États-Unis, CC0), depuis 1950, assez fréquents ($SsaMin) ;
#   - noms de famille du recensement américain de 2010 (CC0), assez fréquents ($CensusMin) ;
#   - prénoms et noms de famille de Wikidata (CC0, tous pays), portés par au moins $WikidataMin personnes, via QLever.
# Les mots courants (dictionnaires anglais et français de LibreOffice) sont retirés de ces ajouts : « rose », « king »,
# « will » ou « page » ne doivent pas rendre suspect un nom de logiciel ordinaire. Les listes de l'Insee ne sont pas touchées.
function Plier([string]$s) {
    # Version rapide de Fold pour les gros fichiers : texte ASCII simplement passé en minuscules
    if ($s -match '^[\x00-\x7F]*$') { return $s.ToLowerInvariant() }
    return Fold $s
}
function AjouterMots($set, [string]$valeur) {
    foreach ($m in [regex]::Matches((Plier $valeur), '[a-z]+')) {
        if ($m.Value.Length -ge 3 -and $Particules -notcontains $m.Value) { [void]$set.Add($m.Value) }
    }
}
function DossierZip([string]$zip) {
    $dir = Join-Path $travail ([IO.Path]::GetFileNameWithoutExtension($zip) + '-tout')
    if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $dir)
    return $dir
}

function MotsCourants {
    $set = New-Object 'Collections.Generic.HashSet[string]'
    foreach ($u in @($DicoAnglaisUrl, $DicoFrancaisUrl)) {
        # Le dépôt de LibreOffice range parfois ses fichiers autrement : on essaie aussi l'emplacement voisin
        $f = $null
        foreach ($essai in @($u, ($u -replace '/dictionaries/([^/]+)$', '/$1'))) {
            try { $f = Telecharger $essai; break } catch { Write-Host "  Introuvable : $essai" }
        }
        if (-not $f) { throw "Dictionnaire introuvable ($u) : rien n'est écrit." }
        foreach ($l in (Lire $f) -split "`r?`n") {
            $w = $l.Split('/')[0].Trim()
            if ($w -cmatch '^\p{Ll}') { AjouterMots $set $w }   # minuscule initiale : nom commun (les noms propres ont une majuscule)
        }
    }
    if ($set.Count -lt 50000) { throw "Dictionnaires anormalement courts ($($set.Count) mots) : rien n'est écrit." }
    return $set
}

function PrenomsSsa {
    $comptes = New-Object 'Collections.Generic.Dictionary[string,int]'
    $dir = DossierZip (Telecharger $SsaUrl)
    foreach ($f in Get-ChildItem $dir -Filter 'yob*.txt') {
        if ([int]($f.BaseName.Substring(3)) -lt 1950) { continue }
        foreach ($l in [IO.File]::ReadLines($f.FullName)) {
            $p = $l.Split(',')
            if ($p.Count -lt 3) { continue }
            $n = 0; [void][int]::TryParse($p[2], [ref]$n)
            if ($comptes.ContainsKey($p[0])) { $comptes[$p[0]] += $n } else { $comptes[$p[0]] = $n }
        }
    }
    $set = New-Object 'Collections.Generic.HashSet[string]'
    foreach ($kv in $comptes.GetEnumerator()) { if ($kv.Value -ge $SsaMin) { AjouterMots $set $kv.Key } }
    return $set
}

function NomsCensus {
    $set = New-Object 'Collections.Generic.HashSet[string]'
    $lignes = (Lire (Extraire (Telecharger $CensusUrl))) -split "`r?`n" | Where-Object { $_ }
    $c = Colonne $lignes '(?i)^name$'
    $entete = $lignes[0].Split($c.Sep) | ForEach-Object { $_.Trim('"', ' ') }
    $iCompte = [Array]::FindIndex([string[]]$entete, [Predicate[string]] { param($h) $h -match '(?i)^count$' })
    foreach ($l in $lignes | Select-Object -Skip 1) {
        $p = $l.Split($c.Sep)
        $n = 0; if ($iCompte -ge 0) { [void][int]::TryParse($p[$iCompte].Trim('"'), [ref]$n) }
        if ($n -ge $CensusMin -and $p[$c.Index] -notmatch '(?i)all other') { AjouterMots $set $p[$c.Index].Trim('"', ' ') }
    }
    return $set
}

function NomsWikidata([string]$propriete) {
    # P735 : prénom ; P734 : nom de famille. Étiquettes anglaises ou « mul » (toutes langues), écritures latines seulement.
    $q = "PREFIX wdt: <http://www.wikidata.org/prop/direct/> PREFIX rdfs: <http://www.w3.org/2000/01/rdf-schema#> " +
         "SELECT ?l (COUNT(DISTINCT ?p) AS ?n) WHERE { ?p wdt:$propriete ?x . ?x rdfs:label ?l . FILTER(LANG(?l) = `"en`" || LANG(?l) = `"mul`") } " +
         "GROUP BY ?l HAVING (COUNT(DISTINCT ?p) >= $WikidataMin)"
    $texte = RequeteWikidata $q "wikidata-$propriete.tsv" $propriete
    $set = New-Object 'Collections.Generic.HashSet[string]'
    foreach ($l in $texte -split "`r?`n" | Select-Object -Skip 1) {
        if ($l -match '^"(.*)"@') { AjouterMots $set $Matches[1] }
    }
    return $set
}

function RequeteWikidata([string]$q, [string]$fichier, [string]$libelle) {
    $dest = Join-Path $travail $fichier
    Write-Host "Wikidata ($libelle) : interrogation de QLever..."
    # Windows PowerShell 5.1 ne suit pas les redirections 308 (service déplacé) : on les suit à la main, au plus 3 fois
    $url = "$WikidataApi" + '?query=' + [Uri]::EscapeDataString($q)
    for ($essai = 0; $essai -lt 4; $essai++) {
        try {
            Invoke-WebRequest -Uri $url -Headers @{ Accept = 'text/tab-separated-values' } -OutFile $dest -UseBasicParsing `
                -UserAgent $Agent -TimeoutSec 900
            break
        }
        catch {
            $rep = $_.Exception.Response
            $code = if ($rep) { [int]$rep.StatusCode } else { 0 }
            $vers = if ($rep) { $rep.Headers['Location'] } else { $null }
            if ($code -notin 301, 302, 303, 307, 308 -or -not $vers -or $essai -eq 3) { throw }
            $url = [Uri]::new([Uri]$url, $vers).AbsoluteUri
            Write-Host "  Service déplacé : $(([Uri]$url).GetLeftPart([UriPartial]::Path))"
        }
    }
    $texte = Lire $dest
    if (-not $texte.StartsWith('?l')) { throw "Réponse inattendue de Wikidata : $($texte.Substring(0, [Math]::Min(120, $texte.Length)))" }
    return $texte
}

# Autres écritures : mêmes règles que PersonNames.FoldWord (appli) et plierMot (serveur). Un mot d'au moins 3 lettres,
# ou tout mot chinois, japonais ou coréen (« 김 » est un nom de famille) ; les mots en alphabet latin sont déjà couverts.
function EstCjk([string]$m) { return $m -match '^[\u4E00-\u9FFF\u3400-\u4DBF\u3040-\u30FF\uAC00-\uD7AF]+$' }
function AjouterMotsEcritures($set, [string]$valeur) {
    foreach ($m in [regex]::Matches($valeur, '[\p{L}\p{M}]+')) {
        $f = Fold $m.Value
        if ($f -match '[a-z]') { continue }
        $f = $f -replace '[^\p{L}\p{M}]', ''
        if (($f.Length -ge 3 -or (EstCjk $f)) -and $f -notmatch '[\x00-\u036F]') { [void]$set.Add($f) }
    }
}
$LanguesEcritures = 'ru uk be bg sr mk kk ky tg mn el ka hy he yi ar fa ur ps hi mr ne bn pa gu ta te kn ml si th lo km my am zh ja ko'
function NomsWikidataEcritures([string]$propriete) {
    $langues = ($LanguesEcritures -split ' ' | ForEach-Object { "`"$_`"" }) -join ', '
    $q = "PREFIX wdt: <http://www.wikidata.org/prop/direct/> PREFIX rdfs: <http://www.w3.org/2000/01/rdf-schema#> " +
         "SELECT ?l (COUNT(DISTINCT ?p) AS ?n) WHERE { ?p wdt:$propriete ?x . ?x rdfs:label ?l . FILTER(LANG(?l) IN ($langues)) } " +
         "GROUP BY ?l HAVING (COUNT(DISTINCT ?p) >= $WikidataMin)"
    $texte = RequeteWikidata $q "wikidata-$propriete-ecritures.tsv" "$propriete, autres écritures"
    $set = New-Object 'Collections.Generic.HashSet[string]'
    foreach ($l in $texte -split "`r?`n" | Select-Object -Skip 1) {
        if ($l -match '^"(.*)"@') { AjouterMotsEcritures $set $Matches[1] }
    }
    return $set
}

if (-not $SansInternational) {
    $courants = MotsCourants
    # Wikidata (tous pays) est indispensable ; les listes américaines sont un plus : un site qui refuse le
    # téléchargement automatique (la SSA le fait parfois) est signalé et passé, sans jamais contourner son refus.
    $sources = @(
        @{ Nom = 'prénoms Wikidata'; Code = 'wikidata'; Lire = { NomsWikidata 'P735' }; Cible = $prenoms; Min = 5000; Requise = $true }
        @{ Nom = 'noms Wikidata'; Code = 'wikidata'; Lire = { NomsWikidata 'P734' }; Cible = $noms; Min = 10000; Requise = $true }
        @{ Nom = 'noms du recensement américain'; Code = 'census.gov'; Lire = { NomsCensus }; Cible = $noms; Min = 20000; Requise = $false }
        @{ Nom = 'prénoms SSA'; Code = 'ssa.gov'; Lire = { PrenomsSsa }; Cible = $prenoms; Min = 5000; Requise = $false }
    )
    # Autres écritures : un plus (une liste trop volumineuse ou indisponible n'empêche pas le reste)
    if (-not $SansEcritures) {
        $sources += @(
            @{ Nom = 'prénoms Wikidata (autres écritures)'; Code = 'wikidata'; Lire = { NomsWikidataEcritures 'P735' }; Cible = $prenoms; Min = 2000; Requise = $false }
            @{ Nom = 'noms Wikidata (autres écritures)'; Code = 'wikidata'; Lire = { NomsWikidataEcritures 'P734' }; Cible = $noms; Min = 2000; Requise = $false }
        )
    }
    $utilisees = New-Object 'Collections.Generic.List[string]'
    foreach ($s in $sources) {
        $liste = $null
        $bloc = $s.Lire
        try { $liste = @(& $bloc) }
        catch {
            if ($s.Requise) { throw "Source « $($s.Nom) » indisponible : $($_.Exception.Message) Rien n'est écrit." }
            Write-Host "  Source « $($s.Nom) » indisponible, passée : $($_.Exception.Message.Split("`n")[0])" -ForegroundColor Yellow
            continue
        }
        if ($liste.Count -lt $s.Min) {
            if ($s.Requise) { throw "Liste « $($s.Nom) » anormalement courte ($($liste.Count)) : source changée ? Rien n'est écrit." }
            Write-Host "  Liste « $($s.Nom) » anormalement courte ($($liste.Count)), passée." -ForegroundColor Yellow
            continue
        }
        $avant = $s.Cible.Count
        foreach ($m in $liste) { if (-not $courants.Contains($m)) { [void]$s.Cible.Add($m) } }
        Write-Host ("{0} : {1} mots, {2} ajoutés" -f $s.Nom, $liste.Count, ($s.Cible.Count - $avant))
        if (-not $utilisees.Contains($s.Code)) { $utilisees.Add($s.Code) }
    }
    $sourcesInternationales = ($utilisees | ForEach-Object { "$_(CC0)" }) -join ' '
}

$editeurs = New-Object 'Collections.Generic.HashSet[string]'
foreach ($l in Get-Content (Join-Path $PSScriptRoot 'editeurs-connus.txt') -Encoding UTF8) {
    $t = $l.Trim()
    if ($t -and -not $t.StartsWith('#')) { [void]$editeurs.Add((Fold $t)) }
}

# ------------------------------------------------------------------ écriture (seulement si le contenu change)
function Trie($set) { $a = [string[]]@($set); [Array]::Sort($a, [StringComparer]::Ordinal); return $a }
$corps = "[prenoms]`n" + ((Trie $prenoms) -join "`n") + "`n[noms]`n" + ((Trie $noms) -join "`n") + "`n[editeurs]`n" + ((Trie $editeurs) -join "`n") + "`n"

$gz = Join-Path $racine 'Catalogue\noms.gz'
function Decompresser([string]$f) {
    $in = [IO.File]::OpenRead($f)
    try { $z = New-Object IO.Compression.GZipStream($in, [IO.Compression.CompressionMode]::Decompress); return (New-Object IO.StreamReader($z, [Text.Encoding]::UTF8)).ReadToEnd() }
    finally { $in.Dispose() }
}
if (Test-Path $gz) {
    $ancien = Decompresser $gz
    $i = $ancien.IndexOf('[prenoms]')
    if ($i -ge 0 -and $ancien.Substring($i) -ceq $corps) { Write-Host 'Listes inchangées : rien à écrire.'; Remove-Item $travail -Recurse -Force; exit 0 }
}

$texte = "CentrePC-noms 1`nversion=$(Get-Date -Format 'yyyyMMdd')`nsources=$([IO.Path]::GetFileName($fichierPrenoms)) $([IO.Path]::GetFileName($fichierNoms)) $sourcesInternationales`n" + $corps
$octets = (New-Object Text.UTF8Encoding($false)).GetBytes($texte)
$ms = New-Object IO.MemoryStream
$z = New-Object IO.Compression.GZipStream($ms, [IO.Compression.CompressionLevel]::Optimal)
$z.Write($octets, 0, $octets.Length); $z.Dispose()
$compresse = $ms.ToArray()
# Le service des retours embarque la liste : le Worker gratuit de Cloudflare est limité à 3 Mo compressés au total
if ($compresse.Length -gt 2MB) { throw "Liste trop volumineuse ($([math]::Round($compresse.Length / 1KB)) Ko compressés) : augmenter les seuils (-SsaMin, -CensusMin, -WikidataMin). Rien n'est écrit." }
[IO.File]::WriteAllBytes($gz, $compresse)
# La signature précédente ne correspond plus : supprimée pour ne pas publier un couple incohérent
if (Test-Path "$gz.sig") { Remove-Item "$gz.sig" }

$js = "// Fichier produit par Outils\listes-noms.ps1 : ne pas modifier à la main.`n// Même contenu que Catalogue\noms.gz (prénoms et noms de l'Insee, éditeurs connus), compressé puis encodé en base64.`nexport default `"" + [Convert]::ToBase64String($compresse) + "`";`n"
[IO.File]::WriteAllText((Join-Path $racine 'Serveur\noms-donnees.js'), $js, (New-Object Text.UTF8Encoding($false)))

Remove-Item $travail -Recurse -Force
Write-Host "Prénoms : $($prenoms.Count) mots, noms : $($noms.Count) mots au total."
Write-Host "Écrit : Catalogue\noms.gz ($([math]::Round($compresse.Length / 1KB)) Ko) et Serveur\noms-donnees.js."
Write-Host 'Ensuite : .\Catalogue\signer.ps1 -Fichier noms.gz, puis redéployer le service des retours (cd Serveur ; wrangler deploy).'
