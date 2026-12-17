# PICXY Android Emulator — Installation Guide

## System requirements

| Component | Minimum | Recommended |
| :--- | :--- | :--- |
| OS | Windows 10 22H2 x64 | Windows 11 x64 (23H2+) |
| CPU | x64 with VT-x / AMD-V (SLAT) | 6+ cores |
| RAM | 8 GB | 16 GB or more |
| GPU | DirectX 11 capable | Dedicated GPU with Vulkan support |
| Storage | 12 GB free | 40 GB free (one system image ≈ 3 GB on disk) |
| Virtualization | **Required** for usable speed | Windows Hypervisor Platform enabled |

PICXY runs as a standard user. It never asks for administrator rights and never changes
Windows security features.

## Install from the MSI

1. Download `PICXY-Android-Emulator-Setup-x64-v0.1.0.msi` from
   [Releases](https://github.com/fusagein/PICXY-Android-Emulator/releases/latest).
2. Double-click it. The installer is **per-user** — it installs to
   `%LOCALAPPDATA%\PICXY\Android Emulator` and needs no elevation.
3. Launch **PICXY Android Emulator** from the Start menu.

## Or use the portable build

1. Download `PICXY-Android-Emulator-portable-win-x64-v0.1.0.zip`.
2. Extract anywhere (e.g. `D:\PICXY`).
3. Run `PICXY.Emulator.exe`.

## First run — install the Android engine

PICXY does not bundle Android binaries or system images (they are ~450 MB and ~1.6 GB
respectively, and system images are licensed by Google). The app downloads them for you:

1. Open **Diagnostics** in the left sidebar.
2. Click **Install emulator engine** — downloads the official Android Emulator from
   `dl.google.com` and verifies its SHA-1 against Google's repository manifest.
3. Click **Install ADB platform-tools** — installs `adb.exe`.
4. Under **Android system images**, install at least one image (Android 14 recommended).
5. Click **Re-detect** and confirm **Hardware virtualization (WHPX): Available**.

Everything lands under `%LOCALAPPDATA%\PICXY\Emulator\engine` (the app shows the exact
path). You can open that folder from the Diagnostics page.

## Create your first device

1. **Create Device** → keep the default name or type your own.
2. Choose Android version (14 by default) and a device profile.
3. Press **Apply hardware recommendations** — it reads your CPU/RAM/GPU and fills in safe
   values.
4. Press **Create device**, then **My Devices → Start**.

The emulator window opens and Android boots (first cold boot: 20–60 s on a modern CPU;
later starts with quick boot: a few seconds).

## Enabling hardware virtualization (if Diagnostics says "Not available")

PICXY cannot enable this for you — it requires a reboot and is a system-level change.

**Option A — Windows Hypervisor Platform (works alongside Hyper-V / VBS / WSL2):**

1. *Turn Windows features on or off* → tick **Windows Hypervisor Platform** → OK.
2. Reboot.

**Option B — BIOS/UEFI:**

Intel: enable **Intel VT-x** (often "Virtualization Technology").
AMD: enable **SVM Mode**.
Reboot. (On some systems Windows also needs the hypervisor feature for WHPX regardless.)

Never disable Hyper-V, VBS or Memory Integrity to "fix" virtualization — Option A keeps
them all on.

## Uninstall

**Settings → Apps → Installed apps → PICXY Android Emulator → Uninstall** (or
*Settings → Apps → Apps & features*).

The uninstaller removes every file the MSI installed and the Start-menu entry. Your
devices, Android images and logs in `%LOCALAPPDATA%\PICXY\Emulator` are **kept** — deleting
your Android devices silently would be destructive. To remove them too, delete that folder
after uninstalling.

## Where things live

| Path | Contents |
| :--- | :--- |
| `%LOCALAPPDATA%\PICXY\Android Emulator\` | Application binaries |
| `%LOCALAPPDATA%\PICXY\Emulator\settings.json` | Settings |
| `%LOCALAPPDATA%\PICXY\Emulator\instances\` | Virtual devices (one folder each) |
| `%LOCALAPPDATA%\PICXY\Emulator\engine\` | Android Emulator + system images |
| `%LOCALAPPDATA%\PICXY\Emulator\logs\` | Rotating logs |
