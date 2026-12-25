# ╔══════════════════════════════════════════════════════════════════╗
# ║  SwiftGrab — Generate Extension Icons from Style PNGs          ║
# ║  Creates 16, 32, 48, 128 px variants for each icon style      ║
# ╚══════════════════════════════════════════════════════════════════╝
#
# Source: icon_aqua.png, icon_sunset.png, icon_cosmic.png, icon_classic.png
# Output: icon_aqua_16.png, icon_aqua_32.png, icon_aqua_48.png, icon_aqua_128.png, etc.
#
# Run: powershell -ExecutionPolicy Bypass -File GenerateExtensionIcons.ps1

param(
    [string]$IconDir = $PSScriptRoot
)

Add-Type -AssemblyName System.Drawing

$styles = @("aqua", "sunset", "cosmic", "classic")
$sizes  = @(16, 32, 48, 128)

foreach ($style in $styles) {
    $srcPath = Join-Path $IconDir "icon_${style}.png"
    if (-not (Test-Path $srcPath)) {
        Write-Warning "Source not found: $srcPath — skipping $style"
        continue
    }

    $srcImage = [System.Drawing.Image]::FromFile($srcPath)

    foreach ($size in $sizes) {
        $outPath = Join-Path $IconDir "icon_${style}_${size}.png"

        $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $bmp.SetResolution(96, 96)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.InterpolationMode  = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $g.SmoothingMode      = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
        $g.PixelOffsetMode    = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
        $g.DrawImage($srcImage, 0, 0, $size, $size)
        $g.Dispose()

        $bmp.Save($outPath, [System.Drawing.Imaging.ImageFormat]::Png)
        $bmp.Dispose()

        Write-Host "  Created: icon_${style}_${size}.png"
    }

    $srcImage.Dispose()
    Write-Host "✓ $style icons generated"
}

Write-Host "`nAll extension icon variants generated successfully."
