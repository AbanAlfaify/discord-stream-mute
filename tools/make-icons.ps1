# Draws the watcher's tray icons into assets\. Run it again after changing a shape or a color, and commit the
# .ico files: the build embeds them as they are, so building needs no drawing library.
#
#   tray-paused.ico, tray-attention.ico                 for a dark taskbar
#   tray-paused-light.ico, tray-attention-light.ico     for a light taskbar
#
# Each holds 16, 20, 24 and 32 px images, one per display scale up to 200%. The shapes are C-States' tray glyph
# on a 16 unit grid: the speaker with its cross, moved up and left to make room for a badge in the lower right
# corner.
param([string]$OutDir = (Join-Path $PSScriptRoot '..\assets'))

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$sizes = 16, 20, 24, 32
$themes = @{
    ''       = @{ Ink = '#FFFFFF'; Accent = '#86B4EC'; Warning = '#F0A766'; OnWarning = '#1F1D1A' }
    '-light' = @{ Ink = '#1F1D1A'; Accent = '#1D5DAE'; Warning = '#A04E0C'; OnWarning = '#FFFFFF' }
}

function New-Pen([string]$color, [single]$width) {
    $pen = New-Object System.Drawing.Pen ([System.Drawing.ColorTranslator]::FromHtml($color)), $width
    $pen.StartCap = $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    return $pen
}

function Draw-Icon([int]$size, [string]$badge, $theme) {
    $bitmap = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bitmap)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.ScaleTransform($size / 16, $size / 16)

    $ink = New-Pen $theme.Ink 1.3
    $speaker = New-Object System.Drawing.Drawing2D.GraphicsPath
    $speaker.AddPolygon([System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF 1.2, 4.4), (New-Object System.Drawing.PointF 3.5, 4.4),
        (New-Object System.Drawing.PointF 6.7, 1.6), (New-Object System.Drawing.PointF 6.7, 10.8),
        (New-Object System.Drawing.PointF 3.5, 8.0), (New-Object System.Drawing.PointF 1.2, 8.0)))
    $g.DrawPath($ink, $speaker)

    $accent = New-Pen $theme.Accent 1.3
    $g.DrawLine($accent, 9.2, 3.0, 12.6, 6.4)
    $g.DrawLine($accent, 12.6, 3.0, 9.2, 6.4)

    # The badge sits on a cleared disc, so the speaker never runs into it.
    $g.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceCopy
    $clear = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::Transparent)
    $g.FillEllipse($clear, 6.4, 6.4, 9.6, 9.6)
    $g.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceOver

    if ($badge -eq 'paused') {
        $bars = New-Pen $theme.Ink 1.6
        $g.DrawLine($bars, 9.7, 8.9, 9.7, 13.9)
        $g.DrawLine($bars, 13.1, 8.9, 13.1, 13.9)
    }
    else {
        $fill = New-Object System.Drawing.SolidBrush ([System.Drawing.ColorTranslator]::FromHtml($theme.Warning))
        $g.FillEllipse($fill, 7.2, 7.2, 8.4, 8.4)
        $mark = New-Pen $theme.OnWarning 1.5
        $g.DrawLine($mark, 11.4, 9.0, 11.4, 11.7)
        $dot = New-Object System.Drawing.SolidBrush ([System.Drawing.ColorTranslator]::FromHtml($theme.OnWarning))
        $g.FillEllipse($dot, 10.55, 12.75, 1.7, 1.7)
    }
    $g.Dispose()

    # The image as an .ico holds it: a 40 byte bitmap header that claims twice the height, the pixels from the
    # bottom row up, then a one bit mask, left empty because the alpha channel says what is transparent.
    $rect = New-Object System.Drawing.Rectangle 0, 0, $size, $size
    $data = $bitmap.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $pixels = New-Object byte[] ($size * $size * 4)
    for ($y = 0; $y -lt $size; $y++) {
        [Runtime.InteropServices.Marshal]::Copy([IntPtr]::Add($data.Scan0, $y * $data.Stride), $pixels, ($size - 1 - $y) * $size * 4, $size * 4)
    }
    $bitmap.UnlockBits($data)
    $bitmap.Dispose()
    $mask = New-Object byte[] ([int][Math]::Ceiling($size / 32) * 4 * $size)

    $stream = New-Object System.IO.MemoryStream
    $w = New-Object System.IO.BinaryWriter $stream
    $w.Write([uint32]40); $w.Write([int32]$size); $w.Write([int32]($size * 2)); $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]0); $w.Write([uint32]($pixels.Length + $mask.Length))
    $w.Write([int32]0); $w.Write([int32]0); $w.Write([uint32]0); $w.Write([uint32]0)
    $w.Write($pixels); $w.Write($mask)
    $w.Flush()
    return , $stream.ToArray()
}

# An .ico file: a 6 byte header, a 16 byte entry per image, then the images.
function Write-Ico([string]$path, [byte[][]]$images) {
    $out = New-Object System.IO.MemoryStream
    $w = New-Object System.IO.BinaryWriter $out
    $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$images.Count)
    $offset = 6 + 16 * $images.Count
    for ($i = 0; $i -lt $images.Count; $i++) {
        $w.Write([byte]$sizes[$i]); $w.Write([byte]$sizes[$i]); $w.Write([byte]0); $w.Write([byte]0)
        $w.Write([uint16]1); $w.Write([uint16]32)
        $w.Write([uint32]$images[$i].Length); $w.Write([uint32]$offset)
        $offset += $images[$i].Length
    }
    foreach ($image in $images) { $w.Write($image) }
    $w.Flush()
    [IO.File]::WriteAllBytes($path, $out.ToArray())
}

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
foreach ($suffix in $themes.Keys) {
    foreach ($badge in 'paused', 'attention') {
        $images = foreach ($size in $sizes) { , (Draw-Icon $size $badge $themes[$suffix]) }
        $path = Join-Path $OutDir "tray-$badge$suffix.ico"
        Write-Ico $path $images
        "Wrote $path ($((Get-Item $path).Length) bytes)"
    }
}
