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
2. Extract anywhere (e.g. `D:\`). You get one folder, `PICXY\`, holding exactly:
   `PICXY.exe`, `README.txt` and the `app\` folder.
3. Double-click **`PICXY.exe`**.

## First run — automatic

Nothing to install by hand. The first time you open PICXY it downloads the official Android
Emulator, ADB platform-tools and the Android 14 (Google APIs, x86_64) system image (~2 GB,
one time) and shows the progress on the Dashboard banner. When the banner says
**Ready**, create a device and press **Start**.

You can still install extra system images or re-run any download from **Diagnostics**.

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
