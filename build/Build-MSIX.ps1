# Build an unsigned package by default. Signing uses an existing certificate.
[CmdletBinding()]
param(
    [ValidateSet("Debug","Release")][string]$Configuration = "Release",
    [ValidateSet("win-x64","win-arm64")][string]$Platform = "win-x64",
    [string]$Version,
    [string]$PublishDirectory,
    [string]$CertificateThumbprint,
    [switch]$SkipRestore,
    [switch]$SkipRust,
    [switch]$ForceMakeAppx
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root "SwiftGrab.csproj"
if (!$Version) { $Version = ([xml](Get-Content $project -Raw)).SelectSingleNode('//Version').InnerText }
if ($Version -match '^\d+\.\d+\.\d+$') { $Version += '.0' }
if ($Version -notmatch '^\d+\.\d+\.\d+\.\d+$') { throw "Expected a numeric package version" }
$arch = $Platform.Substring(4)
$sdk = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\makeappx.exe" |
    Sort-Object { [version]$_.Directory.Parent.Name } -Descending | Select-Object -First 1
if (!$sdk) { throw "Install the Windows SDK with MakeAppx" }
$output = Join-Path $root "artifacts\msix"
$stage = Join-Path $output ("stage-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage -Force | Out-Null
try {
    if ($PublishDirectory) {
        Copy-Item -Path (Join-Path $PublishDirectory '*') -Destination $stage -Recurse
    } else {
        $options = @()
        if ($SkipRestore) { $options += "--no-restore" }
        dotnet publish $project -c $Configuration -r $Platform --self-contained true "-p:Version=$Version" -o $stage @options
        if ($LASTEXITCODE) { throw "Publish failed" }
    }
    if (!(Test-Path "$stage\SwiftGrab.exe")) { throw "Missing SwiftGrab.exe" }
    [xml]$manifest = Get-Content "$root\Package.appxmanifest" -Raw
    $manifest.Package.Identity.Version = $Version
    $manifest.Package.Identity.ProcessorArchitecture = $arch
    $manifest.Save("$stage\AppxManifest.xml")
    New-Item -ItemType Directory -Force "$stage\Assets" | Out-Null
    foreach ($name in 'Square44x44Logo','Square150x150Logo') {
        Copy-Item "$root\Assets\Images\$name.scale-100.png" "$stage\Assets\$name.png"
    }
    Copy-Item "$root\Assets\Images\Square44x44Logo.scale-100.png" "$stage\Assets\StoreLogo.png"
    $package = Join-Path $output "SwiftGrab-$Version-$arch.msix"
    & $sdk.FullName pack /o /nc /d $stage /p $package
    if ($LASTEXITCODE) { throw "MakeAppx failed" }
    if ($CertificateThumbprint) {
        $signTool = Join-Path $sdk.DirectoryName 'signtool.exe'
        & $signTool sign /fd SHA256 /sha1 $CertificateThumbprint $package
        if ($LASTEXITCODE) { throw "Signing failed" }
        & $signTool verify /pa $package
        if ($LASTEXITCODE) { throw "Signature verification failed" }
    } else { Write-Warning "Unsigned MSIX. Sign before installation." }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($package)
    try {
        foreach ($entry in 'AppxManifest.xml','SwiftGrab.exe','AppxBlockMap.xml') {
            if (!$zip.GetEntry($entry)) { throw "Missing $entry in package" }
        }
    } finally { $zip.Dispose() }
    Get-Item -LiteralPath $package
} finally {
    if ((Split-Path -Parent (Resolve-Path -LiteralPath $stage).Path) -eq $output) {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}
