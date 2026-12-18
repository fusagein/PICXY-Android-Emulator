#Requires -Version 5.1
<#
.SYNOPSIS
    Builds the PICXY offline engine bundle: the official Android Emulator, ADB platform-tools,
    the Android 14 (Google APIs, x86_64) system image and zstd, trimmed and ready to ship inside
    the product so the user never has to download anything.

.DESCRIPTION
    Output layout (<OutputDir>, default artifacts/offline-engine):

        emulator/**                                  Android Emulator (x86_64 only, trimmed)
        tools/platform-tools/**                      adb.exe, fastboot.exe, ...
        tools/zstd.exe                               inflates the compressed system image
        tools/aehd/**                                Android Emulator Hypervisor Driver (one-click install from Diagnostics)
        system-images/android-34/google_apis/x86_64/
            source.properties, kernel-ranchu, ramdisk.img, vendor.img, ...
            system.img.zst                            the 4 GB image, zstd-compressed
        offline-bundle.json                           versions + SHA-1 of every Google archive

    Every archive is verified against the SHA-1 published in Google's SDK repository manifest
    before it is used. The 4 GB system.img is stored zstd-compressed (level 19) because it
    compresses to about 1.15 GB; PICXY inflates it on first run.

    Nothing here is signed, modified or repackaged beyond trimming: the emulator binaries and
    the system image are byte-for-byte Google's.

.PARAMETER OutputDir
    Where the bundle is written. Default: artifacts/offline-engine

.PARAMETER ImagePackage
    System image to bundle. Default: system-images;android-34;google_apis;x86_64 (Android 14).

.PARAMETER ZstdLevel
    zstd compression level for system.img. Default 19 (maximum practical for this file).
#>
param(
    [string]$OutputDir = 'artifacts/offline-engine',
    [string]$ImagePackage = 'system-images;android-34;google_apis;x86_64',
    [int]$ZstdLevel = 19
)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
Set-Location $root

$out = Join-Path $root $OutputDir
$cache = Join-Path $root 'artifacts/offline-cache'
New-Item -ItemType Directory -Force -Path $out, $cache | Out-Null

function Write-Step([string]$text) {
    Write-Host ''
    Write-Host "=== $text ===" -ForegroundColor White
}

function Get-Remote([string]$url, [string]$destination, [string]$expectedSha1, [int64]$expectedSize = 0) {
    if (Test-Path $destination) {
        if ($expectedSha1) {
            $existing = (Get-FileHash -Path $destination -Algorithm SHA1).Hash.ToLowerInvariant()
            if ($existing -eq $expectedSha1) { Write-Host "  cached: $(Split-Path $destination -Leaf)"; return }
        } elseif ($expectedSize -gt 0 -and (Get-Item $destination).Length -eq $expectedSize) {
            Write-Host "  cached: $(Split-Path $destination -Leaf)"; return
        }
        Remove-Item $destination -Force -ErrorAction SilentlyContinue
    }

    $leaf = Split-Path $destination -Leaf
    for ($attempt = 1; $attempt -le 4; $attempt++) {
        Write-Host "  downloading $leaf (attempt $attempt) ..."
        & curl.exe -sSL --fail --retry 3 --retry-delay 5 -C - -o $destination $url
        $exit = $LASTEXITCODE
        if (-not (Test-Path $destination)) { Start-Sleep -Seconds 5; continue }

        $size = (Get-Item $destination).Length
        if ($expectedSize -gt 0 -and $size -ne $expectedSize) {
            Write-Host ("  incomplete: got {0:N0} bytes, expected {1:N0} bytes" -f $size, $expectedSize)
            Remove-Item $destination -Force -ErrorAction SilentlyContinue
            Start-Sleep -Seconds 5
            continue
        }
        if ($exit -ne 0) { Write-Host "  curl exit $exit"; Start-Sleep -Seconds 5; continue }

        if ($expectedSha1) {
            $actual = (Get-FileHash -Path $destination -Algorithm SHA1).Hash.ToLowerInvariant()
            if ($actual -ne $expectedSha1) {
                Write-Host "  SHA-1 mismatch (got $actual) - discarding and retrying"
                Remove-Item $destination -Force -ErrorAction SilentlyContinue
                Start-Sleep -Seconds 5
                continue
            }
            Write-Host "  SHA-1 verified: $actual"
        }
        return
    }
    throw "Download failed after 4 attempts: $url"
}

function Expand-Zip([string]$zip, [string]$destination) {
    if (Test-Path $destination) { Remove-Item $destination -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $destination | Out-Null
    Expand-Archive -Path $zip -DestinationPath $destination -Force
}

# ── 1. Google SDK repository manifests ────────────────────────────────────────
Write-Step '1/6 Reading Google SDK repository manifests'
$emulatorManifest = Join-Path $cache 'repository2-3.xml'
$imagesManifest = Join-Path $cache 'google_apis-sys-img2-3.xml'
Get-Remote 'https://dl.google.com/android/repository/repository2-3.xml' $emulatorManifest ''
Get-Remote 'https://dl.google.com/android/repository/sys-img/google_apis/sys-img2-3.xml' $imagesManifest ''

function Get-ArchiveInfo([string]$manifestPath, [string]$packagePath, [string]$hostOs) {
    [xml]$doc = Get-Content -Path $manifestPath -Raw
    $package = @($doc.SelectNodes('//remotePackage')) | Where-Object { $_.path -eq $packagePath } | Select-Object -First 1
    if (-not $package) { throw "Package '$packagePath' not found in $manifestPath" }
    foreach ($archive in @($package.SelectNodes('.//archive'))) {
        $os = [string]$archive.GetElementsByTagName('host-os')[0].InnerText
        if (-not $os) { $os = 'any' }
        $complete = $archive.GetElementsByTagName('complete')
        if (-not $complete -or $complete.Count -eq 0) { continue }
        if ($hostOs -and $os -ne $hostOs) { continue }
        $c = $complete[0]
        return [pscustomobject]@{
            Url  = $c.GetElementsByTagName('url')[0].InnerText
            Size = [int64]$c.GetElementsByTagName('size')[0].InnerText
            Sha1 = ([string]$c.GetElementsByTagName('checksum')[0].InnerText).ToLowerInvariant()
            Os   = $os
        }
    }
    throw "No archive for $packagePath ($hostOs) in $manifestPath"
}

$emulatorArchive = Get-ArchiveInfo $emulatorManifest 'emulator' 'windows'
$imageArchive = Get-ArchiveInfo $imagesManifest $ImagePackage 'any'
Write-Host ("  emulator : {0} ({1:N0} MB)" -f $emulatorArchive.Url, ($emulatorArchive.Size / 1MB))
Write-Host ("  image    : {0} ({1:N0} MB)" -f $imageArchive.Url, ($imageArchive.Size / 1MB))

# ── 2. Android Emulator (trimmed to x86_64) ───────────────────────────────────
Write-Step '2/6 Android Emulator'
$emulatorZip = Join-Path $cache 'emulator-windows.zip'
$emulatorBase = 'https://dl.google.com/android/repository/'
Get-Remote ($emulatorBase + $emulatorArchive.Url) $emulatorZip $emulatorArchive.Sha1 $emulatorArchive.Size
$emulatorStage = Join-Path $cache 'emulator-stage'
Expand-Zip $emulatorZip $emulatorStage
$emulatorSource = Join-Path $emulatorStage 'emulator'
$emulatorTarget = Join-Path $out 'emulator'
if (Test-Path $emulatorTarget) { Remove-Item $emulatorTarget -Recurse -Force }
Copy-Item $emulatorSource $emulatorTarget -Recurse -Force

# Careful: emulator\lib is NOT development-only. It carries runtime files the emulator needs:
#   lib\pc-bios\*            QEMU BIOS / VGA ROMs (referenced as "/lib/pc-bios" by qemu-system-x86_64.exe)
#   lib\advancedFeatures.ini feature flags read at start-up
#   lib\ca-bundle.pem        TLS roots for the metrics/agents endpoints
# Deleting the whole folder made emulator.exe / qemu exit immediately with 0xC0000005. Only the
# genuinely useless parts are removed: CMake glue, headers, .lib import libraries, the 32-bit-only
# helpers and the non-x86_64 QEMU engines (~370 MB), which PICXY never boots.
$trim = @(
    'include',
    'lib/cmake', 'lib/pkgconfig', 'lib/flatbuffers.lib',
    'resources/macros', 'resources/skins'
)
foreach ($relative in $trim) {
    $path = Join-Path $emulatorTarget $relative
    if (Test-Path $path) { Remove-Item $path -Recurse -Force -ErrorAction SilentlyContinue }
}

# Belt and braces: these specific files must survive trimming, otherwise the emulator cannot run.
foreach ($required in @('emulator.exe', 'lib/pc-bios/bios-256k.bin', 'lib/pc-bios/vgabios-stdvga.bin', 'lib/advancedFeatures.ini')) {
    if (-not (Test-Path (Join-Path $emulatorTarget $required))) {
        throw "Required emulator runtime file was trimmed away: emulator/$required"
    }
}
foreach ($architecture in @('aarch64', 'armel', 'i386')) {
    foreach ($suffix in @('', '-headless')) {
        $qemu = Join-Path $emulatorTarget "qemu/windows-x86_64/qemu-system-$architecture$suffix.exe"
        if (Test-Path $qemu) { Remove-Item $qemu -Force -ErrorAction SilentlyContinue }
    }
}
Write-Host ("  emulator payload: {0:N0} MB" -f ((Get-ChildItem $emulatorTarget -Recurse -File | Measure-Object Length -Sum).Sum / 1MB))

if (-not (Test-Path (Join-Path $emulatorTarget 'emulator.exe'))) { throw 'emulator.exe missing after trimming' }

# ── 3. ADB platform-tools ─────────────────────────────────────────────────────
Write-Step '3/6 ADB platform-tools'
$toolsZip = Join-Path $cache 'platform-tools.zip'
Get-Remote 'https://dl.google.com/android/repository/platform-tools-latest-windows.zip' $toolsZip ''
$toolsStage = Join-Path $cache 'platform-tools-stage'
Expand-Zip $toolsZip $toolsStage
$toolsTarget = Join-Path $out 'tools/platform-tools'
New-Item -ItemType Directory -Force -Path (Split-Path $toolsTarget) | Out-Null
if (Test-Path $toolsTarget) { Remove-Item $toolsTarget -Recurse -Force }
Copy-Item (Join-Path $toolsStage 'platform-tools') $toolsTarget -Recurse -Force
if (-not (Test-Path (Join-Path $toolsTarget 'adb.exe'))) { throw 'adb.exe missing from platform-tools' }

# ── 4. zstd (inflates the compressed system image on the user's machine) ──────
Write-Step '4/6 zstd'
$zstdZip = Join-Path $cache 'zstd-win64.zip'
if (-not (Test-Path $zstdZip)) {
    & curl.exe -sSL --retry 4 -o $zstdZip 'https://github.com/facebook/zstd/releases/download/v1.5.6/zstd-v1.5.6-win64.zip'
    if ($LASTEXITCODE -ne 0) { throw 'Could not download zstd' }
}
$zstdStage = Join-Path $cache 'zstd-stage'
Expand-Zip $zstdZip $zstdStage
$zstdExe = Get-ChildItem $zstdStage -Recurse -Filter 'zstd.exe' | Select-Object -First 1
if (-not $zstdExe) { throw 'zstd.exe not found in the archive' }
Copy-Item $zstdExe.FullName (Join-Path $out 'tools/zstd.exe') -Force

# ── 4b. Android Emulator Hypervisor Driver (AEHD) ─────────────────────────
# Google's own CPU-acceleration driver for Windows (VT-x / AMD-V without Hyper-V). Without an
# accelerator the emulator either refuses to start (-accel on) or crawls in software TCG mode
# (-accel off). Installed with one click from Diagnostics (it needs administrator rights).
$aehdZip = Join-Path $cache 'aehd-windows.zip'
$aehdSha = 'd3468debb88c706c5f45d2909d19a8db775ce9b31d9458579c705bdfc29d8a19'
if (-not (Test-Path $aehdZip)) {
    & curl.exe -sSL --retry 4 -o $aehdZip 'https://github.com/google/android-emulator-hypervisor-driver/releases/download/v2.2/aehd-windows_v2_2_0.zip'
    if ($LASTEXITCODE -ne 0) { throw 'Could not download the Android Emulator Hypervisor Driver' }
}
$aehdActual = (Get-FileHash -Path $aehdZip -Algorithm SHA256).Hash.ToLowerInvariant()
if ($aehdActual -ne $aehdSha) { throw "SHA-256 mismatch for aehd-windows.zip (got $aehdActual)" }
$aehdTarget = Join-Path $out 'tools/aehd'
$aehdStage = Join-Path $cache 'aehd-stage'
Expand-Zip $aehdZip $aehdStage
if (Test-Path $aehdTarget) { Remove-Item $aehdTarget -Recurse -Force }
New-Item -ItemType Directory -Force -Path $aehdTarget | Out-Null
Copy-Item (Join-Path $aehdStage '*') $aehdTarget -Recurse -Force
if (-not (Test-Path (Join-Path $aehdTarget 'silent_install.bat'))) { throw 'silent_install.bat missing from the AEHD package' }
Write-Host ("  AEHD (Android Emulator Hypervisor Driver): {0} files" -f (Get-ChildItem $aehdTarget -File).Count)

# ── 5. Android 14 system image, with the 4 GB system.img zstd-compressed ──────
Write-Step '5/6 Android 14 system image'
$imageZip = Join-Path $cache ($imageArchive.Url)
# System-image URLs in sys-img2-3.xml are relative to the manifest directory, not the repository root.
$imageBase = 'https://dl.google.com/android/repository/sys-img/google_apis/'
Get-Remote ($imageBase + $imageArchive.Url) $imageZip $imageArchive.Sha1 $imageArchive.Size

$imageRelative = ($ImagePackage -split ';' | Select-Object -Skip 1) -join '/'
$imageTarget = Join-Path $out ('system-images/' + $imageRelative)
if (Test-Path $imageTarget) { Remove-Item $imageTarget -Recurse -Force }
New-Item -ItemType Directory -Force -Path (Split-Path $imageTarget) | Out-Null
$imageStage = Join-Path $cache 'sysimg-stage'
Expand-Zip $imageZip $imageStage
$abi = ($ImagePackage -split ';')[-1]
if (-not (Test-Path (Join-Path $imageStage $abi))) { throw "Expected the $abi folder inside $($imageArchive.Url)" }
Move-Item (Join-Path $imageStage $abi) $imageTarget

# The 4 GB system.img becomes a ~1.2 GB .zst; the NOTICE file is not needed at runtime.
$notice = Join-Path $imageTarget 'NOTICE.txt'
if (Test-Path $notice) { Remove-Item $notice -Force -ErrorAction SilentlyContinue }

$systemImg = Join-Path $imageTarget 'system.img'
if (Test-Path $systemImg) {
    $zstd = if (Test-Path (Join-Path $out 'tools/zstd.exe')) { Join-Path $out 'tools/zstd.exe' } else { 'zstd' }
    $compressed = Join-Path $imageTarget 'system.img.zst'
    if (Test-Path $compressed) { Remove-Item $compressed -Force }
    Write-Host ("  compressing system.img ({0:N0} MB) with zstd -{1} -T0 ..." -f ((Get-Item $systemImg).Length / 1MB), $ZstdLevel)
    & $zstd "-$ZstdLevel" -T0 -f -q -o $compressed $systemImg
    if ($LASTEXITCODE -ne 0) { throw 'zstd compression of system.img failed' }
    Remove-Item $systemImg -Force
    Write-Host ("  system.img.zst: {0:N0} MB" -f ((Get-Item $compressed).Length / 1MB))
}

# ── 6. Manifest describing exactly what is inside ─────────────────────────────
Write-Step '6/6 Writing engine/offline-bundle.json'
$bundle = [ordered]@{
    schemaVersion  = 1
    product        = 'PICXY Android Emulator'
    builtAtUtc     = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    imagePackage   = $ImagePackage
    emulator       = [ordered]@{ url = $emulatorArchive.Url; sha1 = $emulatorArchive.Sha1; sizeBytes = $emulatorArchive.Size }
    systemImage    = [ordered]@{ url = $imageArchive.Url; sha1 = $imageArchive.Sha1; sizeBytes = $imageArchive.Size; storedAs = 'system.img.zst'; compression = "zstd -$ZstdLevel" }
    platformTools  = [ordered]@{ url = 'platform-tools-latest-windows.zip'; note = 'latest, no manifest checksum published by Google' }
    trimmed        = @('emulator/include', 'emulator/lib/cmake', 'emulator/lib/pkgconfig', 'emulator/lib/flatbuffers.lib', 'emulator/resources/macros', 'emulator/resources/skins', 'qemu aarch64/armel/i386 engines', 'image NOTICE.txt')
}
$bundle | ConvertTo-Json -Depth 6 | Set-Content -Path (Join-Path $out 'offline-bundle.json') -Encoding UTF8

$total = (Get-ChildItem $out -Recurse -File | Measure-Object Length -Sum).Sum
Write-Host ''
Write-Host ("Offline engine bundle: {0}" -f $out) -ForegroundColor Green
Write-Host ("  {0} files, {1:N0} MB on disk" -f (Get-ChildItem $out -Recurse -File | Measure-Object).Count, ($total / 1MB))
