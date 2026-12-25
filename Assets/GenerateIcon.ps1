<#
.SYNOPSIS
    Converts a source PNG logo to a multi-resolution .ico file for the SwiftGrab EXE,
    and copies developer photo + logo images into the Assets folder.

.DESCRIPTION
    Run this script from the project root.  It requires:
      1. A source logo PNG  (default: Assets\Images\SwiftGrab-Logo.png)
      2. A developer photo  (default: Assets\Images\developer-photo.png)

    It produces:
      - Assets\icon.ico   (16/32/48/64/128/256 px, used as ApplicationIcon for EXE)
      - Assets\Images\SwiftGrab-Logo.png  (used in About dialog)
      - Assets\Images\developer-photo.png (used in About dialog)

.NOTES
    Uses System.Drawing (available on Windows with .NET 8 / WPF projects).
#>
param(
    [string]$LogoPath      = "Assets\Images\SwiftGrab-Logo.png",
    [string]$OutputIcoPath = "Assets\icon.ico"
)

Add-Type -AssemblyName System.Drawing

if (-not (Test-Path $LogoPath)) {
    Write-Error "Logo source not found at '$LogoPath'. Place your SwiftGrab logo there first."
    exit 1
}

$sizes = @(16, 32, 48, 64, 128, 256)
$source = [System.Drawing.Image]::FromFile((Resolve-Path $LogoPath))

# Build ICO binary
$ms = New-Object System.IO.MemoryStream

# ICO header: reserved(2) + type=1(2) + count(2)
$writer = New-Object System.IO.BinaryWriter($ms)
$writer.Write([UInt16]0)          # reserved
$writer.Write([UInt16]1)          # type = ICO
$writer.Write([UInt16]$sizes.Count) # image count

# Pre-render each size into PNG byte arrays
$pngDataList = @()
foreach ($sz in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap($source, $sz, $sz)
    $pngMs = New-Object System.IO.MemoryStream
    $bmp.Save($pngMs, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngDataList += , $pngMs.ToArray()
    $pngMs.Dispose()
    $bmp.Dispose()
}

# Directory entries offset starts after header (6) + entries (16 * count)
$dataOffset = 6 + (16 * $sizes.Count)

for ($i = 0; $i -lt $sizes.Count; $i++) {
    $sz = $sizes[$i]
    $data = $pngDataList[$i]
    $widthByte  = if ($sz -ge 256) { 0 } else { [byte]$sz }
    $heightByte = if ($sz -ge 256) { 0 } else { [byte]$sz }

    $writer.Write([byte]$widthByte)   # width
    $writer.Write([byte]$heightByte)  # height
    $writer.Write([byte]0)            # color palette
    $writer.Write([byte]0)            # reserved
    $writer.Write([UInt16]1)          # color planes
    $writer.Write([UInt16]32)         # bits per pixel
    $writer.Write([UInt32]$data.Length) # image data size
    $writer.Write([UInt32]$dataOffset) # offset to image data

    $dataOffset += $data.Length
}

# Write image data
foreach ($data in $pngDataList) {
    $writer.Write($data)
}

$writer.Flush()

# Ensure output directory exists
$outDir = Split-Path $OutputIcoPath
if ($outDir -and -not (Test-Path $outDir)) { New-Item -ItemType Directory -Path $outDir -Force | Out-Null }

[System.IO.File]::WriteAllBytes((Join-Path $PWD $OutputIcoPath), $ms.ToArray())
$ms.Dispose()
$source.Dispose()

Write-Host "✅ ICO generated: $OutputIcoPath (sizes: $($sizes -join ', '))" -ForegroundColor Green
Write-Host ""
Write-Host "Next steps:" -ForegroundColor Cyan
Write-Host "  1. Place your SwiftGrab logo at:    Assets\Images\SwiftGrab-Logo.png"
Write-Host "  2. Place your developer photo at:   Assets\Images\developer-photo.png"
Write-Host "  3. Rebuild the project to embed the icon into the EXE."
