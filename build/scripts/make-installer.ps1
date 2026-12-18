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
# The offline engine bundle (system.img.zst ~1.2 GB + the emulator) is already compressed, so a
# fast "no compression" pass keeps the release job reasonable. Everything else is small.
$hasEngine = Test-Path (Join-Path $appDir 'app/engine/system-images')
Write-Host "Portable archive: packing (offline engine bundle present: $hasEngine)"
# ZipFile (not Compress-Archive) because the archive is > 2 GB uncompressed: it writes ZIP64 and
# deflates the emulator binaries while leaving the already-compressed system.img.zst alone.
# GitHub limits a release asset to 2 GiB, so the archive must stay compressed.
Add-Type -AssemblyName System.IO.Compression.FileSystem
# includeBaseDirectory must be $false: the staging folder is named "portable-staging" but the
# archive's single top-level folder has to be the PICXY folder inside it.
[System.IO.Compression.ZipFile]::CreateFromDirectory($staging, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
Remove-Item $staging -Recurse -Force -ErrorAction SilentlyContinue
Write-Host ("Portable archive: {0} ({1:N0} MB, single top-level folder: PICXY\)" -f $zip, ((Get-Item $zip).Length / 1MB))

# ── Update-only archive ───────────────────────────────────────────────────────
# A small companion to the portable zip that carries ONLY the application (no app\engine\, which
# is ~2 GB and unchanged between builds). Dropping it over an existing PICXY folder updates the
# launcher and every app file in seconds and leaves the bundled Android engine untouched.
$updateStaging = Join-Path $outDir 'update-staging'
if (Test-Path $updateStaging) { Remove-Item $updateStaging -Recurse -Force }
$updateRoot = Join-Path $updateStaging 'PICXY'
New-Item -ItemType Directory -Force -Path $updateRoot | Out-Null
Copy-Item -Path (Join-Path $appDir '*') -Destination $updateRoot -Recurse -Force
# The update carries no app\engine\ (2 GB, identical between builds) with ONE deliberate
# exception: app\engine\emulator\lib (~2.4 MB). That folder holds the QEMU BIOS ROMs
# (pc-bios), advancedFeatures.ini and ca-bundle.pem which the emulator needs at start-up and which
# older builds trimmed away by mistake. Shipping it means the update zip also repairs an existing
# installation instead of only replacing the application.
$engineInUpdate = Join-Path $updateRoot 'app/engine'
if (Test-Path $engineInUpdate) { Remove-Item $engineInUpdate -Recurse -Force }
$engineLib = Join-Path $appDir 'app/engine/emulator/lib'
if (Test-Path $engineLib) {
    $libTarget = Join-Path $updateRoot 'app/engine/emulator/lib'
    New-Item -ItemType Directory -Force -Path (Split-Path $libTarget) | Out-Null
    Copy-Item -Path $engineLib -Destination $libTarget -Recurse -Force
    Write-Host ("Update archive: bundling the emulator runtime lib patch ({0} files)" -f (Get-ChildItem $libTarget -Recurse -File).Count)
}

# The AEHD accelerator package is tiny (176 KB) and new in this version: include it so an update
# also delivers the one-click accelerator install to existing installations.
$engineAehd = Join-Path $appDir 'app/engine/tools/aehd'
if (Test-Path $engineAehd) {
    $aehdTarget = Join-Path $updateRoot 'app/engine/tools/aehd'
    New-Item -ItemType Directory -Force -Path $aehdTarget | Out-Null
    Copy-Item -Path (Join-Path $engineAehd '*') -Destination $aehdTarget -Recurse -Force
    Write-Host ("Update archive: bundling the AEHD accelerator package ({0} files)" -f (Get-ChildItem $aehdTarget -Recurse -File).Count)
}

$updateZip = Join-Path $outDir "PICXY-Android-Emulator-update-win-x64-v$Version.zip"
if (Test-Path $updateZip) { Remove-Item $updateZip -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($updateStaging, $updateZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
Remove-Item $updateStaging -Recurse -Force -ErrorAction SilentlyContinue
Write-Host ("Update archive: {0} ({1:N0} MB, app files only, no engine)" -f $updateZip, ((Get-Item $updateZip).Length / 1MB))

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
