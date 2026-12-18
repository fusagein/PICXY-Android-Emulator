using System.Text.Json.Serialization;

namespace PICXY.Core.Models;

public enum InstanceStatus
{
    Stopped = 0,
    Starting = 1,
    Running = 2,
    Stopping = 3,
    Crashed = 4
}

public enum GpuMode
{
    Auto = 0,
    Host = 1,
    AngleIndirect = 2,
    AngleD3D11 = 3,
    SwiftShader = 4
}

/// <summary>Persistent definition of a virtual Android device.</summary>
public sealed class Instance
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "PICXY Device";

    // Android system
    public string AndroidVersionId { get; set; } = "android-14";
    public string DeviceProfileId { get; set; } = "pixel-7";

    // Compute
    public int CpuCores { get; set; } = 4;
    public int RamMegabytes { get; set; } = 4096;
    public int InternalStorageMegabytes { get; set; } = 8192;

    // Display
    public int Width { get; set; } = 1080;
    public int Height { get; set; } = 2400;
    public int Dpi { get; set; } = 420;
    public int RefreshRate { get; set; } = 60;

    // Graphics / audio
    public GpuMode GpuMode { get; set; } = GpuMode.Auto;
    /// <summary>Identity the device presents to Android (Settings → About device): google | xiaomi | samsung.</summary>
    public string DeviceIdentityId { get; set; } = "google";
    public int FpsLimit { get; set; } = 60;
    public bool EnableVsync { get; set; } = true;
    public bool EnableAudio { get; set; } = true;

    // Networking
    public bool EnableWifi { get; set; } = true;
    public int AdbPort { get; set; } = 5555;

    // Behaviour
    public bool QuickBoot { get; set; } = true;
    public bool ColdBootOnExit { get; set; }
    public bool HeadlessStart { get; set; }
    public bool UseHardwareAcceleration { get; set; } = true;
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastLaunchedUtc { get; set; }
    public long SnapshotCount { get; set; }

    // Runtime-only state (never written to disk)
    [JsonIgnore] public InstanceStatus Status { get; set; } = InstanceStatus.Stopped;
    [JsonIgnore] public int? ProcessId { get; set; }
    [JsonIgnore] public DateTimeOffset? StartedUtc { get; set; }
    [JsonIgnore] public string? LastError { get; set; }

    /// <summary>Validates the instance settings against the host hardware and emulator limits.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(Name)) errors.Add("Instance name is required.");
        if (Name.Length > 64) errors.Add("Instance name must be 64 characters or fewer.");
        if (AndroidCatalog.Find(AndroidVersionId) is null) errors.Add($"Unknown Android version '{AndroidVersionId}'.");
        if (DeviceProfileCatalog.Find(DeviceProfileId) is null) errors.Add($"Unknown device profile '{DeviceProfileId}'.");
        if (CpuCores < 1 || CpuCores > 16) errors.Add("CPU cores must be between 1 and 16.");
        if (RamMegabytes < 512) errors.Add("RAM must be at least 512 MB.");
        if (RamMegabytes > 32768) errors.Add("RAM must not exceed 32768 MB.");
        if (InternalStorageMegabytes < 2048) errors.Add("Internal storage must be at least 2048 MB.");
        if (InternalStorageMegabytes > 131072) errors.Add("Internal storage must not exceed 131072 MB (128 GB).");
        if (Width < 320 || Height < 320) errors.Add("Screen resolution is too small (minimum 320x320).");
        if (Width > 7680 || Height > 4320) errors.Add("Screen resolution exceeds the supported maximum (7680x4320).");
        if (Dpi < 120 || Dpi > 640) errors.Add("DPI must be between 120 and 640.");
        // 144/240 Hz are offered because the emulator accepts any vsync rate (-vsync-rate) and a
        // 120 Hz cap was the ceiling that made "FPS higher than 60" impossible to configure.
        if (RefreshRate is not (60 or 90 or 120 or 144 or 165 or 240)) errors.Add("Refresh rate must be 60, 90, 120, 144, 165 or 240 Hz.");
        if (FpsLimit is < 15 or > 240) errors.Add("FPS limit must be between 15 and 240.");
        if (AdbPort is < 5555 or > 5585) errors.Add("ADB port must be within 5555-5585.");
        return errors;
    }

    public Instance Clone(string newName)
    {
        var copy = (Instance)MemberwiseClone();
        copy.Id = Guid.NewGuid();
        copy.Name = newName;
        copy.Status = InstanceStatus.Stopped;
        copy.ProcessId = null;
        copy.StartedUtc = null;
        copy.LastError = null;
        copy.CreatedUtc = DateTimeOffset.UtcNow;
        copy.LastLaunchedUtc = null;
        copy.SnapshotCount = 0;
        return copy;
    }
}
