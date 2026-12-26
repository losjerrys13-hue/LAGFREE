param(
    [switch]$Silent
)

$ErrorActionPreference = "Continue"
$installDir = if ($PSScriptRoot) { $PSScriptRoot } else { (Get-Location).Path }

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    $argList = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`""
    if ($Silent) { $argList += " -Silent" }
    Start-Process -FilePath "powershell.exe" -ArgumentList $argList -Verb RunAs
    exit 0
}

if (-not $Silent) {
    Add-Type -AssemblyName System.Windows.Forms
    $ans = [System.Windows.Forms.MessageBox]::Show(
        "Deseja desinstalar o LAGFREE e remover seus arquivos, atalhos e configuracoes em:`n$installDir ?",
        "Desinstalar LAGFREE",
        [System.Windows.Forms.MessageBoxButtons]::YesNo,
        [System.Windows.Forms.MessageBoxIcon]::Question
    )
    if ($ans -ne [System.Windows.Forms.DialogResult]::Yes) {
        exit 0
    }
}

Write-Host "[LAGFREE] Encerrando processos em execucao..."
Get-Process -Name "LAGFREE","mihomo" -ErrorAction SilentlyContinue | ForEach-Object {
    try {
        $pPath = $_.Path
        if (($pPath) -and ($pPath.StartsWith($installDir, [System.StringComparison]::OrdinalIgnoreCase))) {
            Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue
        }
    } catch {}
}
Start-Sleep -Milliseconds 600

$wgExe = "C:\Program Files\WireGuard\wireguard.exe"
if (Test-Path $wgExe) {
    Get-Service -Name "WireGuardTunnel`$warp*" -ErrorAction SilentlyContinue | ForEach-Object {
        $tunName = $_.Name.Substring("WireGuardTunnel`$".Length)
        try {
            & $wgExe /uninstalltunnelservice $tunName | Out-Null
        } catch {}
    }
}

Write-Host "[LAGFREE] Removendo atalhos..."
$shortcuts = @(
    (Join-Path ([Environment]::GetFolderPath("Desktop")) "LAGFREE.lnk"),
    (Join-Path ([Environment]::GetFolderPath("CommonDesktopDirectory")) "LAGFREE.lnk"),
    (Join-Path $env:USERPROFILE "OneDrive\Desktop\LAGFREE.lnk")
)
foreach ($sc in $shortcuts) {
    if (($sc) -and (Test-Path $sc)) {
        Remove-Item -Path $sc -Force -ErrorAction SilentlyContinue
    }
}

$startFolders = @(
    (Join-Path ([Environment]::GetFolderPath("CommonPrograms")) "LAGFREE"),
    (Join-Path ([Environment]::GetFolderPath("Programs")) "LAGFREE")
)
foreach ($sf in $startFolders) {
    if (($sf) -and (Test-Path $sf)) {
        Remove-Item -Path $sf -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host "[LAGFREE] Removendo entrada de Programas e Recursos..."
$regKey = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\LAGFREE"
if (Test-Path $regKey) {
    Remove-Item -Path $regKey -Recurse -Force -ErrorAction SilentlyContinue
}

if (-not $Silent) {
    [System.Windows.Forms.MessageBox]::Show(
        "LAGFREE foi desinstalado com sucesso.",
        "Desinstalar LAGFREE",
        [System.Windows.Forms.MessageBoxButtons]::OK,
        [System.Windows.Forms.MessageBoxIcon]::Information
    ) | Out-Null
}

# Remover pasta em processo filho apos sair deste script
$cmd = "timeout /t 2 /nobreak >nul & rmdir /s /q `"$installDir`""
Start-Process -FilePath "cmd.exe" -ArgumentList "/c $cmd" -WindowStyle Hidden
exit 0
