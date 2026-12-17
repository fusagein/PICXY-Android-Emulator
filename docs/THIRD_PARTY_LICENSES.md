# Third-Party Licenses & Dependencies

PICXY Android Emulator's own source code is licensed **MIT** (see `LICENSE`).
This file lists every third-party component, how it is used, and its license.

## 1. Build-time and runtime dependencies (bundled with the app)

| Component | Version | Use | License | Link |
| :--- | :--- | :--- | :--- | :--- |
| .NET Runtime / SDK | 10.0 | Core libraries and desktop app runtime (self-contained) | MIT | https://github.com/dotnet/runtime |
| Windows App SDK (WinUI 3) | 2.7.2 | Native UI framework | MIT (Windows App SDK license) | https://github.com/microsoft/WindowsAppSDK |
| Windows SDK Build Tools | 10.0.26100.4654 | XAML compiler, PRI tools | Microsoft Software License Terms | https://aka.ms/windowsappsdk |
| xUnit.net | 2.9.3 | Unit tests only | Apache-2.0 | https://github.com/xunit/xunit |
| Microsoft.NET.Test.Sdk | 17.12.0 | Unit tests only | MIT | https://github.com/microsoft/vstest |
| xunit.runner.visualstudio | 2.8.2 | Unit tests only | Apache-2.0 | https://github.com/xunit/visualstudio.xunit |

The Rust components (`picxy-system`, `picxy-monitor`, `picxy-security`) and the C++ component
(`PICXY.IPC`) have **zero third-party dependencies** — only the standard libraries of their
respective toolchains.

## 2. Components downloaded at runtime (NOT redistributed)

| Component | Source | Use | License / terms |
| :--- | :--- | :--- | :--- |
| Android Emulator (`emulator.exe`, QEMU-based) | `dl.google.com/android/repository/` | Android virtualization engine | Android SDK terms; QEMU portions GPL-2.0. The user downloads it directly from Google; it is never bundled in PICXY installers. |
| Android SDK Platform-Tools (`adb.exe`) | `dl.google.com/android/repository/` | Device bridge | Android SDK terms. Downloaded on demand. |
| AOSP / Google APIs system images | `dl.google.com/android/repository/sys-img/` | Android system images | Google Terms of Service / Android SDK terms. Downloaded on demand. |

PICXY does **not** include, link against, patch or redistribute any of the above. It only
resolves current download locations from Google's public repository manifests and verifies
the published checksums.

## 3. Development tools referenced (not distributed)

| Tool | License | Link |
| :--- | :--- | :--- |
| Rust / cargo | MIT / Apache-2.0 | https://www.rust-lang.org |
| CMake | BSD-3-Clause | https://cmake.org |
| WiX Toolset 3.14 | MS-RL | https://wixtoolset.org |
| Visual Studio Build Tools / MSVC | Microsoft Software License Terms | https://visualstudio.microsoft.com |

## 4. Design/assets

* Icons: Segoe Fluent Icons glyphs (shipped with Windows 10/11, governed by Microsoft's
  font licensing). No third-party icon packs are bundled.
* Typography: Segoe UI Variable / Segoe UI / Cascadia Mono — Windows system fonts.
* No third-party fonts or images are redistributed.

## 5. Compliance notes

* MIT license of PICXY requires retaining the copyright and permission notice — done in
  `LICENSE`.
* Apache-2.0 components (xUnit) are used only as NuGet test packages; their NOTICE files
  are preserved inside the NuGet packages during restore.
* GPL-2.0 QEMU code is part of the Android Emulator binary that Google distributes; since
  PICXY downloads that binary unmodified as a separate process, PICXY does not create a
  derived work of it.
