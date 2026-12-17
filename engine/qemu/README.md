# QEMU / Android Emulator engine

The virtualization engine used by PICXY is the **official Android Emulator** (QEMU-based),
downloaded from `https://dl.google.com/android/repository/` and verified against the SHA-1
published in Google's `repository2-3.xml` manifest. It is installed to
`%LOCALAPPDATA%\PICXY\Emulator\engine\emulator\emulator.exe`.

PICXY does not bundle, patch or redistribute the emulator binary, and does not copy any of
its source code. It is launched as an independent process with:

* its own AVD directory (`%LOCALAPPDATA%\PICXY\Emulator\instances\<id>\device.avd`)
* its own `ANDROID_SDK_ROOT` / `ANDROID_AVD_HOME` / `ANDROID_USER_HOME`
* a deterministic console/ADB port (`-port 5554`, ADB serial `emulator-5554`)

Hardware acceleration is provided through **WHPX** (Windows Hypervisor Platform), which the
emulator selects automatically when `-accel on` is passed.
