using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace PICXY.EmulatorManager;

public sealed record RepositoryArchive(string HostOs, string Url, long SizeBytes, string Sha1);

public sealed record RepositoryPackage(string Path, string? Revision, IReadOnlyList<RepositoryArchive> Archives, string? LicenseId);

/// <summary>
/// Client for the official Android SDK repository manifests published by Google
/// (repository2-3.xml and sys-img/.../sys-img2-3.xml). Used to resolve the current
/// emulator, platform-tools and system image archives without hard-coding versions.
/// </summary>
public sealed class SdkRepository
{
    public const string EmulatorManifest = "https://dl.google.com/android/repository/repository2-3.xml";
    public const string GoogleApisImagesManifest = "https://dl.google.com/android/repository/sys-img/google_apis/sys-img2-3.xml";
    public const string DefaultImagesManifest = "https://dl.google.com/android/repository/sys-img/android/sys-img2-3.xml";
    public const string PlatformToolsUrl = "https://dl.google.com/android/repository/platform-tools-latest-windows.zip";
    public const string BaseUrl = "https://dl.google.com/android/repository/";
    /// <summary>System-image archive URLs in sys-img2-3.xml are relative to this folder, not to BaseUrl.</summary>
    public const string GoogleApisImagesBaseUrl = "https://dl.google.com/android/repository/sys-img/google_apis/";
    public const string DefaultImagesBaseUrl = "https://dl.google.com/android/repository/sys-img/android/";

    private readonly HttpClient _http;

    public SdkRepository(HttpClient http) => _http = http;

    public async Task<IReadOnlyList<RepositoryPackage>> LoadPackagesAsync(string manifestUrl, CancellationToken ct = default)
    {
        using var response = await _http.GetAsync(manifestUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var doc = await XDocument.LoadAsync(stream, LoadOptions.None, ct).ConfigureAwait(false);

        var packages = new List<RepositoryPackage>();
        foreach (var element in doc.Descendants().Where(e => e.Name.LocalName == "remotePackage"))
        {
            var path = element.Attribute("path")?.Value;
            if (string.IsNullOrEmpty(path)) continue;

            var revisionElement = element.Elements().FirstOrDefault(e => e.Name.LocalName == "revision");
            var revision = revisionElement is null ? null : string.Join('.', revisionElement.Elements().Select(e => e.Value));

            var archives = new List<RepositoryArchive>();
            foreach (var archive in element.Descendants().Where(e => e.Name.LocalName == "archive"))
            {
                var complete = archive.Elements().FirstOrDefault(e => e.Name.LocalName == "complete");
                if (complete is null) continue;
                var url = complete.Elements().FirstOrDefault(e => e.Name.LocalName == "url")?.Value;
                var sizeText = complete.Elements().FirstOrDefault(e => e.Name.LocalName == "size")?.Value;
                var checksum = complete.Elements().FirstOrDefault(e => e.Name.LocalName == "checksum")?.Value;
                if (string.IsNullOrEmpty(url)) continue;
                long.TryParse(sizeText, out var size);
                archives.Add(new RepositoryArchive(
                    archive.Elements().FirstOrDefault(e => e.Name.LocalName == "host-os")?.Value ?? "any",
                    url!,
                    size,
                    checksum ?? string.Empty));
            }

            var license = element.Elements().FirstOrDefault(e => e.Name.LocalName == "uses-license")?.Attribute("ref")?.Value;
            packages.Add(new RepositoryPackage(path, revision, archives, license));
        }
        return packages;
    }

    public async Task<RepositoryArchive?> ResolveEmulatorWindowsAsync(CancellationToken ct = default)
    {
        var packages = await LoadPackagesAsync(EmulatorManifest, ct).ConfigureAwait(false);
        var emulator = packages.FirstOrDefault(p => p.Path == "emulator" && p.Archives.Any(a => a.HostOs == "windows"))
            ?? packages.FirstOrDefault(p => p.Path == "emulator");
        return emulator?.Archives.FirstOrDefault(a => a.HostOs == "windows") ?? emulator?.Archives.FirstOrDefault();
    }

    /// <summary>Resolves the system image archive for a package path such as system-images;android-34;google_apis;x86_64.
    /// The returned Url is absolute: entries in the sys-img manifests are relative to their own folder.</summary>
    public async Task<RepositoryArchive?> ResolveSystemImageAsync(string packagePath, CancellationToken ct = default)
    {
        var isGoogleApis = packagePath.Contains(";google_apis", StringComparison.OrdinalIgnoreCase);
        var manifest = isGoogleApis ? GoogleApisImagesManifest : DefaultImagesManifest;
        var baseUrl = isGoogleApis ? GoogleApisImagesBaseUrl : DefaultImagesBaseUrl;

        var packages = await LoadPackagesAsync(manifest, ct).ConfigureAwait(false);
        var package = packages.FirstOrDefault(p => string.Equals(p.Path, packagePath, StringComparison.OrdinalIgnoreCase));
        if (package is null) return null;
        var archive = package.Archives.FirstOrDefault(a => a.HostOs == "any" || a.HostOs == "windows") ?? package.Archives.FirstOrDefault();
        if (archive is null) return null;
        // Make the url absolute so callers can use it directly.
        return archive.Url.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? archive
            : archive with { Url = baseUrl + archive.Url };
    }

    /// <summary>Returns the revision-derived build id contained in the archive file name (for logging).</summary>
    public static string? ExtractBuildId(string url)
    {
        var match = Regex.Match(url, @"-(\d{6,})\.zip$");
        return match.Success ? match.Groups[1].Value : null;
    }
}
