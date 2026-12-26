@echo off
chcp 65001 >nul
title LAGFREE - Otimizar Endpoints Cloudflare WARP
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0otimizar-endpoints.ps1"
echo.
pause
