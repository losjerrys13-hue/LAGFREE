$ErrorActionPreference = "Stop"

$base = if ($PSScriptRoot) { $PSScriptRoot } else { (Get-Location).Path }
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$distDir = Join-Path $base "dist"
$stageDir = Join-Path $env:TEMP ("LAGFREE_STAGE_" + [Guid]::NewGuid().ToString("N").Substring(0, 8))
$payloadZip = Join-Path $env:TEMP ("LAGFREE_PAYLOAD_" + [Guid]::NewGuid().ToString("N").Substring(0, 8) + ".zip")
$outSetup = Join-Path $distDir "LAGFREE-Setup.exe"

if (-not (Test-Path $csc)) {
    throw "Compilador C# .NET Framework 4.x nao encontrado em: $csc"
}

Write-Host "=== 1. Compilando LAGFREE.exe atualizado ===" -ForegroundColor Cyan
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $base "build.ps1")
if ($LASTEXITCODE -ne 0) {
    throw "Falha ao compilar LAGFREE.exe"
}

Write-Host "`n=== 2. Extraindo lista publica de CIDRs AWS us-east-1 ===" -ForegroundColor Cyan
$splitConf = Join-Path $base "configs\warp-arc-na-split.conf"
$cidrsOut = Join-Path $base "configs\aws-us-east-1-cidrs.txt"
if (Test-Path $splitConf) {
    $line = Get-Content $splitConf | Where-Object { $_ -match "^AllowedIPs\s*=" } | Select-Object -First 1
    if ($line) {
        $cidrsOnly = ($line -replace "^AllowedIPs\s*=\s*", "").Trim()
        [System.IO.File]::WriteAllText($cidrsOut, $cidrsOnly, (New-Object System.Text.UTF8Encoding($false)))
        Write-Host "CIDRs publicos exportados: $cidrsOut ($((Get-Item $cidrsOut).Length) bytes)" -ForegroundColor Green
    }
}

Write-Host "`n=== 3. Montando pacote limpo (ZERO chaves privadas/dados pessoais) ===" -ForegroundColor Cyan
New-Item -ItemType Directory -Force -Path $distDir | Out-Null
New-Item -ItemType Directory -Force -Path $stageDir | Out-Null

try {
    $copyDirs = @("Netch\bin", "wgcf", "downloads", "configs")
    foreach ($d in $copyDirs) {
        New-Item -ItemType Directory -Force -Path (Join-Path $stageDir $d) | Out-Null
    }

    # Copiar somente arquivos publicos de runtime
    $publicFiles = @(
        "LAGFREE.exe",
        "GUIA-CONFIGURACAO.md",
        "Netch\bin\mihomo.exe",
        "Netch\bin\wintun.dll",
        "wgcf\wgcf.exe",
        "downloads\wireguard-installer.exe",
        "configs\aws-us-east-1-cidrs.txt"
    )

    foreach ($rel in $publicFiles) {
        $src = Join-Path $base $rel
        if (-not (Test-Path $src)) {
            throw "Arquivo obrigatorio ausente: $src"
        }
        $dst = Join-Path $stageDir $rel
        Copy-Item -Path $src -Destination $dst -Force
    }

    # Copiar desinstalador na raiz do app instalado
    $uninstSrc = Join-Path $base "installer\Uninstall-LAGFREE.ps1"
    Copy-Item -Path $uninstSrc -Destination (Join-Path $stageDir "Uninstall-LAGFREE.ps1") -Force

    # Garantir que nenhum arquivo privado entrou no stage
    $forbidden = Get-ChildItem -Path $stageDir -Recurse -File | Where-Object {
        ($_.Extension -eq ".conf") -or
        ($_.Name -eq "wgcf-account.toml") -or
        ($_.Name -eq "lagfree-config.json") -or
        ($_.Name -eq "route-cache.json") -or
        ($_.Name -eq "lagfree-error.log")
    }
    if (($forbidden) -and ($forbidden.Count -gt 0)) {
        throw "ABORTADO: arquivo privado detectado no stage: $($forbidden.FullName -join ', ')"
    }

    Write-Host "`n=== 4. Compactando payload.zip ===" -ForegroundColor Cyan
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    if (Test-Path $payloadZip) { Remove-Item $payloadZip -Force }
    [System.IO.Compression.ZipFile]::CreateFromDirectory($stageDir, $payloadZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
    $zipMb = [math]::Round((Get-Item $payloadZip).Length / 1MB, 2)
    Write-Host "Payload criado: $zipMb MB" -ForegroundColor Green

    Write-Host "`n=== 5. Compilando dist\LAGFREE-Setup.exe ===" -ForegroundColor Cyan
    $setupSrcs = @(
        (Join-Path $base "installer\SetupProgram.cs"),
        (Join-Path $base "installer\SetupForm.cs")
    )
    $icoPath = Join-Path $base "app\lagfree.ico"
    $manifestPath = Join-Path $base "installer\setup.manifest"

    $cscArgs = @(
        "/nologo",
        "/target:winexe",
        "/platform:x64",
        "/optimize+",
        "/warn:4",
        "/utf8output",
        "/out:$outSetup",
        "/win32icon:$icoPath",
        "/win32manifest:$manifestPath",
        "/resource:$payloadZip,LagFreeSetup.payload.zip",
        "/r:System.dll",
        "/r:System.Core.dll",
        "/r:System.Drawing.dll",
        "/r:System.Windows.Forms.dll",
        "/r:System.IO.Compression.dll",
        "/r:System.IO.Compression.FileSystem.dll",
        "/r:System.Web.Extensions.dll"
    )
    $cscArgs += $setupSrcs

    & $csc @cscArgs
    if ($LASTEXITCODE -ne 0) {
        throw "Falha ao compilar LAGFREE-Setup.exe (codigo $LASTEXITCODE)"
    }

    $fi = Get-Item $outSetup
    $hashSetup = (Get-FileHash -Path $outSetup -Algorithm SHA256).Hash
    $distExe = Join-Path $distDir "LAGFREE.exe"
    Copy-Item -Path (Join-Path $base "LAGFREE.exe") -Destination $distExe -Force
    $hashExe = (Get-FileHash -Path $distExe -Algorithm SHA256).Hash

    $shaTxt = "$hashSetup  LAGFREE-Setup.exe"
    [System.IO.File]::WriteAllText((Join-Path $distDir "SHA256.txt"), $shaTxt, (New-Object System.Text.UTF8Encoding($false)))

    $shaSums = "$hashExe  LAGFREE.exe`r`n$hashSetup  LAGFREE-Setup.exe`r`n"
    [System.IO.File]::WriteAllText((Join-Path $distDir "SHA256SUMS.txt"), $shaSums, (New-Object System.Text.UTF8Encoding($false)))

    $readme = @"
LAGFREE - Instalador Oficial para Amigos (Windows 10/11 64-bit)
================================================================

1. Execute LAGFREE-Setup.exe e aceite o aviso de Administrador (UAC).
   OBS: Como e um aplicativo open-source sem certificado pago, o Windows SmartScreen
   pode mostrar "O Windows protegeu o computador". Clique em "Mais informacoes" -> "Executar assim mesmo".

2. Deixe as opcoes padrao marcadas e clique em "Instalar Agora".
   - O instalador cria AUTOMATICAMENTE uma conta Cloudflare WARP gratuita e exclusiva
     para o seu PC (nenhuma chave pessoal e compartilhada).
   - O modo "Somente no Jogo (isolado)" ja vem ativado: apenas o jogo passa pelo tunel,
     enquanto Windows, navegador, Discord e downloads continuam 100% diretos.
   - Inclui 21 servidores Cloudflare WARP (3 sub-redes e 6 portas UDP), 8 regioes
     globais (NA-VA, NA-OH, NA-CA, NA-OR, EU-FRA, EU-LON, BR-SP e ASIA-JP) e suporte
     para importar servidores WireGuard customizados (.conf de ProtonVPN, Oracle Cloud
     VPS, Mullvad ou VPN propria) pelo botao "Servidores (21)".
   - Atualizacao automatica OTA via GitHub Releases com verificacao SHA-256!

3. Ao abrir o LAGFREE:
   - Seus jogos instalados serao detectados automaticamente.
   - Marque "Auto-ativar ao abrir" nos jogos que quiser otimizar sozinho.
   - Mantenha "Auto-Rota na Partida" e "Somente no Jogo (isolado)" marcados.
   - Clique em "Bandeja" e abra seu jogo normalmente!

4. Para desinstalar quando quiser:
   - Configuracoes do Windows -> Aplicativos -> LAGFREE -> Desinstalar.

Integridade SHA-256:
LAGFREE.exe       : $hashExe
LAGFREE-Setup.exe : $hashSetup
"@
    [System.IO.File]::WriteAllText((Join-Path $distDir "LEIA-ME-AMIGOS.txt"), $readme, (New-Object System.Text.UTF8Encoding($false)))

    Write-Host "`n=== Instalador criado com sucesso! ===" -ForegroundColor Green
    Write-Host "Arquivo   : $($fi.FullName)" -ForegroundColor Green
    Write-Host "Tamanho   : $([math]::Round($fi.Length / 1MB, 2)) MB" -ForegroundColor Green
    Write-Host "SHA-256   : $hashSetup" -ForegroundColor Cyan
    Write-Host "EXE Hash  : $hashExe" -ForegroundColor Cyan
    Write-Host "Checksums : $(Join-Path $distDir 'SHA256SUMS.txt')" -ForegroundColor Green
} finally {
    if (Test-Path $stageDir) { Remove-Item $stageDir -Recurse -Force -ErrorAction SilentlyContinue }
    if (Test-Path $payloadZip) { Remove-Item $payloadZip -Force -ErrorAction SilentlyContinue }
}
