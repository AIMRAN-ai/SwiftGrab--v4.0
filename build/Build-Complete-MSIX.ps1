# Compatibility entry point for the standard MSIX build.
param(
    [ValidateSet('Debug','Release')][string]$Configuration = 'Release',
    [ValidateSet('win-x64','win-arm64')][string]$Platform = 'win-x64',
    [switch]$SkipRust,
    [switch]$SkipIconRegen,
    [string]$CertificateThumbprint
)
& "$PSScriptRoot\Build-MSIX.ps1" -Configuration $Configuration -Platform $Platform -CertificateThumbprint $CertificateThumbprint
