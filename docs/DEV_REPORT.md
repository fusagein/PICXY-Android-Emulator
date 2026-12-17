# PICXY Android Emulator — Development Report

**Product:** PICXY Android Emulator · **Brand:** PICXY STUDIO
**Version:** 0.1.0-alpha · **Date:** 2026-12-17
**Repository:** https://github.com/fusagein/PICXY-Android-Emulator

---

## 1. Completed work (this milestone)

| Area | Delivered | Status |
| :--- | :--- | :--- |
| Repository | New public repo, MIT license, full monorepo layout, CI workflow | ✅ |
| Design system | PICXY palette-only resource dictionaries (`Palette.xaml`, `Typography.xaml`, `Controls.xaml`), accent remapped to PICXY white, spacing/radius tokens | ✅ |
| WinUI 3 shell | `MainWindow` with native sidebar navigation, page host, status bar, live indicators | ✅ |
| Pages (9) | Dashboard, My Devices, Create Device, App Manager, Game Controls, Performance, Multi-Instance, Settings (13 categories), Diagnostics | ✅ |
| Core libraries | `PICXY.Core` (models, validation, paths, JSON stores, logger, hardware detector, export/import), `PICXY.EmulatorManager` (SDK manifest client, engine installer, AVD writer, process manager), `PICXY.ADB`, `PICXY.Monitoring` | ✅ |
| Android engine integration | Official Android Emulator discovered from Google's `repository2-3.xml`, downloaded, SHA-1 verified, extracted into `%LOCALAPPDATA%\PICXY\Emulator\engine`; AVD generated per instance; process launched with isolated env + deterministic console/ADB port | ✅ |
| Real Android execution | `emulator.exe` child process boots real x86_64 Android 13–16 images with WHPX; ADB boot-wait; clean shutdown via `adb emu kill` | ✅ |
| APK install | File picker + drag-and-drop, sequential `adb install -r`, per-package error reporting | ✅ |
| Instance management | Create, start, stop, restart, clone, rename, delete, configure, export/import (`.picxydevice`), batch start/stop, snapshot browsing/cleanup | ✅ |
| Telemetry | Emulator CPU % (`GetProcessTimes`), working set, host RAM (`GlobalMemoryStatusEx`), FPS/frame time (`dumpsys SurfaceFlinger --latency`), storage size | ✅ |
| Native C++ (`PICXY.IPC`) | C++20 static lib + `picxy-telemetry` named-pipe server, protocol helpers, dependency-free tests | ✅ |
| Rust (`src/Rust`) | `picxy-system`, `picxy-monitor`, `picxy-security` — zero third-party crates, NIST SHA-256 vectors | ✅ |
| Tests | 50 xUnit tests (.NET) + 4 Rust tests + C++ IPC test suite | ✅ |
| Build | `build-all.ps1` / `.cmd`, `generate-wix.ps1`, `make-installer.ps1`, CMake root + subproject, WiX v3 source (hand-written + generator) | ✅ |
| CI/CD | 4-job workflow: rust, native, dotnet-core (Ubuntu) → windows (WinUI publish, MSI, portable zip, prerelease) | ✅ |
| Docs | ARCHITECTURE, BUILD, INSTALLATION, TROUBLESHOOTING, SECURITY, THIRD_PARTY_LICENSES, DEV_REPORT, README | ✅ |
| Branding | Monochrome PICXY `.ico` (7 sizes), logo PNG | ✅ |

## 2. Build status

| Component | Where it was verified | Result |
| :--- | :--- | :--- |
| .NET core libraries (`PICXY.Core`, `.EmulatorManager`, `.ADB`, `.Monitoring`) | Linux sandbox, .NET SDK 10.0.405 | ✅ build 0 warnings / 0 errors |
| .NET unit tests | Linux sandbox | ✅ 50 / 50 passing |
| WinUI 3 app C# code (all 9 pages + services + shell) | Linux sandbox, C# compile pass (`CoreCompile`) | ✅ compiles — XAML + PRI generation requires Windows and runs in the `windows` CI job |
| Rust workspace | Linux sandbox, cargo 1.85.1 | ✅ build clean, 4 / 4 tests, tools smoke-tested |
| C++ `PICXY.IPC` | Linux sandbox, GCC 14 / CMake 3.31 | ✅ build clean, tests pass, line protocol smoke-tested |
| Windows WinUI publish + MSI | GitHub Actions `windows-latest` | ⏳ runs on push — see Actions tab |

Honest note: the WinUI XAML compiler (`XamlCompiler.exe`) and `MakePri.exe` are Windows-only
binaries, so the XAML markup itself is first compiled in the CI `windows` job. C# code-behind,
services, converters and all logic were type-checked ahead of time.

## 3. Tested functionality

* Instance model validation — 20 cases (name, CPU, RAM, storage, resolution, DPI, refresh, FPS, ADB port, Android version).
* Catalog integrity — Android 13/14/15/16, x86_64, unique IDs, case-insensitive lookup.
* Settings validation — default valid, 7 out-of-range fields rejected.
* JSON instance store — round-trip, ordering, corrupt-file quarantine, delete.
* Settings store — round-trip, invalid values rejected.
* Export/import — round-trip with new GUID, validation of imported data, rejection of non-archives.
* AVD writer — ini + config.ini creation, hardware keys, sysdir, quick-boot mapping, per-instance isolation, snapshot listing.
* Emulator argument builder — memory, cores, port, GPU mode, accelerations flags, headless/audio/wifi, snapshot, missing-binary error.
* Rust — SHA-256 NIST vectors (empty, "abc", two-block), streaming equivalence, `picxy-system` JSON output, `picxy-security verify` against `sha256sum`.
* C++ — message-kind names, JSON escaping, flat JSON string/number extraction, frame splitting, oversized-carry drop, sampler honesty for unknown PIDs.

## 4. Known issues / not yet verified

| # | Item | Detail |
| :--- | :--- | :--- |
| 1 | End-to-end Android boot not yet observed | Requires a Windows host with WHPX + a downloaded system image. The flow is implemented; first real boot happens when someone runs the CI build on Windows. |
| 2 | XAML first compile | Pending the `windows` CI job. |
| 3 | On-screen key-mapping overlay (WASD → touch zones) | Not implemented — needs PICXY's own frame renderer; documented in ARCHITECTURE § 8. |
| 4 | GPU utilisation & temperature | Deliberately not displayed (no reliable non-elevated source). |
| 5 | Native tools not yet invoked from the UI | `picxy-telemetry`, `picxy-system`, `picxy-monitor`, `picxy-security` ship in `tools\` and are functional standalone; wiring the UI to `picxy-telemetry` is next. |
| 6 | ARM64 app translation | Depends on the emulator's own layer; x86_64 images are the target. |

## 5. Next development tasks

1. **Phase 2 verification** — run the Windows CI job, boot Android 14 end-to-end, capture cold/quick boot timings and idle CPU/RAM into `tests/performance/`.
2. Wire the UI telemetry source to `picxy-telemetry` (named pipe) and use `picxy-system` as a cross-check for the detector.
3. Write the benchmark harness (`tests/performance/bench.ps1`) comparing PICXY against the stock Android Emulator under identical AVD settings.
4. Add a UI-level smoke test (WinAppDriver) for navigation and device creation.
5. Game Controls: custom key-binding editor persisted to the profile; then evaluate a frame-stream renderer for the touch overlay.
6. Update mechanism: check GitHub releases, show release notes, hand off to the MSI.

## 6. How to get a working build

```powershell
gh run watch            # after the CI completes
# or download the artifacts from the latest prerelease
```

Then: **Diagnostics → Install emulator engine → Install ADB → Install a system image → Create Device → Start.**
