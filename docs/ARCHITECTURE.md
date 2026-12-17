# PICXY Android Emulator — Architecture

PICXY STUDIO · Version 0.1.0 · Target: Windows 10 22H2 x64 / Windows 11 x64

---

## 1. Design goals

| Priority | Goal | How the architecture serves it |
| :--- | :--- | :--- |
| 1 | **Functionality** | A real Android system runs: the official Android Emulator (QEMU) boots Google's x86_64 system images with WHPX. Nothing is simulated. |
| 2 | **Stability** | One process per instance, explicit error handling everywhere, atomic JSON writes, AVD state never shared between instances. |
| 3 | **Performance** | Hardware-assisted virtualization, no background services beyond a 1 s telemetry timer, no web runtime, no duplicated work across languages. |
| 4 | **Visual polish** | 100% native WinUI 3 with a strict monochrome design system. |

## 2. Component map

```
┌──────────────────────────────────────────────────────────────────────────┐
│  PICXY.App  (WinUI 3 · XAML · C# · .NET 10, self-contained, per-user)    │
│  Views (9 pages) · MainWindow shell · AppServices composition root       │
└───────────────┬──────────────────────────────────────────────────────────┘
                │ in-process calls (typed C# APIs)
┌───────────────▼──────────────────────────────────────────────────────────┐
│  Core libraries (.NET 10 class libraries)                                │
│  PICXY.Core       models, validation, paths, JSON stores, logging,       │
│                   hardware detection, export/import                       │
│  PICXY.EmulatorManager  SDK repository client, engine installer,         │
│                   AVD config writer, emulator process manager            │
│  PICXY.ADB        argument-safe adb.exe wrapper                          │
│  PICXY.Monitoring process + system telemetry, FPS sampler                │
└───────────────┬──────────────────────────────────────────────────────────┘
                │ CreateProcess (argument vector, isolated env per instance)
┌───────────────▼──────────────────────────────────────────────────────────┐
│  Android Emulator engine (official, downloaded at runtime)               │
│  %LOCALAPPDATA%\PICXY\Emulator\engine\emulator\emulator.exe              │
│  QEMU · WHPX (Windows Hypervisor Platform) · ANGLE/SwiftShader · ADB     │
└──────────────────────────────────────────────────────────────────────────┘

Native companion tools (also shipped in <install>\tools):
  picxy-telemetry  C++20  named-pipe telemetry server (\\.\pipe\picxy-telemetry)
  picxy-system     Rust   one-shot hardware probe (JSON to stdout)
  picxy-monitor    Rust   per-PID CPU/working-set sampler (NDJSON)
  picxy-security   Rust   SHA-256 / manifest verification / Authenticode status
```

### Why these boundaries

* **The UI never touches the emulator directly.** Every emulator action goes through
  `PICXY.EmulatorManager` (process lifecycle) or `PICXY.ADB` (device control), and the UI
  only ever sees `Instance`, `AdbResult`, `InstanceTelemetry` — plain records.
* **The engine is independent of the desktop app.** `emulator.exe` is launched as a child
  process with its own environment (`ANDROID_SDK_ROOT`, `ANDROID_AVD_HOME`,
  `ANDROID_USER_HOME`), its own AVD directory and its own console/ADB port. Killing or
  restarting PICXY never corrupts a running device: the emulator keeps running.
* **Rust is used where memory safety and zero-dependency binaries matter** (hashing for
  integrity checks, cross-process telemetry, hardware probing). It is not used to
  duplicate anything the .NET layer already does.
* **C++ is used for the low-level IPC/telemetry component** where a stable, small,
  ABI-neutral binary that can be launched independently is useful, and where Win32 pipe
  and process APIs are called directly.

## 3. Data layout (all under one root)

```
%LOCALAPPDATA%\PICXY\Emulator\
├── settings.json                       AppSettings (validated on save)
├── logs\picxy.log, picxy.1.log …       rotating structured log (16 MB × 5 default)
├── instances\
│   ├── {instance-id}\device.json       Instance definition (atomic write)
│   ├── {instance-id}\device.avd\       AVD: config.ini, userdata, snapshots\
│   └── avd\picxy_{instance-id}.ini     AVD ini (ANDROID_AVD_HOME)
├── engine\                             ANDROID_SDK_ROOT for the emulator
│   ├── emulator\emulator.exe
│   └── system-images\android-34\google_apis\x86_64\…
├── tools\platform-tools\adb.exe
├── cache\                              download staging (deleted after extraction)
└── shared\                             shared-folder staging
```

Every path is resolved by `PicxyPaths`; nothing else in the code base builds a path by
hand.

## 4. Instance lifecycle

```
Create   → validate (Instance.Validate) → save device.json → write AVD config.ini
Start    → engine + system image checks → rewrite AVD config → emulator.exe (child process)
         → adb connect emulator-<port-1> → poll sys.boot_completed → status Running
Stop     → adb -s emulator-<port> emu kill (clean shutdown saves the quick-boot snapshot)
         → wait 45 s → terminate process tree if needed
Crash    → process exit event → status Crashed + last output line stored on the instance
```

`AdbPort` (5555–5585 odd/even pairs) is the deterministic identity of a device:
console = `AdbPort - 1`, ADB serial = `emulator-<AdbPort - 1>`. The port is always
passed explicitly to the emulator (`-port`), so the serial never drifts.

## 5. Security model

| Area | Decision |
| :--- | :--- |
| Process isolation | Each instance = one `emulator.exe` process, one AVD directory, one port. |
| Privileges | `asInvoker` manifest — PICXY never requests administrator rights and never needs them. |
| ADB safety | All arguments passed as an argument vector (`ProcessStartInfo.ArgumentList`), never through a shell string, so package names and paths cannot be interpreted by `cmd.exe`. |
| Downloads | HTTPS from `dl.google.com`; emulator archives are checked against the SHA-1 published in Google's repository manifest and discarded on mismatch; platform-tools SHA-256 is recorded in the log. |
| IPC | Named pipe in message mode, message size capped at 64 KB, remote clients rejected (`PIPE_REJECT_REMOTE_CLIENTS`), one client at a time, flat JSON only. |
| Logging | Structured, rotating, no secrets; paths are user-owned `%LOCALAPPDATA%`. |
| Windows features | PICXY never disables Hyper-V, VBS, Memory Integrity or Defender and never modifies system settings silently. |
| System images | Never redistributed. Downloaded by the user from Google's repository at runtime. |

## 6. Monitoring: what is real and what is not

| Metric | Source | Status |
| :--- | :--- | :--- |
| Emulator CPU % | `GetProcessTimes` deltas / logical cores | Real |
| Emulator RAM | `Process.WorkingSet64`, `PrivateMemorySize64` | Real |
| Host RAM | `GlobalMemoryStatusEx` | Real |
| FPS / frame time | `adb shell dumpsys SurfaceFlinger --latency` | Real (requires a booted device) |
| Instance storage | Directory size of the instance folder | Real |
| GPU utilisation | — | **Not reported.** Windows exposes no vendor-neutral, non-elevated GPU load API; PDH counter names differ per vendor. PICXY shows "Not reported" rather than inventing a number. |
| Temperature | — | **Not reported** (only shown when reliable hardware telemetry exists; none is available without vendor SDKs). |

## 7. Licensing

* PICXY's own code: MIT.
* Android Emulator / QEMU: Apache-2.0 / GPL-2.0 (the emulator is a separate program
  downloaded by the user, not linked into PICXY).
* AOSP system images and Google APIs images: downloaded from Google's repository under
  Google's terms; not redistributed by PICXY.
* Windows App SDK, .NET, xUnit: MIT.
* Rust components: no third-party crates.

See `docs/THIRD_PARTY_LICENSES.md`.

## 8. Known limitations (v0.1.0-alpha)

1. **On-screen key-mapping overlay** (WASD → custom touch zones, multi-touch choreography)
   is not implemented. The official emulator renders its own window, so a touch overlay
   would require rendering the Android frame inside PICXY itself (a custom renderer on the
   emulator's gRPC/WebRTC stream). Tracked for Phase 6. Native hardware keyboard
   passthrough (WASD/arrows as Android key events) is available today.
2. **GPU utilisation and temperature** are not displayed (see § 6).
3. **ARM64 application translation** depends on the emulator's own translation layer;
   PICXY targets x86_64 system images.
4. **Camera passthrough** uses the emulator's virtual scene/emulated cameras; host webcam
   passthrough is not wired in v0.1.
5. **Automatic updates** are checked but not silently installed; the update channel is a
   setting, and release artifacts are published on GitHub.
