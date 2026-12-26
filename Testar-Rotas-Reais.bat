@echo off
chcp 65001 >nul
title LAGFREE - Testar Rotas Reais (Direto vs WARP)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Testar-Rotas-Reais.ps1"
echo.
pause
