param(
    [Parameter(Mandatory=$true)]
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version,

    [string]$Notes = "Melhorias de rotas, estabilidade e desempenho.",

    [switch]$FullInstaller
)

$ErrorActionPreference = "Stop"
$base = if ($PSScriptRoot) { $PSScriptRoot } else { (Get-Location).Path }

$pluginGh = Join-Path $env:USERPROFILE ".gemini\config\plugins\github\skills\github\scripts\gh.cmd"
$ghCmd = if (Test-Path $pluginGh) { $pluginGh } else { "gh" }

Write-Host "=== 1. Atualizando versao para $Version ===" -ForegroundColor Cyan
$updaterPath = Join-Path $base "app\AutoUpdater.cs"
$updaterTxt = [System.IO.File]::ReadAllText($updaterPath, [System.Text.Encoding]::UTF8)
$updaterTxt = [regex]::Replace($updaterTxt, 'public const string Version = "[^"]+";', ('public const string Version = "' + $Version + '";'))
[System.IO.File]::WriteAllText($updaterPath, $updaterTxt, (New-Object System.Text.UTF8Encoding($false)))

$setupPath = Join-Path $base "installer\SetupProgram.cs"
$setupTxt = [System.IO.File]::ReadAllText($setupPath, [System.Text.Encoding]::UTF8)
$setupTxt = [regex]::Replace($setupTxt, 'public const string AppVersion = "[^"]+";', ('public const string AppVersion = "' + $Version + '";'))
[System.IO.File]::WriteAllText($setupPath, $setupTxt, (New-Object System.Text.UTF8Encoding($false)))

Write-Host "`n=== 2. Compilando LAGFREE.exe e dist\LAGFREE-Setup.exe ===" -ForegroundColor Cyan
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $base "build-installer.ps1")
if ($LASTEXITCODE -ne 0) {
    throw "Falha ao compilar instalador/executavel."
}

Write-Host "`n=== 3. Executando --smoke-test e --verify-package ===" -ForegroundColor Cyan
$pSmoke = Start-Process -FilePath (Join-Path $base "LAGFREE.exe") -ArgumentList "--smoke-test" -Wait -PassThru
if ($pSmoke.ExitCode -ne 0) {
    throw "Smoke test falhou (codigo $($pSmoke.ExitCode)). Veja configs\_smoke_result.txt"
}
$pVer = Start-Process -FilePath (Join-Path $base "dist\LAGFREE-Setup.exe") -ArgumentList "--verify-package" -Wait -PassThru
if ($pVer.ExitCode -ne 0) {
    throw "Verificacao de privacidade do pacote falhou (codigo $($pVer.ExitCode))."
}

Write-Host "`n=== 4. Commit, Tag e Push para origin/main ===" -ForegroundColor Cyan
$tag = "v$Version"
& git -C $base add -A
& git -C $base commit -m "Release $tag"
if ($LASTEXITCODE -ne 0) {
    Write-Host "Aviso: nada novo para commitar (continuando com tag/release)." -ForegroundColor Yellow
}
& git -C $base tag -a $tag -m "LAGFREE $tag"
if ($LASTEXITCODE -ne 0) {
    throw "Falha ao criar tag $tag (talvez ja exista)."
}
& git -C $base push origin main
if ($LASTEXITCODE -ne 0) {
    throw "Falha no git push origin main."
}
& git -C $base push origin $tag
if ($LASTEXITCODE -ne 0) {
    throw "Falha no git push origin $tag."
}

Write-Host "`n=== 5. Publicando GitHub Release $tag ===" -ForegroundColor Cyan
$finalNotes = if ($FullInstaller) { "[FULL-INSTALLER]`n`n$Notes" } else { $Notes }
$assets = @(
    (Join-Path $base "dist\LAGFREE.exe"),
    (Join-Path $base "dist\LAGFREE-Setup.exe"),
    (Join-Path $base "dist\SHA256SUMS.txt"),
    (Join-Path $base "dist\LEIA-ME-AMIGOS.txt")
)
& $ghCmd release create $tag @assets --title "LAGFREE $tag" --notes $finalNotes
if ($LASTEXITCODE -ne 0) {
    throw "Falha ao criar release $tag no GitHub."
}

Write-Host "`n=== Release $tag publicada com sucesso! ===" -ForegroundColor Green
Write-Host "Todos os PCs com LAGFREE instalado receberao aviso OTA automaticamente." -ForegroundColor Green
