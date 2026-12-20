Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'

function New-RoundedPath([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $p = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

$S = 1024
$fmt = [System.Drawing.Imaging.PixelFormat]::Format32bppArgb
$bmp = [System.Drawing.Bitmap]::new([int]$S, [int]$S, $fmt)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
$g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
$g.Clear([System.Drawing.Color]::Transparent)

$bg = New-RoundedPath 0 0 $S $S 230
$c1 = [System.Drawing.Color]::FromArgb(255, 22, 74, 148)
$c2 = [System.Drawing.Color]::FromArgb(255, 46, 129, 214)
$brush = [System.Drawing.Drawing2D.LinearGradientBrush]::new([System.Drawing.Point]::new(0, 0), [System.Drawing.Point]::new([int]$S, [int]$S), $c1, $c2)
$g.FillPath($brush, $bg)

$shadow = New-RoundedPath 236 190 556 664 26
$sb = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(48, 0, 12, 32))
$g.FillPath($sb, $shadow)

$paper = New-RoundedPath 220 176 556 664 26
$pb = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::White)
$g.FillPath($pb, $paper)

$fold = [System.Drawing.Drawing2D.GraphicsPath]::new()
$fold.AddPolygon([System.Drawing.Point[]]@(
    [System.Drawing.Point]::new(636, 176),
    [System.Drawing.Point]::new(776, 316),
    [System.Drawing.Point]::new(636, 316)))
$foldBrush = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(255, 212, 226, 245))
$g.FillPath($foldBrush, $fold)

$lineBrush = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(255, 44, 78, 120))
$lines = @(
    @(272, 372, 452),
    @(272, 456, 452),
    @(272, 540, 320),
    @(272, 624, 452),
    @(272, 708, 236)
)
foreach ($l in $lines) {
    $lp = New-RoundedPath $l[0] $l[1] $l[2] 34 17
    $g.FillPath($lineBrush, $lp)
}

$state = $g.Save()
$clipPaper = New-RoundedPath 220 176 556 664 26
$g.SetClip($clipPaper)
$glow = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(40, 255, 176, 36))
$g.FillRectangle($glow, [int]220, [int]520, [int]556, [int]112)
$g.Restore($state)
$scanBrush = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(255, 255, 168, 38))
$g.FillRectangle($scanBrush, [int]204, [int]566, [int]588, [int]20)

$penW = [System.Drawing.Pen]::new([System.Drawing.Color]::White, [single]46)
$penW.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
$penW.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
$g.DrawLine($penW, 96, 300, 96, 168)
$g.DrawLine($penW, 96, 168, 232, 168)
$g.DrawLine($penW, 928, 300, 928, 168)
$g.DrawLine($penW, 928, 168, 792, 168)
$g.DrawLine($penW, 96, 724, 96, 856)
$g.DrawLine($penW, 96, 856, 232, 856)
$g.DrawLine($penW, 928, 724, 928, 856)
$g.DrawLine($penW, 928, 856, 792, 856)

$g.Dispose()

$outDir = "c:\Users\Administrator\Desktop\离线OCR\assets\icon"
[System.IO.Directory]::CreateDirectory($outDir) | Out-Null
$bmp.Save((Join-Path $outDir "master-1024.png"), [System.Drawing.Imaging.ImageFormat]::Png)

function Resize-Bitmap($src, [int]$size) {
    $b = [System.Drawing.Bitmap]::new($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $gg = [System.Drawing.Graphics]::FromImage($b)
    $gg.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
    $gg.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $gg.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $gg.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $attr = [System.Drawing.Imaging.ImageAttributes]::new()
    $attr.SetWrapMode([System.Drawing.Drawing2D.WrapMode]::TileFlipXY)
    $rect = [System.Drawing.Rectangle]::new(0, 0, $size, $size)
    $gg.DrawImage($src, $rect, 0, 0, $src.Width, $src.Height, [System.Drawing.GraphicsUnit]::Pixel, $attr)
    $gg.Dispose()
    return $b
}

foreach ($sz in @(16, 20, 24, 32, 40, 48, 64, 96, 128, 180, 192, 256, 512)) {
    $r = Resize-Bitmap $bmp $sz
    $r.Save((Join-Path $outDir ("icon-{0}.png" -f $sz)), [System.Drawing.Imaging.ImageFormat]::Png)
    $r.Dispose()
}

$icoSizes = @(256, 128, 64, 48, 40, 32, 24, 20, 16)
$blobs = @()
foreach ($sz in $icoSizes) {
    $r = Resize-Bitmap $bmp $sz
    $tmp = [System.IO.MemoryStream]::new()
    $r.Save($tmp, [System.Drawing.Imaging.ImageFormat]::Png)
    $blobs += , $tmp.ToArray()
    $tmp.Dispose()
    $r.Dispose()
}

$ms = [System.IO.MemoryStream]::new()
$bw = [System.IO.BinaryWriter]::new($ms)
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$icoSizes.Count)
$offset = 6 + 16 * $icoSizes.Count
for ($i = 0; $i -lt $icoSizes.Count; $i++) {
    $sz = $icoSizes[$i]
    $dim = 0
    if ($sz -lt 256) { $dim = $sz }
    $bw.Write([Byte]$dim); $bw.Write([Byte]$dim)
    $bw.Write([Byte]0); $bw.Write([Byte]0)
    $bw.Write([UInt16]1); $bw.Write([UInt16]32)
    $bw.Write([UInt32]$blobs[$i].Length); $bw.Write([UInt32]$offset)
    $offset += $blobs[$i].Length
}
foreach ($b in $blobs) { $bw.Write($b) }
$bw.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $outDir "app.ico"), $ms.ToArray())
$bw.Dispose(); $ms.Dispose()
$bmp.Dispose()

Get-ChildItem $outDir | Select-Object Name, Length | Format-Table -AutoSize
