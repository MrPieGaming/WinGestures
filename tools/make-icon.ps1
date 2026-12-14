# Generates src/WinGestures/Resources/WinGestures.ico (multi-size, 32-bit).
# Run from the repository root:  powershell -ExecutionPolicy Bypass -File tools\make-icon.ps1
Add-Type -AssemblyName System.Drawing

$out = Join-Path $PSScriptRoot '..\src\WinGestures\Resources\WinGestures.ico'
$sizes = 16, 20, 24, 32, 40, 48, 64, 256

function New-IconBitmap([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)

    # Rounded square with a blue-violet gradient.
    $inset = [Math]::Max(0.5, $s * 0.03)
    $r = $s * 0.22
    $rect = New-Object System.Drawing.RectangleF $inset, $inset, ($s - 2 * $inset), ($s - 2 * $inset)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = 2 * $r
    $path.AddArc($rect.X, $rect.Y, $d, $d, 180, 90)
    $path.AddArc($rect.Right - $d, $rect.Y, $d, $d, 270, 90)
    $path.AddArc($rect.Right - $d, $rect.Bottom - $d, $d, $d, 0, 90)
    $path.AddArc($rect.X, $rect.Bottom - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 37, 99, 235)), ([System.Drawing.Color]::FromArgb(255, 124, 58, 237)), 45
    $g.FillPath($brush, $path)

    $white = [System.Drawing.Brushes]::White
    $w = [Math]::Max(1.6, $s * 0.10)

    # Horizontal double arrow (desktop swipe).
    $y = $s * 0.62
    $x1 = $s * 0.18; $x2 = $s * 0.82
    $head = $s * 0.16
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), $w
    $g.DrawLine($pen, [single]($x1 + $head * 0.6), [single]$y, [single]($x2 - $head * 0.6), [single]$y)
    $left = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF $x1, $y),
        (New-Object System.Drawing.PointF ($x1 + $head), ($y - $head * 0.85)),
        (New-Object System.Drawing.PointF ($x1 + $head), ($y + $head * 0.85)))
    $right = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF $x2, $y),
        (New-Object System.Drawing.PointF ($x2 - $head), ($y - $head * 0.85)),
        (New-Object System.Drawing.PointF ($x2 - $head), ($y + $head * 0.85)))
    $g.FillPolygon($white, $left)
    $g.FillPolygon($white, $right)

    # Up arrowhead (Task View / scroll).
    $cx = $s * 0.5; $top = $s * 0.16; $hh = $s * 0.22
    $up = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF $cx, $top),
        (New-Object System.Drawing.PointF ($cx - $hh * 0.95), ($top + $hh)),
        (New-Object System.Drawing.PointF ($cx + $hh * 0.95), ($top + $hh)))
    $g.FillPolygon($white, $up)

    $g.Dispose()
    return $bmp
}

# Each image is stored as a classic 32-bit DIB (BITMAPINFOHEADER + BGRA rows bottom-up + AND mask);
# the 256 px image is stored as PNG, as Windows expects.
$images = @()
foreach ($s in $sizes) {
    $bmp = New-IconBitmap $s
    $ms = New-Object System.IO.MemoryStream
    if ($s -ge 256) {
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    } else {
        $bw = New-Object System.IO.BinaryWriter $ms
        $bw.Write([int]40); $bw.Write([int]$s); $bw.Write([int]($s * 2))
        $bw.Write([int16]1); $bw.Write([int16]32); $bw.Write([int]0)
        $maskStride = [int]([Math]::Ceiling($s / 32.0) * 4)
        $bw.Write([int]($s * $s * 4 + $maskStride * $s))
        $bw.Write([int]0); $bw.Write([int]0); $bw.Write([int]0); $bw.Write([int]0)
        for ($y = $s - 1; $y -ge 0; $y--) {
            for ($x = 0; $x -lt $s; $x++) {
                $c = $bmp.GetPixel($x, $y)
                $bw.Write([byte]$c.B); $bw.Write([byte]$c.G); $bw.Write([byte]$c.R); $bw.Write([byte]$c.A)
            }
        }
        for ($y = $s - 1; $y -ge 0; $y--) {
            $row = New-Object byte[] $maskStride
            for ($x = 0; $x -lt $s; $x++) {
                if ($bmp.GetPixel($x, $y).A -eq 0) { $row[[int][Math]::Floor($x / 8)] = $row[[int][Math]::Floor($x / 8)] -bor (0x80 -shr ($x % 8)) }
            }
            $bw.Write($row)
        }
        $bw.Flush()
    }
    $images += , @($s, $ms.ToArray())
    $bmp.Dispose()
}

$fs = [System.IO.File]::Create($out)
$w = New-Object System.IO.BinaryWriter $fs
$w.Write([int16]0); $w.Write([int16]1); $w.Write([int16]$images.Count)
$offset = 6 + 16 * $images.Count
foreach ($img in $images) {
    $s = $img[0]; $data = $img[1]
    $dim = if ($s -ge 256) { 0 } else { $s }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([int16]1); $w.Write([int16]32); $w.Write([int]$data.Length); $w.Write([int]$offset)
    $offset += $data.Length
}
foreach ($img in $images) { $w.Write([byte[]]$img[1]) }
$w.Close()
Write-Host "Wrote $out"
