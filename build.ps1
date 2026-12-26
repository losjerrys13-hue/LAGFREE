$ErrorActionPreference = "Stop"

$base = if ($PSScriptRoot) { $PSScriptRoot } else { (Get-Location).Path }
$appDir = Join-Path $base "app"
$icoPath = Join-Path $appDir "lagfree.ico"
$manifestPath = Join-Path $appDir "app.manifest"
$outExe = Join-Path $base "LAGFREE.exe"
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"

if (-not (Test-Path $csc)) {
    throw "Compilador C# .NET Framework 4.x nao encontrado em: $csc"
}

Write-Host "=== Gerando icone multi-resolucao: $icoPath ===" -ForegroundColor Cyan
Add-Type -AssemblyName System.Drawing

function New-LagFreePngBytes([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.Clear([System.Drawing.Color]::Transparent)

    $s = [float]$size
    $cx = $s / 2.0
    $cy = $s / 2.0
    $pad = $s * 0.08

    # Hexagono/escudo
    $pts = @(
        (New-Object System.Drawing.PointF($cx, $pad)),
        (New-Object System.Drawing.PointF(($s - $pad), ($s * 0.28))),
        (New-Object System.Drawing.PointF(($s - $pad), ($s * 0.66))),
        (New-Object System.Drawing.PointF($cx, ($s - $pad))),
        (New-Object System.Drawing.PointF($pad, ($s * 0.66))),
        (New-Object System.Drawing.PointF($pad, ($s * 0.28)))
    )

    $bgBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.RectangleF(0, 0, $s, $s)),
        [System.Drawing.Color]::FromArgb(255, 22, 26, 38),
        [System.Drawing.Color]::FromArgb(255, 11, 13, 19),
        90.0
    )
    $g.FillPolygon($bgBrush, $pts)

    $borderWidth = [Math]::Max(1.2, $s * 0.055)
    $borderPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 255, 46, 76), $borderWidth)
    $borderPen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $g.DrawPolygon($borderPen, $pts)

    # Raio estilizado (neon crimson + highlight verde)
    $bolt = @(
        (New-Object System.Drawing.PointF(($s * 0.56), ($s * 0.20))),
        (New-Object System.Drawing.PointF(($s * 0.30), ($s * 0.54))),
        (New-Object System.Drawing.PointF(($s * 0.49), ($s * 0.54))),
        (New-Object System.Drawing.PointF(($s * 0.42), ($s * 0.81))),
        (New-Object System.Drawing.PointF(($s * 0.71), ($s * 0.45))),
        (New-Object System.Drawing.PointF(($s * 0.52), ($s * 0.45)))
    )
    $boltBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.RectangleF(0, ($s * 0.20), $s, ($s * 0.65))),
        [System.Drawing.Color]::FromArgb(255, 0, 229, 160),
        [System.Drawing.Color]::FromArgb(255, 255, 46, 76),
        75.0
    )
    $g.FillPolygon($boltBrush, $bolt)

    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bytes = $ms.ToArray()

    $ms.Dispose()
    $boltBrush.Dispose()
    $borderPen.Dispose()
    $bgBrush.Dispose()
    $g.Dispose()
    $bmp.Dispose()
    return $bytes
}

$sizes = @(16, 32, 48, 256)
$images = @()
foreach ($sz in $sizes) {
    $images += ,@($sz, (New-LagFreePngBytes $sz))
}

$fs = [System.IO.File]::Create($icoPath)
$bw = New-Object System.IO.BinaryWriter($fs)
# ICONDIR header
$bw.Write([uint16]0)             # reserved
$bw.Write([uint16]1)             # type = 1 (icon)
$bw.Write([uint16]$images.Count) # count

$offset = 6 + (16 * $images.Count)
foreach ($entry in $images) {
    $sz = [int]$entry[0]
    $data = [byte[]]$entry[1]
    $dim = if ($sz -ge 256) { [byte]0 } else { [byte]$sz }
    $bw.Write($dim)                    # width
    $bw.Write($dim)                    # height
    $bw.Write([byte]0)                 # color count
    $bw.Write([byte]0)                 # reserved
    $bw.Write([uint16]1)               # planes
    $bw.Write([uint16]32)              # bit count
    $bw.Write([uint32]$data.Length)    # size in bytes
    $bw.Write([uint32]$offset)         # offset
    $offset += $data.Length
}
foreach ($entry in $images) {
    $bw.Write([byte[]]$entry[1])
}
$bw.Flush()
$bw.Dispose()
$fs.Dispose()
Write-Host "Icone criado: $((Get-Item $icoPath).Length) bytes" -ForegroundColor Green

Write-Host "`n=== Compilando LAGFREE.exe ===" -ForegroundColor Cyan
# Limpar backups antigos desbloqueados
Get-ChildItem -Path $base -Filter "LAGFREE.old*.exe" -ErrorAction SilentlyContinue | ForEach-Object {
    try { Remove-Item $_.FullName -Force -ErrorAction Stop } catch {}
}
# Se LAGFREE.exe estiver em uso, renomear antes de compilar (suportado pelo NTFS)
if (Test-Path $outExe) {
    try {
        $fsTest = [System.IO.File]::Open($outExe, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
        $fsTest.Close()
    } catch {
        $bakName = "LAGFREE.old." + (Get-Date -Format "yyyyMMddHHmmss") + ".exe"
        $bakPath = Join-Path $base $bakName
        Rename-Item -Path $outExe -NewName $bakName -Force
        Write-Host "LAGFREE.exe em uso foi renomeado para $bakName para permitir atualizacao." -ForegroundColor Yellow
    }
}

$sources = Get-ChildItem -Path $appDir -Filter "*.cs" | Sort-Object Name | Select-Object -ExpandProperty FullName
if ((-not $sources) -or ($sources.Count -eq 0)) {
    throw "Nenhum arquivo .cs encontrado em $appDir"
}

$cscArgs = @(
    "/nologo",
    "/target:winexe",
    "/platform:x64",
    "/optimize+",
    "/warn:4",
    "/utf8output",
    "/out:$outExe",
    "/win32icon:$icoPath",
    "/win32manifest:$manifestPath",
    "/r:System.dll",
    "/r:System.Core.dll",
    "/r:System.Drawing.dll",
    "/r:System.Windows.Forms.dll",
    "/r:System.ServiceProcess.dll",
    "/r:System.Web.Extensions.dll",
    "/r:System.Net.Http.dll"
)
$cscArgs += $sources

& $csc @cscArgs
if ($LASTEXITCODE -ne 0) {
    throw "Falha na compilacao (codigo $LASTEXITCODE)"
}

$fi = Get-Item $outExe
Write-Host "Compilacao concluida com sucesso: $($fi.FullName) ($([math]::Round($fi.Length / 1KB, 1)) KB)" -ForegroundColor Green
