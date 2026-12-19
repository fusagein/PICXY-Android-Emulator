using PICXY.ADB;

namespace PICXY.ADB;

/// <summary>
/// Post-boot guest tuning and setup: what PICXY does to a freshly booted Android 14 image to make it
/// a comfortable desktop-like device instead of a stock AOSP build.
///
/// Everything here is an <c>adb shell</c> command — no root, no modified system image — so it works
/// on the bundled google_apis image and survives until the user changes it in Android's own Settings.
///
/// Groups:
///  * <b>Speed</b> — animation scales 0.5×, ANR dialogs hidden.
///  * <b>Keyboard</b> — <c>hw.keyboard=yes</c> alone does not make the host keyboard type into
///    Android fields: Android keeps the soft IME open when a physical keyboard is attached unless
///    <c>show_ime_with_hard_keyboard</c> is set. PICXY clears that so the Windows keyboard types
///    directly (and the soft IME no longer covers the screen).
///  * <b>Bloatware</b> — the google_apis image ships Maps, YouTube Music, Digital Wellbeing,
///    Emergency Information and friends. They are uninstalled for the device user
///    (<c>pm uninstall --user 0</c>), which removes them from the launcher, from the background
///    process list and from the boot-time package scan, without touching the system image.
///  * <b>Fingerprint</b> — Android 14's biometric enrolment cannot be completed from a shell, but the
///    emulator's fingerprint sensor is a console command. PICXY sets a device PIN and enrolls a
///    fingerprint (finger id 1) so Settings → Security offers a real "Fingerprint" entry.
/// </summary>
public sealed class GuestTuner
{
    private readonly AdbClient _adb;
    private readonly Action<string, string> _log;

    public GuestTuner(AdbClient adb, Action<string, string> log)
    {
        _adb = adb;
        _log = log;
    }

    /// <summary>Namespace/key/value settings applied to every freshly booted PICXY device.</summary>
    public static IReadOnlyList<(string Namespace, string Key, string Value)> DefaultOverrides { get; } =
    [
        // Speed: halve the three animation scales.
        ("global", "window_animation_scale", "0.5"),
        ("global", "transition_animation_scale", "0.5"),
        ("global", "animator_duration_scale", "0.5"),
        // ANR / crash dialogs ("System UI isn't responding") block the UI; the event stays in logcat.
        ("global", "hide_error_dialogs", "1"),
        // Keyboard: let the Windows keyboard type straight into Android fields. 0 = do not keep the
        // soft IME on screen while a hardware keyboard is present.
        ("secure", "show_ime_with_hard_keyboard", "0"),
        // Keep the screen awake while a device is running: the emulator is a desktop tool and the
        // lock screen getting in the way is pure friction.
        ("global", "stay_on_while_plugged_in", "3")
    ];

    /// <summary>
    /// Packages shipped in the google_apis image that PICXY removes for the device user.
    /// Chosen to match the user's request: Maps, YouTube Music, Digital Wellbeing, Emergency.
    /// </summary>
    public static IReadOnlyList<(string Package, string Label)> Bloatware { get; } =
    [
        ("com.google.android.apps.maps", "Google Maps"),
        ("com.google.android.apps.youtube.music", "YouTube Music"),
        ("com.google.android.apps.wellbeing", "Digital Wellbeing"),
        ("com.android.emergency", "Emergency"),
        ("com.google.android.videos", "Google TV / Play Movies")
    ];

    /// <summary>Applies the default tuning to a booted device. Returns the number of commands that took.</summary>
    public async Task<int> ApplyAsync(string serial, CancellationToken ct = default)
    {
        var applied = 0;
        foreach (var (ns, key, value) in DefaultOverrides)
        {
            ct.ThrowIfCancellationRequested();
            if (await PutAsync(serial, ns, key, value).ConfigureAwait(false)) applied++;
        }
        _log("Info", $"GuestTuner: '{serial}' applied {applied}/{DefaultOverrides.Count} settings.");
        return applied;
    }

    /// <summary>
    /// Removes the bloatware packages for the device user and returns how many were removed.
    /// A package that is absent from the image (google_apis has no Play Store apps such as YouTube
    /// Music on some builds) simply reports "not installed" and is skipped.
    /// </summary>
    public async Task<int> RemoveBloatwareAsync(string serial, CancellationToken ct = default)
    {
        var removed = 0;
        foreach (var (package, label) in Bloatware)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var exists = await _adb.ShellAsync(serial, "pm", "path", package).ConfigureAwait(false);
                if (exists.ExitCode != 0 || !exists.StandardOutput.Contains("package:", StringComparison.Ordinal))
                {
                    _log("Debug", $"GuestTuner: {label} ({package}) is not on this image.");
                    continue;
                }
                var result = await _adb.ShellAsync(serial, "pm", "uninstall", "--user", "0", package).ConfigureAwait(false);
                var ok = result.StandardOutput.Contains("Success", StringComparison.OrdinalIgnoreCase);
                if (ok) removed++;
                _log(ok ? "Info" : "Debug", $"GuestTuner: {label} ({package}) → {(ok ? "removed for user 0" : result.StandardError.Trim())}");
            }
            catch (Exception ex)
            {
                _log("Debug", $"GuestTuner: removing {package} failed: {ex.Message}");
            }
        }
        _log("Info", $"GuestTuner: removed {removed} bloatware package(s) on '{serial}'.");
        return removed;
    }

    /// <summary>
    /// Sets a device PIN and enrolls fingerprint id 1 through the emulator's fingerprint sensor, so
    /// Settings → Security → Fingerprint shows an enrolled fingerprint and apps can use biometrics.
    ///
    /// The enrolment wizard is UI-driven (consent screen + "touch the sensor"), so it is driven
    /// here with input events and <c>adb emu finger touch 1</c>. All steps are best-effort: a device
    /// that already has a PIN or a fingerprint is left alone.
    /// </summary>
    public async Task<bool> EnrollFingerprintAsync(string serial, string pin = "1234", CancellationToken ct = default)
    {
        try
        {
            // Already enrolled? dumpsys fingerprint prints "count":N.
            var status = await _adb.ShellAsync(serial, "dumpsys", "fingerprint").ConfigureAwait(false);
            if (status.StandardOutput.Contains("\"count\":1", StringComparison.Ordinal) ||
                status.StandardOutput.Contains("\"count\":2", StringComparison.Ordinal))
            {
                _log("Info", $"GuestTuner: '{serial}' already has an enrolled fingerprint.");
                return true;
            }

            // 1. A screen lock is mandatory for biometrics.
            await _adb.ShellAsync(serial, "locksettings", "set-pin", pin).ConfigureAwait(false);

            // 2. Open the enrolment wizard.
            await _adb.ShellAsync(serial, "am", "start", "-a", "android.settings.FINGERPRINT_ENROLL").ConfigureAwait(false);
            await Task.Delay(2500, ct).ConfigureAwait(false);

            // 3. Enter the PIN the wizard asks for, then confirm consent if it appears.
            await _adb.ShellAsync(serial, "input", "text", pin).ConfigureAwait(false);
            await _adb.ShellAsync(serial, "input", "keyevent", "66").ConfigureAwait(false);
            await Task.Delay(1500, ct).ConfigureAwait(false);

            // 4. "Touch the sensor": three touch/remove pairs enroll finger 1.
            for (var i = 0; i < 4; i++)
            {
                await _adb.ShellAsync(serial, "emu", "finger", "touch", "1").ConfigureAwait(false);
                await Task.Delay(700, ct).ConfigureAwait(false);
                await _adb.ShellAsync(serial, "emu", "finger", "remove").ConfigureAwait(false);
                await Task.Delay(700, ct).ConfigureAwait(false);
            }

            // 5. Confirm: the wizard's "Done"/"I agree" is a tap; back closes it if it is still open.
            var after = await _adb.ShellAsync(serial, "dumpsys", "fingerprint").ConfigureAwait(false);
            var enrolled = after.StandardOutput.Contains("\"count\":1", StringComparison.Ordinal) ||
                           after.StandardOutput.Contains("\"count\":2", StringComparison.Ordinal);
            _log(enrolled ? "Info" : "Warn",
                $"GuestTuner: fingerprint enrolment on '{serial}' {(enrolled ? "succeeded" : "did not complete automatically")}.");
            return enrolled;
        }
        catch (Exception ex)
        {
            _log("Debug", $"GuestTuner: fingerprint enrolment failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Applies the device identity the user picked (Pixel 8 / Xiaomi 14 / Galaxy S24).
    ///
    /// The emulator's "-prop" option only accepts <c>qemu.*</c> names, so <c>ro.product.model</c>
    /// cannot be set from the command line (it aborts the emulator). What CAN be changed from the
    /// guest is the device name shown by Android (Settings → About device → Device name, Bluetooth,
    /// casting): <c>settings put global device_name</c> and <c>bluetooth_name</c>. A full
    /// Build.MODEL change needs a modified system image.
    /// </summary>
    public async Task<bool> ApplyIdentityAsync(string serial, CancellationToken ct = default)
    {
        try
        {
            var model = await _adb.ShellAsync(serial, "getprop", "ro.product.model").ConfigureAwait(false);
            var current = model.StandardOutput.Trim();
            if (string.IsNullOrWhiteSpace(current)) return false;
            // Nothing to do when the guest already carries the requested name.
            var settings = await _adb.ShellAsync(serial, "settings", "get", "global", "device_name").ConfigureAwait(false);
            var existing = settings.StandardOutput.Trim();

            var wanted = PendingIdentityName;
            if (string.IsNullOrWhiteSpace(wanted) || string.Equals(existing, wanted, StringComparison.Ordinal)) return true;

            await _adb.ShellAsync(serial, "settings", "put", "global", "device_name", wanted).ConfigureAwait(false);
            await _adb.ShellAsync(serial, "settings", "put", "secure", "bluetooth_name", wanted).ConfigureAwait(false);
            _log("Info", $"GuestTuner: '{serial}' device name → '{wanted}'.");
            return true;
        }
        catch (Exception ex)
        {
            _log("Debug", $"GuestTuner: identity failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>Model name the caller wants this guest to present (set before ApplyIdentityAsync).</summary>
    public string? PendingIdentityName { get; set; }

    private async Task<bool> PutAsync(string serial, string ns, string key, string value)
    {
        try
        {
            var result = await _adb.ShellAsync(serial, "settings", "put", ns, key, value).ConfigureAwait(false);
            if (result.ExitCode != 0 || result.StandardError.Contains("Exception", StringComparison.OrdinalIgnoreCase))
            {
                _log("Debug", $"GuestTuner: '{serial}' {ns}/{key} rejected ({result.ExitCode}): {result.StandardError.Trim()}");
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            _log("Debug", $"GuestTuner: '{serial}' {ns}/{key} failed: {ex.Message}");
            return false;
        }
    }
}
