namespace PICXY.Core.Models;

/// <summary>An Android release that PICXY can host.</summary>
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

/// <summary>
/// The Android release PICXY is built around. There is exactly one: Android 14 (API 34,
/// Google APIs, x86_64), because it is the image that ships inside the offline bundle and it hits
/// the best balance between guest performance and app compatibility on a desktop CPU.
///
/// A single-version product means:
///  * no "system image is not installed" dead ends in Start,
///  * no 1.6 GB sys-img downloads from Diagnostics,
///  * no version picker in Create Device (the release is fixed and shown read-only),
///  * every device created by an older build (Android 13/15/16) is migrated to Android 14.
/// </summary>
public static class AndroidCatalog
{
    public const string DefaultId = "android-14";

    public static IReadOnlyList<AndroidVersion> Supported { get; } =
    [
        new AndroidVersion
        {
            Id = DefaultId,
            DisplayName = "Android 14 (UpsideDownCake)",
            ApiLevel = 34,
            Abi = "x86_64",
            SystemImagePackage = "system-images;android-34;google_apis;x86_64",
            CodeName = "UpsideDownCake",
            SupportsGoogleApis = true,
            SupportsPlayStore = false,
            ReleaseNotes = "Bundled with PICXY. Balanced guest performance and app compatibility."
        }
    ];

    /// <summary>The one Android release PICXY ships.</summary>
    public static AndroidVersion Default => Supported[0];

    /// <summary>
    /// Device identities that can be presented to Android as a real phone. The emulator's
    /// <c>-prop</c> option can only set properties whose names start with <c>ro.</c> and are
    /// writable by the boot property service (<c>qemu_prop</c>); the ones that actually reach
    /// <c>Build.MODEL</c>, <c>Build.BRAND</c> and <c>Build.MANUFACTURER</c> are the
    /// <c>ro.product.*</c> family, which is what the Settings → About device screen reads.
    /// </summary>
    public static readonly (string Id, string Label, string Model, string Brand, string Manufacturer)[] DeviceIdentityPresets =
    [
        ("google",   "Google Pixel 8",  "Pixel 8",          "google",  "Google"),
        ("xiaomi",   "Xiaomi 14",       "23127PN0CC",       "Xiaomi",  "Xiaomi"),
        ("samsung",  "Galaxy S24",      "SM-S921B",         "samsung", "samsung")
    ];

    public static AndroidVersion? Find(string id) =>
        Supported.FirstOrDefault(v => string.Equals(v.Id, id, StringComparison.OrdinalIgnoreCase));
}
