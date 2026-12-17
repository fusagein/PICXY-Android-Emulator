<div align="center">

# PICXY Android Emulator

**A native, lightweight, high-performance Android emulator for Windows — built by PICXY STUDIO.**

<a href="https://github.com/fusagein/PICXY-Android-Emulator/releases/latest"><img src="https://img.shields.io/github/v/release/fusagein/PICXY-Android-Emulator?style=flat-square&color=white&label=download" /></a>
<a href="https://github.com/fusagein/PICXY-Android-Emulator/actions/workflows/build.yml"><img src="https://img.shields.io/github/actions/workflow/status/fusagein/PICXY-Android-Emulator/build.yml?style=flat-square&color=black&label=build" /></a>
<img src="https://img.shields.io/badge/Windows-10%2022H2%20%7C%2011-black?style=flat-square" />
<img src="https://img.shields.io/badge/WinUI%203-Desktop-black?style=flat-square" />
<img src="https://img.shields.io/badge/.NET-10-black?style=flat-square" />
<img src="https://img.shields.io/badge/C%2B%2B-20-black?style=flat-square" />
<img src="https://img.shields.io/badge/Rust-1.85-black?style=flat-square" />

</div>

---

## 🧭 Overview

PICXY Android Emulator is a **100% native Windows desktop application** that boots and runs real Android system
images on top of the official Android Emulator / QEMU engine with **WHPX (Windows Hypervisor Platform)** hardware
acceleration. There is no Electron, no WebView2, no HTML/CSS/JavaScript UI — every pixel is drawn by WinUI 3.

| Layer | Technology | Responsibility |
| :--- | :--- | :--- |
| Desktop UI | WinUI 3 · Windows App SDK · XAML · C# · .NET 10 | Native interface, navigation, device management, settings |
| Core engine | C# (.NET 10) class libraries | Instance store, ADB client, hardware detection, telemetry, logging |
| Native engine | C++20 · CMake | IPC server (named pipe), Real-time telemetry, Win32 helpers |
| Rust components | Rust 1.85 | `picxy-system` (hardware probe) · `picxy-monitor` (process telemetry) · `picxy-security` (signature & hash verification) |
| Virtualization | Android Emulator (`emulator.exe` / QEMU) + WHPX | Android boot, vCPU, virtual memory, storage, snapshots |

<img src="assets/branding/picxy-mark-on-dark.png" width="96" alt="PICXY" align="right" />

## 🎨 Official PICXY Color Palette

| Role | HEX |
| :--- | :--- |
| Main Background | `#080808` |
| Secondary Background | `#151515` |
| Cards and Panels | `#1B1B1B` |
| Inner Surfaces | `#202020` |
| Primary White | `#F4F4F0` |
| Secondary White | `#EDEDE8` |
| Soft White | `#E3E3DC` |

No gray, no blue, no purple, no green, no decorative gradients. Opacity variations only.

## 📦 Repository Layout

```
PICXY-Android-Emulator/
├── src/
│   ├── Desktop/PICXY.App/       WinUI 3 application (XAML, MVVM, design system)
│   ├── Core/                    PICXY.Core, .EmulatorManager, .ADB, .Storage, .Monitoring, .Input, .Network
│   ├── Native/                  PICXY.IPC (C++20 named-pipe telemetry server + client)
│   ├── Rust/                    picxy-system, picxy-monitor, picxy-security
│   └── Shared/                  Contracts & protocols
├── engine/                      Android Emulator / QEMU integration scripts
├── build/                       CMake tools, PowerShell build scripts, configuration
├── installer/wix/               WiX Toolset MSI definition
├── tests/                       Unit tests (xUnit)
├── docs/                        Architecture, Build, Installation, Troubleshooting, Security, Licenses
└── .github/workflows/           CI: builds Rust + C++ + .NET + WinUI 3 + MSI on windows-latest
```

## 🚀 Download & Install

1. Open [Releases](https://github.com/fusagein/PICXY-Android-Emulator/releases/latest).
2. Pick one:
   * **Installer** — `PICXY-Android-Emulator-Setup-x64-v0.1.0.msi` (per-user, no admin rights). It adds
     Start-menu and desktop shortcuts that launch **PICXY**.
   * **Portable** — `PICXY-Android-Emulator-portable-win-x64-v0.1.0.zip`. Extract it and you get **one**
     folder, `PICXY\`, containing exactly three items:

     ```
     PICXY\
     ├── PICXY.exe      👈 double-click this — the only file you need
     ├── README.txt     quick start, 15 lines
     └── app\           the application itself (do not move files out of it)
     ```
3. Double-click **`PICXY.exe`**. That is the whole install procedure.

### 🪄 First launch is automatic

Nothing to configure. PICXY provisions its own engine on the first run and shows the progress right in
the app: the official **Android Emulator**, **ADB platform-tools** and the **Android 14 (Google APIs,
x86_64)** system image (~2 GB, downloaded once, SHA-1 verified against Google's manifest) land in
`%LOCALAPPDATA%\PICXY\Emulator`. When the banner says **Ready**, create a device and press **Start**.

If a launch ever fails, PICXY does not exit quietly: the `PICXY.exe` launcher watches the app for
6 seconds, and if it dies it shows a message box with the exact exit code and writes the details to
`%LOCALAPPDATA%\PICXY\Emulator\logs\startup-crash.log`.

> 💡 **Why ~90 MB and not 700 MB like an offline LDPlayer package?** Because PICXY ships the
> application only and fetches the official Google Android Emulator, ADB and the Android 14 system
> image (~2 GB, one time, SHA-1 verified) on first launch — those binaries are licensed by Google
> and are updated often. A fully offline bundle (app + engine + image ≈ 2.2 GB) is a separate,
> larger deliverable and is on the roadmap.

## 🧱 Build From Source

See [`docs/BUILD.md`](docs/BUILD.md). Short version:

```powershell
# 1. Rust components
cargo build --release --manifest-path src/Rust/Cargo.toml

# 2. C++ IPC / telemetry server (CMake)
cmake -S . -B build/native -G "Visual Studio 17 2022" -A x64
cmake --build build/native --config Release

# 3. .NET + WinUI 3 desktop app
dotnet publish src/Desktop/PICXY.App/PICXY.App.csproj -c Release -p:PublishProfile=win-x64

# 4. MSI installer (optional, requires WiX 3.14)
candle.exe installer/wix/PICXY.wxs -o build/wix/PICXY.wixobj
light.exe build/wix/PICXY.wixobj -o PICXY-Android-Emulator-Setup-x64.msi
```

## 📚 Documentation

| Document | Contents |
| :--- | :--- |
| [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md) | Component map, data layout, lifecycle, security model, monitoring honesty, known limitations |
| [`docs/BUILD.md`](docs/BUILD.md) | Prerequisites and step-by-step build for Rust, C++, .NET, WinUI 3 and the MSI |
| [`docs/INSTALLATION.md`](docs/INSTALLATION.md) | Install, first-run engine setup, enabling WHPX, uninstall |
| [`docs/TROUBLESHOOTING.md`](docs/TROUBLESHOOTING.md) | Failure modes and fixes |
| [`docs/SECURITY.md`](docs/SECURITY.md) | Threat model and mitigations |
| [`docs/THIRD_PARTY_LICENSES.md`](docs/THIRD_PARTY_LICENSES.md) | Every dependency and its license |
| [`docs/DEV_REPORT.md`](docs/DEV_REPORT.md) | **Current build status, test results, known issues, next tasks** |

## ✅ Status — v0.1.0-alpha

| Area | State |
| :--- | :--- |
| .NET core libraries + 50 unit tests | ✅ build + tests green |
| Rust tools (`picxy-system`, `picxy-monitor`, `picxy-security`) | ✅ build + tests green |
| C++ `PICXY.IPC` (`picxy-telemetry`) | ✅ build + tests green |
| WinUI 3 app (9 pages, XAML + C#) | ✅ C# compiled; XAML compiled in the Windows CI job |
| MSI installer + portable zip | ✅ built and published by the `windows` CI job (527-file portable, one `PICXY\` folder) |
| Real Android boot | ✅ implemented through the official Android Emulator + WHPX engine |

Not yet done in v0.1: on-screen key-mapping overlay, GPU-utilisation/temperature display,
custom key-binding editor, UI-level smoke tests — see [`docs/DEV_REPORT.md`](docs/DEV_REPORT.md) § 4.

## 📄 Licence

MIT — see [`LICENSE`](LICENSE). Third-party components are documented in
[`docs/THIRD_PARTY_LICENSES.md`](docs/THIRD_PARTY_LICENSES.md).
