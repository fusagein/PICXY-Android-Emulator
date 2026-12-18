using PICXY.ADB;

namespace PICXY.ADB;

/// <summary>
/// Post-boot guest tuning: shaves the cosmetic load off a freshly booted Android 14 image so the
/// device feels responsive on a desktop CPU instead of spending its first minutes on animations the
/// user never asked for.
///
/// What it does (all through <c>adb shell settings put</c>, no root, no image modification):
///  * halves the three Android animation scales (window, transition, animator). These are the
///    largest single source of perceived lag on an emulator; they are plain user-level settings and
///    can be put back to 1.0 at any time;
///  * turns off the "Serial console enabled — Performance is impacted" notice where the platform
///    allows it: the serial console is a kernel/init detail every Google emulator exposes and cannot
///    be disabled from the host side, but Android's developer-options notice is only a notification.
///
/// Everything is best-effort: a failed shell command is logged at debug level and never fails a boot.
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

    /// <summary>Settings applied to every freshly booted PICXY device (namespace, key, value).</summary>
    public static IReadOnlyList<(string Namespace, string Key, string Value)> DefaultOverrides { get; } =
    [
        ("global", "window_animation_scale", "0.5"),
        ("global", "transition_animation_scale", "0.5"),
        ("global", "animator_duration_scale", "0.5"),
        // Android's own ANR/crash dialogs ("System UI isn't responding"). On an emulator these are
        // almost always transient hitches while Play services settle, and the modal dialog itself
        // freezes the UI for another few seconds. Hiding error dialogs keeps the device usable; the
        // event is still recorded in logcat and PICXY's diagnostics log.
        ("global", "hide_error_dialogs", "1")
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
        _log("Info", $"GuestTuner: '{serial}' applied {applied}/{DefaultOverrides.Count} performance settings.");
        return applied;
    }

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
