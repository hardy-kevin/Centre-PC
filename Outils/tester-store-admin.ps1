# Lance Outils\tester-store.ps1 en administrateur (le kit de certification l'exige), avec l'identité du produit Store.
# Valeurs publiques (présentes dans chaque paquet publié) : Partner Center > Identité du produit.
$script = Join-Path $PSScriptRoot 'tester-store.ps1'
$arguments = @('-NoExit', '-ExecutionPolicy', 'Bypass', '-File', "`"$script`"",
    '-Name', 'KevinHardy.CentrePC', '-Publisher', 'CN=B3435A50-E7A3-43BB-B3BA-2BB433DA04CC', '-PublisherName', '"Kevin Hardy"')
Start-Process powershell.exe -Verb RunAs -ArgumentList $arguments -WorkingDirectory (Split-Path $PSScriptRoot -Parent)
Write-Host "Test du paquet Store lancé dans une fenêtre administrateur (accepter la demande de Windows)."
