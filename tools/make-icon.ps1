# DisplayManager — генерация app.ico / setup.ico
# Иконка: три белых «окна» ровно по раскладке Zimberkik
#   1920x1080 (основной)  + 1920x1080 (второй)  внизу рядом
#   2460x1080 (телефон)   сверху по центру
# Запуск: powershell -ExecutionPolicy Bypass -File tools\make-icon.ps1

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $PSScriptRoot
$sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)

function New-RoundPath([System.Drawing.RectangleF]$r, [float]$rad) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = [Math]::Min($rad * 2, [Math]::Min($r.Width, $r.Height))
    $p.AddArc($r.X, $r.Y, $d, $d, 180, 90)
    $p.AddArc($r.Right - $d, $r.Y, $d, $d, 270, 90)
    $p.AddArc($r.Right - $d, $r.Bottom - $d, $d, $d, 0, 90)
    $p.AddArc($r.X, $r.Bottom - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

function New-IconBitmap([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap($s, $s, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $pad = $s * 0.075
    $boxW = $s - $pad * 2
    $boxH = $boxW * 0.60
    $top = ($s - $boxH) / 2
    $stroke = [Math]::Max(1.0, $s * 0.04)
    $rad = [Math]::Max(0.6, $s * 0.018)

    $upper = New-Object System.Drawing.RectangleF(($pad + $boxW * 0.15), $top, ($boxW * 0.70), ($boxH * 0.46))
    $bl    = New-Object System.Drawing.RectangleF($pad, ($top + $boxH * 0.34), ($boxW * 0.55), ($boxH * 0.66))
    $br    = New-Object System.Drawing.RectangleF(($pad + $boxW * 0.45), ($top + $boxH * 0.34), ($boxW * 0.55), ($boxH * 0.66))

    $pen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 248, 250, 253), $stroke)
    $pen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    foreach ($r in @($upper, $bl, $br)) {
        $path = New-RoundPath $r $rad
        $g.DrawPath($pen, $path)
        $path.Dispose()
    }
    $pen.Dispose()
    $g.Dispose()
    return $bmp
}

function Get-DibBytes([System.Drawing.Bitmap]$bmp) {
    $w = $bmp.Width; $h = $bmp.Height
    $maskStride = [int]([Math]::Ceiling($w / 32.0) * 4)
    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter($ms)

    $bw.Write([int]40)
    $bw.Write([int]$w)
    $bw.Write([int]($h * 2))
    $bw.Write([uint16]1)
    $bw.Write([uint16]32)
    $bw.Write([int]0)
    $bw.Write([int]($w * $h * 4 + $maskStride * $h))
    $bw.Write([int]0); $bw.Write([int]0); $bw.Write([int]0); $bw.Write([int]0)

    for ($y = $h - 1; $y -ge 0; $y--) {
        for ($x = 0; $x -lt $w; $x++) {
            $c = $bmp.GetPixel($x, $y)
            $bw.Write([byte]$c.B); $bw.Write([byte]$c.G); $bw.Write([byte]$c.R); $bw.Write([byte]$c.A)
        }
    }
    for ($y = 0; $y -lt $h; $y++) {
        for ($x = 0; $x -lt $maskStride; $x++) { $bw.Write([byte]0) }
    }
    $bw.Flush()
    $bytes = $ms.ToArray()
    $bw.Dispose(); $ms.Dispose()
    Write-Output -NoEnumerate ([byte[]]$bytes)
}

function New-IcoFile([string]$path) {
    $bmps = @(); $blobs = New-Object System.Collections.ArrayList
    foreach ($s in $sizes) {
        $b = New-IconBitmap $s
        $bmps += $b
        [void]$blobs.Add((Get-DibBytes $b))
    }

    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter($ms)
    $bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)

    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $s = $sizes[$i]
        $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
        $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
        $bw.Write([byte]0); $bw.Write([byte]0)
        $bw.Write([uint16]1); $bw.Write([uint16]32)
        $bw.Write([uint32]$blobs[$i].Length)
        $bw.Write([uint32]$offset)
        $offset += $blobs[$i].Length
    }
    foreach ($blob in $blobs) { $bw.Write([byte[]]$blob) }
    $bw.Flush()
    [System.IO.File]::WriteAllBytes($path, $ms.ToArray())
    $bw.Dispose(); $ms.Dispose()
    foreach ($b in $bmps) { $b.Dispose() }

    Write-Host ("  " + $path + "  " + (Get-Item $path).Length + " байт")
}

Write-Host "Иконка DisplayManager:"
New-IcoFile (Join-Path $root 'app.ico')
New-IcoFile (Join-Path $root 'setup.ico')
Write-Host "готово"
