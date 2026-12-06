@echo off
cd /d "%~dp0.."
set LOG=%~dp0verification.log
echo === Verification %DATE% %TIME% > "%LOG%"
dotnet build CentrePC.csproj -c Release -nologo -v q >> "%LOG%" 2>&1
echo build=%ERRORLEVEL% >> "%LOG%"
dotnet test Tests\CentrePC.Tests\CentrePC.Tests.csproj -c Release -nologo >> "%LOG%" 2>&1
echo tests=%ERRORLEVEL% >> "%LOG%"
echo === Fin >> "%LOG%"
(goto) 2>nul & del "%~f0"
