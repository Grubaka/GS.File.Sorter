# Builds app.ico from art\logo.png and resized images for embedding (res\).
Add-Type -AssemblyName System.Drawing
$root = Join-Path $PSScriptRoot 'art'   # исходные logo.png и grifon.png
$ErrorActionPreference = 'Stop'
$res = Join-Path $PSScriptRoot 'res'
[void][IO.Directory]::CreateDirectory($res)

function Resize-Image($src, [int]$w, [int]$h) {
  $bmp = New-Object Drawing.Bitmap $w, $h, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
  $g = [Drawing.Graphics]::FromImage($bmp)
  $g.InterpolationMode = 'HighQualityBicubic'; $g.SmoothingMode = 'HighQuality'; $g.PixelOffsetMode = 'HighQuality'; $g.CompositingQuality = 'HighQuality'
  $g.Clear([Drawing.Color]::Transparent)
  $g.DrawImage($src, 0, 0, $w, $h)
  $g.Dispose()
  return $bmp
}

$logo = [Drawing.Image]::FromFile((Join-Path $root 'logo.png'))
$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = foreach ($s in $sizes) {
  $b = Resize-Image $logo $s $s
  $ms = New-Object IO.MemoryStream; $b.Save($ms, [Drawing.Imaging.ImageFormat]::Png); $b.Dispose()
  ,$ms.ToArray()
}
$fs = [IO.File]::Create((Join-Path $PSScriptRoot 'app.ico'))
$w = New-Object IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
  $s = $sizes[$i]; $d = if ($s -ge 256) { 0 } else { $s }
  $w.Write([byte]$d); $w.Write([byte]$d); $w.Write([byte]0); $w.Write([byte]0)
  $w.Write([uint16]1); $w.Write([uint16]32)
  $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset)
  $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write($p) }
$w.Close()

$b = Resize-Image $logo 160 160; $b.Save((Join-Path $res 'logo.png'), [Drawing.Imaging.ImageFormat]::Png); $b.Dispose()
$logo.Dispose()

$gr = [Drawing.Image]::FromFile((Join-Path $root 'grifon.png'))
$h = 1000; $wd = [int]($gr.Width * $h / $gr.Height)
$b = Resize-Image $gr $wd $h; $b.Save((Join-Path $res 'grifon.png'), [Drawing.Imaging.ImageFormat]::Png); $b.Dispose()
$gr.Dispose()
