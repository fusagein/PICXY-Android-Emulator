# PICXY Android Emulator — Troubleshooting Guide

The in-app **Diagnostics** page mirrors most of this and can copy an error report to the
clipboard. Always check the **Log viewer** there first.

---

## The device will not start

| Message | Cause | Fix |
| :--- | :--- | :--- |
| "The Android Emulator engine is not installed yet" | Engine missing | Diagnostics → **Install emulator engine**. |
| "The system image for Android … is not installed yet" | Image missing | Diagnostics → install that Android version's image (~1.6 GB). |
| "The emulator process exited with code 1" | Usually a missing DLL or a locked AVD | Open **Console** on the device card for the emulator's own output. Common: system image folder incomplete — reinstall the image. |
| "An emulator process is already running for this instance" | Previous process still alive | Wait for it to exit, or end `emulator.exe` in Task Manager. |
| "ADB port must be within 5555–5585" | Too many devices | Delete unused devices or change the port in Configure. |

## Boot is extremely slow (minutes, high CPU)

**Hardware virtualization is not active.** Diagnostics → *Hardware virtualization (WHPX)*
must say **Available**. See `docs/INSTALLATION.md` → "Enabling hardware virtualization".

Never disable Hyper-V / VBS / Memory Integrity to work around this — enable the **Windows
Hypervisor Platform** optional feature instead.

## "device offline" in App Manager

* Android is still booting — it can take 30–60 s after the emulator window appears. Click
  **Refresh** in App Manager.
* `adb` is missing — Diagnostics → **Install ADB platform-tools**.
* The device was started in *headless* mode before ADB was installed — stop it, install
  ADB, start again.

## The emulator window is black or the UI is glitchy

1. In **Create Device → Configure**, change **GPU renderer**:
   * *Auto* → *ANGLE (Direct3D 11)* for Intel/AMD iGPUs,
   * *Host (hardware GPU)* for NVIDIA/AMD dedicated GPUs,
   * *SwiftShader (software)* only as a last resort (slow, but always works).
2. Update the vendor graphics driver — Windows Update often ships an old one.
3. Remove the device's snapshots if the display is stuck: Multi-Instance → **Delete all
   snapshots** (device must be stopped).

## Quick boot does not work / starts cold every time

* Quick boot requires a **clean shutdown**. If the emulator was killed (or the PC lost
  power), no snapshot exists and the next start is cold.
* `Instances → device.avd\snapshots\default_boot` must exist. Multi-Instance shows what is
  on disk.
* With **Quick boot** switched off in Configure, snapshots are disabled on purpose.

## A device folder was deleted manually, or the app crashed after deleting files

PICXY re-creates `config.ini` and the `.ini` before every start. If `device.json` is
missing the device no longer appears — create a new one. A corrupt `device.json` is moved
to `device.corrupt.<timestamp>.json` and the rest of your devices still load.

## High RAM use with several instances

Each instance reserves the RAM you configured (`hw.ramSize`), plus the emulator's own
overhead (~0.6–1.0 GB). With 8 GB of host RAM run **one** instance at 2048 MB. Use
*Create Device → Apply hardware recommendations* for conservative values.

## Downloaded image fails verification

The emulator archive SHA-1 is compared to Google's manifest. On mismatch the ZIP is
deleted and an error is logged. Re-run the install; if it persists, check your network /
proxy — a captive portal or TLS-inspecting proxy can corrupt the download.

## Installer does not run

* The MSI is **per-user** (`InstallScope="perUser"`) and will not prompt for elevation.
* If Windows SmartScreen warns, choose *More info → Run anyway*; releases are built by the
  public GitHub Actions workflow from this repository.
* Requires .NET 10 desktop runtime **only if** you build from source; the published app is
  self-contained.

## Where to get help

Open an issue with the **error report** copied from Diagnostics → *Copy error report*.
Include: Windows version, CPU/GPU, whether WHPX is available, and the last ~100 log lines.
