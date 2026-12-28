# Inno Setup 6.3+ and the .NET 10 SDK are required.
param(
    [ValidateSet("Debug","Release")][string]$Configuration = "Release",
    [ValidateSet("win-x64","win-arm64")][string]$Platform = "win-x64",
    [string]$Version,
    # A finished folder, for example from Build-Complete-Package.ps1. Without it the script publishes SwiftGrab only.
    [string]$PublishDirectory,
    [switch]$SkipPublish,
    [switch]$SkipRustBuild,
    [switch]$SkipWizardImages
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'SwiftGrab.csproj'
if (!$Version) { $Version = ([xml](Get-Content $project -Raw)).SelectSingleNode('//Version').InnerText }
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Use a three-part version" }
$publish = Join-Path $root "artifacts\publish\installer\$Platform"
if ($PublishDirectory) { $publish = (Resolve-Path $PublishDirectory).Path; $SkipPublish = $true }
$compiler = Get-Command iscc.exe -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source
if (!$compiler) {
    $compiler = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (!$compiler) { throw "Install Inno Setup 6.3 or newer and make ISCC.exe available." }
if (!$SkipPublish) {
    dotnet publish $project -c $Configuration -r $Platform --self-contained true "-p:Version=$Version" -o $publish
    if ($LASTEXITCODE) { throw "Publish failed" }
}
if (!(Test-Path "$publish\SwiftGrab.exe")) { throw "Missing SwiftGrab.exe" }
& $compiler /Qp "/DMyAppVersion=$Version" "/DPlatform=$Platform" "/DPublishDir=$publish" "$PSScriptRoot\installer\SwiftGrab.iss" | Out-Host
if ($LASTEXITCODE) { throw "Installer compilation failed" }
Get-Item "$root\artifacts\installer\SwiftGrabSetup-$Version-$Platform.exe"
