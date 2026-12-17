# PICXY Android Emulator — Security

## Principles

1. **Least privilege.** The app manifest requests `asInvoker`. PICXY never asks for
   administrator rights and never installs a service or driver.
2. **No silent system changes.** PICXY does not modify Windows settings, does not enable or
   disable Windows features, and specifically **never** disables Windows Defender, Hyper-V,
   VBS, Memory Integrity or any other security feature.
3. **No hidden network activity.** The only outbound connections are to
   `dl.google.com` (engine + system images) and, when the user clicks the check-for-updates
   action, to the GitHub release API. Anonymous diagnostics are **off by default**.
4. **Nothing proprietary redistributed.** Android system images and the Android Emulator
   binary are downloaded by the user from Google's repository at runtime.

## Attack surface and mitigations

| Surface | Mitigation |
| :--- | :--- |
| `adb.exe` invocation | Arguments are passed as a vector (`ProcessStartInfo.ArgumentList`); no shell, no string concatenation. Inputs are validated (ports 5555–5585, names ≤ 64 chars, package names from the device only). |
| Emulator downloads | HTTPS to `dl.google.com` only; emulator archive verified against the SHA-1 from Google's repository manifest; mismatching archives are deleted; platform-tools SHA-256 is logged. |
| Imported device archives (`.picxydevice`) | ZIP with `device.json`; deserialized with a strict model, re-identified (new GUID), and validated with `Instance.Validate()` before it can be saved. Invalid archives are rejected. |
| Settings / instance files | Written atomically (`.tmp` + replace) so a crash cannot leave a half-written file; every value passes validation on load/save. |
| Native IPC pipe | Message-mode named pipe `\\.\pipe\picxy-telemetry`, `PIPE_REJECT_REMOTE_CLIENTS`, one client at a time, 64 KB message cap, flat JSON only, no dynamic code, no command execution. |
| Log files | Plain text, no secrets, user-owned directory, size-capped and rotated. |
| Crash recovery | Unhandled UI exceptions are logged and swallowed; instances whose state said "Running" are reconciled to "Stopped" on next launch; stale emulator processes are terminated by the exit handler. |

## Code integrity

* `picxy-security` (no third-party crates) implements FIPS 180-4 SHA-256, verified against
  the NIST test vectors in its unit tests, plus a `manifest-verify` mode for
  `<sha256> <path>` lists.
* `picxy-security signature <file>` reports the Authenticode status of a file via
  `WinVerifyTrust` (no elevation required).
* Release builds are produced exclusively by the public GitHub Actions workflow
  (`.github/workflows/build.yml`) from the tagged source.

## Update verification

Update artifacts are fetched over HTTPS from the project's GitHub Releases. The update
channel (`stable` / `beta`) is a user setting. PICXY does not install updates silently;
the user downloads and runs the MSI.

## Reporting a vulnerability

Open a GitHub security advisory (private) on
`fusagein/PICXY-Android-Emulator` with reproduction steps. Please do not file public
issues for vulnerabilities.
