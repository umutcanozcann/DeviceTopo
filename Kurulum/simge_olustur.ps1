# DeviceTopo.ico üretir: degrade zemin üstünde USB üç dişli simgesi; uç noktalar uygulamanın hız renklerinde
# (sarı = USB 1/2 aygıt, camgöbeği = USB 3). 4 kat büyük çizilip yumuşak küçültülür. Çok boyutlu (16-256) ICO.
param([string]$Cikti = (Join-Path $PSScriptRoot '..\DeviceTopo.ico'))
Add-Type -AssemblyName System.Drawing

function Renk([int]$a, [int]$r, [int]$g, [int]$b) { [System.Drawing.Color]::FromArgb($a, $r, $g, $b) }

function Yuvarlak([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = 2 * $r
    $p.AddArc($x, $y, $d, $d, 180, 90); $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90); $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure(); return , $p
}

# USB üç dişlisi: 256 birimlik tuvalde, (dx,dy) kaydırmayla (gölge için)
function Trident($g, [single]$dx, [single]$dy, $govdeRengi, $solRenk, $sagRenk, [single]$kalin) {
    $pen = New-Object System.Drawing.Pen $govdeRengi, $kalin
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round'
    $b = New-Object System.Drawing.SolidBrush $govdeRengi
    # gövde
    $g.DrawLine($pen, 128 + $dx, 196 + $dy, 128 + $dx, 70 + $dy)
    # ok ucu
    $ok = [System.Drawing.PointF[]]@(
        [System.Drawing.PointF]::new(128 + $dx, 26 + $dy),
        [System.Drawing.PointF]::new(100 + $dx, 74 + $dy),
        [System.Drawing.PointF]::new(156 + $dx, 74 + $dy))
    $g.FillPolygon($b, $ok)
    # sol kol (daire uçlu)
    $g.DrawLines($pen, [System.Drawing.PointF[]]@(
        [System.Drawing.PointF]::new(128 + $dx, 168 + $dy),
        [System.Drawing.PointF]::new(76 + $dx, 132 + $dy),
        [System.Drawing.PointF]::new(76 + $dx, 108 + $dy)))
    # sağ kol (kare uçlu)
    $g.DrawLines($pen, [System.Drawing.PointF[]]@(
        [System.Drawing.PointF]::new(128 + $dx, 146 + $dy),
        [System.Drawing.PointF]::new(182 + $dx, 112 + $dy),
        [System.Drawing.PointF]::new(182 + $dx, 92 + $dy)))
    # taban dairesi
    $g.FillEllipse($b, 128 + $dx - 24, 200 + $dy - 24, 48, 48)
    # uç noktalar
    $sb = New-Object System.Drawing.SolidBrush $solRenk
    $g.FillEllipse($sb, 76 + $dx - 19, 96 + $dy - 19, 38, 38)
    $rb = New-Object System.Drawing.SolidBrush $sagRenk
    $kare = Yuvarlak (182 + $dx - 18) (80 + $dy - 18) 36 36 6
    $g.FillPath($rb, $kare)
    $pen.Dispose(); $b.Dispose(); $sb.Dispose(); $rb.Dispose(); $kare.Dispose()
}

function Ciz([int]$n) {
    $k = 4                                     # süper örnekleme
    $tuval = 256 * $k
    $big = New-Object System.Drawing.Bitmap $tuval, $tuval
    $g = [System.Drawing.Graphics]::FromImage($big)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.ScaleTransform($k, $k)
    $kucuk = $n -le 24

    # zemin: köşegen degrade + üstte ince parlaklık
    $zemin = Yuvarlak 4 4 248 248 54
    $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush ([System.Drawing.PointF]::new(0, 0)), ([System.Drawing.PointF]::new(256, 256)), (Renk 255 57 73 171), (Renk 255 2 136 209)
    $g.FillPath($bg, $zemin)
    if (-not $kucuk) {
        $par = Yuvarlak 4 4 248 124 54
        $pb = New-Object System.Drawing.Drawing2D.LinearGradientBrush ([System.Drawing.PointF]::new(0, 4)), ([System.Drawing.PointF]::new(0, 128)), (Renk 60 255 255 255), (Renk 0 255 255 255)
        $g.FillPath($pb, $par)
        $kenar = New-Object System.Drawing.Pen (Renk 70 255 255 255), 3
        $g.DrawPath($kenar, $zemin)
    }

    $kalin = if ($kucuk) { 30 } else { 20 }
    $sari = Renk 255 255 213 79
    $cam = Renk 255 77 208 225
    if (-not $kucuk) { Trident $g 0 7 (Renk 70 0 20 60) (Renk 70 0 20 60) (Renk 70 0 20 60) $kalin }
    Trident $g 0 0 ([System.Drawing.Color]::White) $sari $cam $kalin
    $g.Dispose()

    $bmp = New-Object System.Drawing.Bitmap $n, $n
    $g2 = [System.Drawing.Graphics]::FromImage($bmp)
    $g2.InterpolationMode = 'HighQualityBicubic'
    $g2.PixelOffsetMode = 'HighQuality'
    $g2.CompositingQuality = 'HighQuality'
    $g2.DrawImage($big, 0, 0, $n, $n)
    $g2.Dispose(); $big.Dispose()
    $ms = New-Object System.IO.MemoryStream
    if ($n -ge 256) {
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    } else {
        # Klasik ICO girdisi: BITMAPINFOHEADER + 32 bit BGRA (alttan üste) + 1 bit AND maskesi
        $bw = New-Object System.IO.BinaryWriter $ms
        $bw.Write([UInt32]40); $bw.Write([Int32]$n); $bw.Write([Int32]($n * 2))
        $bw.Write([UInt16]1); $bw.Write([UInt16]32); $bw.Write([UInt32]0)
        $bw.Write([UInt32]($n * $n * 4)); $bw.Write([Int32]0); $bw.Write([Int32]0); $bw.Write([UInt32]0); $bw.Write([UInt32]0)
        for ($y = $n - 1; $y -ge 0; $y--) {
            for ($x = 0; $x -lt $n; $x++) {
                $c = $bmp.GetPixel($x, $y)
                $bw.Write([byte]$c.B); $bw.Write([byte]$c.G); $bw.Write([byte]$c.R); $bw.Write([byte]$c.A)
            }
        }
        $stride = [int]([Math]::Ceiling($n / 32.0) * 4)
        $bw.Write((New-Object byte[] ($stride * $n)))
        $bw.Flush()
    }
    $bmp.Dispose()
    return , $ms.ToArray()
}

$sizes = 16, 24, 32, 48, 64, 128, 256
$imgs = foreach ($n in $sizes) { , (Ciz $n) }
$fs = [System.IO.File]::Create((Resolve-Path -LiteralPath (Split-Path $Cikti) | Join-Path -ChildPath (Split-Path $Cikti -Leaf)))
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $n = $sizes[$i]
    $bw.Write([byte]($(if ($n -ge 256) { 0 } else { $n }))); $bw.Write([byte]($(if ($n -ge 256) { 0 } else { $n })))
    $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([UInt16]1); $bw.Write([UInt16]32)
    $bw.Write([UInt32]$imgs[$i].Length); $bw.Write([UInt32]$offset)
    $offset += $imgs[$i].Length
}
foreach ($d in $imgs) { $bw.Write($d) }
$bw.Dispose()
"simge: $Cikti"
