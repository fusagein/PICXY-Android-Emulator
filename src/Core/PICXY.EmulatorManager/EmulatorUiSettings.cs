using System.Runtime.Versioning;
using PICXY.Core.Abstractions;

namespace PICXY.EmulatorManager;

/// <summary>
/// Silences the Android Emulator's own Qt dialogs, which otherwise block the very first boot.
///
/// The emulator 37.x launcher shows a modal "Compatibility Warnings" box
/// ("Update to Windows Hypervisor Platform (WHPX) ... Android Emulator hypervisor driver support
/// ends Jan 1, 2027") whenever AEHD is the accelerator. It is produced by
/// <c>EmulatorQtWindow::displayCheckWarnings()</c> and gated on a Qt <c>QSettings</c> entry whose
/// key is <c>showCompatibilityWarning_&lt;avd-name&gt;</c> (see emulator-qt-window.cpp and
/// qt-settings.h in the AOSP emulator sources). The dialog waits for an OK click while Android is
/// already booting behind it, so the user sees a black window covered by a warning.
///
/// On Windows QSettings defaults to <c>NativeFormat</c>, i.e. the registry under
/// <c>HKCU\Software\Android Open Source Project\Emulator\</c>; on other hosts (and whenever Qt is
/// configured for IniFormat) it is <c>~/.config/Android Open Source Project/Emulator.conf</c>.
/// PICXY writes the value to both places for every AVD it launches, plus the sibling
/// "never show again" keys, so no emulator dialog can interrupt a PICXY start.
/// </summary>
public static class EmulatorUiSettings
{
    private const string OrgName = "Android Open Source Project";
    private const string AppName = "Emulator";

    /// <summary>Warning keys read by emulator-qt-window.cpp; false hides the dialog for good.</summary>
    private static readonly string[] GlobalWarningKeys =
    [
        "showAvdArchWarning",
        "showGpuWarning",
        "showAdbWarning",
        "showNestedWarning",
        "showVirtualSceneInfo"
    ];

    /// <summary>Per-AVD compatibility warning key: the emulator stores it as showCompatibilityWarning_&lt;name&gt;.</summary>
    public static string CompatibilityWarningKey(string avdName) => "showCompatibilityWarning_" + avdName;

    /// <summary>
    /// Makes sure no warning dialog is shown for <paramref name="avdName"/>. Returns the number of
    /// places that were updated (0 when everything was already silenced).
    /// </summary>
    public static int Suppress(string avdName, IAppLogger? logger = null, string? configRoot = null)
    {
        var written = 0;
        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"Software\{OrgName}\{AppName}");
                if (key is not null)
                {
                    written += SetBool(key, CompatibilityWarningKey(avdName));
                    foreach (var name in GlobalWarningKeys) written += SetBool(key, name);
                }
            }
            catch (Exception ex)
            {
                logger?.Warn("Emulator", $"Could not write the emulator UI registry keys: {ex.Message}");
            }
        }

        // IniFormat location used when QSettings runs in ini mode (and by the Linux build).
        try
        {
            var root = configRoot ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (!string.IsNullOrEmpty(root))
            {
                var dir = Path.Combine(root, "Android Open Source Project");
                Directory.CreateDirectory(dir);
                var conf = Path.Combine(dir, "Emulator.conf");
                if (SetIniBool(conf, CompatibilityWarningKey(avdName))) written++;
                foreach (var name in GlobalWarningKeys)
                    if (SetIniBool(conf, name)) written++;
            }
        }
        catch (Exception ex)
        {
            logger?.Warn("Emulator", $"Could not write the emulator UI ini settings: {ex.Message}");
        }

        if (written > 0) logger?.Info("Emulator", $"Silenced the emulator compatibility/warning dialogs for '{avdName}' ({written} keys).");
        return written;
    }

    [SupportedOSPlatform("windows")]
    private static int SetBool(Microsoft.Win32.RegistryKey key, string name)
    {
        // QSettings NativeFormat (Windows) stores booleans as REG_SZ "false".
        if (key.GetValue(name) is string s && string.Equals(s, "false", StringComparison.OrdinalIgnoreCase)) return 0;
        key.SetValue(name, "false", Microsoft.Win32.RegistryValueKind.String);
        return 1;
    }

    internal static bool SetIniBool(string path, string name)
    {
        var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : new List<string>();
        if (lines.Count == 0) lines.Add("[General]");
        var wanted = name + "=false";
        for (var i = 0; i < lines.Count; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.StartsWith(name + "=", StringComparison.Ordinal))
            {
                if (string.Equals(trimmed, wanted, StringComparison.OrdinalIgnoreCase)) return false;
                lines[i] = wanted;
                File.WriteAllLines(path, lines);
                return true;
            }
        }
        var general = lines.FindIndex(l => l.Trim().Equals("[General]", StringComparison.OrdinalIgnoreCase));
        if (general < 0) { lines.Insert(0, "[General]"); general = 0; }
        var insertAt = general + 1;
        while (insertAt < lines.Count && lines[insertAt].TrimStart().StartsWith("[")) break;
        // Keep the new key inside the [General] section (before the next section header).
        var nextSection = lines.FindIndex(general + 1, l => l.TrimStart().StartsWith("["));
        insertAt = nextSection < 0 ? lines.Count : nextSection;
        while (insertAt > general + 1 && string.IsNullOrWhiteSpace(lines[insertAt - 1])) insertAt--;
        lines.Insert(insertAt, wanted);
        File.WriteAllLines(path, lines);
        return true;
    }
}
