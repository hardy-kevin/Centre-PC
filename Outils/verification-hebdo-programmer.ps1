# Programme (ou retire) la vérification hebdomadaire de Centre PC dans le Planificateur de tâches de Windows :
# chaque dimanche à partir de 17 h 30, quand le PC n'est pas utilisé depuis 10 minutes (jusqu'à 20 h 15 au plus tard),
# lance Outils\verification-hebdo.ps1 pour que la revue qualité de 20 h 36 travaille sur des tests et des écrans à jour.
# Tâche de l'utilisateur seulement (aucun droit administrateur), qui ne tourne que s'il est connecté.
# Retour à l'état initial : .\Outils\verification-hebdo-programmer.ps1 -Retirer (la tâche est supprimée, rien d'autre n'est modifié).
param([switch]$Retirer)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$nom = 'Centre PC - vérification hebdomadaire'

if ($Retirer) {
    if (Get-ScheduledTask -TaskName $nom -ErrorAction SilentlyContinue) {
        Unregister-ScheduledTask -TaskName $nom -Confirm:$false
        Write-Host "  Vérification hebdomadaire retirée du Planificateur de tâches." -ForegroundColor Green
    }
    else { Write-Host "  Aucune vérification hebdomadaire n'était programmée." -ForegroundColor Yellow }
    exit 0
}

$script = Join-Path $PSScriptRoot 'verification-hebdo.ps1'
if (-not (Test-Path $script)) { throw "Script introuvable : $script" }
$powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
$action = New-ScheduledTaskAction -Execute $powershell -Argument "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$script`"" -WorkingDirectory (Split-Path $PSScriptRoot -Parent)
$trigger = New-ScheduledTaskTrigger -Weekly -DaysOfWeek Sunday -At '17:30'
$settings = New-ScheduledTaskSettingsSet -RunOnlyIfIdle -IdleDuration (New-TimeSpan -Minutes 10) -IdleWaitTimeout (New-TimeSpan -Hours 2 -Minutes 45) `
    -DontStopOnIdleEnd -StartWhenAvailable -ExecutionTimeLimit (New-TimeSpan -Hours 2) -AllowStartIfOnBatteries:$false -MultipleInstances IgnoreNew
$principal = New-ScheduledTaskPrincipal -UserId "$env:USERDOMAIN\$env:USERNAME" -LogonType Interactive -RunLevel Limited
$existait = [bool](Get-ScheduledTask -TaskName $nom -ErrorAction SilentlyContinue)
Register-ScheduledTask -TaskName $nom -Action $action -Trigger $trigger -Settings $settings -Principal $principal `
    -Description "Tests et photographie des écrans de Centre PC avant la revue qualité du dimanche. Retirer : Outils\verification-hebdo-programmer.ps1 -Retirer" -Force | Out-Null
Write-Host ("  Vérification hebdomadaire " + $(if ($existait) { "mise à jour" } else { "programmée" }) + " : chaque dimanche dès 17 h 30, quand le PC n'est pas utilisé.") -ForegroundColor Green
Write-Host "  Pour la retirer : Atelier › « Arrêter la vérification hebdomadaire »."
