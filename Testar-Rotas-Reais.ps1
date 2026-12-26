<#
.SYNOPSIS
    Testa o tunel WireGuard do Cloudflare WARP em tempo real (sem instalar nada
    e sem precisar de Administrador) comparando latencia REAL em keep-alive:
    DIRETO (seu provedor) vs WARP (via mihomo.exe em memoria).
#>
param(
    [string]$Endpoint = "",
    [int]$Requests = 5
)

$ErrorActionPreference = "Stop"
$base = if ($PSScriptRoot) { $PSScriptRoot } else { (Get-Location).Path }
$confPath = Join-Path $base "configs\warp-gaming-ipv4-otimizado.conf"
$mihomoPath = Join-Path $base "Netch\bin\mihomo.exe"

if (-not (Test-Path $confPath)) { throw "Perfil nao encontrado: $confPath" }
if (-not (Test-Path $mihomoPath)) { throw "mihomo.exe nao encontrado: $mihomoPath" }

$conf = Get-Content $confPath
$privKey = ($conf | Where-Object { $_ -match "^PrivateKey\s*=" } | Select-Object -First 1) -replace "^PrivateKey\s*=\s*", ""
$addrRaw = ($conf | Where-Object { $_ -match "^Address\s*=" } | Select-Object -First 1) -replace "^Address\s*=\s*", ""
$addrV4  = (($addrRaw -split "," | ForEach-Object { $_.Trim() } | Where-Object { $_ -match "^\d+\.\d+\.\d+\.\d+" } | Select-Object -First 1) -replace "/\d+$", "")
if (-not $addrV4) { throw "Nao foi possivel extrair endereco IPv4 de $confPath" }
$pubKey  = ($conf | Where-Object { $_ -match "^PublicKey\s*=" } | Select-Object -First 1) -replace "^PublicKey\s*=\s*", ""
if (-not $Endpoint) {
    $Endpoint = ($conf | Where-Object { $_ -match "^Endpoint\s*=" } | Select-Object -First 1) -replace "^Endpoint\s*=\s*", ""
}
$epHost, $epPort = $Endpoint -split ":"
$inv = [System.Globalization.CultureInfo]::InvariantCulture

function Test-KeepAlive($url, $proxy, $count) {
    $argsList = @("-sS", "--max-time", "8", "-w", "%{time_pretransfer}|%{time_starttransfer}\n")
    if ($proxy) { $argsList += @("-x", $proxy) }
    1..$count | ForEach-Object { $argsList += @("-o", "NUL", $url) }
    $raw = & curl.exe @argsList 2>$null
    $rtts = @()
    foreach ($line in ($raw -split "`r?`n")) {
        if ($line -match "^(\d+[.,]\d+)\|(\d+[.,]\d+)$") {
            $pre = [double]::Parse(($Matches[1] -replace ",", "."), $inv)
            $st  = [double]::Parse(($Matches[2] -replace ",", "."), $inv)
            $rtts += [math]::Round(($st - $pre) * 1000, 1)
        }
    }
    return $rtts
}

function Get-SteadyStats($rtts) {
    if ($rtts.Count -eq 0) { return [PSCustomObject]@{ Avg = "FAIL"; Jitter = "-" } }
    $steady = if ($rtts.Count -gt 1) { $rtts[1..($rtts.Count - 1)] } else { $rtts }
    $avg = [math]::Round(($steady | Measure-Object -Average).Average, 1)
    $jit = if ($steady.Count -gt 1) {
        $diffs = for ($i = 1; $i -lt $steady.Count; $i++) { [math]::Abs($steady[$i] - $steady[$i-1]) }
        [math]::Round(($diffs | Measure-Object -Average).Average, 1)
    } else { 0 }
    return [PSCustomObject]@{ Avg = $avg; Jitter = $jit }
}

$targets = @(
    @{ Name = "Sao Paulo (AWS sa-east-1)";     Url = "https://dynamodb.sa-east-1.amazonaws.com/" },
    @{ Name = "EUA Leste (AWS us-east-1)";     Url = "https://dynamodb.us-east-1.amazonaws.com/" },
    @{ Name = "Europa (AWS eu-central-1)";     Url = "https://dynamodb.eu-central-1.amazonaws.com/" }
)

$yaml = @"
mixed-port: 17891
allow-lan: false
mode: rule
log-level: warning
ipv6: false
proxies:
  - name: "WARP"
    type: wireguard
    server: $epHost
    port: $epPort
    ip: $addrV4
    private-key: "$privKey"
    public-key: "$pubKey"
    udp: true
    mtu: 1280
    remote-dns-resolve: true
    dns: [1.1.1.1, 1.0.0.1]
rules:
  - MATCH,WARP
"@

$tmp = Join-Path $base "configs\_teste_rota_tmp.yaml"
[System.IO.File]::WriteAllText($tmp, $yaml, (New-Object System.Text.UTF8Encoding($false)))

Write-Host "=== Testando rotas reais: DIRETO vs WARP ($Endpoint) ===" -ForegroundColor Cyan
$proc = Start-Process -FilePath $mihomoPath -ArgumentList "-f `"$tmp`"" -PassThru -WindowStyle Hidden
try {
    Start-Sleep -Milliseconds 1500
    if ($proc.HasExited) { throw "mihomo.exe encerrou inesperadamente (codigo $($proc.ExitCode)). Verifique $confPath." }
    $dTrace = (& curl.exe -sS --max-time 6 https://1.1.1.1/cdn-cgi/trace 2>$null) -join " "
    $wTrace = (& curl.exe -sS --max-time 8 -x socks5h://127.0.0.1:17891 https://1.1.1.1/cdn-cgi/trace 2>$null) -join " "
    $dIp = if ($dTrace -match "ip=(\S+)") { $Matches[1] } else { "?" }
    $wIp = if ($wTrace -match "ip=(\S+)") { $Matches[1] } else { "?" }
    $wOn = if ($wTrace -match "warp=(\S+)") { $Matches[1] } else { "?" }
    $wColo = if ($wTrace -match "colo=(\S+)") { $Matches[1] } else { "?" }
    Write-Host "Direto: ip=$dIp (warp=off)"
    Write-Host "WARP:   ip=$wIp (warp=$wOn, colo=$wColo)`n" -ForegroundColor Green

    $rows = foreach ($t in $targets) {
        $d = Get-SteadyStats (Test-KeepAlive $t.Url $null $Requests)
        $w = Get-SteadyStats (Test-KeepAlive $t.Url "socks5h://127.0.0.1:17891" $Requests)
        $diff = if (($d.Avg -ne "FAIL") -and ($w.Avg -ne "FAIL")) {
            $delta = [math]::Round($w.Avg - $d.Avg, 1)
            if ($delta -lt 0) { "$delta ms (MELHOR)" } else { "+$delta ms" }
        } else { "-" }
        [PSCustomObject]@{
            Regiao     = $t.Name
            DiretoMs   = "$($d.Avg) ms"
            DiretoJit  = "$($d.Jitter) ms"
            WarpMs     = "$($w.Avg) ms"
            WarpJit    = "$($w.Jitter) ms"
            Diferenca  = $diff
        }
    }
    $rows | Format-Table -AutoSize
} finally {
    if (($proc) -and (-not $proc.HasExited)) { Stop-Process -Id $proc.Id -Force }
    Remove-Item $tmp -Force -ErrorAction SilentlyContinue
}
Write-Host "Tunel temporario encerrado. Sua internet continua 100% direta." -ForegroundColor Gray
