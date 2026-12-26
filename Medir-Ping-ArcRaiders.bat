@echo off
chcp 65001 >nul
title LAGFREE - Medir Ping Real ARC Raiders NA (Desligado vs Ligado)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Medir-Ping-ArcRaiders.ps1"
echo.
pause
