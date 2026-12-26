<#
.SYNOPSIS
    Monitora silenciosamente o processo PioneerGame.exe (consulta read-only do Windows,
    zero hook, 100% seguro contra EAC/Elytra).
    Abriu ARC Raiders -> ativa o tunel WireGuard automaticamente.
    Fechou ARC Raiders -> desativa o tunel automaticamente.
#>
param(
    [switch]$Completo,
    [int]$IntervaloSeg = 3
)

$ErrorActionPreference = "Stop"
$base = if ($PSScriptRoot) { $PSScriptRoot } else { (Get-Location).Path }
$wgExe = "C:\Program Files\WireGuard\wireguard.exe"
$confName = if ($Completo) { "warp-arc-raiders-NA.conf" } else { "warp-arc-na-split.conf" }
$confPath = Join-Path $base "configs\$confName"
$tunnelName = [System.IO.Path]::GetFileNameWithoutExtension($confPath)
$svcName = "WireGuardTunnel`$$tunnelName"

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    $argList = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`""
    if ($Completo) { $argList += " -Completo" }
    Start-Process -FilePath "powershell.exe" -ArgumentList $argList -Verb RunAs
    exit 0
}

if (-not (Test-Path $wgExe)) {
    Write-Host "WireGuard oficial ainda nao esta instalado!" -ForegroundColor Red
    Write-Host "Instale primeiro: $base\downloads\wireguard-installer.exe" -ForegroundColor Yellow
    pause
    exit 1
}
if (-not (Test-Path $confPath)) { throw "Config nao encontrada: $confPath" }

$active = $false
$installedByUs = $false

function Set-TunnelState([bool]$on) {
    $svc = Get-Service -Name $svcName -ErrorAction SilentlyContinue
    if ($on) {
        if ($svc) {
            if ($svc.Status -ne "Running") { Start-Service -Name $svcName }
        } else {
            & $wgExe /installtunnelservice $confPath | Out-Null
            if ($LASTEXITCODE -eq 0) { $script:installedByUs = $true }
        }
        $script:active = $true
        Write-Host "[$(Get-Date -Format 'HH:mm:ss')] ARC Raiders detectado -> WireGuard ATIVADO ($confName)" -ForegroundColor Green
    } else {
        if ($svc) {
            if ($script:installedByUs) {
                & $wgExe /uninstalltunnelservice $tunnelName | Out-Null
                $script:installedByUs = $false
            } elseif ($svc.Status -eq "Running") {
                Stop-Service -Name $svcName -Force
            }
        }
        $script:active = $false
        Write-Host "[$(Get-Date -Format 'HH:mm:ss')] ARC Raiders fechado -> WireGuard DESATIVADO (internet direta)" -ForegroundColor Yellow
    }
}

Write-Host "============================================================" -ForegroundColor Cyan
Write-Host "  LAGFREE Auto-Monitor ARC Raiders NA" -ForegroundColor Cyan
Write-Host "  Config: $confName" -ForegroundColor Cyan
Write-Host "  Aguardando voce abrir o ARC Raiders (Ctrl+C para encerrar)" -ForegroundColor Gray
Write-Host "============================================================`n" -ForegroundColor Cyan

try {
    while ($true) {
        $running = [bool](Get-Process -Name "PioneerGame" -ErrorAction SilentlyContinue)
        if (($running) -and (-not $active)) {
            Set-TunnelState $true
        } elseif ((-not $running) -and ($active)) {
            Set-TunnelState $false
        }
        Start-Sleep -Seconds $IntervaloSeg
    }
} finally {
    if ($active) {
        Set-TunnelState $false
    }
}
