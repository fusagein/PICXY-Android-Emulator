#Requires -Version 5.1
<#
.SYNOPSIS
    Produces the PICXY Android Emulator MSI installer with the WiX Toolset.

.DESCRIPTION
    Expects build/scripts/build-all.ps1 to have produced artifacts/app and artifacts/bin.
    Requires WiX 3.14 (candle.exe + light.exe on PATH or in %WIX%).
    Also zips the portable build (artifacts/PICXY-Android-Emulator-portable-win-x64.zip).

.PARAMETER Version
    Product version embedded in the MSI. Default 0.1.0.
#>
param(
    [string]$Version = '0.1.0',
    [switch]$PortableOnly
)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
Set-Location $root

$appDir = Join-Path $root 'artifacts/app'
$outDir = Join-Path $root 'artifacts'
if (-not (Test-Path (Join-Path $appDir 'PICXY.exe'))) {
    throw "Desktop build not found (PICXY.exe missing). Run build/scripts/build-all.ps1 first."
}

# ── Portable archive ──────────────────────────────────────────────────────────
# The zip unpacks to ONE folder, "PICXY", whose top level holds just three items:
#   PICXY.exe   - the file to double-click (native launcher)
#   README.txt  - quick start, written by build-all.ps1
#   app\        - the self-contained application (runtime + WinUI + PICXY DLLs)
$staging = Join-Path $outDir 'portable-staging'
if (Test-Path $staging) { Remove-Item $staging -Recurse -Force }
$portableRoot = Join-Path $staging 'PICXY'
New-Item -ItemType Directory -Force -Path $portableRoot | Out-Null
Copy-Item -Path (Join-Path $appDir '*') -Destination $portableRoot -Recurse -Force

$zip = Join-Path $outDir "PICXY-Android-Emulator-portable-win-x64-v$Version.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $staging '*') -DestinationPath $zip -CompressionLevel Optimal
Remove-Item $staging -Recurse -Force -ErrorAction SilentlyContinue
Write-Host "Portable archive: $zip (single top-level folder: PICXY\\)"

if ($PortableOnly) { exit 0 }

# ── MSI ───────────────────────────────────────────────────────────────────────
$candle = Get-Command candle.exe -ErrorAction SilentlyContinue
$light = Get-Command light.exe -ErrorAction SilentlyContinue
if (-not $candle -or -not $light) {
    Write-Warning "WiX Toolset (candle.exe / light.exe) not found on PATH — skipping MSI. Install WiX 3.14 to build the installer."
    exit 0
}

$wixDir = Join-Path $root 'build/wix'
New-Item -ItemType Directory -Force -Path $wixDir | Out-Null

# The generated WiX source carries one component per published file; fall back to the
# hand-written skeleton only if it has not been generated.
$wxs = Join-Path $root 'installer/wix/PICXY.generated.wxs'
if (-not (Test-Path $wxs)) {
    & (Join-Path $PSScriptRoot 'generate-wix.ps1') -Version $Version -SourceDir 'artifacts/app' -OutputFile 'installer/wix/PICXY.generated.wxs'
    $wxs = Join-Path $root 'installer/wix/PICXY.generated.wxs'
}
& $candle -nologo -arch x64 -out (Join-Path $wixDir 'PICXY.wixobj') $wxs
if ($LASTEXITCODE -ne 0) { throw "candle failed" }

$msi = Join-Path $outDir "PICXY-Android-Emulator-Setup-x64-v$Version.msi"
# ICE03 / ICE30 are suppressed deliberately: the self-contained Windows App SDK output contains
# MUI satellite resource assemblies (Microsoft.ui.xaml.dll.mui, ...) that carry no version-resource
# language id and share the same 8.3 short name across language folders. Both are benign for a
# per-user MSI; every other ICE check stays enabled.
& $light -nologo -ext WixUIExtension -cultures:en-us -sice:ICE03 -sice:ICE30 `
    -out $msi (Join-Path $wixDir 'PICXY.wixobj')
if ($LASTEXITCODE -ne 0) { throw "light failed" }

Write-Host "Installer: $msi"
