<#
.SYNOPSIS
    Medidor pratico de ping real para ARC Raiders (NA):
    - Mostra se o WireGuard esta ativo agora e qual IP de saida esta sendo usado.
    - Se o ARC Raiders (PioneerGame.exe) estiver aberto em partida, mostra os IPs remotos
      detectados (consulta read-only do Windows, 100% segura com anti-cheat EAC/Elytra)
      e testa ping ICMP direto.
    - Sempre executa um comparativo real de 20 amostras: DESLIGADO vs LIGADO
      usando o perfil warp-arc-raiders-NA.conf em memoria (sem alterar sua internet).
#>
param(
    [int]$Amostras = 20
)

$ErrorActionPreference = "Stop"
$base = if ($PSScriptRoot) { $PSScriptRoot } else { (Get-Location).Path }
$confPath = Join-Path $base "configs\warp-arc-raiders-NA.conf"
$mihomoPath = Join-Path $base "Netch\bin\mihomo.exe"
$inv = [System.Globalization.CultureInfo]::InvariantCulture

if (-not (Test-Path $confPath)) { throw "Config nao encontrada: $confPath" }
if (-not (Test-Path $mihomoPath)) { throw "mihomo.exe nao encontrado: $mihomoPath" }

$conf = Get-Content $confPath
$privKey = ($conf | Where-Object { $_ -match "^PrivateKey\s*=" } | Select-Object -First 1) -replace "^PrivateKey\s*=\s*", ""
$addrRaw = ($conf | Where-Object { $_ -match "^Address\s*=" } | Select-Object -First 1) -replace "^Address\s*=\s*", ""
$addrV4  = (($addrRaw -split "," | ForEach-Object { $_.Trim() } | Where-Object { $_ -match "^\d+\.\d+\.\d+\.\d+" } | Select-Object -First 1) -replace "/\d+$", "")
if (-not $addrV4) { throw "Nao foi possivel extrair endereco IPv4 de $confPath" }
$pubKey  = ($conf | Where-Object { $_ -match "^PublicKey\s*=" } | Select-Object -First 1) -replace "^PublicKey\s*=\s*", ""
$endpoint = ($conf | Where-Object { $_ -match "^Endpoint\s*=" } | Select-Object -First 1) -replace "^Endpoint\s*=\s*", ""
$epHost, $epPort = $endpoint -split ":"

Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host "  LAGFREE - Teste Real ARC Raiders NA ($endpoint)" -ForegroundColor Cyan
Write-Host "==========================================================`n" -ForegroundColor Cyan

# 1) Status atual da conexao
$trace = (& curl.exe -sS --max-time 6 https://1.1.1.1/cdn-cgi/trace 2>$null) -join " "
$curIp = if ($trace -match "ip=(\S+)") { $Matches[1] } else { "?" }
$curWarp = if ($trace -match "warp=(\S+)") { $Matches[1] } else { "?" }
Write-Host "[1] Status atual do seu Windows: ip=$curIp | warp=$curWarp" -ForegroundColor Yellow

# 2) Se ARC Raiders estiver aberto, mostrar conexoes ativas (read-only)
$gameProcs = Get-Process -Name "PioneerGame" -ErrorAction SilentlyContinue
if ($gameProcs) {
    Write-Host "`n[2] ARC Raiders DETECTADO (PID: $(($gameProcs.Id) -join ', '))" -ForegroundColor Green
    $pids = $gameProcs.Id
    $tcp = Get-NetTCPConnection -ErrorAction SilentlyContinue |
        Where-Object { ($pids -contains $_.OwningProcess) -and ($_.RemoteAddress -notmatch "^(0\.0\.0\.0|::|127\.|10\.|192\.168\.|172\.(1[6-9]|2\d|3[01])\.)") } |
        Select-Object -ExpandProperty RemoteAddress -Unique
    $udp = Get-NetUDPEndpoint -ErrorAction SilentlyContinue |
        Where-Object { ($pids -contains $_.OwningProcess) -and ($_.LocalAddress -notmatch "^(127\.|::1)") } |
        Select-Object LocalAddress, LocalPort
    if ($tcp) {
        Write-Host "    IPs TCP remotos do jogo: $($tcp -join ', ')"
        foreach ($ip in ($tcp | Select-Object -First 4)) {
            $pOut = & ping.exe -n 4 -w 1000 $ip 2>&1
            $ms = @()
            foreach ($l in $pOut) { if ($l -match "[=<](\d+)\s*ms") { $ms += [int]$Matches[1] } }
            if ($ms.Count -gt 0) {
                $mAvg = [math]::Round(($ms | Measure-Object -Average).Average, 1)
                Write-Host "      -> Ping $ip : avg=${mAvg}ms (min=$($($ms|Measure-Object -Minimum).Minimum)ms, max=$($($ms|Measure-Object -Maximum).Maximum)ms)" -ForegroundColor Cyan
            } else {
                Write-Host "      -> $ip : ICMP bloqueado pelo firewall do servidor (normal em AWS)." -ForegroundColor Gray
            }
        }
    } else {
        Write-Host "    Nenhuma conexao TCP externa ativa no momento (entre em uma partida)." -ForegroundColor Gray
    }
    if ($udp) {
        Write-Host "    Sockets UDP abertos pelo jogo: $(($udp | ForEach-Object { "$($_.LocalAddress):$($_.LocalPort)" }) -join ', ')"
    }
} else {
    Write-Host "`n[2] ARC Raiders nao esta aberto agora (pulando deteccao de IP da partida)." -ForegroundColor Gray
}

# 3) Teste estatistico DESLIGADO vs LIGADO
if ($curWarp -eq "on") {
    Write-Host "`n[!] ATENCAO: seu WireGuard/WARP ja esta LIGADO no Windows!" -ForegroundColor Red
    Write-Host "    Para comparar DESLIGADO vs LIGADO corretamente, clique em DESATIVAR no WireGuard e rode este teste novamente." -ForegroundColor Yellow
    exit 0
}

function Run-Samples($url, $proxy, $count) {
    $n = $count + 1
    $argsList = @("-sS", "--max-time", "8", "-w", "%{time_pretransfer}|%{time_starttransfer}|%{http_code}\n")
    if ($proxy) { $argsList += @("-x", $proxy) }
    1..$n | ForEach-Object { $argsList += @("-o", "NUL", $url) }
    $raw = & curl.exe @argsList 2>$null
    $rtts = @()
    foreach ($line in ($raw -split "`r?`n")) {
        if (($line -match "^(\d+[.,]\d+)\|(\d+[.,]\d+)\|(\d+)$") -and ([int]$Matches[3] -gt 0)) {
            $pre = [double]::Parse(($Matches[1] -replace ",", "."), $inv)
            $st  = [double]::Parse(($Matches[2] -replace ",", "."), $inv)
            $rtts += [math]::Round(($st - $pre) * 1000, 1)
        }
    }
    $s = if ($rtts.Count -gt 1) { $rtts[1..($rtts.Count - 1)] } else { @() }
    if ($s.Count -eq 0) { return [PSCustomObject]@{ Avg=9999; Min=9999; Max=9999; P95=9999; Jit=9999; Loss=100 } }
    $sorted = $s | Sort-Object
    $p95Idx = [math]::Min($sorted.Count - 1, [math]::Floor($sorted.Count * 0.95))
    $diffs = @()
    for ($i = 1; $i -lt $s.Count; $i++) { $diffs += [math]::Abs($s[$i] - $s[$i-1]) }
    $jit = if ($diffs.Count -gt 0) { [math]::Round(($diffs | Measure-Object -Average).Average, 1) } else { 0 }
    $loss = [math]::Max(0, [math]::Round((($count - $s.Count) / $count) * 100, 1))
    return [PSCustomObject]@{
        Avg  = [math]::Round(($s | Measure-Object -Average).Average, 1)
        Min  = $sorted[0]
        Max  = $sorted[-1]
        P95  = $sorted[$p95Idx]
        Jit  = $jit
        Loss = $loss
    }
}

$targets = @(
    @{ Name = "NA East - Virginia (us-east-1)"; Url = "https://dynamodb.us-east-1.amazonaws.com/" },
    @{ Name = "NA East - Ohio (us-east-2)";     Url = "https://dynamodb.us-east-2.amazonaws.com/" },
    @{ Name = "NA West - Oregon (us-west-2)";   Url = "https://dynamodb.us-west-2.amazonaws.com/" },
    @{ Name = "Brasil - SP (sa-east-1)";        Url = "https://dynamodb.sa-east-1.amazonaws.com/" }
)

$yaml = @"
mixed-port: 17893
allow-lan: false
mode: rule
log-level: warning
ipv6: false
proxies:
  - name: "ARC-NA"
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
  - MATCH,ARC-NA
"@
$tmp = Join-Path $base "configs\_medir_tmp.yaml"
[System.IO.File]::WriteAllText($tmp, $yaml, (New-Object System.Text.UTF8Encoding($false)))

Write-Host "`n[3] Rodando $Amostras amostras reais por regiao (DESLIGADO vs LIGADO)..." -ForegroundColor Cyan
$proc = Start-Process -FilePath $mihomoPath -ArgumentList "-f `"$tmp`"" -PassThru -WindowStyle Hidden
try {
    Start-Sleep -Milliseconds 1500
    if ($proc.HasExited) { throw "mihomo.exe encerrou inesperadamente (codigo $($proc.ExitCode)). Verifique $confPath." }
    $wTr = (& curl.exe -sS --max-time 8 -x socks5h://127.0.0.1:17893 https://1.1.1.1/cdn-cgi/trace 2>$null) -join " "
    $wIp = if ($wTr -match "ip=(\S+)") { $Matches[1] } else { "?" }
    $wOn = if ($wTr -match "warp=(\S+)") { $Matches[1] } else { "?" }
    Write-Host "    Tunel de teste ativo: ip=$wIp | warp=$wOn`n" -ForegroundColor Green

    foreach ($t in $targets) {
        $off = Run-Samples $t.Url $null $Amostras
        $on  = Run-Samples $t.Url "socks5h://127.0.0.1:17893" $Amostras
        $delta = [math]::Round($on.Avg - $off.Avg, 1)
        if ($delta -lt -1) {
            Write-Host "[$($t.Name)] -> MELHOROU $delta ms" -ForegroundColor Green
        } elseif ($delta -gt 1) {
            Write-Host "[$($t.Name)] -> PIOROU +$delta ms" -ForegroundColor Yellow
        } else {
            Write-Host "[$($t.Name)] -> EMPATE ($delta ms)" -ForegroundColor Cyan
        }
        Write-Host ("  DESLIGADO : Avg={0,5}ms | Min={1,5}ms | Max={2,5}ms | P95={3,5}ms | Jitter={4,4}ms | Perda={5}%" -f $off.Avg,$off.Min,$off.Max,$off.P95,$off.Jit,$off.Loss)
        Write-Host ("  LIGADO    : Avg={0,5}ms | Min={1,5}ms | Max={2,5}ms | P95={3,5}ms | Jitter={4,4}ms | Perda={5}%`n" -f $on.Avg,$on.Min,$on.Max,$on.P95,$on.Jit,$on.Loss)
    }
} finally {
    if (($proc) -and (-not $proc.HasExited)) { Stop-Process -Id $proc.Id -Force }
    Remove-Item $tmp -Force -ErrorAction SilentlyContinue
}
Write-Host "Teste concluido! Tunel temporario encerrado. Sua internet continua 100% direta." -ForegroundColor Gray
