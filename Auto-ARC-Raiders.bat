@echo off
chcp 65001 >nul
title LAGFREE - Auto-Monitor ARC Raiders NA
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Auto-ARC-Raiders.ps1"
