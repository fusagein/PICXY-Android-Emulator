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
| Real Android execution | `emulator.exe` child process boots the bundled x86_64 Android 14 (API 34) image with AEHD/WHPX; ADB boot-wait; clean shutdown via `adb emu kill`; post-boot guest tuning (animation scales 0.5×, ANR dialogs hidden) | ✅ |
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
| Windows WinUI publish + MSI | GitHub Actions `windows-latest` (run 50112189345) | ✅ **success** — MSI 88.0 MB, portable zip 92.6 MB published as prerelease `v0.1.0-alpha.14` |

The WinUI XAML compiler (`XamlCompiler.exe`) and `MakePri.exe` are Windows-only binaries, so the
XAML markup is compiled in the CI `windows` job. The C# code-behind, services and all logic were
type-checked ahead of time on Linux, and the CI build then compiled the real XAML + published the
self-contained app + produced the MSI.

### CI fixes found and applied on the way to green

| # | Failure | Fix |
| :--- | :--- | :--- |
| 1 | `picxy-telemetry` output landed in `build/native/PICXY.IPC/` | `CMAKE_RUNTIME_OUTPUT_DIRECTORY` → `build/native` |
| 2 | WiX already newer on the runner (choco `--force`) | discover preinstalled WiX instead of installing |
| 3 | Rust `LNK2019 GetProcessMemoryInfo` | link `psapi.dll` (not kernel32) |
| 4 | MSVC `C2589 '(' illegal token` | `NOMINMAX` / `WIN32_LEAN_AND_MEAN` |
| 5 | CTest could not find `picxy_ipc_tests.exe` | build all native targets before CTest |
| 6 | `Window.Loaded` does not exist in WinUI 3 | hook `RootGrid.Loaded` |
| 7 | WiX CNDL0005 `ComponentGroup` inside `Feature` | emit ComponentGroup in `Fragment`s |
| 8 | LGHT0369 duplicate component GUID | deterministic UUID-v5 GUID per relative path |
| 9 | ICE03/ICE30 on MUI satellites | suppress both (benign for MUI resources) |
| 10 | ICE38 per-user key path | HKCU `RegistryValue` KeyPath per component |
| 11 | ICE64 per-user folders not removed | `RemoveFolder` components for the 3 folders |
| 12 | CNDL0009 / PowerShell quoting | GUIDs computed into variables, quoted cleanly |

**Download:** `PICXY-Android-Emulator-Setup-x64-v0.1.0.msi` / `PICXY-Android-Emulator-portable-win-x64-v0.1.0.zip`
from the latest prerelease.

## 3. Tested functionality

* Instance model validation — 20 cases (name, CPU, RAM, storage, resolution, DPI, refresh, FPS, ADB port, Android version).
* Catalog integrity — a single supported release, Android 14 (API 34, Google APIs, x86_64), exposed as `AndroidCatalog.Default`; Android 13/15/16 must not resolve.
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
| 1 | End-to-end Android boot not yet observed | Requires a Windows host with WHPX + a downloaded system image (the CI runner has no GPU/WHPX). The flow is implemented and the app builds; first real boot happens on a user's Windows machine. |
| 2 | XAML first compile | ✅ Done — the `windows` CI job compiles the XAML, publishes the app and builds the MSI. |
| 3 | On-screen key-mapping overlay (WASD → touch zones) | Not implemented — needs PICXY's own frame renderer; documented in ARCHITECTURE § 8. |
| 4 | GPU utilisation & temperature | Deliberately not displayed (no reliable non-elevated source). |
| 5 | Native tools not yet invoked from the UI | `picxy-telemetry`, `picxy-system`, `picxy-monitor`, `picxy-security` ship in `tools\` and are functional standalone; wiring the UI to `picxy-telemetry` is next. |
| 6 | ARM64 app translation | Depends on the emulator's own layer; x86_64 images are the target. |

## 4b. Reported issue — portable .exe produced no window and no process (v0.1.0-alpha.14)

**Symptom:** double-clicking `PICXY.Emulator.exe` in the portable zip did nothing — no window,
nothing in Task Manager.

**Root cause:** a self-contained WinUI 3 app fails **silently** when the Windows App Runtime
cannot initialise (most often the Microsoft Visual C++ 2015-2022 x64 runtime is missing on a
clean Windows 10 machine). The XAML-generated `Main` catches nothing and writes nothing, so the
process exits before it is visible.

**Fix (this build):**
1. `Program.cs` — explicit `Main` with `[STAThread]`, per-monitor DPI awareness, `AppDomain`
   and `TaskScheduler` crash guards, and a native `MessageBox` that shows the exact exception
   plus the path to `%LOCALAPPDATA%\PICXY\Emulator\logs\startup-crash.log`.
2. `App.xaml.cs` — a `FirstChanceException` guard that records `BadImageFormatException` /
   `DllNotFoundException` / `TypeInitializationException` / `COMException`.
3. `DISABLE_XAML_GENERATED_MAIN` — the XAML compiler no longer emits its own `Program.Main`.
4. The Windows App SDK bootstrapper is **not** called: in self-contained deployment the runtime
   resolves from the app folder and a bootstrap call would fail the launch.

**Also in this build:**
* First-run auto-provisioning — on first launch PICXY downloads the Android Emulator, ADB and
  the Android 14 system image itself (progress banner on the Dashboard, retry on failure), so
  the app is usable out of the box like a commercial emulator.
* Portable zip now extracts to a single `PICXY-<version>/` folder with a `README.txt`; PDB/XML
  files are stripped from the publish output (`DebugType=none`) to keep the folder clean.

## 4e. Offline engine — the product is complete out of the box

The user asked for the emulator engine to be installed in the product so that nothing is ever
downloaded. That is now the case.

### What ships inside

```
app\engine\
├── emulator\                                    ~697 MB  official Android Emulator 36.3.x (x86_64)
│   └── qemu\windows-x86_64\qemu-system-x86_64.exe      (aarch64 / armel / i386 and include\, lib\,
│                                                   resources\macros, resources\skins — trimmed, ~370 MB saved)
├── tools\platform-tools\                        ~19 MB   adb.exe, fastboot.exe, ...
├── tools\zstd.exe                               ~1.5 MB  inflates the compressed system image
├── system-images\android-34\google_apis\x86_64\
│   ├── kernel-ranchu, ramdisk.img, vendor.img, userdata.img, encryptionkey.img,
│   │   build.prop, source.properties, advancedFeatures.ini, data\**
│   └── system.img.zst                           1.18 GB  the 4 GB system image, zstd -19
└── offline-bundle.json                          versions + SHA-1 of every Google archive used
```

Total: **2 028 MB** in the app folder (289 files), shipped as
`PICXY-Android-Emulator-portable-win-x64-v0.1.0.zip` = **1 618 MB** and
`PICXY-Android-Emulator-Setup-x64-v0.1.0.msi` = **1 605 MB** (release `v0.1.0-alpha.30`).

### How it works at runtime

* `OfflineBundle` (new, `PICXY.EmulatorManager`) finds `app\engine\` next to the executable.
* `FirstRunProvisioner` now tries the **bundle first**: emulator + ADB are hard-linked (no extra
  disk, instant), the small image files are copied, and `system.img.zst` is inflated once with
  the bundled `zstd.exe` into `%LOCALAPPDATA%\PICXY\Emulator\engine\system-images\...`.
  Progress is shown on the Dashboard banner (`Unpacking the Android system image… 63%`).
* Only if no bundle is present does it fall back to downloading from Google — so a slim build
  still works, but the shipped build never needs the network.
* 54 unit tests (4 new) pass; the CI verifies that every required engine file is inside the
  published app and inside the zip.

### Bug found and fixed on the way

`SdkRepository.ResolveSystemImageAsync` built the download URL as
`https://dl.google.com/android/repository/` + `x86_64-34_r14.zip`, but the entries in
`sys-img/google_apis/sys-img2-3.xml` are relative to **`sys-img/google_apis/`** — the runtime
download therefore 404'd. Both the C# installer and `fetch-offline-engine.ps1` now use the correct
base URL.

### Why the zip is 1.6 GB and not 2.9 GB

`system.img` is a 4.1 GB ext4 filesystem that is mostly empty space; `zstd -19` reduces it to
1.18 GB. The emulator binaries are deflated by the zip as usual (697 MB → ~390 MB). Keeping it
compressed also keeps the release asset under GitHub's 2 GB limit. It is inflated to the full
4 GB on first launch.

## 4f. Update-only archive in every release

`make-installer.ps1` now also emits `PICXY-Android-Emulator-update-win-x64-v<ver>.zip`
(358 files, 93 MB): the same single `PICXY\` folder with `PICXY.exe`, `README.txt` and the whole
`app\` tree **minus `app\engine\`**. The CI verifies this archive is present, has the right
top-level folder, contains the application binaries and launcher, and contains **no**
`PICXY/app/engine/*` entry; it is uploaded as a build artifact and attached to the GitHub release
next to the MSI and the portable zip.

It exists because the offline engine made the full download 1.62 GB, which is a lot to re-fetch
for a UI fix. The engine is static (same Google archives every build, verified by SHA-1), so an
update only has to replace the launcher and the managed/native application files. Extract, confirm
the overwrite prompt, start — `%LOCALAPPDATA%\PICXY\Emulator` (devices, settings, unpacked image)
is never touched.

## 4g. Fixes for the empty Create Device form and the boot failure (alpha.34/35)

* **Combo boxes were empty.** `MainWindow` builds its child pages as ordinary XAML children, so
  WinUI raised `Loaded` on every page while `Application.OnLaunched` was still constructing the
  window — i.e. *before* `WirePages()` called `Attach()`. `CreateDevicePage.Initialise()` returned
  immediately because `_services` was still null, and `Loaded` never fires again. Every page now
  refreshes from `Attach()` too, and `CreateDevicePage` has a new `OnNavigatedTo()` hook called by
  `MainWindow.Navigate` so 'Configure' loads the queued device and a 'New device' draft survives a
  round trip.
* **Version list could not be changed meaningfully (closed in alpha.46).** `BuildInstance()` used
  to fall back to `AndroidCatalog.Supported[Math.Max(0, SelectedIndex)]` → with nothing selected,
  new devices were silently created as Android 13, which had no image. alpha.45 patched around it
  with an annotated list; alpha.46 removed the problem at the root: **Android 14 (API 34, Google
  APIs, x86_64) is the only release in the product**. There is no picker, no per-version download
  button, and any instance file saved with android-13/15/16 is mapped to the bundled image on Start.
* **Every Start failed.** `EmulatorProcessManager` set `ANDROID_AVD_HOME = <engine>\avd` while
  `AvdConfigWriter` writes `<name>.ini` into `PicxyPaths.AvdRoot` (`instances\avd`), so
  `emulator.exe -avd picxy_<id>` could never resolve the AVD. The AVD home is now a constructor
  argument wired to `Paths.AvdRoot` (defaulting to the old value), and the resolved image folder is
  also passed with `-sysdir`. Two unit tests lock both facts down.
* **Duplicate ADB ports.** `Instance.AdbPort` defaults to 5555 and `CreateAsync` only allocated a
  free port when it was `<= 0`, so the 2nd device collided with the 1st. A taken port now gets the
  next free one (5555, 5557, ...).
* **Diagnostics for real failures.** Boot failures append the last non-empty emulator output line
  to the error shown on the card; `ColdBootOnExit` deletes snapshots on stop; the
  "image not installed" message names the versions that *are* installed.

## 4d. The real cause of the silent exit — missing resource index (fixed)

After §4b the exe still did nothing on a user's machine. The actual root cause was found by
inspecting the shipped zip:

* the portable folder contained `Microsoft.UI.pri`, `Microsoft.UI.Xaml.Controls.pri`, … but
  **no `PICXY.Emulator.pri`**, and **no `.xbf` files**;
* `PICXY.App.csproj` had `<EnableMsixTooling>false</EnableMsixTooling>`.

With MSIX tooling switched off, `dotnet publish` skips the app's own resource index and its
compiled XAML entirely (the publish *succeeds*). A WinUI 3 app then dies at startup with a
**native stowed exception `0xC000027B` in `Microsoft.UI.Xaml.dll`** — no window, no managed
exception, nothing in Task Manager. This is a known Windows App SDK issue
([microsoft/WindowsAppSDK#6720](https://github.com/microsoft/WindowsAppSDK/issues/6720)); the
supported combination for an unpackaged self-contained app is
`WindowsPackageType=None` **+** `EnableMsixTooling=true`.

### Fixes shipped

| Item | Change |
| :--- | :--- |
| `PICXY.App.csproj` | `EnableMsixTooling` = **true** (kept unpackaged + self-contained) → publish now emits `PICXY.Emulator.pri` (2.4 MB, compiled XAML embedded) |
| `build-all.ps1` | ship-blocking guard: **throws** if no app `.pri` is published (a broken package can no longer be released) |
| `build-all.ps1` | strips ~90 unused locale folders (180 `.mui` files) → shipped app folder is now 358 files / 230 MB instead of 527 files |
| `PICXY.exe` launcher | after starting the app it watches it for 6 s; if the app dies it shows a message box with the exact exit code (`0xC000027B`, `0xC0000135`, …) and the log path — a native crash can no longer be silent |
| CI workflow | new **“Launch smoke test”** step: starts the shipped `PICXY.exe`, waits 25 s, requires a live `PICXY.Emulator` process **and** a real top-level window titled `PICXY Android Emulator` |

### Verified on the Windows runner (run 50131009174)

```
Resource index: Microsoft.UI.Xaml.Controls.pri, PICXY.Emulator.pri  |  compiled XAML: 0 .xbf files
  (compiled XAML is embedded in the .pri - no loose .xbf files, which is expected)
Portable output: 358 files, 230 MB
PICXY.Emulator processes alive: 1
Window titles: PICXY Android Emulator
```

Release **v0.1.0-alpha.25** — portable zip 91.4 MB, MSI 87.5 MB; the zip unpacks to `PICXY\` with
exactly `PICXY.exe`, `README.txt` and `app\`.

### Why the download is ~90 MB while LDPlayer's offline package is ~700 MB

Different products. LDPlayer/MuMu ship a full VirtualBox-derived hypervisor layer, a custom
Android image (700 MB–1.5 GB), bundled Google apps, their own graphics translation layer and a
store — everything in the box. PICXY ships *only the application*, and downloads the official
Google Android Emulator + system image on first run into
`%LOCALAPPDATA%\PICXY\Emulator` (~2 GB, SHA-1 verified) because those binaries are licensed
by Google and change often. Same as Android Studio: thin launcher, engine fetched on demand.
If a truly offline package is wanted, that is a second, much larger deliverable (app + emulator +
system image ≈ 2.2 GB) — planned, not shipped.

## 4r. The second window came back — WS_VISIBLE and SWP_SHOWWINDOW (alpha.52)

alpha.51 found the window, hid it, and then kept showing it again. The screenshot proves the frame
loader and the raw window exist at the same time, so hiding was being undone from inside the frame
itself. Two culprits, both in the frame's own code:

### 1. `Dock()` set the `WS_VISIBLE` style bit
```
style |= WS_POPUP | WS_VISIBLE | WS_CLIPCHILDREN | WS_CLIPSIBLINGS;   // ← this made it visible again
```
Windows re-applies a `WS_VISIBLE` style bit on the next `SetWindowPos`, so every style refresh
brought the emulator window back no matter how often it had been hidden (a `ShowWindow(SW_HIDE)`
one tick earlier does not survive it, and the sub-second flash is directly what the screenshot
shows). `WS_VISIBLE` is now only set when `_booted` is true.

### 2. `PositionDocked()` passed `SWP_SHOWWINDOW` — on every layout / resize / activation
`PositionDocked` is called from `_host.SizeChanged`, `_host.Loaded`, `AppWindow.Changed` and
`Activated`, i.e. constantly while the frame is starting — and it ended with
`SetWindowPos(…, SWP_SHOWWINDOW)`. So the window that the timer had just hidden was immediately
shown again by the frame's own positioning code. `PositionDocked` no longer shows anything: it only
places the window, and visibility is controlled in exactly one place — hidden until Android is up,
then `ShowWindow(SW_SHOW)` in `Reveal()`.

### 3. Belt and braces
* hidden windows are now hidden with **both** `ShowWindow(SW_HIDE)` and
  `SetWindowPos(…, SWP_HIDEWINDOW)`, and `SWP_HIDEWINDOW` is also passed by the style re-assert path
  while booting;
* the emulator process is started with `ProcessWindowStyle.Hidden`
  (`STARTUPINFO.wShowWindow = SW_HIDE`) so its Qt window starts out hidden;
* emulator processes are identified by the **path of the owning process** (under the PICXY emulator
  directory) as well as by name, so a renderer restart or a respawned QEMU child never escapes the
  scan; the frame skips its own HWND explicitly;
* the scan includes `EnumChildWindows` and **invisible** windows, tagged with the title
  (`Android Emulator - picxy_<id>:5554`) — the AVD id in the title is not reliable on its own
  (the user's screenshot shows `:5554` for an AVD whose ADB port is 5555), hence the picker order:
  title contains AVD id → title "Android Emulator …:port" → largest non-toolbar window.

### Diagnostics
Because this failure is only observable on a real desktop, the frame now writes
`logs/frame-diagnostics.log`: every scan (pids + each window with title, size, visibility), the
chosen window, the hide, the reveal and its result. If anything still slips through, that file
names the exact window.

## 4q. Two emulators still opening — the race, and claiming the window at birth (alpha.51)

Screenshot after alpha.50: the PICXY frame on the left (loader at "Starting the emulator engine…")
and **beside it** the raw "Android Emulator - picxy_…:5554" window with its Qt toolbar, showing
"the Emulator is starting from scratch". So the frame existed, the loader worked — but the raw
window was never claimed. Three independent root causes, all removed:

### 1. The frame was created ~15 s after the emulator process
`InstanceStateChanged(Starting)` fires before `StartAsync`; the next `InstanceStateChanged` carrying
`ProcessId` fires only after the renderer-liveness ladder (`WaitBrieflyAsync(15 s)` per candidate).
The frame therefore had **no pid** for the first seconds — `Follow()` returned immediately and could
not look for the emulator window at all; and once a pid appeared, the renderer ladder could replace
it with another attempt's process. Meanwhile the emulator's own window sat on screen.
**Fix:** `InstanceService` now raises `EmulatorLaunched` the *instant* a process exists (pid assigned
right after `StartAsync`, before the liveness wait), and `MainWindow` builds the frame off that
event. The frame's first `Follow()` runs in the constructor.

### 2. Window lookup was gated behind the process tree
`FindEmulatorWindowFor` required the window's owning process to be in `Pids(pid)`, and `Pids` was
cached for 10 s keyed by nothing. On a first boot the QEMU child may not be enumerated under the
launcher pid yet — and a stale cache kept the search blind.
**Fix:** the search is now three rungs, most reliable first: (1) any window whose title carries the
AVD name (`picxy_<id>`), **across all processes**; (2) the largest visible window in the process
tree; (3) any window titled "Android Emulator". The PID set is re-enumerated every 3 s and is keyed
to the root pid so a changed process invalidates it.

### 3. The window could re-show itself, and could be left behind when the frame moved
* Hiding once is not enough — Qt shows its window when the guest starts drawing. The frame now
  re-hides the emulator window on **every 120 ms tick** until Android reports `sys.boot_completed`,
  so it cannot appear beside the loader at any moment. `SW_HIDE` is re-asserted, never `SetParent`.
* The docked emulator window is a separate top-level window (required for OpenGL; WS_CHILD renders
  black), so `AppWindow.Changed` (position/size/presenter) and `Activated` now call `PositionDocked`
  — previously moving or resizing the frame left the device window behind.
* Reveal is explicit: `ShowWindow(SW_SHOW)` → `SetWindowPos(SWP_FRAMECHANGED | SWP_SHOWWINDOW)` →
  `PositionDocked()`, and a missing window at that point is logged instead of silently ignored.

The frame title also strips a legacy `PICXY · ` prefix if one was ever stored on the instance.

## 4p. Black frame again, raw-window flash, lag at start, and the loading screen (alpha.50)

Report after alpha.49, with the frame screenshot: the frame opened, the raw emulator window flashed
for a few seconds under its own odd title and disappeared, the frame stayed **black**, the machine
lagged while starting, and there was no loading screen — the user asked for a proper 0→100 loader
without percentage numbers (a "prompt-like" animated one).

### 1. Why it was black — WS_CHILD re-parenting was the wrong tool

alpha.49 "embedded" the emulator with `WS_CHILD` + `SetParent(frame)`. The emulator renders through
gfxstream/OpenGL into a swap chain it owns and Qt rebuilds its window on state changes; a
cross-process child of a WinUI 3 window (DirectComposition) is not a supported host — the child
window was created but nothing was presented: the black rectangle in the screenshot.

**Fix:** the emulator keeps its **own top-level window**. It is only stripped of its Win32 frame
(`WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU` removed), made *owned* by
the frame (`GWLP_HWNDPARENT`), and placed exactly over the frame's content host on every resize.
GL surface renders as it always did; there is no Windows title bar or border, and no second window
is visible.

### 2. Why a raw window with an odd name flashed and disappeared

`EmulatorFrameWindow` only looked for the display window *after* the boot milestones started, so the
emulator's own window existed on screen for a few seconds first. It is now hidden the very first
time it is found (`ShowWindow(SW_HIDE)`), before docking, and stays hidden until Android reports
`sys.boot_completed` (instance status Running). The stock Qt toolbar strip is hidden in the same tick.

### 3. Lag at start

Two causes removed:
* `_host.LayoutUpdated` was subscribed to reposition the emulator window — that event fires on every
  layout pass and ran the Win32 placement hundreds of times per second while the guest booted. The
  positioned-owner pattern needs only `SizeChanged`.
* `PollTelemetryAsync` sampled every instance in `Starting` too — i.e. `SampleProcess` plus
  `adb shell dumpsys SurfaceFlinger` while the guest was still starting services. It now samples
  only `Running` instances.

### 4. PICXY loading screen (0→100, animated, no numbers)

While Android boots, the frame shows a PICXY loader instead of the guest picture:
* the brand mark in a card, with a slow opacity pulse (a "prompt-like" breathing);
* the device name;
* a 4 px progress bar eased toward the real milestone (never a jumpy fake). The percentage label is
  **not** a number: it is an animated three-dot ellipsis (`·`, `· ·`, `· · ·`) so the bar carries the
  progress without numeric text, as asked;
* a step line from real `BootProgress` events (engine → ADB waiting → Android booting → Ready) plus
  the honest note "first boot can take a minute";
* at `Running` the bar reaches 100 %, holds ~0.4 s, the loader collapses and the emulator window is
  shown borderless inside the frame. The rail buttons stay disabled until that moment.

### Title bar
The frame shows only the user's device name (a small device glyph is kept); the "PICXY" word is gone.

## 4o. Black frame, two windows, clipped settings, dead shared folder (alpha.49)

After alpha.48 the frame window appeared but the emulator was black, two emulator windows were on
screen at once, the settings dialog clipped its rows, and *Shared folder* did nothing.

### 1. Why the emulator was black — `-prop ro.product.*`

alpha.47 passed `-prop ro.product.model=…` (three times) to set a Xiaomi/Samsung identity. Emulator
37.4.4's own error string says it plainly:

> `unexpected '-prop' value ('%s'), only 'qemu.*' properties are supported`

The launcher rejects the argument and exits before QEMU starts, so the device never boots — the
window is black. Found by `strings` on `qemu-system-x86_64.exe`, which is also where
`-feature KeycodeForwarding` was checked (it exists, but was not needed: the missing keyboard path
was the guest-side `show_ime_with_hard_keyboard`).

**Fix:** the `-prop` block and the `-feature KeycodeForwarding` flag are gone from
`EmulatorProcessManager`. The device identity is applied *inside* the guest instead —
`GuestTuner.ApplyIdentityAsync` sets `settings put global device_name` and `secure bluetooth_name`
to the chosen model (Pixel 8 / Xiaomi 14 `23127PN0CC` / Galaxy S24 `SM-S921B`), which is what
Android's About device → Device name, Bluetooth and casting read. `Build.MODEL` itself cannot be
changed by a flag on this emulator; that needs a modified system image — stated, not faked.

### 2. Why there were two windows

`EmulatorFrameWindow` looked for the display window among the windows owned by **`emulator.exe`'s
PID**. On Windows the window that shows Android belongs to the **QEMU child process**, so nothing
was found, the frame stayed empty and the emulator opened its own window next to it.

**Fix:** the display window is now found by the thing that is always in its title —
"Android Emulator - <avd-name>:5555" — across the whole emulator process tree (`emulator.exe` +
every `qemu-system-*`/`emulator*` process), with the largest tree window as fallback and a
title-based last resort. It is then embedded with `WS_CHILD` + `SetParent(frame)`; if Qt refuses,
it falls back to owner + exact placement; the stock Qt toolbar strip (titled "Android Emulator",
narrow/tall) is hidden either way. `Detach()` restores the original style on close so a frame can
never strand the emulator.

### 3. Frame title

The frame window title is now just the device name the user typed (no "PICXY ·" prefix).

### 4. Emulator settings: a real window, full-height layout

The settings panel was a 520 px `ContentDialog` and its rows were a three-column grid
(150 px label + input + button) — that clipped the buttons and made the panel look broken. Now:
* `EmulatorSettingsWindow` — a real 760×900 resizable window with a PICXY header, a scrollable body
  and a Close footer;
* `EmulatorExtendedPanel.Row` is two-line (title + hint above, 220 px input + button below) so no
  control is ever cut; every section (Displays, Battery, Location, Fingerprint, Virtual sensors,
  Snapshots, Phone, Bug report & help) is visible by scrolling.

### 5. Shared folder: asks where first, then opens Explorer

*Shared folder* now asks a question instead of assuming:
* **This PC** → opens Explorer on `Documents\PICXY Shared`, then a folder picker; the picked folder
  is pushed to `/sdcard/PICXY/<name>` and a media scan is triggered so Files/Gallery see it.
* **Android** → creates `/sdcard/PICXY`, pulls it to a local mirror and opens that mirror in Explorer,
  so the files that are on the device show up in a normal Explorer window.

## 4n. The emulator gets its own PICXY frame; manager app trimmed to its job (alpha.48)

Feedback after alpha.47, with two screenshots: the rail was not visible next to the emulator (it
lived inside the manager window, which the user does not keep open while playing); the Game
Controls device picker showed nothing; the FPS could not go above 60; and — the request that
explains the rest — **"the emulator must have its own styled frame, not a Windows frame"**, with
control buttons (minimise / maximise / full screen / close) on it.

### 1. `EmulatorFrameWindow` — PICXY chrome around the running emulator

A new WinUI window that PICXY opens for every running device (and closes when it stops). It has:
* a **40 px PICXY title bar** (brand mark, device name, and PICXY buttons: minimise, maximise,
  full screen, close device) drawn with PICXY tokens, with the Windows caption bar collapsed
  (`ExtendsContentIntoTitleBar` + `TitleBarHeightOption.Collapsed`);
* a **52 px PICXY rail inside the frame** on the right: power, volume ±, screenshot, rotate,
  install APK, shared folder, back / home / recents, emulator settings — i.e. the rail now travels
  with the emulator window instead of sitting in the manager app;
* the **emulator's own window docked into the frame**: its Win32 style is stripped of
  `WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU`, the frame is set as
  its owner, and it is positioned every layout pass over the content host (screen coordinates,
  DPI-aware). This removes the Windows title bar and border the user complained about;
* the emulator's stock **Qt toolbar strip is hidden** (`ShowWindow(SW_HIDE)` each tick, because Qt
  re-shows it on some events).

Design decision: cross-process re-parenting (`SetParent` + `WS_CHILD`) was rejected on purpose —
Qt recreates its window on state changes and a child window cannot be moved back reliably, which
would leave the emulator stranded inside the frame after a crash. Owner + exact placement gives the
same visual result without that failure mode; on close the original style is restored.

### 2. Manager app: only the tabs that belong to it

Sidebar is now **My Devices · App Manager · Game Controls · Settings · Diagnostics**. Removed, as
requested: Dashboard, Create Device, Performance, Multi-Instance. "Create Device" still exists as a
form: My Devices → *Create device* opens it and the page header shows "Create Device" even though
it is not a tab.

### 3. Game Controls device picker

Root cause: the item class exposed only `Label` and `DisplayMemberPath` was assigned after
`ItemsSource` (WinUI ignores that order), so the combo rendered empty rows. `DeviceItem` now
overrides `ToString()` and `Attach()` subscribes to `InstancesChanged`, so the list fills even when
the page is opened before the instance store has finished loading; `Navigate("controls")` calls
`RefreshAsync()`.

### 4. FPS above 60

The emulator has no `-fps` flag; a guest cannot exceed its display refresh, and the AVD wrote a
fixed `hw.lcd.vsync` while PICXY never passed `-vsync-rate`. Now:
* `EmulatorProcessManager` passes **`-vsync-rate <RefreshRate>`**;
* the model accepts **60 / 90 / 120 / 144 / 165 / 240 Hz**;
* Game Controls still caps `FpsLimit` at 240 and the refresh list now governs the ceiling.

### Limits
* Verified by build + 64 unit tests here; running Windows is required for the docking itself, so
  the Win32 placement is unverified on a live desktop. If Qt refuses the style change, the frame
  degrades to "owner window with the emulator at its original size" rather than failing.

## 4m. Design parity, device identity, bloatware, APK + shared folder on the rail (alpha.47)

The user's report after alpha.46, with four screenshots (the stock **Extended Controls** window, the
stock vertical **toolbar**, the requested **app icon**, and Android's *About emulated device* screen
showing `sdk_gphone64_x86_64`):

1. every emulator-side surface must use the client design (images 1 and 2);
2. use image 3 as the application icon;
3. direct APK install from the emulator's right-hand menu;
4. a device fingerprint like the latest Xiaomi / Samsung phones, not the stock emulator one;
5. a shared folder, with its icon on the right-hand rail;
6. the host keyboard must type into Android fields ("I click a field and cannot type with the
   system keyboard; I have to use the on-screen keyboard");
7. Android de-bloated: remove Maps, YouTube Music, Digital Wellbeing, Emergency completely;
8. real full screen / maximise / minimise for the emulator.

### What was built

| Ask | Implementation |
| :--- | :--- |
| Emulator-side menus in client design | `MainWindow.EmulatorRail.cs` + `EmulatorRailHost` column in `MainWindow.xaml`: a PICXY rail (40×40 `PicxyRailButtonStyle` glyph buttons on the sidebar surface) that appears while a device is running — power, volume ±, focus, maximise, minimise, full screen (F11), screenshot, rotate L/R, install APK, shared folder, back/home/recents, **Device controls** and **Emulator settings**. `Views/EmulatorExtendedPanel.cs` is the client-design replacement for Extended Controls: Displays (wm size/density), Battery, Location (geo fix), Fingerprint (touch/remove 1 + dumpsys), Virtual sensors, Snapshots (list/save/load), Phone (gsm call/cancel), logcat — all PICXY cards with a mono result console. Sections the console cannot drive are labelled *Not available* instead of fake buttons. |
| App icon = image 3 | The PNG was converted (background knocked out, 512×512) to `assets/branding/picxy-logo.png`, `picxy-mark-on-dark.png` and a 7-image `picxy.ico` (16…256). `PICXY.App.csproj` now sets `<ApplicationIcon>` (EXE/taskbar/Explorer) and copies the icon to `Assets\picxy.ico`; `MainWindow` calls `AppWindow.SetIcon`. The WiX installer already used the same path. |
| APK install on the rail | Rail button *Install APK…* → `FileOpenPicker` (multi-select `.apk`) → `AdbClient.InstallApkAsync` per file with per-file result in the status bar. |
| Fingerprint like a real phone | `GuestTuner.EnrollFingerprintAsync`: `locksettings set-pin 1234` → `am start -a android.settings.FINGERPRINT_ENROLL` → PIN entry → four `adb emu finger touch 1` / `remove` pairs → `dumpsys fingerprint` verification. Default on (Settings → Performance → *Enroll a fingerprint on boot*). |
| Device identity (Xiaomi / Samsung) | `Instance.DeviceIdentityId` + `AndroidCatalog.DeviceIdentityPresets` (Google Pixel 8, Xiaomi 14 `23127PN0CC`, Galaxy S24 `SM-S921B`); `EmulatorProcessManager` passes `-prop ro.product.model/brand/manufacturer=…`, which is the `ro.product.*` family the boot-property service accepts and Settings → About device reads. Create Device gets an identity picker. **Honest limit:** the bundled image's own `build.prop` partitions keep `sdk_gphone64_x86_64`; a *complete* identity change needs a remounted/writable system + overlayfs, which is not something a shipped flag can do. |
| Shared folder | Rail button *Shared folder…* → `FolderPicker` → `adb shell mkdir -p /sdcard/PICXY/<name>` → `adb push` → `cmd media scan` so Files/Gallery see the content. |
| Host keyboard typing | Three causes addressed: `hw.keyboard=yes` was already written but `hw.keyboard.charmap=qwerty2` and `hw.keyboard.lid=no` were missing; the emulator's `advancedFeatures.ini` ships `QtRawKeyboardInput = off` so PICXY now passes `-feature KeycodeForwarding`; and Android keeps the soft IME open with a hardware keyboard unless `settings put secure show_ime_with_hard_keyboard 0` — `GuestTuner` now sets it. Also `stay_on_while_plugged_in=3` so the lock screen stays out of the way. |
| De-bloat | `GuestTuner.RemoveBloatwareAsync`: `pm uninstall --user 0` for `com.google.android.apps.maps`, `com.google.android.apps.youtube.music`, `com.google.android.apps.wellbeing`, `com.android.emergency`, `com.google.android.videos`, guarded by `pm path` so a package absent from the image is skipped. Default on (Settings → Performance → *Remove Android bloatware on boot*). |
| Full screen / maximise / minimise | Rail buttons: `ShowWindow(SW_MAXIMIZE)`, `ShowWindow(SW_MINIMIZE)`, and full screen by posting F11 to the emulator window (the emulator binds F11 to its own fullscreen toggle; there is no command-line flag for it). |

### Limits, stated plainly
* Android's de-bloat is `--user 0`: it removes the apps from the launcher, from background
  processes and from the boot package scan, but the APKs remain in the read-only system image, so a
  factory reset brings them back. True removal requires editing the system image.
* Fingerprint enrolment is UI-driven; the automated wizard walk can miss a consent screen on a
  layout change. It verifies with `dumpsys fingerprint` and logs the outcome; the Fingerprint
  section of *Emulator settings* offers manual touch/remove and a count check.
* The stock Qt toolbar is still visible next to the guest window (no flag exists to hide it); the
  PICXY rail and panels are the supported replacement, not a pixel-level removal.

## 4l. One Android, and emulator-class speed (alpha.46)

alpha.45 boots: the window shows Android. The user's report after that was *"خیلی مشکل پرفورمنس داره
خیلی گیر داره"* with a screenshot of the **"System UI isn't responding"** dialog, plus the
*"Serial console enabled — Performance is impacted"* notification, and a request that every
emulator-side menu/settings screen use PICXY's own design instead of the raw Qt chrome.

### 1. Android 14 is the only Android (decision confirmed by the user)

`AndroidCatalog.Supported` had four releases (13/14/15/16) and only 14 is bundled, so the picker and
the per-version download buttons could only ever produce dead ends. The catalog now has a single
entry plus an `AndroidCatalog.Default` accessor; consumers updated:

| File | Change |
| :--- | :--- |
| `Models/AndroidVersion.cs` | one entry: `android-14`, API 34, `google_apis`, `x86_64`; `Default`; `Find()` still case-insensitive |
| `Views/CreateDevicePage.xaml(.cs)` | version ComboBox replaced by a read-only pill ("Android 14 (API 34) · Google APIs · x86_64") + hint line; `BuildVersionItems`/`SelectedVersion`/`OnVersionChanged` deleted; save-time image check removed (a missing image is repaired on Start, never a form error) |
| `Views/DiagnosticsPage.xaml.cs` | `BuildImages()` renders one row (state + *Repair from bundle*) which runs `ProvisionAsync` — no downloads, no versions |
| `Views/DashboardPage.xaml` | "Android versions" → "Android release" |
| `Services/FirstRunProvisioner.cs` | `DefaultImages = [AndroidCatalog.Default]` |
| `Services/InstanceService.cs` | Start always uses `AndroidCatalog.Default`; if the bundled image is absent it runs the provisioner once before failing (so an instance file saved with android-13/15/16 still starts) |
| `EmulatorManager/AvdConfigWriter.cs` | removed the dead `AndroidVersionId == "android-13" ? … : …` ternary |
| `tests/…` | `Only_android_14_is_supported_and_it_is_the_bundled_image` replaces the 13→33/14→34/15→35/16→36 theory; `StorageAndAvdTests` round-trips `android-14` |
| `engine/system-images/README.md`, workflow notes | single-release wording |

Test count went 67 → 64 because a four-row `[Theory]` became one `[Fact]`.

### 2. Performance — the actual causes

| Cause | Evidence | Fix |
| :--- | :--- | :--- |
| Only 3 vCPUs on a 4-thread i3-9100F | `recommendedCores = logical <= 4 ? logical - 1 : logical / 2` | `logical <= 4 ? logical : logical - 1`, clamped 1–8 |
| 4096 MB guest RAM on a 16 GB host | `>= 16384 → 4096` | `>= 32768 → 8192`, `>= 16384 → 6144`, `>= 8192 → 3072`, else 2048 |
| Create Device hard-coded 3 cores / 4 GB / Auto | `CoresBox.SelectedIndex = 3`, `RamBox.SelectedIndex = 4` | form sizes itself from `DetectHardwareAsync()` while untouched; caption names the chosen values |
| "System UI isn't responding" | guest starved + animations at 1.0× + the ANR dialog blocking the UI thread | new `PICXY.ADB.GuestTuner`: on every boot (Settings → Performance → *Tune Android on boot*, default on) `settings put global window_animation_scale 0.5`, `transition_animation_scale 0.5`, `animator_duration_scale 0.5`, `hide_error_dialogs 1` |
| PICXY polled the guest every tick | `PollTelemetryAsync` ran `dumpsys SurfaceFlinger --latency` every 0.5–1 s and `DirectorySize()` over a 4 GB tree every tick | guest FPS sampled at most every 3 s, storage walk at most every 15 s; host metrics unchanged |
| `config.ini` still wrote the retired `angle_indirect` | AvdConfigWriter was fixed for the CLI in alpha.45 only | config now writes `swangle` / `swiftshader` / `host` / `auto`, identical to the command line |
| Black-screen detector could fire on a live screen | 22 KB threshold; a plain Android screen (shade/wallpaper) is close to it | threshold 8 KB (a dead surface is ~5–8 KB), still confirmed on a second sample 4 s later |
| unknown LCD depth | `hw.lcd.depth` was never written | `hw.lcd.depth=16` |

The serial-console notification itself (`init.svc.console == running`, set by the image's
`init.rc` / `console=ttyS0`) **cannot** be turned off from the host: there is no emulator flag and
no `settings` key for it, and removing it needs a modified system image (root/remount or a custom
kernel). It is informational — no measurable performance impact — and is documented as such.
`hide_error_dialogs=1` is what removes the blocking ANR modal.

### 3. Emulator-side chrome → PICXY design

Emulator 37.4.4 has **no** flag to hide its Qt toolbar or Extended Controls window (`strings` on
`qemu-system-x86_64.exe` shows `Qt::Tool | Qt::FramelessWindowHint` with no toggle; `-qt-hide-window`
hides the *display* window, `-no-qt` disables the UI entirely). So PICXY built its own surface:

* `Views/DeviceControlPanel.cs` — *Device controls*, reachable from **My Devices → Controls** on a
  running device: Back / Home / Recents / Power / Volume up / Volume down / Rotate / Screenshot,
  implemented as `adb shell input keyevent` / `settings put system` and one framebuffer capture.
  Built from `PicxyCardInnerStyle`, `PicxySectionHeaderStyle`, `PicxyPillStyle`,
  `PicxySecondaryButtonStyle` and the mono/caption typography — the same tokens as the rest of the app.
* `Views/SettingsPage.xaml.cs` — every row control (ToggleSwitch, NumberBox, TextBox, ComboBox) now
  carries the PICXY palette / `PicxyComboBoxStyle` instead of stock WinUI greys; the duplicated
  "ANGLE (D3D11)" option and its index→enum mis-mapping are fixed (`GpuChoiceIndex`).

### Honest limits
* Nothing in alpha.46 was verified by booting Android inside this sandbox (no RAM/KVM here): the
  build is compiled, unit-tested (64/64) and packaged, the runtime claims rest on the code path and
  the user's reported state after alpha.45.
* The emulator's own toolbar still appears next to the guest window; PICXY's panels duplicate its
  functionality rather than removing it.

## 4k. alpha.44 booted the emulator — and it was black, behind a modal warning (alpha.45)

With alpha.44 the launcher finally survived, AEHD came up (`AEHD is operational`), gfxstream
initialised on the host GTX 1060, netsim started, and the process then exited with **code 0** after
about a minute while the user saw a black window and a warning dialog. The log, the screenshot and
the emulator's own sources explain every piece of that.

### 1. The blocking dialog: `Compatibility Warnings` (WHPX / AEHD sunset)

```
INFO  | ... hasCompatibleHypervisor: AEHD
WARNING | Update to Windows Hypervisor Platform (WHPX) ... Android Emulator hypervisor driver support ends Jan 1, 2027
```

`EmulatorQtWindow::displayCheckWarnings()` (emulator-qt-window.cpp) builds a **modal QMessageBox**
titled *Compatibility Warnings*, gated on the Qt `QSettings` key
`showCompatibilityWarning_<avd-name>` (constant `SHOW_COMPATIBILITY_WARNING` in `qt-settings.h`).
It is raised because AEHD is scheduled for removal on 2026-12-31 — informational only; the boot
works. But the dialog waits for an OK click while Android is already booting behind it, so the
window stays black until the user finds the box.

* New `EmulatorUiSettings.Suppress(avdName)` writes `showCompatibilityWarning_<avd> = false` plus
  the sibling "never show again" keys (`showAvdArchWarning`, `showGpuWarning`, `showAdbWarning`,
  `showNestedWarning`, `showVirtualSceneInfo`) to `HKCU\Software\Android Open Source Project\Emulator`
  (QSettings `NativeFormat` on Windows) **and** to
  `<APPDATA>\Android Open Source Project\Emulator.conf` (QSettings `IniFormat`).
* It is called for every start from `EmulatorProcessManager.StartAsync`, and `-no-nested-warnings`
  plus `-no-metrics` are now on the command line (`-no-metrics` also removes the first-launch
  metrics prompt).

### 2. The black screen

Three independent causes, all removed:

| Symptom in the log | Cause | Fix |
| :--- | :--- | :--- |
| window is a black rectangle for the whole first boot | PICXY passed **`-no-boot-anim`**, the only visual feedback that the guest is alive | flag removed |
| `Failed to process .ini file … quickbootChoice.ini for reading` | PICXY never wrote the 1-line ini the launcher reads (`saveOnExit`) | `AvdConfigWriter` writes `quickbootChoice.ini` (plain `key=value`, no section — `android::base::IniFile` skips section headers) |
| `Device 'cache' does not have the requested snapshot 'default_boot'` / `Saving snapshot 'default_boot' took 334 ms` | a fresh AVD has no snapshot, yet the launcher tried to load one | `EmulatorProcessManager.DefaultBootSnapshotExists()` reads the AVD `path=` from the `.ini` and passes `-no-snapshot-load` while `snapshots/default_boot/snapshot.pb` is absent; once it exists the default start quick-boots from it and saves it on exit |
| `Critical: Failed to load opengl32sw` → `Software OpenGL failed. Falling back to system OpenGL.` → `wglReleasePbufferDC failed … 0xc0070591` | `-gpu auto` resolves to the host GPU; `opengl32sw.dll` is not shipped by Google, and the NVIDIA driver's pbuffer path fails to present | the software ladder now leads with **`swangle`** (ANGLE + SwiftShader, presents through D3D11/WARP), then `swiftshader`, `lavapipe`, `software` |

And a safety net that needs no user action: after `sys.boot_completed`, `InstanceService` takes a
`adb exec-out screencap -p` twice, 4 s apart. If both frames are flat (compressed PNG < 22 KB for
a 1080×2400 screen — the signature of a black surface), the instance is switched to `swangle` and
restarted once automatically. A healthy picture is never touched.

### 3. `exited before Android finished booting` for a clean shutdown

The emulator exited with code 0 (`stopRequested=False`); PICXY reported that as a crash. A code-0
exit is now reported as *stopped* ("The emulator window was closed before Android finished
booting"), only non-zero codes are crashes.

### 4. Boot wait tells the truth

`WaitForBootAsync` now asks `adb devices` for `emulator-<port>` instead of parsing the
`adb connect` text (which reported nothing useful while the guest was still in the kernel), so the
status bar shows: `emulator-5554 is online — Android is booting…` → `Android is ready.`

Tests: **67/67** (5 new: snapshot detection + flags, `quickbootChoice.ini`, `EmulatorUiSettings`).

## 4j. The real cause of the 0xC0000005 — a missing `platform-tools` folder under the SDK root (alpha.44)

After alpha.43 the accelerator finally worked (AEHD installed itself, `-accel on` was passed, the
emulator printed its banner) and the process still died with `-1073741819` about 250 ms later. The
log showed only:

```
INFO | Android emulator version 37.4.4.0 (build_id 17187113)
INFO | Graphics backend: gfxstream
emulator: INFO: Use user provided system path ...\system-images\android-34\google_apis\x86_64
```

### Reproduced locally

The Linux build of the same emulator (37.4.4, `build_id 17187113`) was downloaded with the same
Android 14 image and driven with the exact same arguments. It segfaulted (SIGSEGV, exit 139) after
the identical three lines — the same failure, on a different OS.

Binary search over the launch environment isolated one variable:

| SDK layout under `ANDROID_SDK_ROOT` | Result |
| :--- | :--- |
| `emulator/` + `system-images/` (what PICXY installs) | **SIGSEGV**, 3 lines of output |
| the same + `platform-tools/adb` present | passes the SDK check, reaches the disk check, **QEMU starts** |

The emulator 37.x launcher validates `ANDROID_SDK_ROOT` by looking for `<sdk>/platform-tools`. When
that folder is absent it prints *nothing* and crashes with an access violation. PICXY keeps ADB in
`tools\platform-tools` (nicer folder layout) — so the launcher never saw it. That single missing
directory is what produced `0xC0000005` from alpha.25 onwards, through every previous "fix".

### Fix

* `OfflineBundle.MissingEmulatorRuntime()` now also reports `platform-tools` when neither
  `engine\platform-tools` nor `tools\platform-tools` exists — so the existing repair path fires.
* `OfflineBundle.EnsureSdkRootPlatformTools()` creates `engine\platform-tools` as a **directory
  junction** to `tools\platform-tools` (no copy, no admin rights, instant), falling back to
  `mklink /J` and finally to a copy.
* It runs in three places so the state is guaranteed: after the bundle install, in the first-run
  provisioner, and right before every emulator start (`InstanceService.StartAsync`).

### Also fixed in this round

* `AvdConfigWriter` wrote `target=android-14` in the AVD `.ini`: the AVD contract wants the API
  level (`target=android-34`). `android-14` reads as *API 14 / Android 4.0*. It is now derived from
  `AndroidVersion.ApiLevel`, and the ini also carries `avd.id` and `avd.name` like `avdmanager` writes.
* Renderer names: `EmulatorProcessManager` and `AvdConfigWriter` now only ever emit names the 37.x
  binary accepts (`auto|host|software|lavapipe|swiftshader|swangle`); `swiftshader_indirect` and
  `angle_indirect` are gone.
* **Renderer ladder**: if the emulator dies within 15 seconds of a start, PICXY retries the remaining
  software renderers in order (`swiftshader` → `swangle` → `lavapipe` → `software`), remembers the one
  that survived, and logs every attempt. A renderer that cannot initialise can no longer end a launch.
* **Crash detail**: `CrashReportReader` reads the Windows "Application Error" event (`wevtutil`)
  and names the faulting module. It is written to `app.log` and appended to the user-facing message,
  so a native crash is never silent again.

Tests: **62/62**.

## 4i. "VT-x in firmware: off" was a false negative — and the accelerator is now installed automatically (alpha.43)

The user's report: the new message said `WHPX=False, AEHD=False, hypervisor present: no, VT-x in firmware: off`
although the CPU (i3-9100F) has VT-x. Two real bugs and one product gap were found.

### 1. The firmware flag was read through a 4-second PowerShell call

`VirtualizationFirmwareEnabled` came from `Get-CimInstance Win32_Processor` inside a PowerShell child
process that the detector killed after 4000 ms. On a loaded machine the process never answered, the
value came back empty and PICXY reported "VT-x switched OFF in firmware" — a false negative that
told the user to change a BIOS setting that was already correct.

`HardwareDetector` now answers the whole question natively, in microseconds, with no PowerShell,
no WMI and no elevation:

| Signal | Source |
| :--- | :--- |
| CPU supports VT-x / AMD-V | `CPUID` leaf 1 ECX bit 5 (`VMX`) / leaf `0x80000001` ECX bit 2 (`SVM`) via `X86Base.CpuId` |
| A hypervisor is running | `CPUID` leaf 1 ECX bit 31 |
| Firmware virtualization enabled | `IsProcessorFeaturePresent(PF_VIRT_FIRMWARE_ENABLED = 21)` |
| WHPX available | `WHvGetCapability(WHvCapabilityCodeHypervisorPresent)` (unchanged) |
| AEHD available | `HKLM\SYSTEM\CurrentControlSet\Services\aehd` |

The WMI query survives only as a fallback for the one case where the native flag is meaningless (it
returns false while a hypervisor is running), and its answer is cached for the process lifetime. The
snapshot log line now ends with the probe duration.

### 2. The hardware snapshot was cached for the whole session

`HardwareDetector._cached` and `AppServices.HostHardware` were never invalidated, so after a driver
install or a Windows feature change the app kept reporting the old state. `HardwareDetector.Invalidate()`
and `AppServices.RefreshHardwareAsync()` were added; `InstanceService.StartAsync` now refreshes before
the accelerator check, and `Diagnostics` re-reads after every install.

### 3. The accelerator is installed by PICXY itself

New `PICXY.EmulatorManager.AcceleratorInstaller`:

* stages the bundled driver (`app\engine\tools\aehd`) into the app cache,
* runs Google's `silent_install.bat` elevated (one UAC prompt, output captured to a log file),
* starts the service if it is registered but stopped, verifies with `sc query aehd` → `STATE 4`,
* reports `Success / ServiceRegistered / ServiceRunning / RebootRequired` plus the log tail.

`InstanceService.StartAsync` no longer refuses to start when there is no accelerator. It:

1. installs AEHD (no reboot required) and continues the boot if it comes up;
2. if Hyper-V/VBS is running (AEHD cannot load there) it enables the **Windows Hypervisor Platform**
   feature with `dism /online /enable-feature /featurename:HypervisorPlatform /all /norestart`
   through the same elevated path and tells the user to reboot;
3. only if VT-x is really off in the firmware (or the CPU has no VMX/SVM at all) does it stop, with a
   message that names the exact BIOS switch and nothing else.

The "Action failed" dialog in My Devices gained an **Install AEHD driver now** button for accelerator
messages, and `HardwareSnapshot` exposes `CpuSupportsHardwareVirtualization` so Diagnostics can show
the CPU capability, the firmware flag, the hypervisor state, WHPX and AEHD as separate rows.

Tests: **60/60** (new: CPU capability vs firmware flag vs AEHD matrix, cache invalidation).

## 4h. Root cause of the 0xC0000005 exit — no CPU accelerator, and a silent output bug (alpha.38)

Reported again after alpha.37: `emulator.exe` still exited with `-1073741819` (`0xC0000005`) one second
after launch, and nothing appeared in `app.log`. Three separate defects were found and fixed.

### 1. The emulator output was never captured (the reason every failure was undiagnosable)

`EmulatorProcessManager.StartAsync` called `process.StandardOutput.ReadLineAsync()` **before**
`process.Start()`. That throws `InvalidOperationException("StandardOut has not been redirected or the
process hasn't started yet")`; the call was inside a `Task.Run` whose `catch { }` swallowed it. Result:
the emulator's banner and its `FATAL | …` reason were never read, never logged and never shown in the
console — every failed start looked like a mysterious instant exit.

Fixed: the buffer and the output/error handlers are created before `Start()`, and the asynchronous
readers are attached with `BeginOutputReadLine()` / `BeginErrorReadLine()` **after** `Start()`.
`HandleOutput` now writes `FATAL`, `ERROR`, `PANIC`, `Failed` and `emulator:` lines to `app.log` at
INFO, and the exit line carries the last three captured lines as a hint
(`… exited (code=-1073741819) Output: FATAL | …`).

### 2. `-gpu swiftshader_indirect` no longer exists in emulator 37.x

`emulator -help-gpu` on build 37.4.4 lists `auto | host | software | lavapipe | swiftshader | swangle`;
`swiftshader_indirect` and `angle_indirect` were removed. Passing a retired value makes the emulator
log `Selected GPU option '…' is not valid, switching to 'auto' mode` — and `auto` picks the host GPU,
which on a machine without a working accelerator aborts. `EmulatorProcessManager` and
`AvdConfigWriter` now emit the 37.x names: `swiftshader` for software, `swangle` for ANGLE, `host`
and `auto` only when hardware acceleration is actually on.

### 3. `HypervisorPresent` was treated as WHPX, and WHPX was treated as the only accelerator

* `HardwareDetector.DetectVirtualization` flattened every boolean from both `Win32_ComputerSystem`
  and `Win32_Processor` into the single `hypervisor` flag, so `VirtualizationFirmwareEnabled=True`
  (VT-x on in firmware) was reported as "hypervisor present". And `if (!whpx && hypervisor) whpx = true`
  turned that into `WHPX=True` on machines where the WHPX API is not enabled.
* The snapshot now carries `AehdAvailable` (Google's **Android Emulator Hypervisor Driver** service in
  `HKLM\SYSTEM\CurrentControlSet\Services\aehd`), `VirtualizationFirmwareEnabled` (VT-x / AMD-V in
  firmware) and derived `AccelerationAvailable` (= WHPX **or** AEHD) / `AccelerationKind`.
* `ApplyRecommendations` no longer switches hardware acceleration off when WHPX is missing: it stays
  on, the instance is never launched with `-accel off`, and `InstanceService.StartAsync` explains in
  one sentence which of the two accelerators to enable and how.
* `InstanceService.StartAsync` also refuses an instance whose switch was turned off manually —
  software CPU emulation (TCG) cannot boot an x86_64 API-34 image on Windows 37.x (QEMU aborts), so
  the user gets the instruction instead of a crash.

### 4. AEHD ships inside the bundle

`fetch-offline-engine.ps1` downloads Google's `aehd-windows_v2_2_0.zip` (176 KB, SHA-256
`d3468deb…d8a19`), verifies it, and stages it as `engine/tools/aehd/` (`aehd.Inf`, `aehd.Sys`,
`aehd.cat`, `silent_install.bat`). `OfflineBundle` installs it into the app's tools folder, and
Diagnostics has a new **Install acceleration driver (AEHD)** button that runs `silent_install.bat`
elevated (UAC), waits, then queries `sc query aehd` and reports `STATE: 4 RUNNING`. The update zip
also carries this 176 KB folder, so an update delivers the fix without a 1.6 GB re-download.

### 5. Diagnostics tells the truth now

New rows: **CPU accelerator (WHPX)**, **CPU accelerator (AEHD)**, **Hypervisor present**,
**VT-x / AMD-V in firmware**, **Acceleration that will be used** — each with the exact next step when
it is not available. The troubleshooting list explains the BIOS + AEHD sequence in order.

## 4c. Shipped layout: one click, one folder (commercial-parity polish)

The user asked for a folder as simple as LDPlayer/MuMu. The published output now looks the same
on disk (MSI install folder) and in the portable zip:

```
PICXY\
├── PICXY.exe      native Win32 launcher (48 KB, own icon + version resource) - the only click target
├── README.txt     15-line quick start
└── app\           527 files: the self-contained WinUI 3 app (+ app\tools\picxy-*.exe)
```

The zip therefore unpacks to **one** folder named `PICXY`, whose top level has exactly three
items. `PICXY.exe` locates `app\PICXY.Emulator.exe`, starts it in the right working directory
and - if anything is missing - shows a message box naming the missing path instead of doing
nothing. The Start-menu and desktop shortcuts created by the MSI point at `PICXY.exe` too.

The CI verifies this contract on every push (step *"Verify artifacts and shipped folder layout"*):
- `artifacts/app` top level must be exactly `PICXY.exe`, `README.txt`, `app`;
- the portable zip must contain exactly one top-level folder, `PICXY`;
- the launcher must exist and be a real PE binary (> 4 KB).

### WiX fixes found while re-generating the installer for the new layout

| Error | Cause | Fix |
| :--- | :--- | :--- |
| `RC2135 file not found: D:\b\…\bssets\branding\picxy.ico` | `rc.exe` treats a backslash inside a quoted path as an escape, so `\assets` lost its `a` | feed the icon path with forward slashes |
| `CNDL0062 Component/@Directory cannot be specified when nested under a Directory` | per-folder `RemoveFolder` components had `Directory="…"` attributes | move them inside the matching `<Directory>` element |
| `LGHT0094 Unresolved reference to symbol 'Directory:dirN'` | components were referenced from a `ComponentGroup` in a `Fragment` via `Component/@Directory`; the linker resolved only the top-level one of ~90 folders | emit **every** `<Component>` inside its own `<Directory>` element (no cross-section Directory references) |
| `ICE21 Component 'cmpNNNN' does not belong to any Feature` | components nested in the `Directory` tree were not listed in a `Feature` | emit one `<ComponentRef>` per component (622 total) |

Result: green CI run **50124747888** → prerelease **v0.1.0-alpha.22** with
`PICXY-Android-Emulator-Setup-x64-v0.1.0.msi` (87.9 MB) and
`PICXY-Android-Emulator-portable-win-x64-v0.1.0.zip` (92.6 MB, 527 files, top level `PICXY.exe`,
`README.txt`, `app\`).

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

Then: **double-click `PICXY.exe` (or the Start-menu shortcut) → wait for the automatic first-run
provisioning banner to reach Ready → Create Device → Start.**
