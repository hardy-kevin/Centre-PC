@echo off
title Configurer l envoi au Microsoft Store
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0store-configurer.ps1"
pause
