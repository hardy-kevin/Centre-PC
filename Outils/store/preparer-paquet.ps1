# Prépare le dossier du paquet Microsoft Store (MSIX) : programme, images, manifeste rempli et noms traduits (resources.pri).
# Utilisé par GitHub (release.yml) et par Outils\tester-store.ps1 : le paquet testé est fabriqué comme celui publié.
param(
    [Parameter(Mandatory)][string]$Dossier,
    [Parameter(Mandatory)][string]$Exe,
    [Parameter(Mandatory)][string]$Identite,
    [Parameter(Mandatory)][string]$Editeur,
    [Parameter(Mandatory)][string]$NomEditeur,
    [Parameter(Mandatory)][string]$Version
)
$ErrorActionPreference = 'Stop'
$ici = $PSScriptRoot
if (Test-Path $Dossier) { Remove-Item $Dossier -Recurse -Force }
New-Item -ItemType Directory -Path (Join-Path $Dossier 'Assets') -Force | Out-Null
Copy-Item $Exe $Dossier
Copy-Item (Join-Path $ici 'Assets\*') (Join-Path $Dossier 'Assets')
Copy-Item (Join-Path $ici 'Strings') $Dossier -Recurse

$m = Get-Content (Join-Path $ici 'AppxManifest.xml') -Raw -Encoding UTF8
$m = $m.Replace('{IDENTITY}', $Identite).Replace('{PUBLISHER}', $Editeur).Replace('{PUBLISHER_NAME}', $NomEditeur).Replace('{VERSION}', $Version)
$manifeste = Join-Path $Dossier 'AppxManifest.xml'
[IO.File]::WriteAllText($manifeste, $m, (New-Object Text.UTF8Encoding($false)))

# Noms traduits (ms-resource:AppName) : resources.pri fabriqué par makepri, outil du SDK Windows
$makepri = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\makepri.exe" -ErrorAction SilentlyContinue |
    Sort-Object FullName -Descending | Select-Object -First 1
if (-not $makepri) { throw "makepri.exe introuvable (SDK Windows)." }
$config = Join-Path ([IO.Path]::GetTempPath()) "centrepc-priconfig-$PID.xml"
try {
    & $makepri.FullName createconfig /cf $config /dq en-US /pv 10.0.0 /o | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "makepri createconfig a échoué." }
    & $makepri.FullName new /pr $Dossier /cf $config /mn $manifeste /of (Join-Path $Dossier 'resources.pri') /o | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "makepri new a échoué." }
}
finally { Remove-Item $config -Force -ErrorAction SilentlyContinue }
