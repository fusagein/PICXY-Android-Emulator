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
    [string]$Runtime = 'win-x64'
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
$appOut = Join-Path $artifacts 'app'
if (Test-Path $appOut) { Remove-Item $appOut -Recurse -Force }
dotnet publish src/Desktop/PICXY.App/PICXY.App.csproj `
    -c $Configuration -r $Runtime --self-contained true `
    -p:WindowsAppSDKSelfContained=true -p:PublishReadyToRun=false `
    -p:DebugType=none -p:DebugSymbols=false `
    -o $appOut
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

# Ship the native companion tools inside tools\ so they can be launched from Diagnostics.
New-Item -ItemType Directory -Force -Path (Join-Path $appOut 'tools') | Out-Null
Copy-Item "$bin/*.exe" (Join-Path $appOut 'tools') -Force -ErrorAction SilentlyContinue

# Drop development leftovers that only add noise to the portable folder.
Get-ChildItem $appOut -File -Include '*.pdb', '*.xml', '*.lib', '*.exp', '*.iobj', '*.ipdb' -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue
Write-Host ("Portable output: " + (Get-ChildItem $appOut -Recurse -File | Measure-Object).Count + " files, " + [math]::Round(((Get-ChildItem $appOut -Recurse -File | Measure-Object Length -Sum).Sum / 1MB), 1) + " MB")

# ── 5. Summary ────────────────────────────────────────────────────────────────
Write-Step "5/5 Build complete"
Get-ChildItem $appOut -Filter 'PICXY.Emulator.exe' | ForEach-Object {
    Write-Host "Desktop app : $($_.FullName)"
}
Get-ChildItem $bin -Filter '*.exe' -ErrorAction SilentlyContinue | ForEach-Object {
    Write-Host "Native tool : $($_.Name)"
}
Write-Host ""
Write-Host "Artifacts are in: $artifacts" -ForegroundColor White
