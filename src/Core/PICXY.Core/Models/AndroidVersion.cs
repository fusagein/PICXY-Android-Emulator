namespace PICXY.Core.Models;

/// <summary>An Android release that PICXY can host. System images are modular and downloaded on demand.</summary>
public sealed record AndroidVersion
{
    public required string Id { get; init; }
    public required string DisplayName { get; init; }
    public required int ApiLevel { get; init; }
    public required string Abi { get; init; }
    public required string SystemImagePackage { get; init; }
    public string? CodeName { get; init; }
    public bool IsPreview { get; init; }
    public bool SupportsGoogleApis { get; init; }
    public bool SupportsPlayStore { get; init; }
    public string? ReleaseNotes { get; init; }
}

/// <summary>Static catalogue of Android releases supported by the emulator engine.</summary>
public static class AndroidCatalog
{
    public static IReadOnlyList<AndroidVersion> Supported { get; } =
    [
        new AndroidVersion
        {
            Id = "android-13",
            DisplayName = "Android 13 (Tiramisu)",
            ApiLevel = 33,
            Abi = "x86_64",
            SystemImagePackage = "system-images;android-33;google_apis;x86_64",
            SupportsGoogleApis = true,
            SupportsPlayStore = false,
            ReleaseNotes = "Stable baseline. Lowest RAM footprint of the supported releases."
        },
        new AndroidVersion
        {
            Id = "android-14",
            DisplayName = "Android 14 (UpsideDownCake)",
            ApiLevel = 34,
            Abi = "x86_64",
            SystemImagePackage = "system-images;android-34;google_apis;x86_64",
            SupportsGoogleApis = true,
            SupportsPlayStore = false,
            ReleaseNotes = "Recommended default for application compatibility."
        },
        new AndroidVersion
        {
            Id = "android-15",
            DisplayName = "Android 15 (VanillaIceCream)",
            ApiLevel = 35,
            Abi = "x86_64",
            SystemImagePackage = "system-images;android-35;google_apis;x86_64",
            SupportsGoogleApis = true,
            SupportsPlayStore = false,
            ReleaseNotes = "64-bit only. Requires a Vulkan-capable host GPU for best rendering."
        },
        new AndroidVersion
        {
            Id = "android-16",
            DisplayName = "Android 16 (Baklava)",
            ApiLevel = 36,
            Abi = "x86_64",
            SystemImagePackage = "system-images;android-36;google_apis;x86_64",
            SupportsGoogleApis = true,
            SupportsPlayStore = false,
            ReleaseNotes = "Newest supported release. 16 KB page-size system image."
        }
    ];

    public static AndroidVersion? Find(string id) =>
        Supported.FirstOrDefault(v => string.Equals(v.Id, id, StringComparison.OrdinalIgnoreCase));
}
