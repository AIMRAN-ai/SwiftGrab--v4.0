# ╔══════════════════════════════════════════════════════════════════╗
# ║  SwiftGrab — PNG to Multi-Resolution ICO Converter             ║
# ║  Converts each PNG design into a proper Windows .ico file      ║
# ║  containing 256×256, 128×128, 64×64, 48×48, 32×32, 16×16      ║
# ╚══════════════════════════════════════════════════════════════════╝
#
# Source files expected in this folder:
#   1design.png   → icon_aqua.ico     (Teal/Cyan globe)
#   2design.png   → icon_sunset.ico   (Orange/Warm globe)
#   design3.png   → icon_cosmic.ico   (Purple/Dark globe)
#   4 design.png  → icon_classic.ico  (4th design)
#
# Each .ico contains 6 embedded sizes for crisp display at all scales.
# Run: powershell -ExecutionPolicy Bypass -File ConvertPngToIco.ps1

param(
    [string]$IconDir = $PSScriptRoot
)

Add-Type -AssemblyName System.Drawing

# ── Mapping: source PNG → output ICO name ──────────────────────────
$mappings = @(
    @{ Src = "1design.png";  Dst = "icon_aqua.ico";    Label = "Aqua"    },
    @{ Src = "2design.png";  Dst = "icon_sunset.ico";  Label = "Sunset"  },
    @{ Src = "design3.png";  Dst = "icon_cosmic.ico";  Label = "Cosmic"  },
    @{ Src = "4 design.png"; Dst = "icon_classic.ico";  Label = "Classic" }
)

# ── ICO sizes to embed (largest first) ─────────────────────────────
$sizes = @(256, 128, 64, 48, 32, 16)

function Resize-Image {
    param(
        [System.Drawing.Image]$Source,
        [int]$Width,
        [int]$Height
    )
    $bmp = New-Object System.Drawing.Bitmap($Width, $Height, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $bmp.SetResolution(96, 96)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.SmoothingMode     = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
    $g.PixelOffsetMode   = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $g.DrawImage($Source, 0, 0, $Width, $Height)
    $g.Dispose()
    return $bmp
}

function Convert-PngToIco {
    param(
        [string]$PngPath,
        [string]$IcoPath,
        [int[]]$Sizes
    )

    $srcImage = [System.Drawing.Image]::FromFile($PngPath)

    # Make the source square (crop to center if not square)
    $minDim = [Math]::Min($srcImage.Width, $srcImage.Height)
    $cropX = [int](($srcImage.Width  - $minDim) / 2)
    $cropY = [int](($srcImage.Height - $minDim) / 2)
    $cropRect = New-Object System.Drawing.Rectangle($cropX, $cropY, $minDim, $minDim)

    $squareBmp = New-Object System.Drawing.Bitmap($minDim, $minDim, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($squareBmp)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.DrawImage($srcImage, (New-Object System.Drawing.Rectangle(0, 0, $minDim, $minDim)), $cropRect, [System.Drawing.GraphicsUnit]::Pixel)
    $g.Dispose()
    $srcImage.Dispose()

    # Generate each size as PNG bytes
    $pngEntries = @()
    foreach ($size in $Sizes) {
        $resized = Resize-Image -Source $squareBmp -Width $size -Height $size
        $ms = New-Object System.IO.MemoryStream
        $resized.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $pngEntries += @{
            Width  = $size
            Height = $size
            Bytes  = $ms.ToArray()
        }
        $ms.Dispose()
        $resized.Dispose()
    }
    $squareBmp.Dispose()

    # ── Build ICO file binary format ────────────────────────────────
    # ICO header: 6 bytes
    #   Reserved (2) + Type (2, =1 for ICO) + Count (2)
    # Each directory entry: 16 bytes
    # Then PNG data blocks

    $entryCount = $pngEntries.Count
    $headerSize = 6
    $dirEntrySize = 16
    $dataOffset = $headerSize + ($dirEntrySize * $entryCount)

    $icoStream = New-Object System.IO.MemoryStream
    $writer = New-Object System.IO.BinaryWriter($icoStream)

    # ICO Header
    $writer.Write([UInt16]0)           # Reserved
    $writer.Write([UInt16]1)           # Type: 1 = ICO
    $writer.Write([UInt16]$entryCount) # Number of images

    # Calculate offsets
    $currentOffset = $dataOffset
    foreach ($entry in $pngEntries) {
        $w = if ($entry.Width  -ge 256) { 0 } else { [byte]$entry.Width }
        $h = if ($entry.Height -ge 256) { 0 } else { [byte]$entry.Height }

        $writer.Write([byte]$w)                    # Width (0 = 256)
        $writer.Write([byte]$h)                    # Height (0 = 256)
        $writer.Write([byte]0)                     # Color palette
        $writer.Write([byte]0)                     # Reserved
        $writer.Write([UInt16]1)                   # Color planes
        $writer.Write([UInt16]32)                  # Bits per pixel
        $writer.Write([UInt32]$entry.Bytes.Length)  # Size of PNG data
        $writer.Write([UInt32]$currentOffset)       # Offset from start of file

        $currentOffset += $entry.Bytes.Length
    }

    # Write PNG data blocks
    foreach ($entry in $pngEntries) {
        $writer.Write($entry.Bytes)
    }

    $writer.Flush()

    # Write to file
    [System.IO.File]::WriteAllBytes($IcoPath, $icoStream.ToArray())

    $writer.Dispose()
    $icoStream.Dispose()
}

# ── Main conversion loop ───────────────────────────────────────────

$successCount = 0
foreach ($map in $mappings) {
    $srcPath = Join-Path $IconDir $map.Src
    $dstPath = Join-Path $IconDir $map.Dst

    if (-not (Test-Path $srcPath)) {
        Write-Host "[SKIP] Source not found: $($map.Src)" -ForegroundColor Yellow
        continue
    }

    Write-Host "Converting $($map.Src) -> $($map.Dst) [$($map.Label)]..." -NoNewline
    try {
        Convert-PngToIco -PngPath $srcPath -IcoPath $dstPath -Sizes $sizes
        $fileInfo = Get-Item $dstPath
        Write-Host " OK $([Math]::Round($fileInfo.Length / 1024, 1)) KB" -ForegroundColor Green
        $successCount++
    }
    catch {
        Write-Host " FAIL $($_.Exception.Message)" -ForegroundColor Red
    }
}

# Also copy PNGs with standardized names for the Settings UI preview
$pngMappings = @(
    @{ Src = "1design.png";  Dst = "icon_aqua.png"    },
    @{ Src = "2design.png";  Dst = "icon_sunset.png"  },
    @{ Src = "design3.png";  Dst = "icon_cosmic.png"  },
    @{ Src = "4 design.png"; Dst = "icon_classic.png" }
)
foreach ($pm in $pngMappings) {
    $s = Join-Path $IconDir $pm.Src
    $d = Join-Path $IconDir $pm.Dst
    if (Test-Path $s) {
        Copy-Item $s $d -Force
        Write-Host "Copied preview: $($pm.Dst)" -ForegroundColor Cyan
    }
}

Write-Host ""
$msg1 = "Done: $successCount of $($mappings.Count) icons converted."
Write-Host $msg1 -ForegroundColor White
$joinedSizes = $sizes -join ", "
$msg2 = "ICO files contain sizes: ${joinedSizes}px"
Write-Host $msg2 -ForegroundColor Gray
