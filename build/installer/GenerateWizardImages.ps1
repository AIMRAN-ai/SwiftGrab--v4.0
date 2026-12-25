# GenerateWizardImages.ps1
# Generates Inno Setup wizard BMP images from the SwiftGrab logo.
# Run from the build\installer directory or pass parameters.
#
# Outputs:
#   WizardImage.bmp       — 164×314 left-panel image (logo + branding on dark background)
#   WizardSmallImage.bmp  — 55×58  top-right corner image (logo only)
#
# Usage:
#   .\GenerateWizardImages.ps1                           # auto-detect logo and version
#   .\GenerateWizardImages.ps1 -Version "3.0.0"          # explicit version
#   .\GenerateWizardImages.ps1 -LogoPath "C:\logo.png"   # explicit logo path

param(
    [string]$LogoPath  = "",
    [string]$OutputDir = "",
    [string]$Version   = "3.0.0"
)

Add-Type -AssemblyName System.Drawing

$ErrorActionPreference = "Stop"
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path

# ── Resolve logo path ──
if ([string]::IsNullOrWhiteSpace($LogoPath)) {
    $projectDir = Split-Path -Parent (Split-Path -Parent $scriptDir)
    $LogoPath = Join-Path $projectDir "Assets\Images\SwiftGrab-Logo.png"
}

# ── Resolve output directory ──
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = $scriptDir
}

# ── Resolve version from csproj if not supplied ──
if ([string]::IsNullOrWhiteSpace($Version)) {
    try {
        $projectDir2 = Split-Path -Parent (Split-Path -Parent $scriptDir)
        $csprojPath = Join-Path $projectDir2 "SwiftGrab.csproj"
        if (Test-Path $csprojPath) {
            [xml]$proj = Get-Content $csprojPath -Raw
            $projVersion = $proj.Project.PropertyGroup.Version | Select-Object -First 1
            if (-not [string]::IsNullOrWhiteSpace($projVersion)) {
                $Version = $projVersion.Trim()
            }
        }
    } catch { }
}
if ([string]::IsNullOrWhiteSpace($Version)) { $Version = "3.0.0" }

if (-not (Test-Path $LogoPath)) {
    Write-Host "[ERROR] Logo not found: $LogoPath" -ForegroundColor Red
    Write-Host "  Expected at: Assets\Images\SwiftGrab-Logo.png" -ForegroundColor Yellow
    exit 1
}

Write-Host "Generating Inno Setup wizard images..." -ForegroundColor Cyan
Write-Host "  Logo    : $LogoPath"
Write-Host "  Version : v$Version"
Write-Host "  Output  : $OutputDir"
Write-Host ""

# Load source logo
$logo = [System.Drawing.Image]::FromFile($LogoPath)

# ─────────────────────────────────────────────────────────
# 1. WizardImage.bmp — 164×314 (sidebar panel)
#    Dark background (#0D0D15) with logo centered,
#    app name, subtitle, and version text.
# ─────────────────────────────────────────────────────────
$wizWidth  = 164
$wizHeight = 314
$bmpWizard = New-Object System.Drawing.Bitmap $wizWidth, $wizHeight
$g = [System.Drawing.Graphics]::FromImage($bmpWizard)
$g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
$g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
$g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality

# Background — matches SwiftGrab's dark theme (#0D0D15)
$bgColor = [System.Drawing.Color]::FromArgb(13, 13, 21)
$g.Clear($bgColor)

# Draw a subtle gradient accent line at the top
$accentBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(0, 188, 212))  # Teal accent
$g.FillRectangle($accentBrush, 0, 0, $wizWidth, 3)

# Draw logo centered horizontally, positioned in the upper-middle area
$logoSize = 120
$logoX = [math]::Floor(($wizWidth - $logoSize) / 2)
$logoY = 45
$g.DrawImage($logo, $logoX, $logoY, $logoSize, $logoSize)

# Draw app name below logo
$fontFamily = "Segoe UI"
$titleFont = New-Object System.Drawing.Font($fontFamily, 14, [System.Drawing.FontStyle]::Bold)
$subtitleFont = New-Object System.Drawing.Font($fontFamily, 7, [System.Drawing.FontStyle]::Regular)
$taglineFont = New-Object System.Drawing.Font($fontFamily, 6, [System.Drawing.FontStyle]::Italic)
$whiteBrush = [System.Drawing.Brushes]::White
$grayBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(160, 160, 180))
$tealBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(0, 188, 212))

$titleFormat = New-Object System.Drawing.StringFormat
$titleFormat.Alignment = [System.Drawing.StringAlignment]::Center

$titleY = $logoY + $logoSize + 12
$g.DrawString("SwiftGrab", $titleFont, $whiteBrush, [float]($wizWidth / 2), [float]$titleY, $titleFormat)

$subtitleY = $titleY + 28
$g.DrawString("Download Manager", $subtitleFont, $grayBrush, [float]($wizWidth / 2), [float]$subtitleY, $titleFormat)

# Tagline
$taglineY = $subtitleY + 18
$g.DrawString("Powered by Rust Engine", $taglineFont, $tealBrush, [float]($wizWidth / 2), [float]$taglineY, $titleFormat)

# Version text at the bottom
$versionFont = New-Object System.Drawing.Font($fontFamily, 6.5, [System.Drawing.FontStyle]::Regular)
$dimBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(100, 100, 120))
$g.DrawString("v$Version", $versionFont, $dimBrush, [float]($wizWidth / 2), [float]($wizHeight - 22), $titleFormat)

# Bottom accent line
$g.FillRectangle($accentBrush, 0, ($wizHeight - 3), $wizWidth, 3)

$g.Dispose()

$wizardPath = Join-Path $OutputDir "WizardImage.bmp"
$bmpWizard.Save($wizardPath, [System.Drawing.Imaging.ImageFormat]::Bmp)
$bmpWizard.Dispose()
Write-Host "  [OK] WizardImage.bmp (${wizWidth}x${wizHeight})" -ForegroundColor Green

# ─────────────────────────────────────────────────────────
# 2. WizardSmallImage.bmp — 55×58 (top-right corner)
#    Logo scaled to fit with a small margin on dark bg.
# ─────────────────────────────────────────────────────────
$smallW = 55
$smallH = 58
$bmpSmall = New-Object System.Drawing.Bitmap $smallW, $smallH
$g2 = [System.Drawing.Graphics]::FromImage($bmpSmall)
$g2.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
$g2.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
$g2.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
$g2.Clear($bgColor)

$margin = 4
$sLogoSize = [math]::Min($smallW, $smallH) - ($margin * 2)
$sX = [math]::Floor(($smallW - $sLogoSize) / 2)
$sY = [math]::Floor(($smallH - $sLogoSize) / 2)
$g2.DrawImage($logo, $sX, $sY, $sLogoSize, $sLogoSize)
$g2.Dispose()

$smallPath = Join-Path $OutputDir "WizardSmallImage.bmp"
$bmpSmall.Save($smallPath, [System.Drawing.Imaging.ImageFormat]::Bmp)
$bmpSmall.Dispose()
Write-Host "  [OK] WizardSmallImage.bmp (${smallW}x${smallH})" -ForegroundColor Green

# Cleanup GDI+ resources
$logo.Dispose()
$titleFont.Dispose()
$subtitleFont.Dispose()
$taglineFont.Dispose()
$versionFont.Dispose()
$grayBrush.Dispose()
$tealBrush.Dispose()
$dimBrush.Dispose()
$accentBrush.Dispose()

Write-Host ""
Write-Host "Wizard images generated in: $OutputDir" -ForegroundColor Cyan
