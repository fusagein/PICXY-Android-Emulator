using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace PICXY.ADB;

public sealed record AdbDevice(string Serial, string State, string? Model, string? Product)
{
    public bool IsOnline => string.Equals(State, "device", StringComparison.OrdinalIgnoreCase);
    public bool IsEmulator => Serial.StartsWith("emulator-", StringComparison.OrdinalIgnoreCase);
}

public sealed record AdbResult(int ExitCode, string StandardOutput, string StandardError)
{
    public bool Success => ExitCode == 0;
    public string Combined => string.IsNullOrEmpty(StandardError) ? StandardOutput : StandardOutput + Environment.NewLine + StandardError;
}

public sealed record InstalledPackage(string PackageName, string? VersionName, string? Label, bool IsSystem);

/// <summary>
/// Thin, safe wrapper around the official <c>adb.exe</c>. Arguments are always passed as an
/// argument vector (never through a shell string), so package names, file paths and user input
/// cannot be interpreted by cmd.exe.
/// </summary>
public sealed class AdbClient
{
    public string AdbPath { get; }
    private readonly TimeSpan _defaultTimeout;

    public AdbClient(string adbPath, TimeSpan? defaultTimeout = null)
    {
        AdbPath = adbPath;
        _defaultTimeout = defaultTimeout ?? TimeSpan.FromSeconds(30);
    }

    public bool IsAvailable => File.Exists(AdbPath);

    public async Task<AdbResult> RunAsync(IEnumerable<string> arguments, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        if (!IsAvailable)
            return new AdbResult(-1, string.Empty, $"adb.exe not found at {AdbPath}");

        var startInfo = new ProcessStartInfo
        {
            FileName = AdbPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);

        try
        {
            using var process = new Process { StartInfo = startInfo };
            var stdout = new StringBuilder();
            var stderr = new StringBuilder();
            process.OutputDataReceived += (_, e) => { if (e.Data is not null) stdout.AppendLine(e.Data); };
            process.ErrorDataReceived += (_, e) => { if (e.Data is not null) stderr.AppendLine(e.Data); };
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout ?? _defaultTimeout);
            try
            {
                await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return new AdbResult(-1, stdout.ToString(), $"adb timed out after {(timeout ?? _defaultTimeout).TotalSeconds:F0}s");
            }
            return new AdbResult(process.ExitCode, stdout.ToString(), stderr.ToString());
        }
        catch (Exception ex)
        {
            return new AdbResult(-1, string.Empty, ex.Message);
        }
    }

    public async Task<IReadOnlyList<AdbDevice>> GetDevicesAsync(CancellationToken ct = default)
    {
        var result = await RunAsync(["devices", "-l"], ct: ct).ConfigureAwait(false);
        var devices = new List<AdbDevice>();
        foreach (var raw in result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase) || line.StartsWith('*')) continue;
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;

            string? model = null, product = null;
            foreach (var token in parts.Skip(2))
            {
                if (token.StartsWith("model:", StringComparison.OrdinalIgnoreCase)) model = token[6..];
                else if (token.StartsWith("product:", StringComparison.OrdinalIgnoreCase)) product = token[8..];
            }
            devices.Add(new AdbDevice(parts[0], parts[1], model, product));
        }
        return devices;
    }

    public async Task<AdbResult> ConnectAsync(string serial, CancellationToken ct = default) =>
        await RunAsync(["connect", serial], ct: ct).ConfigureAwait(false);

    public async Task<bool> WaitForBootAsync(string serial, TimeSpan timeout, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            var boot = await RunAsync(["-s", serial, "shell", "getprop", "sys.boot_completed"], TimeSpan.FromSeconds(8), ct).ConfigureAwait(false);
            if (boot.Success && boot.StandardOutput.Trim() == "1")
            {
                progress?.Report("Android system is fully booted.");
                return true;
            }
            progress?.Report("Waiting for Android to finish booting…");
            await Task.Delay(1000, ct).ConfigureAwait(false);
        }
        return false;
    }

    public async Task<AdbResult> InstallApkAsync(string serial, string apkPath, bool reinstall = true, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (!File.Exists(apkPath)) return new AdbResult(-1, string.Empty, $"APK file not found: {apkPath}");
        progress?.Report($"Installing {Path.GetFileName(apkPath)}…");
        var args = new List<string> { "-s", serial, "install" };
        if (reinstall) args.Add("-r");
        args.Add(apkPath);
        return await RunAsync(args, TimeSpan.FromMinutes(5), ct).ConfigureAwait(false);
    }

    public async Task<AdbResult> UninstallAsync(string serial, string packageName, CancellationToken ct = default) =>
        await RunAsync(["-s", serial, "uninstall", packageName], TimeSpan.FromMinutes(2), ct).ConfigureAwait(false);

    public async Task<AdbResult> ShellAsync(string serial, params string[] commandBits) =>
        await RunAsync(["-s", serial, "shell", .. commandBits], ct: CancellationToken.None).ConfigureAwait(false);

    public async Task<AdbResult> EmuKillAsync(string serial) =>
        await RunAsync(["-s", serial, "emu", "kill"], TimeSpan.FromSeconds(15), CancellationToken.None).ConfigureAwait(false);

    public async Task<AdbResult> ForwardAsync(string serial, int hostPort, int guestPort, CancellationToken ct = default) =>
        await RunAsync(["-s", serial, "forward", $"tcp:{hostPort}", $"tcp:{guestPort}"], ct: ct).ConfigureAwait(false);

    public async Task<AdbResult> PushAsync(string serial, string localPath, string remotePath, CancellationToken ct = default) =>
        await RunAsync(["-s", serial, "push", localPath, remotePath], TimeSpan.FromMinutes(10), ct).ConfigureAwait(false);

    public async Task<AdbResult> PullAsync(string serial, string remotePath, string localPath, CancellationToken ct = default) =>
        await RunAsync(["-s", serial, "pull", remotePath, localPath], TimeSpan.FromMinutes(10), ct).ConfigureAwait(false);

    /// <summary>Captures a PNG screenshot from the device and returns the raw bytes (null on failure).</summary>
    public async Task<byte[]?> CaptureScreenshotAsync(string serial, CancellationToken ct = default)
    {
        if (!IsAvailable) return null;
        var startInfo = new ProcessStartInfo
        {
            FileName = AdbPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var a in new[] { "-s", serial, "exec-out", "screencap", "-p" }) startInfo.ArgumentList.Add(a);
        try
        {
            using var process = Process.Start(startInfo);
            if (process is null) return null;
            using var memory = new MemoryStream();
            var copy = process.StandardOutput.BaseStream.CopyToAsync(memory, ct);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(20));
            await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            await copy.ConfigureAwait(false);
            var bytes = memory.ToArray();
            // PNG signature check — adb prints an error string instead of PNG data on failure.
            return bytes.Length > 8 && bytes[0] == 0x89 && bytes[1] == 0x50 ? bytes : null;
        }
        catch { return null; }
    }

    /// <summary>Lists third-party and system packages, then enriches each with version name and label.</summary>
    public async Task<IReadOnlyList<InstalledPackage>> ListPackagesAsync(string serial, bool includeSystem = true, CancellationToken ct = default)
    {
        string[] cmd = includeSystem ? ["pm", "list", "packages", "-f"] : ["pm", "list", "packages", "-3", "-f"];
        var result = await ShellAsync(serial, cmd).ConfigureAwait(false);
        if (!result.Success) return [];

        var packages = new List<InstalledPackage>();
        foreach (var rawLine in result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (!line.StartsWith("package:", StringComparison.OrdinalIgnoreCase)) continue;
            var body = line[8..];
            var equals = body.LastIndexOf('=');
            if (equals <= 0) continue;
            var apkPath = body[..equals];
            var packageName = body[(equals + 1)..].Trim();
            if (packageName.Length == 0) continue;
            var isSystem = apkPath.StartsWith("/system", StringComparison.OrdinalIgnoreCase)
                           || apkPath.StartsWith("/product", StringComparison.OrdinalIgnoreCase)
                           || apkPath.StartsWith("/vendor", StringComparison.OrdinalIgnoreCase);
            packages.Add(new InstalledPackage(packageName, null, null, isSystem));
        }

        // Version names in one batched shell call keep listing fast on devices with many packages.
        var versionResult = await ShellAsync(serial, "dumpsys", "package", "packages").ConfigureAwait(false);
        if (versionResult.Success)
        {
            var currentPackage = string.Empty;
            foreach (var rawLine in versionResult.StandardOutput.Split('\n'))
            {
                var line = rawLine.Trim();
                var packageMatch = Regex.Match(line, @"^Package \[([^\]]+)\]");
                if (packageMatch.Success) { currentPackage = packageMatch.Groups[1].Value; continue; }
                var versionMatch = Regex.Match(line, @"^versionName=(.+)$");
                if (versionMatch.Success && currentPackage.Length > 0)
                {
                    var index = packages.FindIndex(p => p.PackageName == currentPackage);
                    if (index >= 0) packages[index] = packages[index] with { VersionName = versionMatch.Groups[1].Value.Trim() };
                }
            }
        }
        return packages.OrderBy(p => p.PackageName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Launches the default launcher activity of a package. Returns false when the package has no launchable activity.</summary>
    public async Task<bool> LaunchAppAsync(string serial, string packageName, CancellationToken ct = default)
    {
        var resolve = await ShellAsync(serial, "cmd", "package", "resolve-activity", "--brief", packageName).ConfigureAwait(false);
        if (!resolve.Success) return false;
        var activity = resolve.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .LastOrDefault(l => l.Contains('/'));
        if (activity is null) return false;
        var started = await ShellAsync(serial, "am", "start", "-n", activity).ConfigureAwait(false);
        return started.Success && !started.Combined.Contains("Error", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Installs a batch of APKs (adb install-multiple semantics are emulated by sequential installs for reliability).</summary>
    public async Task<AdbResult> InstallBatchAsync(string serial, IEnumerable<string> apkPaths, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var failures = new List<string>();
        foreach (var path in apkPaths)
        {
            ct.ThrowIfCancellationRequested();
            var result = await InstallApkAsync(serial, path, reinstall: true, progress, ct).ConfigureAwait(false);
            if (!result.Success || result.Combined.Contains("Failure", StringComparison.OrdinalIgnoreCase))
                failures.Add($"{Path.GetFileName(path)}: {result.Combined.Trim()}");
        }
        return failures.Count == 0
            ? new AdbResult(0, "All packages installed.", string.Empty)
            : new AdbResult(1, string.Empty, string.Join(Environment.NewLine, failures));
    }
}
