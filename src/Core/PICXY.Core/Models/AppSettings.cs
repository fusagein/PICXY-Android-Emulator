namespace PICXY.Core.Models;

public enum ThemeMode { Dark = 0 }
public enum TelemetryVerbosity { Minimal = 0, Normal = 1, Verbose = 2 }

/// <summary>Application-wide settings persisted to %LOCALAPPDATA%\PICXY\settings.json.</summary>
public sealed class AppSettings
{
    public string SchemaVersion { get; set; } = "1";

    // General
    public bool CheckForUpdatesOnStartup { get; set; } = true;
    public bool MinimizeToTray { get; set; } = false;
    public bool RestoreWindowOnLaunch { get; set; } = true;
    public TelemetryVerbosity TelemetryVerbosity { get; set; } = TelemetryVerbosity.Normal;
    public bool SendAnonymousDiagnostics { get; set; } = false; // opt-in only, disabled by default

    // Performance
    public bool DefaultQuickBoot { get; set; } = true;
    public int DefaultFpsLimit { get; set; } = 60;
    public bool EnableFpsLimiter { get; set; } = true;
    public bool EnableVsync { get; set; } = true;
    public int TelemetryPollIntervalMs { get; set; } = 1000;
    /// <summary>When true (default), PICXY halves the Android animation scales and hides ANR dialogs on
    /// every freshly booted device — the largest single win for perceived speed on an emulator.</summary>
    public bool TuneGuestOnBoot { get; set; } = true;
    /// <summary>Uninstall the google_apis bloatware (Maps, YouTube Music, Digital Wellbeing,
    /// Emergency) for the device user on every boot. Default on.</summary>
    public bool RemoveBloatwareOnBoot { get; set; } = true;
    /// <summary>Set a device PIN and enroll fingerprint id 1 through the emulator sensor, so
    /// Settings → Security offers a real Fingerprint entry. Default on.</summary>
    public bool EnrollFingerprintOnBoot { get; set; } = true;

    // Graphics
    public GpuMode DefaultGpuMode { get; set; } = GpuMode.Auto;
    public int ResolutionScalePercent { get; set; } = 100;

    // Display
    public bool StartInFullscreen { get; set; } = false;
    public bool AutoRotate { get; set; } = false;

    // Audio
    public bool EnableAudio { get; set; } = true;
    public int AudioBufferMs { get; set; } = 50;

    // Network
    public bool EnableNetwork { get; set; } = true;
    public bool EnableAdbBridge { get; set; } = true;

    // Storage
    public string? CustomStorageRoot { get; set; }
    public int DiskCacheMegabytes { get; set; } = 512;

    // ADB
    public string? CustomAdbPath { get; set; }
    public bool AutoConnectOnStart { get; set; } = true;

    // Shared folders
    public List<string> SharedFolders { get; set; } = [];

    // Input
    public int MouseSensitivity { get; set; } = 50;
    public bool EnableGamepad { get; set; } = true;
    public bool EnableKeyboardMapping { get; set; } = true;

    // Virtualization
    public bool PreferWhpx { get; set; } = true;
    public bool AllowSoftwareFallback { get; set; } = false;
    public bool WarnOnMissingVirtualization { get; set; } = true;

    // Advanced
    public bool VerboseLogging { get; set; } = false;
    public int MaxLogFileMegabytes { get; set; } = 16;
    public int MaxLogFiles { get; set; } = 5;

    // Updates
    public string UpdateChannel { get; set; } = "stable";

    public IEnumerable<string> Validate()
    {
        if (TelemetryPollIntervalMs is < 250 or > 10000) yield return "Telemetry poll interval must be 250-10000 ms.";
        if (ResolutionScalePercent is < 25 or > 200) yield return "Resolution scale must be 25-200 %.";
        if (AudioBufferMs is < 10 or > 500) yield return "Audio buffer must be 10-500 ms.";
        if (DiskCacheMegabytes is < 64 or > 16384) yield return "Disk cache must be 64-16384 MB.";
        if (MaxLogFileMegabytes is < 1 or > 512) yield return "Max log file size must be 1-512 MB.";
        if (MaxLogFiles is < 1 or > 50) yield return "Max log files must be 1-50.";
        if (MouseSensitivity is < 1 or > 100) yield return "Mouse sensitivity must be 1-100.";
    }
}
