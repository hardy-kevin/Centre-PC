# Configuration unique de l'envoi automatique au Microsoft Store.
#   .\Outils\store-configurer.ps1
#
# 1. installe l'outil officiel de Microsoft « Microsoft Store Developer CLI » (msstore) ;
# 2. le relie au compte Partner Center avec l'application Microsoft Entra créée pour lui
#    (Partner Center › Paramètres du compte › Gestion des utilisateurs › Applications Microsoft Entra, rôle Gestionnaire).
#
# msstore garde ces identifiants sur ce PC. Ils ne sont jamais écrits dans le dépôt ni envoyés sur GitHub :
# ils permettent de publier sur le Store au nom de Kevin et méritent la même protection que la clé du catalogue.
$ErrorActionPreference = 'Stop'
if (-not (Get-Command msstore -ErrorAction SilentlyContinue)) {
    Write-Host "Installation de Microsoft Store Developer CLI..." -ForegroundColor Cyan
    winget install --exact --name "Microsoft Store Developer CLI" --accept-package-agreements --accept-source-agreements
    $env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')
    if (-not (Get-Command msstore -ErrorAction SilentlyContinue)) { throw "msstore introuvable : rouvrez PowerShell puis relancez ce script." }
}
Write-Host "`nIdentifiants demandés (Partner Center) : ID du locataire, ID du vendeur, ID client et secret client de l'application Entra." -ForegroundColor Cyan
& msstore reconfigure
if ($LASTEXITCODE -ne 0) { throw "Configuration refusée : vérifiez les identifiants et le rôle de l'application (Gestionnaire)." }
& msstore info
Write-Host "`nPrêt : Publier.bat enverra désormais chaque version au Store tout seul." -ForegroundColor Green
