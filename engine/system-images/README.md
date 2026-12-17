# Android system images

This folder is intentionally empty in source control.

PICXY downloads Android system images at runtime from Google's repository
(`https://dl.google.com/android/repository/sys-img/...`) into
`%LOCALAPPDATA%\PICXY\Emulator\engine\system-images\<api>\<tag>\<abi>\`.

Supported packages (Android 13–16, x86_64):

| Android | Package |
| :--- | :--- |
| 13 | `system-images;android-33;google_apis;x86_64` |
| 14 | `system-images;android-34;google_apis;x86_64` |
| 15 | `system-images;android-35;google_apis;x86_64` |
| 16 | `system-images;android-36;google_apis;x86_64` |

System images are **never** redistributed by PICXY — they are licensed by Google and
downloaded by the user through **Diagnostics → Android system images**.
