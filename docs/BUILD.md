# PICXY Android Emulator — Build Guide

## Prerequisites (Windows 10 22H2 / Windows 11 x64)

| Tool | Version | Purpose | Notes |
| :--- | :--- | :--- | :--- |
| .NET SDK | 10.0.x | Core libraries, WinUI 3 app, tests | `winget install Microsoft.DotNet.SDK.10` |
| Windows App SDK | 2.7.2 (NuGet) | WinUI 3 runtime | Restored automatically |
| Visual Studio 2022 Build Tools | 17.10+ with *Desktop development with C++* | C++20 compiler (MSVC), CMake integration | Needed for `PICXY.IPC` |
| CMake | 3.24+ | Native build | `winget install Kitware.CMake` |
| Rust | 1.85+ stable (`x86_64-pc-windows-msvc`) | `picxy-system`, `picxy-monitor`, `picxy-security` | `winget install Rustlang.Rustup` |
| WiX Toolset | 3.14.1 | MSI installer | `choco install wixtoolset --version=3.14.1` |

No administrator rights are needed to build or to run PICXY. The MSI installs per-user
into `%LOCALAPPDATA%\PICXY\Android Emulator`.

## One-shot build

```powershell
git clone https://github.com/fusagein/PICXY-Android-Emulator.git
cd PICXY-Android-Emulator

# Rust + C++ + .NET + WinUI 3 + tests
.\build\scripts\build-all.ps1 -Configuration Release -Runtime win-x64

# WiX source from the published output, then the MSI + portable zip
.\build\scripts\generate-wix.ps1 -Version 0.1.0
.\build\scripts\make-installer.ps1 -Version 0.1.0
```

Outputs:

```
artifacts/
├── app/PICXY.exe                     native launcher — the single click target
├── app/README.txt                    quick start
├── app/app/                          self-contained WinUI 3 app (+ app/tools/*.exe)
├── bin/picxy-*.exe                   native companion tools
├── PICXY-Android-Emulator-Setup-x64-v0.1.0.msi
└── PICXY-Android-Emulator-portable-win-x64-v0.1.0.zip   (unpacks to one folder: PICXY/)
```

## Step by step

### 1. Rust components

```powershell
cargo test  --manifest-path src/Rust/Cargo.toml
cargo build --release --manifest-path src/Rust/Cargo.toml
```

### 2. Native C++ (`PICXY.IPC`)

```powershell
cmake -S . -B build/native -A x64
cmake --build build/native --config Release --target picxy-telemetry
ctest --test-dir build/native -C Release --output-on-failure
```

### 3. .NET unit tests

```powershell
dotnet test tests/PICXY.Core.Tests/PICXY.Core.Tests.csproj -c Release
```

50 tests cover: instance validation, catalog integrity, settings validation, JSON stores
(including corrupt-file quarantine), export/import, AVD config generation, emulator
argument construction.

### 4. WinUI 3 desktop app

```powershell
dotnet publish src/Desktop/PICXY.App/PICXY.App.csproj `
  -c Release -r win-x64 --self-contained true `
  -p:WindowsAppSDKSelfContained=true -o artifacts/app
```

The app is published **self-contained** (`WindowsAppSDKSelfContained=true`,
`WindowsPackageType=None`): no MSIX packaging, no separate Windows App Runtime install.

### 5. Installer

```powershell
.\build\scripts\generate-wix.ps1 -Version 0.1.0 -SourceDir artifacts/app
candle installer\wix\PICXY.generated.wxs -arch x64 -o build\wix\PICXY.wixobj
light  build\wix\PICXY.wixobj -ext WixUIExtension -cultures:en-us `
       -o artifacts\PICXY-Android-Emulator-Setup-x64-v0.1.0.msi
```

## Continuous integration

`.github/workflows/build.yml` runs four jobs:

1. `rust` — test + build on Ubuntu, smoke-test the tools.
2. `native` — CMake build + CTest + IPC line-protocol smoke test on Ubuntu.
3. `dotnet-core` — restore + `dotnet test` on Ubuntu.
4. `windows` — full WinUI 3 publish, MSI, portable zip, artifact upload, and a GitHub
   prerelease on every push to `main`.

## Troubleshooting the build

| Symptom | Fix |
| :--- | :--- |
| `NU1605` Windows SDK BuildTools downgrade | Keep `Microsoft.Windows.SDK.BuildTools` at `10.0.26100.4654` (matches Windows App SDK 2.7.2). |
| `The XAML compiler may have crashed` | The WinUI XAML compiler (XamlCompiler.exe) only runs on Windows — build the app on a Windows host; CI does. |
| `MakePri.exe … Exec format error` | Same as above: the PRI tool is a Windows binary. |
| `cargo: command not found` | Install Rust with the `x86_64-pc-windows-msvc` target. |
| `candle.exe not found` | Install WiX 3.14.1 and add `%ProgramFiles(x86)%\WiX Toolset v3.14\bin` to `PATH`. |
