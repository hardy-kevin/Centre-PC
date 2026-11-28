@echo off
title Installer la veille Centre PC
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0veille-installer.ps1"
pause
