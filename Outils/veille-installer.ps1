# Lance la veille Centre PC à chaque ouverture de session, sans fenêtre (icône dans la barre des tâches), et la démarre maintenant.
#   .\Outils\veille-installer.ps1            installer
#   .\Outils\veille-installer.ps1 -Retirer   ne plus la lancer au démarrage
param([switch]$Retirer)
$ErrorActionPreference = 'Stop'
$demarrage = [Environment]::GetFolderPath('Startup')
$raccourci = Join-Path $demarrage 'Centre PC - veille.lnk'
$vbs = Join-Path $PSScriptRoot 'veille.vbs'

if ($Retirer) {
    Remove-Item $raccourci -ErrorAction SilentlyContinue
    Write-Host 'La veille ne sera plus lancée au démarrage (menu de l''icône : « Quitter la veille » pour l''arrêter maintenant).' -ForegroundColor Green
    return
}

$sh = New-Object -ComObject WScript.Shell
$lnk = $sh.CreateShortcut($raccourci)
$lnk.TargetPath = Join-Path $env:WINDIR 'System32\wscript.exe'
$lnk.Arguments = "`"$vbs`""
$lnk.WorkingDirectory = $PSScriptRoot
$lnk.IconLocation = (Join-Path (Split-Path $PSScriptRoot -Parent) 'app.ico')
$lnk.Description = 'Veille Centre PC (retours, GitHub, Microsoft Store)'
$lnk.Save()
Start-Process -FilePath (Join-Path $env:WINDIR 'System32\wscript.exe') -ArgumentList "`"$vbs`""
Write-Host 'Veille installée : elle démarre avec Windows et vient de démarrer (icône Centre PC près de l''horloge).' -ForegroundColor Green
