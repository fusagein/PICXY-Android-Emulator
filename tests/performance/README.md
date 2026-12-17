# Performance benchmarks

Reproducible measurements only — nothing in this folder is estimated or fabricated.

## What is measured

| Metric | Method | Script |
| :--- | :--- | :--- |
| Cold boot time | Stop device, delete snapshots, start, time until `adb shell getprop sys.boot_completed` == 1 | `bench.ps1 -Scenario ColdBoot` |
| Quick boot time | Start a device that has a `default_boot` snapshot | `bench.ps1 -Scenario QuickBoot` |
| Idle CPU | 30 s average of `picxy-monitor --pid <emulator pid> --samples 30 --interval-ms 1000` after boot settles | `bench.ps1 -Scenario Idle` |
| Idle RAM | Working set from the same samples | `bench.ps1 -Scenario Idle` |
| FPS stability / frame time | `adb shell dumpsys SurfaceFlinger --latency` sampled for 30 s while a known APK runs | `bench.ps1 -Scenario Fps` |
| APK install speed | Time `adb install -r` for a fixed APK (record APK name + size) | `bench.ps1 -Scenario Install` |
| Storage overhead | Directory size of `instances\<id>` after install | `bench.ps1 -Scenario Storage` |
| Multi-instance overhead | Idle CPU/RAM with N instances running | `bench.ps1 -Scenario Multi` |

## Comparison baseline

To compare with the stock Android Emulator under equivalent conditions, create the same AVD
properties (cores, RAM, density, resolution, GPU mode) in Android Studio's Device Manager
and run the same script with `-AdbPath` / `-Serial` pointing at that device.

## Rules

* Every number written to `results\` comes from a command output — never typed by hand.
* Record the host (CPU model, core count, RAM, GPU, Windows build) in the result file header.
* Report medians of at least 3 runs for boot timings.
