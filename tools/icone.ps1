# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 CreepySaumon
# Dessine src\saumon.ico : un saumon qui saute par-dessus une puce. Apercu facultatif : -Preview fichier.png
param([string]$Preview)
Add-Type -AssemblyName System.Drawing
function C($h) { [Drawing.ColorTranslator]::FromHtml($h) }
function B($h) { New-Object Drawing.SolidBrush (C $h) }
function Rounded($x, $y, $w, $h, $r) {
    $p = New-Object Drawing.Drawing2D.GraphicsPath; $d = 2 * $r
    $p.AddArc($x, $y, $d, $d, 180, 90); $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90); $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure(); $p
}
function Curve([single[]]$n) {
    $p = New-Object Drawing.Drawing2D.GraphicsPath
    $pts = for ($i = 0; $i -lt $n.Count; $i += 2) { New-Object Drawing.PointF $n[$i], $n[$i + 1] }
    $p.AddBeziers([Drawing.PointF[]]$pts); $p.CloseFigure(); $p
}

function Render([int]$size) {
    $k = 4; $big = New-Object Drawing.Bitmap ($size * $k), ($size * $k)
    $g = [Drawing.Graphics]::FromImage($big); $g.SmoothingMode = 'AntiAlias'
    $g.ScaleTransform($size * $k / 256, $size * $k / 256)   # dessin dans un carre de 256
    $small = $size -le 32

    # Puce : broches, boitier, coeur
    $pins = if ($small) { 76, 128, 180 } else { 68, 98, 128, 158, 188 }
    $t = if ($small) { 22 } else { 14 }
    foreach ($c in $pins) {
        $g.FillRectangle((B '#E3B04B'), $c - $t / 2, 14, $t, 228)
        $g.FillRectangle((B '#E3B04B'), 14, $c - $t / 2, 228, $t)
    }
    $g.FillPath((B '#1F5C4D'), (Rounded 36 36 184 184 20))
    if (-not $small) {
        $g.DrawPath((New-Object Drawing.Pen (C '#2F8570'), 5), (Rounded 46 46 164 164 13))
        $g.FillEllipse((B '#E3B04B'), 58, 58, 14, 14)
    }

    # Saumon, incline vers le haut
    $g.TranslateTransform(128, 130); $g.RotateTransform(-24); if ($small) { $g.ScaleTransform(1.06, 1.15) }
    $tail = Curve @(-72,0, -92,-14, -104,-36, -122,-46,  -114,-20, -112,-8, -106,2,  -112,14, -114,28, -118,50,  -102,38, -90,18, -72,0)
    $fin = Curve @(-18,-34, -10,-58, 8,-66, 24,-66,  20,-54, 22,-44, 30,-32,  12,-30, -4,-30, -18,-34)
    $belly = Curve @(-8,34, -10,50, -24,62, -36,64,  -38,50, -36,40, -32,28,  -24,30, -16,32, -8,34)
    $body = Curve @(-84,2, -50,-34, 10,-52, 62,-34,  88,-26, 106,-10, 116,4,  104,18, 84,28, 60,34,  8,50, -50,34, -84,2)
    $edge = New-Object Drawing.Pen (C '#FFF4EE'), $(if ($small) { 14 } else { 11 }); $edge.LineJoin = 'Round'
    foreach ($p in $tail, $fin, $belly, $body) { $g.DrawPath($edge, $p) }   # lisere clair : detache le poisson de la puce
    foreach ($p in $tail, $fin, $belly) { $g.FillPath((B '#E8614A'), $p) }
    $g.FillPath((B '#FF8A70'), $body)
    $g.SetClip($body)
    $g.FillPath((B '#FFC9B8'), (Curve @(-84,2, -40,30, 20,28, 116,4,  110,60, 0,70, -84,40,  -84,30, -84,10, -84,2)))
    if (-not $small) {
        foreach ($s in @(-40,-16), @(-14,-26), @(-10,-8), @(14,-34), @(18,-14), @(42,-28)) { $g.FillEllipse((B '#C9452F'), $s[0], $s[1], 9, 9) }
        $gill = New-Object Drawing.Pen (C '#C9452F'), 5; $g.DrawArc($gill, 36, -28, 32, 52, -70, 140)
    }
    $g.ResetClip()
    $e = if ($small) { 20 } else { 15 }
    $g.FillEllipse((B '#2B0F08'), 82 - $e / 2, -9 - $e / 2, $e, $e)
    if (-not $small) { $g.FillEllipse((B '#FFFFFF'), 82, -14, 5, 5) }
    $g.Dispose()

    $out = New-Object Drawing.Bitmap $size, $size
    $h = [Drawing.Graphics]::FromImage($out); $h.InterpolationMode = 'HighQualityBicubic'; $h.PixelOffsetMode = 'HighQuality'
    $h.DrawImage($big, 0, 0, $size, $size); $h.Dispose(); $big.Dispose(); $out
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$pngs = foreach ($s in $sizes) { $b = Render $s; $m = New-Object IO.MemoryStream; $b.Save($m, [Drawing.Imaging.ImageFormat]::Png); $b.Dispose(); , $m.ToArray() }
$f = New-Object IO.MemoryStream; $w = New-Object IO.BinaryWriter $f
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$at = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $d = [byte]($sizes[$i] % 256)   # 0 signifie 256
    $w.Write($d); $w.Write($d); $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$at); $at += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write([byte[]]$p) }
[IO.File]::WriteAllBytes((Join-Path $PSScriptRoot '..\src\saumon.ico'), $f.ToArray())

if ($Preview) {
    $sheet = New-Object Drawing.Bitmap 760, 290; $g = [Drawing.Graphics]::FromImage($sheet)
    $g.Clear((C '#F3F3F3')); $g.FillRectangle((B '#1B1D21'), 480, 0, 280, 290)
    $g.DrawImage((Render 256), 15, 15, 256, 256)
    foreach ($x0 in 300, 500) { $y = 15; foreach ($s in 64, 48, 32, 16) { $g.DrawImage((Render $s), $x0, $y, $s, $s); $y += $s + 12 } }
    $g.InterpolationMode = 'NearestNeighbor'; $g.DrawImage((Render 16), 600, 15, 128, 128); $g.DrawImage((Render 32), 600, 155, 128, 128)
    $sheet.Save($Preview)
}
