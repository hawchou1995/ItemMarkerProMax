$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Drawing
$bitmap=[Drawing.Bitmap]::new(256,256)
$g=[Drawing.Graphics]::FromImage($bitmap)
$g.SmoothingMode=[Drawing.Drawing2D.SmoothingMode]::AntiAlias
$g.Clear([Drawing.Color]::FromArgb(16,24,31))
$accent=[Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(104,226,177))
$white=[Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(240,246,249))
$dark=[Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(16,24,31))
$pen=[Drawing.Pen]::new([Drawing.Color]::FromArgb(104,226,177),5)
$font=[Drawing.Font]::new('Segoe UI',23,[Drawing.FontStyle]::Bold)
try {
 $g.DrawEllipse($pen,47,23,162,162)
 $g.FillPolygon($accent,[Drawing.Point[]]@([Drawing.Point]::new(128,204),[Drawing.Point]::new(96,160),[Drawing.Point]::new(160,160)))
 $g.FillRectangle($accent,85,64,86,82)
 $g.FillRectangle($dark,119,64,18,29)
 $g.DrawString('IM+',$font,$white,86,208)
 $path=Join-Path (Split-Path $PSScriptRoot -Parent) 'Thunderstore\icon.png'
 $bitmap.Save($path,[Drawing.Imaging.ImageFormat]::Png)
 "ICON=$path;SIZE=256x256"
} finally { $font.Dispose();$pen.Dispose();$accent.Dispose();$white.Dispose();$dark.Dispose();$g.Dispose();$bitmap.Dispose() }
