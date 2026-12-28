# Builds everything a user needs: SwiftGrab.exe, its download tools and the browser extension.
# Creates a ready-to-run folder and ZIP, the extension ZIP, and an installer when Inno Setup is available.
# Requires the .NET 10 SDK and an internet connection. Works in Windows PowerShell 5.1 and PowerShell 7.
param(
    [string]$Version,
    [switch]$SkipInstaller
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'SwiftGrab.csproj'
if (!$Version) { $Version = ([xml](Get-Content $project -Raw)).SelectSingleNode('//Version').InnerText }
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Use a three-part version' }

$artifacts = Join-Path $root 'artifacts'
$name = "SwiftGrab-$Version-win-x64"
$package = Join-Path $artifacts "package/$name"
$tools = Join-Path $package 'tools'
$downloads = Join-Path $artifacts 'tool-downloads'
if (Test-Path $package) { Remove-Item $package -Recurse -Force }
New-Item $tools, $downloads -ItemType Directory -Force | Out-Null

function Get-Text([string]$Url) {
    $content = (Invoke-WebRequest $Url -UseBasicParsing).Content
    if ($content -is [byte[]]) { [Text.Encoding]::UTF8.GetString($content) } else { $content }
}

# Downloads a file and refuses it when its published SHA-256 value is missing or different.
function Get-Verified([string]$Url, [string]$Checksum) {
    if ($Checksum -notmatch '^[0-9a-fA-F]{64}$') { throw "No SHA-256 value for $Url" }
    $file = Join-Path $downloads ($Url.Split('/')[-1])
    if (!(Test-Path $file) -or (Get-FileHash $file).Hash -ne $Checksum) {
        Write-Host "Downloading $Url"
        Invoke-WebRequest $Url -OutFile $file -UseBasicParsing
    }
    if ((Get-FileHash $file).Hash -ne $Checksum) { throw "Checksum mismatch: $Url" }
    $file
}

function Find-Checksum([string]$Text, [string]$File) {
    foreach ($line in $Text -split "`n") {
        if ($line -match '^([0-9a-fA-F]{64})\s+\*?(\S+)\s*$' -and $Matches[2] -eq $File) { return $Matches[1] }
    }
}

function Expand-Tool([string]$Archive) {
    $folder = Join-Path $downloads ([IO.Path]::GetFileNameWithoutExtension($Archive))
    if (Test-Path $folder) { Remove-Item $folder -Recurse -Force }
    Expand-Archive $Archive $folder
    $folder
}

Write-Host "Publishing SwiftGrab $Version"
dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishProfile=SwiftGrab-Exe-win-x64 "-p:Version=$Version" -o $package
if ($LASTEXITCODE) { throw 'Publish failed' }
if (!(Test-Path "$package/SwiftGrab.exe")) { throw 'Missing SwiftGrab.exe' }

$base = 'https://github.com/yt-dlp/yt-dlp/releases/latest/download'
$file = Get-Verified "$base/yt-dlp.exe" (Find-Checksum (Get-Text "$base/SHA2-256SUMS") 'yt-dlp.exe')
Copy-Item $file $tools

# The shared build keeps one copy of the codecs for ffmpeg.exe and ffprobe.exe.
$base = 'https://github.com/BtbN/FFmpeg-Builds/releases/download/latest'
$asset = 'ffmpeg-master-latest-win64-gpl-shared.zip'
$folder = Expand-Tool (Get-Verified "$base/$asset" (Find-Checksum (Get-Text "$base/checksums.sha256") $asset))
Get-ChildItem $folder -Recurse -File | Where-Object { $_.Name -in 'ffmpeg.exe', 'ffprobe.exe' -or $_.Extension -eq '.dll' } | Copy-Item -Destination $tools
Get-ChildItem $folder -Recurse -Filter 'LICENSE*' | Select-Object -First 1 | Copy-Item -Destination "$tools/FFmpeg-LICENSE.txt"

$url = 'https://github.com/denoland/deno/releases/latest/download/deno-x86_64-pc-windows-msvc.zip'
$checksum = [regex]::Match((Get-Text "$url.sha256sum"), '[0-9a-fA-F]{64}').Value
$folder = Expand-Tool (Get-Verified $url $checksum)
Copy-Item "$folder/deno.exe" $tools

# aria2 publishes no checksum file. Services/ToolsManager.cs holds the same address and value.
$folder = Expand-Tool (Get-Verified 'https://github.com/aria2/aria2/releases/download/release-1.37.0/aria2-1.37.0-win-64bit-build1.zip' `
    '67d015301eef0b612191212d564c5bb0a14b5b9c4796b76454276a4d28d9b288')
Get-ChildItem $folder -Recurse -Filter 'aria2c.exe' | Copy-Item -Destination $tools
Get-ChildItem $folder -Recurse -Filter 'COPYING' | Copy-Item -Destination "$tools/aria2-LICENSE.txt"

foreach ($tool in 'yt-dlp.exe', 'ffmpeg.exe', 'ffprobe.exe', 'deno.exe', 'aria2c.exe') {
    if (!(Test-Path "$tools/$tool")) { throw "Missing $tool" }
}
@'
SwiftGrab starts these separate programs. Each keeps its own licence.

yt-dlp   Unlicense   https://github.com/yt-dlp/yt-dlp
FFmpeg   GPL 3       https://github.com/BtbN/FFmpeg-Builds (build scripts and source links)
aria2    GPL 2       https://github.com/aria2/aria2
Deno     MIT         https://github.com/denoland/deno
'@ | Set-Content "$tools/THIRD-PARTY.txt" -Encoding ASCII

$extension = Join-Path $package 'BrowserExtension'
Copy-Item (Join-Path $root 'BrowserExtension') $extension -Recurse
Get-ChildItem $extension -Recurse -Include '*.ps1', '*.svg' | Remove-Item
Copy-Item "$PSScriptRoot/START-HERE.txt" $package

$extensionVersion = (Get-Content "$extension/manifest.json" -Raw | ConvertFrom-Json).version
$extensionZip = Join-Path $artifacts "SwiftGrab-Extension-$extensionVersion.zip"
Compress-Archive "$extension/*" $extensionZip -Force
$zip = Join-Path $artifacts "$name-portable.zip"
Compress-Archive $package $zip -Force
$results = @($zip, $extensionZip)

if (!$SkipInstaller) {
    try { $results += (& "$PSScriptRoot/Build-Installer.ps1" -Version $Version -PublishDirectory $package).FullName }
    catch { if ("$_" -like 'Install Inno Setup*') { Write-Warning "No installer was built. $_" } else { throw } }
}
Get-Item $results | Select-Object FullName, @{ Name = 'MB'; Expression = { [math]::Round($_.Length / 1MB, 1) } }
