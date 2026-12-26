@echo off
title LAGFREE - Iniciar Netch (Administrador)
set "BASE_DIR=%~dp0"
if "%BASE_DIR:~-1%"=="\" set "BASE_DIR=%BASE_DIR:~0,-1%"
powershell -NoProfile -Command "Start-Process -FilePath '%BASE_DIR%\Netch\Netch.App.exe' -WorkingDirectory '%BASE_DIR%\Netch' -Verb RunAs"
