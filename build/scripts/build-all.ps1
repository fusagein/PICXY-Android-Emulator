#Requires -Version 5.1
<#
.SYNOPSIS
    Builds every PICXY Android Emulator component on a Windows machine.

.DESCRIPTION
    Order of operations:
      1. Rust components      (src/Rust)            -> artifacts/bin/picxy-*.exe
      2. Native C++ component (src/Native/PICXY.IPC) -> artifacts/bin/picxy-telemetry.exe
      3. .NET core libraries  (src/Core)             -> compiled as project references
      4. WinUI 3 desktop app  (src/Desktop/PICXY.App) -> artifacts/app
      5. Unit tests           (tests/PICXY.Core.Tests + CTest)

.PARAMETER Configuration
    Debug or Release. Default Release.

.PARAMETER Configuration
    Skips tests when -SkipTests is supplied.

.EXAMPLE
    pwsh build/scripts/build-all.ps1 -Configuration Release
#>
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$SkipTests,
    [string]$Runtime = 'win-x64',
    [switch]$SkipOfflineEngine
)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
Set-Location $root

$artifacts = Join-Path $root 'artifacts'
$bin = Join-Path $artifacts 'bin'
New-Item -ItemType Directory -Force -Path $bin | Out-Null

function Write-Step([string]$text) {
    Write-Host ""
    Write-Host "=== $text ===" -ForegroundColor White
}

# ── 1. Rust ───────────────────────────────────────────────────────────────────
Write-Step "1/5 Rust components"
if (Get-Command cargo -ErrorAction SilentlyContinue) {
    cargo build --release --manifest-path src/Rust/Cargo.toml
    if ($LASTEXITCODE -ne 0) { throw "cargo build failed" }
    foreach ($tool in 'picxy-system', 'picxy-monitor', 'picxy-security') {
        Copy-Item "src/Rust/target/release/$tool.exe" $bin -Force
    }
    if (-not $SkipTests) {
        cargo test --manifest-path src/Rust/Cargo.toml
        if ($LASTEXITCODE -ne 0) { throw "cargo test failed" }
    }
} else {
    Write-Warning "cargo not found — skipping Rust components (install the Rust toolchain to include them)."
}

# ── 2. Native C++ ─────────────────────────────────────────────────────────────
Write-Step "2/5 Native C++ (PICXY.IPC)"
$nativeBuild = Join-Path $root 'build/native'
cmake -S . -B $nativeBuild -A x64
if ($LASTEXITCODE -ne 0) { throw "cmake configure failed" }
cmake --build $nativeBuild --config $Configuration
if ($LASTEXITCODE -ne 0) { throw "cmake build failed" }

$telemetry = Join-Path $nativeBuild "$Configuration/picxy-telemetry.exe"
if (-not (Test-Path $telemetry)) { $telemetry = Join-Path $nativeBuild 'picxy-telemetry.exe' }
if (Test-Path $telemetry) { Copy-Item $telemetry $bin -Force }

# The Win32 launcher (PICXY.exe) — the single click target of the portable folder and MSI.
$launcherBuilt = Join-Path $nativeBuild "PICXY.exe"
if (-not (Test-Path $launcherBuilt)) { $launcherBuilt = Join-Path $nativeBuild "$Configuration/PICXY.exe" }
if (Test-Path $launcherBuilt) { Copy-Item $launcherBuilt $bin -Force }

if (-not $SkipTests) {
    ctest --test-dir $nativeBuild -C $Configuration --output-on-failure
    if ($LASTEXITCODE -ne 0) { throw "native tests failed" }
}

# ── 3 + 4. .NET core + WinUI 3 desktop app ────────────────────────────────────
Write-Step "3/5 .NET unit tests"
if (-not $SkipTests) {
    dotnet test tests/PICXY.Core.Tests/PICXY.Core.Tests.csproj -c $Configuration --nologo
    if ($LASTEXITCODE -ne 0) { throw "dotnet test failed" }
}

Write-Step "4/5 Publishing the WinUI 3 desktop application"
# The shipped layout is deliberately tiny and self-explanatory:
#
#   PICXY.exe          <- single click target (native launcher, starts app\PICXY.Emulator.exe)
#   README.txt         <- 10-line quick start
#   app\               <- the self-contained application (~520 files: runtime + WinUI + PICXY DLLs)
#
# Everything the application needs at runtime sits in app\, so the top level of the portable
# folder and of %LOCALAPPDATA%\PICXY\Android Emulator stays clean.
$appOut = Join-Path $artifacts 'app'
$appInner = Join-Path $appOut 'app'
if (Test-Path $appOut) { Remove-Item $appOut -Recurse -Force }
New-Item -ItemType Directory -Force -Path $appInner | Out-Null
dotnet publish src/Desktop/PICXY.App/PICXY.App.csproj `
    -c $Configuration -r $Runtime --self-contained true `
    -p:WindowsAppSDKSelfContained=true -p:PublishReadyToRun=false `
    -p:DebugType=none -p:DebugSymbols=false `
    -o $appInner
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

# Ship the native companion tools inside app\tools\ so they can be launched from Diagnostics.
New-Item -ItemType Directory -Force -Path (Join-Path $appInner 'tools') | Out-Null
# Case-sensitive match: on Windows -Filter is case-insensitive and would also pick up PICXY.exe.
Get-ChildItem $bin -Filter '*.exe' -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -clike 'picxy-*' } |
    Copy-Item -Destination (Join-Path $appInner 'tools') -Force

# Keep only the English WinUI satellite resources. The publish output ships ~90 locale folders
# (180 .mui files) for Microsoft.ui.xaml's own strings; PICXY has no localised resources of its
# own, so the extra folders are pure noise in the portable directory and in the Start menu folder.
$keepLocales = @('en-us', 'en-US')
Get-ChildItem $appInner -Directory | Where-Object {
    $_.Name -match '^[a-z]{2,3}(-[A-Za-z0-9]{2,8})*$' -and $keepLocales -notcontains $_.Name
} | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue

# Drop development leftovers that only add noise to the application folder.
# -Include only filters when the path contains a wildcard, so enumerate recursively and
# match on the extension: sub-folders (app\tools, app\en-us) must be cleaned too.
# Never touch app\engine: the bundled Android system image ships .xml config files that the
# emulator needs at boot (apns-conf.xml, radioconfig.xml, display settings...).
$enginePath = Join-Path $appInner 'engine'
Get-ChildItem $appInner -Recurse -File -ErrorAction SilentlyContinue |
    Where-Object { $_.Extension -in '.pdb', '.xml', '.lib', '.exp', '.iobj', '.ipdb' -and $_.FullName -notlike "*$([IO.Path]::DirectorySeparatorChar)engine$([IO.Path]::DirectorySeparatorChar)*" } |
    Remove-Item -Force -ErrorAction SilentlyContinue

# The native launcher becomes the single click target at the top of the folder.
$launcher = Join-Path $bin 'PICXY.exe'
if (Test-Path $launcher) {
    Copy-Item $launcher (Join-Path $appOut 'PICXY.exe') -Force
} else {
    Write-Warning "Launcher PICXY.exe was not built (native step) — the app can still be started from app\PICXY.Emulator.exe."
}

# Short, friendly README so the folder explains itself.
$quickStart = @(
    'PICXY Android Emulator',
    '=======================',
    '',
    'START HERE',
    '  Double-click  PICXY.exe',
    '',
    'Everything is bundled. Nothing is downloaded - the Android Emulator, ADB and',
    'the Android 14 system image already ship inside the app folder.',
    'The first launch unpacks the 4 GB system image into',
    '  %LOCALAPPDATA%\\PICXY\\Emulator\\engine',
    'which takes a minute and happens once; then create a device and press Start.',
    '',
    'FOLDER LAYOUT',
    '  PICXY.exe   - start PICXY (this is the only file you need to click)',
    '  app\\        - the application (runtime + DLLs + engine\\ with Android)',
    '',
    'No internet connection, no installer and no administrator rights are required.'
)
Set-Content -Path (Join-Path $appOut 'README.txt') -Value $quickStart -Encoding ASCII

# ── Offline engine bundle: ship the Android Emulator, ADB and the Android 14 image inside the app ──
# This is what makes the product usable with zero downloads. build/scripts/fetch-offline-engine.ps1
# prepares artifacts/offline-engine (it caches the Google archives, so later builds are fast).
$bundleSource = Join-Path $artifacts 'offline-engine'
if (-not $SkipOfflineEngine) {
    if (-not (Test-Path (Join-Path $bundleSource 'offline-bundle.json'))) {
        Write-Step 'Fetching the offline engine bundle (Android Emulator + ADB + Android 14 image)'
        & (Join-Path $PSScriptRoot 'fetch-offline-engine.ps1') -OutputDir 'artifacts/offline-engine'
        if ($LASTEXITCODE -ne 0) { throw 'fetch-offline-engine.ps1 failed' }
    } else {
        Write-Host "Offline engine bundle already present: $bundleSource"
    }
    $engineTarget = Join-Path $appInner 'engine'
    if (Test-Path $engineTarget) { Remove-Item $engineTarget -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $engineTarget | Out-Null
    Copy-Item -Path (Join-Path $bundleSource '*') -Destination $engineTarget -Recurse -Force
    Write-Host ("Offline engine bundled: {0:N0} MB" -f ((Get-ChildItem $engineTarget -Recurse -File | Measure-Object Length -Sum).Sum / 1MB))
}

# ── Ship-blocking guard: the app's own resource index and compiled XAML must be present ──
# Without PICXY.Emulator.pri and the .xbf files a WinUI 3 app builds and publishes fine but
# dies at startup with a native stowed exception (0xC000027B) - no window, no message.
$priFiles = @(Get-ChildItem $appInner -File -Filter '*.pri' | Where-Object { $_.Name -ne 'Microsoft.UI.pri' -and $_.Name -notlike 'Microsoft.Windows*' })
$xbfFiles = @(Get-ChildItem $appInner -Recurse -File -Filter '*.xbf')
Write-Host ("Resource index: " + (($priFiles | ForEach-Object { $_.Name }) -join ', ') + "  |  compiled XAML: " + $xbfFiles.Count + " .xbf files")
if ($priFiles.Count -eq 0) {
    throw "The application resource index (.pri) is missing from $appInner. The app would crash at startup. Check that EnableMsixTooling is true in PICXY.App.csproj."
}
# The compiled XAML is normally embedded inside the app's .pri, so zero loose .xbf files is fine;
# it is only a warning so a packaging change never silently blocks a good build.
if ($xbfFiles.Count -eq 0) {
    Write-Host "  (compiled XAML is embedded in the .pri - no loose .xbf files, which is expected)"
}

Write-Host ("Portable output: " + (Get-ChildItem $appOut -Recurse -File | Measure-Object).Count + " files, " + [math]::Round(((Get-ChildItem $appOut -Recurse -File | Measure-Object Length -Sum).Sum / 1MB), 1) + " MB")

# ── 5. Summary ────────────────────────────────────────────────────────────────
Write-Step "5/5 Build complete"
Get-ChildItem $appOut -Filter 'PICXY.exe' | ForEach-Object {
    Write-Host "Launcher    : $($_.FullName)"
}
Get-ChildItem $bin -Filter '*.exe' -ErrorAction SilentlyContinue | ForEach-Object {
    Write-Host "Native tool : $($_.Name)"
}
Write-Host ""
Write-Host "Artifacts are in: $artifacts" -ForegroundColor White
