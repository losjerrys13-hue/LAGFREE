@echo off
chcp 65001 >nul
title LAGFREE - Jogar ARC Raiders NA (Automatico)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Jogar-ARC-Raiders-NA.ps1"
