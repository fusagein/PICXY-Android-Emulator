using System.IO.Compression;
using System.Security.Cryptography;
using PICXY.Core.Abstractions;
using PICXY.Core.Storage;

namespace PICXY.EmulatorManager;

/// <summary>
/// Downloads, verifies and installs the official Android Emulator binaries, the ADB platform tools
/// and Android system images into the PICXY engine directory. Everything is fetched from
/// dl.google.com, checked against the SHA-1 published in Google's repository manifest, and
/// invoked directly from <c>C:\Android\Sdk\emulator</c>-style layout under %LOCALAPPDATA%\PICXY\Emulator\engine.
/// </summary>
public sealed class EngineInstaller
{
    private readonly PicxyPaths _paths;
    private readonly SdkRepository _repository;
    private readonly IAppLogger _logger;

    public EngineInstaller(PicxyPaths paths, SdkRepository repository, IAppLogger logger)
    {
        _paths = paths;
        _repository = repository;
        _logger = logger;
    }

    public string EmulatorExecutable => Path.Combine(_paths.EngineRoot, "emulator", "emulator.exe");
    public string AdbExecutable => Path.Combine(_paths.ToolsRoot, "platform-tools", "adb.exe");
    public bool IsEmulatorInstalled => File.Exists(EmulatorExecutable);
    public bool IsAdbInstalled => File.Exists(AdbExecutable);

    public string ExpectedImageDirectory(string packagePath)
    {
        // system-images;android-34;google_apis;x86_64  ->  engine/system-images/android-34/google_apis/x86_64
        var parts = packagePath.Split(';', StringSplitOptions.RemoveEmptyEntries);
        var dir = _paths.SystemImagesRoot;
        foreach (var part in parts.Skip(1)) dir = Path.Combine(dir, part);
        return dir;
    }

    public bool IsSystemImageInstalled(string packagePath)
    {
        var dir = ExpectedImageDirectory(packagePath);
        return Directory.Exists(dir) && File.Exists(Path.Combine(dir, "system.img"));
    }

    public async Task<bool> InstallEmulatorAsync(IProgress<DownloadProgress>? progress = null, CancellationToken ct = default)
    {
        var archive = await _repository.ResolveEmulatorWindowsAsync(ct).ConfigureAwait(false);
        if (archive is null)
        {
            _logger.Error("Engine", "Could not resolve the emulator archive from the Google repository manifest.");
            return false;
        }
        _logger.Info("Engine", $"Installing Android Emulator from {archive.Url} ({archive.SizeBytes / 1024 / 1024} MB)");
        return await DownloadAndExtractAsync(SdkRepository.BaseUrl + archive.Url, Path.Combine(_paths.EngineRoot, "emulator"), archive.Sha1, progress, ct).ConfigureAwait(false);
    }

    public async Task<bool> InstallPlatformToolsAsync(IProgress<DownloadProgress>? progress = null, CancellationToken ct = default)
    {
        // platform-tools-latest-windows.zip does not publish a stable SHA-1 in a manifest we parse here;
        // the file is downloaded over HTTPS from dl.google.com and its SHA-256 is written to the install log.
        var destination = Path.Combine(_paths.ToolsRoot, "platform-tools");
        return await DownloadAndExtractAsync(SdkRepository.PlatformToolsUrl, destination, expectedSha1: null, progress, ct).ConfigureAwait(false);
    }

    public async Task<bool> InstallSystemImageAsync(string packagePath, IProgress<DownloadProgress>? progress = null, CancellationToken ct = default)
    {
        var archive = await _repository.ResolveSystemImageAsync(packagePath, ct).ConfigureAwait(false);
        if (archive is null)
        {
            _logger.Error("Engine", $"System image package not found in the repository manifest: {packagePath}");
            return false;
        }
        _logger.Info("Engine", $"Installing system image {packagePath} from {archive.Url} ({archive.SizeBytes / 1024 / 1024 / 1024.0:F2} GB)");
        var destination = _paths.SystemImagesRoot;
        // ResolveSystemImageAsync already returns an absolute URL (the sys-img manifest entries are
        // relative to sys-img/google_apis/, not to the repository root).
        var url = archive.Url.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? archive.Url : SdkRepository.BaseUrl + archive.Url;
        return await DownloadAndExtractAsync(url, destination, archive.Sha1, progress, ct).ConfigureAwait(false);
    }

    private async Task<bool> DownloadAndExtractAsync(string url, string destination, string? expectedSha1, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(_paths.CacheRoot);
        var zipPath = Path.Combine(_paths.CacheRoot, Path.GetFileName(new Uri(url).AbsolutePath));
        try
        {
            using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? -1;

            await using (var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var output = File.Create(zipPath))
            {
                var buffer = new byte[1024 * 512];
                long received = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    received += read;
                    if (total > 0) progress?.Report(new DownloadProgress(zipPath, received, total, "downloading"));
                }
            }

            if (!string.IsNullOrEmpty(expectedSha1))
            {
                var actual = await ComputeSha1Async(zipPath, ct).ConfigureAwait(false);
                if (!string.Equals(actual, expectedSha1, StringComparison.OrdinalIgnoreCase))
                {
                    _logger.Error("Engine", $"Checksum mismatch for {Path.GetFileName(zipPath)}: expected {expectedSha1}, got {actual}. The archive was discarded.");
                    File.Delete(zipPath);
                    return false;
                }
                _logger.Info("Engine", $"SHA-1 verified for {Path.GetFileName(zipPath)}: {actual}");
            }
            else
            {
                _logger.Info("Engine", $"SHA-256 of {Path.GetFileName(zipPath)}: {await ComputeSha256Async(zipPath, ct).ConfigureAwait(false)} (HTTPS download from dl.google.com, no manifest checksum published)");
            }

            progress?.Report(new DownloadProgress(zipPath, 1, 1, "extracting"));
            Directory.CreateDirectory(destination);
            await Task.Run(() => ZipFile.ExtractToDirectory(zipPath, destination, overwriteFiles: true), ct).ConfigureAwait(false);
            File.Delete(zipPath);
            progress?.Report(new DownloadProgress(zipPath, 1, 1, "complete"));
            _logger.Info("Engine", $"Extracted {Path.GetFileName(new Uri(url).AbsolutePath)} to {destination}");
            return true;
        }
        catch (OperationCanceledException)
        {
            _logger.Warn("Engine", $"Download cancelled: {url}");
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error("Engine", $"Failed to install from {url}", ex);
            return false;
        }
    }

    private static Task<string> ComputeSha1Async(string file, CancellationToken ct) => ComputeHashAsync(file, SHA1.Create(), ct);
    private static Task<string> ComputeSha256Async(string file, CancellationToken ct) => ComputeHashAsync(file, SHA256.Create(), ct);

    private static async Task<string> ComputeHashAsync(string file, HashAlgorithm algorithm, CancellationToken ct)
    {
        using (algorithm)
        await using (var stream = File.OpenRead(file))
        {
            var hash = await algorithm.ComputeHashAsync(stream, ct).ConfigureAwait(false);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }
    }
}

public sealed record DownloadProgress(string FileName, long ReceivedBytes, long TotalBytes, string Stage)
{
    public double Percent => TotalBytes <= 0 ? 0 : Math.Clamp((double)ReceivedBytes / TotalBytes * 100.0, 0, 100);
    public string Display => Stage switch
    {
        "extracting" => "Extracting…",
        "complete" => "Installed",
        _ => $"{Percent:F1}%  ({ReceivedBytes / 1048576} / {Math.Max(TotalBytes, 0) / 1048576} MB)"
    };
}
