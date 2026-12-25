# Draws the NEXUS mark (four linked nodes forming an N) and writes Assets\nexus.ico + PNGs.
# Small sizes drop the nodes and thicken the stroke so the tray icon stays readable.
param([string]$OutDir = (Join-Path (Split-Path $PSScriptRoot) 'src\Nexus.App\Assets'), [string]$Preview)
Add-Type -AssemblyName System.Drawing
New-Item -ItemType Directory -Force $OutDir | Out-Null

function New-Mark([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'
    $small = $s -le 32
    # Plate
    $m = if ($small) { 0 } else { $s * 0.035 }
    $w = $s - 2 * $m; $r = $w * 0.25; $d = 2 * $r
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $p.AddArc($m, $m, $d, $d, 180, 90); $p.AddArc($m + $w - $d, $m, $d, $d, 270, 90)
    $p.AddArc($m + $w - $d, $m + $w - $d, $d, $d, 0, 90); $p.AddArc($m, $m + $w - $d, $d, $d, 90, 90); $p.CloseFigure()
    $rect = New-Object System.Drawing.RectangleF 0, 0, $s, $s
    $plate = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 92, 140, 255)), ([System.Drawing.Color]::FromArgb(255, 48, 78, 214)), 60
    $g.FillPath($plate, $p)
    if (-not $small) {
        $edge = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(60, 255, 255, 255)), ($s * 0.008)
        $g.DrawPath($edge, $p)
    }
    # N
    $a = if ($small) { 0.27 } else { 0.30 }; $b = 1 - $a
    $x1 = $s * $a; $x2 = $s * $b; $y1 = $s * $a; $y2 = $s * $b
    $stroke = if ($s -le 20) { $s * 0.150 } elseif ($small) { $s * 0.135 } else { $s * 0.072 }
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), $stroke
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round'
    $pts = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF $x1, $y2), (New-Object System.Drawing.PointF $x1, $y1),
        (New-Object System.Drawing.PointF $x2, $y2), (New-Object System.Drawing.PointF $x2, $y1))
    $g.DrawLines($pen, $pts)
    if (-not $small) {
        $n = $s * 0.088
        foreach ($q in $pts) { $g.FillEllipse([System.Drawing.Brushes]::White, $q.X - $n, $q.Y - $n, 2 * $n, 2 * $n) }
    }
    $g.Dispose(); $bmp
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 96, 128, 256
$blobs = foreach ($s in $sizes) {
    $b = New-Mark $s; $ms = New-Object System.IO.MemoryStream
    $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $b.Dispose(); , $ms.ToArray()
}
$out = New-Object System.IO.MemoryStream; $bw = New-Object System.IO.BinaryWriter $out
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dim = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32); $bw.Write([uint32]$blobs[$i].Length); $bw.Write([uint32]$offset)
    $offset += $blobs[$i].Length
}
foreach ($b in $blobs) { $bw.Write($b) }
[IO.File]::WriteAllBytes((Join-Path $OutDir 'nexus.ico'), $out.ToArray())
$mark = New-Mark 256; $mark.Save((Join-Path $OutDir 'nexus-256.png'), [System.Drawing.Imaging.ImageFormat]::Png)

if ($Preview) {
    $sheet = New-Object System.Drawing.Bitmap 760, 300; $g = [System.Drawing.Graphics]::FromImage($sheet)
    $g.Clear([System.Drawing.Color]::FromArgb(255, 24, 26, 32)); $g.FillRectangle([System.Drawing.Brushes]::WhiteSmoke, 380, 0, 380, 300)
    foreach ($ox in 10, 390) { $x = $ox; foreach ($s in 16, 20, 24, 32, 48, 64, 128) { $b = New-Mark $s; $g.DrawImageUnscaled($b, $x, 20); $x += $s + 6 } }
    $g.InterpolationMode = 'NearestNeighbor'
    $x = 10; foreach ($s in 16, 24) { $b = New-Mark $s; $g.DrawImage($b, $x, 165, 120, 120); $x += 130 }
    $sheet.Save($Preview, [System.Drawing.Imaging.ImageFormat]::Png)
}
"wrote $OutDir"
