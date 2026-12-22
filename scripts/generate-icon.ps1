# Generate the TermLink application icon.
# Geometry matches the Suilan Toolbox logo (>_ prompt), background recolored to purple.
# Output: TermLink/Resources/icon.ico, icon-debug.ico, icon.png, webui/public/favicon.svg
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File scripts/generate-icon.ps1

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $PSScriptRoot
$resDir = Join-Path $root 'TermLink\Resources'
$webPublic = Join-Path $root 'webui\public'
New-Item -ItemType Directory -Force -Path $resDir, $webPublic | Out-Null

$purple      = [System.Drawing.ColorTranslator]::FromHtml('#7C3AED') # body (Release)
$purpleDebug = [System.Drawing.ColorTranslator]::FromHtml('#A855F7') # body (Debug variant)
$amber       = [System.Drawing.ColorTranslator]::FromHtml('#FBBF24') # prompt underscore
$paper       = [System.Drawing.ColorTranslator]::FromHtml('#F0FDFA') # prompt arrow

function New-RoundedRectPath([float]$X, [float]$Y, [float]$W, [float]$H, [float]$R) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = [Math]::Min($R, [Math]::Min($W, $H) / 2) * 2
    if ($d -le 0) {
        $path.AddRectangle([System.Drawing.RectangleF]::new($X, $Y, $W, $H))
        return $path
    }
    $path.AddArc($X, $Y, $d, $d, 180, 90)
    $path.AddArc($X + $W - $d, $Y, $d, $d, 270, 90)
    $path.AddArc($X + $W - $d, $Y + $H - $d, $d, $d, 0, 90)
    $path.AddArc($X, $Y + $H - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

function Fill-RoundedRect([System.Drawing.Graphics]$G, [float]$X, [float]$Y, [float]$W, [float]$H, [float]$R, [System.Drawing.Color]$Color) {
    $path = New-RoundedRectPath $X $Y $W $H $R
    $brush = New-Object System.Drawing.SolidBrush $Color
    $G.FillPath($brush, $path)
    $brush.Dispose()
    $path.Dispose()
}

function New-RoundPen([System.Drawing.Color]$Color, [single]$Width) {
    $pen = New-Object System.Drawing.Pen $Color, $Width
    $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    return $pen
}

function Draw-Logo([System.Drawing.Graphics]$G, [int]$Size, [bool]$Compact, [System.Drawing.Color]$Background) {
    $G.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $G.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $G.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $G.Clear([System.Drawing.Color]::Transparent)
    $G.ScaleTransform($Size / 64.0, $Size / 64.0)

    Fill-RoundedRect $G 0 0 64 64 15 $Background

    if ($Compact) {
        $arrowPen = New-RoundPen $paper 7.5
        $G.DrawLines($arrowPen, [System.Drawing.PointF[]]@(
            [System.Drawing.PointF]::new(14, 19),
            [System.Drawing.PointF]::new(30, 32),
            [System.Drawing.PointF]::new(14, 45)
        ))
        $arrowPen.Dispose()

        $underscorePen = New-RoundPen $amber 7.5
        $G.DrawLine($underscorePen, 36, 45, 50, 45)
        $underscorePen.Dispose()
        return
    }

    $arrowPen = New-RoundPen $paper 6.2
    $G.DrawLines($arrowPen, [System.Drawing.PointF[]]@(
        [System.Drawing.PointF]::new(16, 20),
        [System.Drawing.PointF]::new(30, 32),
        [System.Drawing.PointF]::new(16, 44)
    ))
    $arrowPen.Dispose()

    $underscorePen = New-RoundPen $amber 6.2
    $G.DrawLine($underscorePen, 36, 44, 48, 44)
    $underscorePen.Dispose()
}

function New-LogoBitmap([int]$Size, [bool]$Compact, [System.Drawing.Color]$Background) {
    $bmp = New-Object System.Drawing.Bitmap $Size, $Size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    Draw-Logo -G $g -Size $Size -Compact $Compact -Background $Background
    $g.Dispose()
    return $bmp
}

function Write-IcoFile([object[]]$Frames, [string]$Dest) {
    $fs = [System.IO.File]::Open($Dest, [System.IO.FileMode]::Create)
    $bw = New-Object System.IO.BinaryWriter $fs
    $bw.Write([uint16]0)
    $bw.Write([uint16]1)
    $bw.Write([uint16]$Frames.Count)

    $offset = 6 + (16 * $Frames.Count)
    foreach ($f in $Frames) {
        $s = $f.Size
        $bw.Write([byte]$(if ($s -ge 256) { 0 } else { $s }))
        $bw.Write([byte]$(if ($s -ge 256) { 0 } else { $s }))
        $bw.Write([byte]0)
        $bw.Write([byte]0)
        $bw.Write([uint16]1)
        $bw.Write([uint16]32)
        $bw.Write([uint32]$f.Bytes.Length)
        $bw.Write([uint32]$offset)
        $offset += $f.Bytes.Length
    }
    foreach ($f in $Frames) { $bw.Write($f.Bytes) }
    $bw.Flush()
    $fs.Dispose()
}

$svgLogo = @'
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64" fill="none">
  <title>TermLink</title>
  <rect width="64" height="64" rx="15" fill="#7C3AED"/>
  <path d="M16 20 30 32 16 44" stroke="#F0FDFA" stroke-width="6.2" stroke-linecap="round" stroke-linejoin="round"/>
  <path d="M36 44h12" stroke="#FBBF24" stroke-width="6.2" stroke-linecap="round"/>
</svg>
'@

$utf8 = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText((Join-Path $webPublic 'favicon.svg'), $svgLogo, $utf8)

$png = New-LogoBitmap -Size 512 -Compact $false -Background $purple
$png.Save((Join-Path $resDir 'icon.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$png.Dispose()

foreach ($variant in @(
    @{ Suffix = ''; Background = $purple },
    @{ Suffix = '-debug'; Background = $purpleDebug }
)) {
    $frames = @()
    foreach ($size in @(16, 24, 32, 48, 64, 128, 256)) {
        $bmp = New-LogoBitmap -Size $size -Compact ($size -le 24) -Background $variant.Background
        $ms = New-Object System.IO.MemoryStream
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $frames += [pscustomobject]@{ Size = $size; Bytes = $ms.ToArray() }
        $ms.Dispose()
        $bmp.Dispose()
    }
    Write-IcoFile -Frames $frames -Dest (Join-Path $resDir "icon$($variant.Suffix).ico")
}

Write-Host "OK: $resDir\icon.ico, icon-debug.ico, icon.png"
Write-Host "OK: $webPublic\favicon.svg"
