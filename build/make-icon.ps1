$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function Draw-Icon([int]$S) {
    $bmp = [System.Drawing.Bitmap]::new($S, $S)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $f = $S / 256.0
    $rect = [System.Drawing.Rectangle]::new(0, 0, $S, $S)
    $r = [int](58 * $f); $d = $r * 2
    $path = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $path.AddArc(0, 0, $d, $d, 180, 90)
    $path.AddArc($S - $d, 0, $d, $d, 270, 90)
    $path.AddArc($S - $d, $S - $d, $d, $d, 0, 90)
    $path.AddArc(0, $S - $d, $d, $d, 90, 90)
    $path.CloseFigure()

    $c1 = [System.Drawing.Color]::FromArgb(255, 37, 99, 235)
    $c2 = [System.Drawing.Color]::FromArgb(255, 16, 185, 160)
    $brush = [System.Drawing.Drawing2D.LinearGradientBrush]::new($rect, $c1, $c2, 40.0)
    $g.FillPath($brush, $path)

    $hl = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(26, 255, 255, 255))
    $g.SetClip($path)
    $g.FillEllipse($hl, [int](-$S * 0.3), [int](-$S * 0.55), [int]($S * 1.4), [int]($S * 1.1))
    $g.ResetClip()

    $pts = [System.Drawing.Point[]]@(
        [System.Drawing.Point]::new([int](74 * $f), [int](78 * $f)),
        [System.Drawing.Point]::new([int](148 * $f), [int](78 * $f)),
        [System.Drawing.Point]::new([int](182 * $f), [int](112 * $f)),
        [System.Drawing.Point]::new([int](182 * $f), [int](190 * $f)),
        [System.Drawing.Point]::new([int](74 * $f), [int](190 * $f))
    )
    $sim = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $sim.AddPolygon($pts)
    $white = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(245, 255, 255, 255))
    $g.FillPath($white, $sim)

    $chip = [System.Drawing.Rectangle]::new([int](96 * $f), [int](108 * $f), [int](64 * $f), [int](54 * $f))
    $chipBrush = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(255, 30, 120, 200))
    $g.FillRectangle($chipBrush, $chip)
    $linePen = [System.Drawing.Pen]::new([System.Drawing.Color]::FromArgb(235, 255, 255, 255), [float](2.5 * $f))
    $g.DrawLine($linePen, [int](96 * $f), [int](126 * $f), [int](160 * $f), [int](126 * $f))
    $g.DrawLine($linePen, [int](96 * $f), [int](144 * $f), [int](160 * $f), [int](144 * $f))

    for ($i = 0; $i -lt 3; $i++) {
        $alpha = 230 - $i * 55
        $pen = [System.Drawing.Pen]::new([System.Drawing.Color]::FromArgb($alpha, 255, 255, 255), [float](7 * $f))
        $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
        $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
        $rr = [int]((26 + $i * 24) * $f)
        $cx = [int](204 * $f); $cy = [int](52 * $f)
        $g.DrawArc($pen, $cx - $rr, $cy - $rr, $rr * 2, $rr * 2, 195, 90)
    }
    $g.Dispose()
    return $bmp
}

function Get-DibBytes($bmp) {
    $w = $bmp.Width; $h = $bmp.Height
    $rect = [System.Drawing.Rectangle]::new(0, 0, $w, $h)
    $data = $bmp.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $stride = [Math]::Abs($data.Stride)
    $raw = [byte[]]::new($stride * $h)
    [System.Runtime.InteropServices.Marshal]::Copy($data.Scan0, $raw, 0, $raw.Length)
    $bmp.UnlockBits($data)

    $ms = [System.IO.MemoryStream]::new()
    $bw = [System.IO.BinaryWriter]::new($ms)
    $bw.Write([UInt32]40)
    $bw.Write([Int32]$w)
    $bw.Write([Int32]($h * 2))
    $bw.Write([UInt16]1)
    $bw.Write([UInt16]32)
    $bw.Write([UInt32]0)
    $bw.Write([UInt32]($w * $h * 4))
    $bw.Write([Int32]0); $bw.Write([Int32]0)
    $bw.Write([UInt32]0); $bw.Write([UInt32]0)
    for ($y = $h - 1; $y -ge 0; $y--) { $bw.Write($raw, $y * $stride, $w * 4) }
    $maskRow = [int]([Math]::Ceiling($w / 32.0) * 4)
    $mask = [byte[]]::new($maskRow * $h)
    $bw.Write($mask)
    $bw.Flush()
    $ms.ToArray()
}

$out = 'Z:\文档\deepseek-harness\default-workspace\dji-4g-toolbox\build'
$big = Draw-Icon 256
$big.Save((Join-Path $out 'icon-preview.png'), [System.Drawing.Imaging.ImageFormat]::Png)

# 小尺寸用 BMP，大尺寸用 PNG（最大兼容性）
$sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)
$entries = @()
foreach ($s in $sizes) {
    $img = $null
    if ($s -eq 256) { $img = $big }
    else {
        $img = [System.Drawing.Bitmap]::new($s, $s)
        $gg = [System.Drawing.Graphics]::FromImage($img)
        $gg.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $gg.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $gg.DrawImage($big, 0, 0, $s, $s)
        $gg.Dispose()
    }
    if ($s -le 64) {
        $entries += [pscustomobject]@{ Size = $s; Data = (Get-DibBytes $img); Kind = 'BMP' }
    } else {
        $ms = [System.IO.MemoryStream]::new()
        $img.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $entries += [pscustomobject]@{ Size = $s; Data = $ms.ToArray(); Kind = 'PNG' }
        $ms.Dispose()
    }
    if ($s -ne 256) { $img.Dispose() }
}
$big.Dispose()

$fs = [System.IO.MemoryStream]::new()
$bw = [System.IO.BinaryWriter]::new($fs)
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$entries.Count)
$offset = 6 + 16 * $entries.Count
foreach ($e in $entries) {
    $v = $e.Size
    if ($v -ge 256) { $v = 0 }
    $bw.Write([Byte]$v); $bw.Write([Byte]$v)
    $bw.Write([Byte]0); $bw.Write([Byte]0)
    $bw.Write([UInt16]1); $bw.Write([UInt16]32)
    $bw.Write([UInt32]$e.Data.Length)
    $bw.Write([UInt32]$offset)
    $offset += $e.Data.Length
}
foreach ($e in $entries) { $bw.Write([byte[]]$e.Data) }
$bw.Flush()
[IO.File]::WriteAllBytes((Join-Path $out 'icon.ico'), $fs.ToArray())
$bw.Dispose(); $fs.Dispose()
"icon.ico = " + (Get-Item (Join-Path $out 'icon.ico')).Length + " bytes, entries=" + $entries.Count
foreach ($e in $entries) { "  $($e.Size)x$($e.Size)  $($e.Kind)  $($e.Data.Length)B" }
