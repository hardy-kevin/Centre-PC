@echo off
setlocal
cd /d "%~dp0.."
set "LOG=%CD%\Retours\Verification\correctifs.log"
if not exist "Retours\Verification" mkdir "Retours\Verification"
echo Correctifs du %date% %time% > "%LOG%"
echo === Compilation >> "%LOG%"
dotnet build CentrePC.csproj -c Release --nologo -v q >> "%LOG%" 2>&1
echo === Tests >> "%LOG%"
dotnet test Tests\CentrePC.Tests\CentrePC.Tests.csproj -c Release --nologo >> "%LOG%" 2>&1
echo === Fin >> "%LOG%"
(goto) 2>nul & del "%~f0"
