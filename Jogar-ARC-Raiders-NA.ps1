<#
.SYNOPSIS
    Ativa o tunel WireGuard para ARC Raiders (NA), abre o jogo pela Steam,
    aguarda fechar e desativa o tunel automaticamente.
    Zero hook de processo (usa apenas o servico oficial assinado WireGuard LLC).
#>
param(
    [switch]$Split,
    [int]$AppId = 1808500
)

$ErrorActionPreference = "Stop"
$base = if ($PSScriptRoot) { $PSScriptRoot } else { (Get-Location).Path }
$wgExe = "C:\Program Files\WireGuard\wireguard.exe"
$confName = if ($Split) { "warp-arc-na-split.conf" } else { "warp-arc-raiders-NA.conf" }
$confPath = Join-Path $base "configs\$confName"
$tunnelName = [System.IO.Path]::GetFileNameWithoutExtension($confPath)
$svcName = "WireGuardTunnel`$$tunnelName"

# Garantir elevacao (Administrador)
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    $argList = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`""
    if ($Split) { $argList += " -Split" }
    Start-Process -FilePath "powershell.exe" -ArgumentList $argList -Verb RunAs
    exit 0
}

if (-not (Test-Path $wgExe)) {
    Write-Host "WireGuard oficial ainda nao esta instalado!" -ForegroundColor Red
    Write-Host "Instale primeiro: $base\downloads\wireguard-installer.exe" -ForegroundColor Yellow
    Read-Host "Pressione Enter para abrir o instalador (ou feche esta janela)"
    Start-Process -FilePath (Join-Path $base "downloads\wireguard-installer.exe")
    exit 1
}
if (-not (Test-Path $confPath)) { throw "Config nao encontrada: $confPath" }

$installedByUs = $false
function Start-LagfreeTunnel {
    $svc = Get-Service -Name $svcName -ErrorAction SilentlyContinue
    if ($svc) {
        if ($svc.Status -ne "Running") {
            Write-Host "[LAGFREE] Iniciando servico WireGuard ($tunnelName)..." -ForegroundColor Cyan
            Start-Service -Name $svcName
        }
    } else {
        Write-Host "[LAGFREE] Ativando tunel WireGuard ($tunnelName)..." -ForegroundColor Cyan
        & $wgExe /installtunnelservice $confPath | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Falha ao ativar tunel WireGuard (codigo $LASTEXITCODE)" }
        $script:installedByUs = $true
    }
}

function Stop-LagfreeTunnel {
    $svc = Get-Service -Name $svcName -ErrorAction SilentlyContinue
    if ($svc) {
        if ($script:installedByUs) {
            Write-Host "[LAGFREE] Desativando e removendo tunel temporario..." -ForegroundColor Yellow
            & $wgExe /uninstalltunnelservice $tunnelName | Out-Null
        } elseif ($svc.Status -eq "Running") {
            Write-Host "[LAGFREE] Parando servico WireGuard..." -ForegroundColor Yellow
            Stop-Service -Name $svcName -Force
        }
    }
}

try {
    Start-LagfreeTunnel
    Start-Sleep -Seconds 2

    if (-not $Split) {
        $tr = (& curl.exe -sS --max-time 6 https://1.1.1.1/cdn-cgi/trace 2>$null) -join " "
        if ($tr -match "warp=on") {
            Write-Host "[LAGFREE] Tunel ATIVO (warp=on)!" -ForegroundColor Green
        } else {
            Write-Host "[LAGFREE] Tunel iniciado. Abrindo o jogo..." -ForegroundColor Yellow
        }
    } else {
        Write-Host "[LAGFREE] Split-tunneling US-East ATIVO! (Discord/navegador/BR seguem diretos)" -ForegroundColor Green
    }

    Write-Host "[LAGFREE] Abrindo ARC Raiders pela Steam (AppID $AppId)..." -ForegroundColor Cyan
    Start-Process "steam://rungameid/$AppId"

    Write-Host "[LAGFREE] Aguardando PioneerGame.exe iniciar..." -ForegroundColor Gray
    $started = $false
    for ($i = 0; $i -lt 90; $i++) {
        if (Get-Process -Name "PioneerGame" -ErrorAction SilentlyContinue) {
            $started = $true
            break
        }
        Start-Sleep -Seconds 2
    }

    if ($started) {
        Write-Host "[LAGFREE] ARC Raiders aberto! Deixe esta janela minimizada." -ForegroundColor Green
        Write-Host "          Quando voce fechar o jogo, o tunel desliga sozinho." -ForegroundColor Gray
        while (Get-Process -Name "PioneerGame" -ErrorAction SilentlyContinue) {
            Start-Sleep -Seconds 3
        }
        Write-Host "`n[LAGFREE] ARC Raiders fechado!" -ForegroundColor Cyan
    } else {
        Write-Host "[LAGFREE] Tempo limite aguardando o jogo abrir. Desativando tunel por seguranca." -ForegroundColor Yellow
    }
} finally {
    Stop-LagfreeTunnel
    Write-Host "[LAGFREE] Internet de volta ao normal (100% direta)." -ForegroundColor Green
    Start-Sleep -Seconds 3
}
