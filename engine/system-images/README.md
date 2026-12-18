# Android system images

This folder is intentionally empty in source control.

PICXY ships **one** Android release: **Android 14 (API 34, Google APIs, x86_64)** —
`system-images;android-34;google_apis;x86_64` — inside the offline bundle. It is unpacked at
runtime into
`%LOCALAPPDATA%\PICXY\Emulator\engine\system-images\android-34\google_apis\x86_64\`.

| Android | Package | Source |
| :--- | :--- | :--- |
| 14 (API 34) | `system-images;android-34;google_apis;x86_64` | bundled offline package (SHA-1 `e0f6c9a0691aa27bd597d0deb1bcfdc943ac8ca7`) |

Android 13, 15 and 16 are **not** supported by PICXY and are not downloaded. If the local image is
missing or damaged, **Diagnostics → Android system images → Repair from bundle** re-expands it from
the offline package; there is no network download path and no version picker.
