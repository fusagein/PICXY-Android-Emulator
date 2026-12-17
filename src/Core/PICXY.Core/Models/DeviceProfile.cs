namespace PICXY.Core.Models;

/// <summary>Hardware profile for a virtual device (screen, input capabilities, form factor).</summary>
public sealed record DeviceProfile
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public int Dpi { get; init; }
    public int RefreshRate { get; init; } = 60;
    public bool HasKeyboard { get; init; }
    public bool HasHardwareButtons { get; init; }
    public bool HasTouch { get; init; } = true;
    public bool IsTablet { get; init; }
    public string? Notes { get; init; }
}

public static class DeviceProfileCatalog
{
    public static IReadOnlyList<DeviceProfile> Profiles { get; } =
    [
        new DeviceProfile { Id = "pixel-7",       Name = "Pixel 7",        Width = 1080, Height = 2400, Dpi = 420, RefreshRate = 90,  HasKeyboard = false, HasHardwareButtons = false, Notes = "Default phone profile." },
        new DeviceProfile { Id = "pixel-8",       Name = "Pixel 8",        Width = 1080, Height = 2400, Dpi = 428, RefreshRate = 120, HasKeyboard = false, HasHardwareButtons = false, Notes = "High-refresh phone profile." },
        new DeviceProfile { Id = "pixel-tablet",  Name = "Pixel Tablet",   Width = 2560, Height = 1600, Dpi = 320, RefreshRate = 60,  HasKeyboard = true,  HasHardwareButtons = false, IsTablet = true, Notes = "Tablet profile for productivity workloads." },
        new DeviceProfile { Id = "gaming-720p",   Name = "Gaming 720p",    Width = 1280, Height = 720,  Dpi = 240, RefreshRate = 120, HasKeyboard = true,  HasHardwareButtons = false, Notes = "Landscape gaming profile with the lowest GPU load." },
        new DeviceProfile { Id = "gaming-1080p",  Name = "Gaming 1080p",   Width = 1920, Height = 1080, Dpi = 320, RefreshRate = 120, HasKeyboard = true,  HasHardwareButtons = false, Notes = "Landscape gaming profile for dedicated GPUs." }
    ];

    public static DeviceProfile? Find(string id) =>
        Profiles.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
}
