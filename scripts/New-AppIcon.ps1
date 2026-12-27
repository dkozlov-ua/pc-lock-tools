<#
.SYNOPSIS
    Draws the icon of PC lock tools: src\PcLockTools\app.ico.

.DESCRIPTION
    The icon is a rounded tile with a closed padlock, the same geometry the tray icon is drawn
    from at run time (src\PcLockTools\Services\TrayIconRenderer.cs, ClosedPath), so the two match.
    The tray tile is one flat colour that says whether the app is on; this one, the app's (window,
    setup, Start menu, Installed apps), runs from indigo to blue.

    Every size is drawn from the same geometry rather than scaled from one bitmap, so the small
    sizes stay sharp. The .ico holds 16-64 px as 32-bit DIBs, which every consumer (the shell,
    WPF, System.Drawing) reads, and 256 px as PNG.

    Runs in Windows PowerShell 5.1 or PowerShell 7 on Windows; needs no other tools.

.PARAMETER PreviewPath
    Also writes the 256 px icon as a PNG, to look at.
#>
[CmdletBinding()]
param(
    [string]$PreviewPath
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase

$Root = Split-Path -Parent $PSScriptRoot
$IcoPath = Join-Path $Root 'src\PcLockTools\app.ico'
$Sizes = 16, 20, 24, 32, 40, 48, 64, 256

# TrayIconRenderer.ClosedPath: the padlock on a 16-unit square. TrayIconTests pins the two.
$PadlockPath = 'F0 M 4.8,7 V 5.2 C 4.8,3.3 6.1,2 8,2 C 9.9,2 11.2,3.3 11.2,5.2 V 7 H 9.5 V 5.2 C 9.5,4.2 8.9,3.6 8,3.6 C 7.1,3.6 6.5,4.2 6.5,5.2 V 7 Z M 4.6,7 H 11.4 C 12.1,7 12.6,7.5 12.6,8.2 V 12.6 C 12.6,13.3 12.1,13.8 11.4,13.8 H 4.6 C 3.9,13.8 3.4,13.3 3.4,12.6 V 8.2 C 3.4,7.5 3.9,7 4.6,7 Z M 7.2,9.2 V 11.6 H 8.8 V 9.2 Z'
$TileFrom = '#FF4F46E5'
$TileTo = '#FF0EA5E9'

function New-Color([string]$Hex) { [System.Windows.Media.ColorConverter]::ConvertFromString($Hex) }

# Draws the icon at $Size px and returns it as straight-alpha BGRA.
function New-IconBitmap([int]$Size) {
    $tile = New-Object System.Windows.Media.LinearGradientBrush((New-Color $TileFrom), (New-Color $TileTo), 45)
    $tile.Freeze()
    $padlock = [System.Windows.Media.Geometry]::Parse($PadlockPath)
    $padlock.Freeze()

    $visual = New-Object System.Windows.Media.DrawingVisual
    $dc = $visual.RenderOpen()
    $radius = $Size * 0.22
    $dc.DrawRoundedRectangle($tile, $null, (New-Object System.Windows.Rect(0, 0, $Size, $Size)), $radius, $radius)
    $dc.PushTransform((New-Object System.Windows.Media.ScaleTransform(($Size / 16.0), ($Size / 16.0))))
    $dc.DrawGeometry([System.Windows.Media.Brushes]::White, $null, $padlock)
    $dc.Pop()
    $dc.Close()

    $target = New-Object System.Windows.Media.Imaging.RenderTargetBitmap($Size, $Size, 96, 96, [System.Windows.Media.PixelFormats]::Pbgra32)
    $target.Render($visual)
    $straight = New-Object System.Windows.Media.Imaging.FormatConvertedBitmap($target, [System.Windows.Media.PixelFormats]::Bgra32, $null, 0)
    $straight.Freeze()
    $straight
}

function Get-PngBytes($Bitmap) {
    $encoder = New-Object System.Windows.Media.Imaging.PngBitmapEncoder
    $encoder.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($Bitmap))
    $stream = New-Object System.IO.MemoryStream
    $encoder.Save($stream)
    $stream.ToArray()
}

# BITMAPINFOHEADER, the pixels bottom-up, and an empty AND mask (the alpha says it all).
function Get-DibBytes($Bitmap) {
    $size = $Bitmap.PixelWidth
    $stride = $size * 4
    $pixels = New-Object byte[] ($stride * $size)
    $Bitmap.CopyPixels($pixels, $stride, 0)
    $maskStride = [int]([math]::Floor(($size + 31) / 32)) * 4

    $stream = New-Object System.IO.MemoryStream
    $w = New-Object System.IO.BinaryWriter($stream)
    $w.Write([int]40); $w.Write([int]$size); $w.Write([int]($size * 2))
    $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([int]0)
    $w.Write([int]($stride * $size + $maskStride * $size))
    $w.Write([int]0); $w.Write([int]0); $w.Write([int]0); $w.Write([int]0)
    for ($row = $size - 1; $row -ge 0; $row--) { $w.Write($pixels, $row * $stride, $stride) }
    $w.Write((New-Object byte[] ($maskStride * $size)))
    $w.Flush()
    $stream.ToArray()
}

$images = foreach ($size in $Sizes) {
    $bitmap = New-IconBitmap $size
    $bytes = if ($size -ge 256) { Get-PngBytes $bitmap } else { Get-DibBytes $bitmap }
    [pscustomobject]@{ Size = $size; Bytes = [byte[]]$bytes; Bitmap = $bitmap }
}

$stream = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter($stream)
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$images.Count)
$offset = 6 + 16 * $images.Count
foreach ($image in $images) {
    $dim = if ($image.Size -ge 256) { 0 } else { $image.Size }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([int]$image.Bytes.Length); $w.Write([int]$offset)
    $offset += $image.Bytes.Length
}
foreach ($image in $images) { $w.Write($image.Bytes) }
$w.Flush()
[System.IO.File]::WriteAllBytes($IcoPath, $stream.ToArray())
Write-Host "Wrote $IcoPath ($($Sizes -join ', ') px)"

if ($PreviewPath) {
    $large = ($images | Where-Object { $_.Size -eq 256 }).Bitmap
    [System.IO.File]::WriteAllBytes($PreviewPath, (Get-PngBytes $large))
    Write-Host "Wrote $PreviewPath"
}
