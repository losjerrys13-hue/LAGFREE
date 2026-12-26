<#
.SYNOPSIS
    Testa endpoints Cloudflare WARP (ICMP ping, jitter e perda) e atualiza
    os perfis WireGuard em configs\ (relativo a pasta do projeto LAGFREE).
#>
param(
    [int]$Count = 6,
    [int]$Port = 2408
)

$ErrorActionPreference = "Stop"
$base = if ($PSScriptRoot) { $PSScriptRoot } else { (Get-Location).Path }
$profilePath = Join-Path $base "wgcf\wgcf-profile.conf"
$configsDir = Join-Path $base "configs"

if (-not (Test-Path $profilePath)) {
    throw "Perfil base nao encontrado em: $profilePath. Execute wgcf generate primeiro."
}

New-Item -ItemType Directory -Force -Path $configsDir | Out-Null

# Ler valores do wgcf-profile.conf
$raw = Get-Content $profilePath
$privKey = ($raw | Where-Object { $_ -match "^PrivateKey\s*=" } | Select-Object -First 1) -replace "^PrivateKey\s*=\s*", ""
$addrAll = ($raw | Where-Object { $_ -match "^Address\s*=" } | Select-Object -First 1) -replace "^Address\s*=\s*", ""
$addrV4  = ($addrAll -split "," | ForEach-Object { $_.Trim() } | Where-Object { $_ -match "^\d+\.\d+\.\d+\.\d+/" } | Select-Object -First 1)
$pubKey  = ($raw | Where-Object { $_ -match "^PublicKey\s*=" } | Select-Object -First 1) -replace "^PublicKey\s*=\s*", ""

if ((-not $privKey) -or (-not $pubKey) -or (-not $addrV4)) {
    throw "Nao foi possivel extrair PrivateKey/PublicKey/Address de $profilePath"
}

Write-Host "=== Trace Cloudflare atual ===" -ForegroundColor Cyan
try {
    $trace = curl.exe -sS --max-time 5 https://1.1.1.1/cdn-cgi/trace
    $trace | Where-Object { $_ -match "^(ip|colo|loc|warp)=" } | ForEach-Object { Write-Host "  $_" }
} catch {
    Write-Host "  Nao foi possivel obter trace." -ForegroundColor Yellow
}

$endpoints = @(
    "162.159.192.1",
    "162.159.192.2",
    "162.159.192.3",
    "162.159.192.4",
    "162.159.192.5",
    "162.159.192.6",
    "162.159.193.1",
    "162.159.193.2",
    "162.159.193.10",
    "162.159.195.1",
    "162.159.195.2",
    "162.159.195.10",
    "188.114.96.1",
    "188.114.96.2",
    "188.114.97.1",
    "188.114.98.1",
    "188.114.99.1"
)

Write-Host "`n=== Testando $($endpoints.Count) endpoints Cloudflare WARP ($Count pings cada) ===" -ForegroundColor Cyan

$jobs = foreach ($ip in $endpoints) {
    Start-Job -ArgumentList $ip, $Count -ScriptBlock {
        param($target, $n)
        $out = & ping.exe -n $n -w 1000 $target 2>&1
        $times = @()
        foreach ($line in $out) {
            if ($line -match "[=<](\d+)\s*ms") {
                $times += [int]$Matches[1]
            }
        }
        $recv = $times.Count
        $loss = [math]::Round((($n - $recv) / $n) * 100, 1)
        if ($recv -gt 0) {
            $avg = [math]::Round(($times | Measure-Object -Average).Average, 2)
            $min = ($times | Measure-Object -Minimum).Minimum
            $max = ($times | Measure-Object -Maximum).Maximum
            $jitter = if ($recv -gt 1) {
                $diffs = for ($i = 1; $i -lt $recv; $i++) { [math]::Abs($times[$i] - $times[$i-1]) }
                [math]::Round(($diffs | Measure-Object -Average).Average, 2)
            } else { 0 }
            [PSCustomObject]@{ IP = $target; AvgMs = $avg; MinMs = $min; MaxMs = $max; JitterMs = $jitter; LossPct = $loss }
        } else {
            [PSCustomObject]@{ IP = $target; AvgMs = 9999; MinMs = 9999; MaxMs = 9999; JitterMs = 9999; LossPct = 100 }
        }
    }
}

$results = $jobs | Wait-Job | Receive-Job
$jobs | Remove-Job

$sorted = $results | Sort-Object LossPct, AvgMs, JitterMs
$sorted | Select-Object IP, AvgMs, MinMs, MaxMs, JitterMs, LossPct | Format-Table -AutoSize

$best = $sorted | Where-Object { $_.LossPct -lt 100 } | Select-Object -First 1
if (-not $best) {
    Write-Host "Nenhum endpoint respondeu a ICMP. Mantendo engage.cloudflareclient.com:$Port" -ForegroundColor Yellow
    $bestEndpoint = "engage.cloudflareclient.com:$Port"
} else {
    $bestEndpoint = "$($best.IP):$Port"
    Write-Host "Melhor endpoint encontrado: $bestEndpoint (avg=$($best.AvgMs)ms, jitter=$($best.JitterMs)ms, loss=$($best.LossPct)%)" -ForegroundColor Green
}

# 1) Perfil IPv4 otimizado (recomendado para jogos no Brasil - evita rotas IPv6 ruins)
$confIPv4 = @"
[Interface]
PrivateKey = $privKey
Address = $addrV4
DNS = 1.1.1.1, 1.0.0.1
MTU = 1280

[Peer]
PublicKey = $pubKey
AllowedIPs = 0.0.0.0/0
Endpoint = $bestEndpoint
PersistentKeepalive = 25
"@

# 2) Perfil Dual-Stack (IPv4 + IPv6)
$confDual = @"
[Interface]
PrivateKey = $privKey
Address = $addrAll
DNS = 1.1.1.1, 1.0.0.1, 2606:4700:4700::1111, 2606:4700:4700::1001
MTU = 1280

[Peer]
PublicKey = $pubKey
AllowedIPs = 0.0.0.0/0, ::/0
Endpoint = $bestEndpoint
PersistentKeepalive = 25
"@

# 3) Perfil Fallback via Dominio Anycast (caso algum IP pare de responder)
$confAnycast = @"
[Interface]
PrivateKey = $privKey
Address = $addrV4
DNS = 1.1.1.1, 1.0.0.1
MTU = 1280

[Peer]
PublicKey = $pubKey
AllowedIPs = 0.0.0.0/0
Endpoint = engage.cloudflareclient.com:$Port
PersistentKeepalive = 25
"@

$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText((Join-Path $configsDir "warp-gaming-ipv4-otimizado.conf"), $confIPv4, $utf8NoBom)
[System.IO.File]::WriteAllText((Join-Path $configsDir "warp-gaming-dualstack.conf"), $confDual, $utf8NoBom)
[System.IO.File]::WriteAllText((Join-Path $configsDir "warp-gaming-anycast-fallback.conf"), $confAnycast, $utf8NoBom)

# Salvar log do benchmark
$sorted | Export-Csv -Path (Join-Path $configsDir "ultimo-benchmark.csv") -NoTypeInformation -Encoding UTF8

Write-Host "`nPerfis atualizados em $configsDir :" -ForegroundColor Green
Write-Host "  - warp-gaming-ipv4-otimizado.conf  (RECOMENDADO)"
Write-Host "  - warp-gaming-dualstack.conf"
Write-Host "  - warp-gaming-anycast-fallback.conf"
