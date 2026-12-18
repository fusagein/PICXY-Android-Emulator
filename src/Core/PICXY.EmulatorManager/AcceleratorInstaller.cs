using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Win32;
using PICXY.Core.Abstractions;
using PICXY.Core.Storage;

namespace PICXY.EmulatorManager;

/// <summary>Outcome of an AEHD installation attempt.</summary>
public sealed record AcceleratorInstallResult(
    bool Success,
    bool ServiceRegistered,
    bool ServiceRunning,
    bool RebootRequired,
    string Message,
    string? LogTail = null);

/// <summary>
/// Installs Google's Android Emulator Hypervisor Driver (AEHD) — the CPU accelerator that works
/// without Hyper-V/WHPX. The driver package ships inside the product
/// (<c>app\engine\tools\aehd</c>: <c>aehd.Inf</c>, <c>aehd.Sys</c>, <c>aehd.cat</c>), so nothing is
/// downloaded.
///
/// Installation is a kernel-service install and therefore always needs elevation. The class runs
/// Google's own <c>silent_install.bat</c> elevated through a single UAC prompt, streams its output
/// to a log file, waits for it to finish and then verifies the result by querying the service
/// (<c>sc query aehd</c>) and trying to start it.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class AcceleratorInstaller
{
    private const string ServiceName = "aehd";
    private const string InfName = "aehd.Inf";

    private readonly PicxyPaths _paths;
    private readonly IAppLogger _logger;
    private readonly string? _bundleRoot;

    public AcceleratorInstaller(PicxyPaths paths, IAppLogger logger, string? bundleRoot)
    {
        _paths = paths;
        _logger = logger;
        _bundleRoot = bundleRoot;
    }

    /// <summary>Where the driver package lives (installed copy first, bundled copy as fallback).</summary>
    public string? PackageDirectory
    {
        get
        {
            var installed = Path.Combine(_paths.ToolsRoot, "aehd");
            if (File.Exists(Path.Combine(installed, InfName))) return installed;

            if (_bundleRoot is not null)
            {
                var bundled = Path.Combine(_bundleRoot, "tools", "aehd");
                if (File.Exists(Path.Combine(bundled, InfName))) return bundled;
            }
            return null;
        }
    }

    public bool IsPackageAvailable => PackageDirectory is not null;

    private static string LogFile => Path.Combine(Path.GetTempPath(), "picxy-aehd-install.log");

    /// <summary>
    /// True when the AEHD kernel driver is registered in the service database (even if it is not
    /// running yet). Reads the registry, so it needs no elevation.
    /// </summary>
    public static bool IsServiceRegistered()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{ServiceName}");
            return key is not null && key.GetValue("ImagePath") is string path && !string.IsNullOrWhiteSpace(path);
        }
        catch { return false; }
    }

    /// <summary>
    /// Installs the driver, starts it and reports the verified service state. Safe to call when the
    /// driver is already installed (Google's script reinstalls it; existing gvm/aehd services are
    /// stopped and deleted first by the script itself).
    /// </summary>
    public async Task<AcceleratorInstallResult> InstallAsync(CancellationToken ct = default)
    {
        var package = PackageDirectory;
        if (package is null)
        {
            return new AcceleratorInstallResult(false, false, false, false,
                "The AEHD driver package is not present in this build. Re-extract the product (or the update zip) over the PICXY folder to restore app\\engine\\tools\\aehd.");
        }

        // 1. Stage a private copy: the driver is installed from a path that is never locked and
        //    does not change while the installer runs.
        var stage = Path.Combine(_paths.CacheRoot, "aehd-install");
        try
        {
            Directory.CreateDirectory(stage);
            foreach (var file in Directory.GetFiles(package))
                File.Copy(file, Path.Combine(stage, Path.GetFileName(file)), overwrite: true);
        }
        catch (Exception ex)
        {
            _logger.Warn("AEHD", $"Could not stage the driver package: {ex.Message}");
            return new AcceleratorInstallResult(false, false, false, false, "Could not prepare the driver package: " + ex.Message);
        }

        var script = Path.Combine(stage, "silent_install.bat");
        if (!File.Exists(script))
        {
            return new AcceleratorInstallResult(false, false, false, false, "silent_install.bat is missing from the AEHD package.");
        }

        try { if (File.Exists(LogFile)) File.Delete(LogFile); } catch { /* best effort */ }

        // 2. Run the installer elevated. The child is `cmd /c silent_install.bat > log 2>&1`, started
        //    with Verb=runas so Windows shows exactly one UAC prompt.
        _logger.Info("AEHD", $"Installing the Android Emulator Hypervisor Driver from {stage}");
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"\"{script}\" > \"{LogFile}\" 2>&1\"",
                WorkingDirectory = stage,
                Verb = "runas",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var process = Process.Start(psi);
            if (process is null)
            {
                return new AcceleratorInstallResult(false, false, false, false, "The installer could not be started.");
            }
            // The elevated process is a different process tree; wait for the cmd wrapper to exit.
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            _logger.Info("AEHD", "The user cancelled the administrator prompt.");
            return new AcceleratorInstallResult(false, IsServiceRegistered(), false, false,
                "Installation cancelled: administrator rights are required to install a CPU acceleration driver.");
        }
        catch (Exception ex)
        {
            _logger.Error("AEHD", "The installer failed to start", ex);
            return new AcceleratorInstallResult(false, false, false, false, "The installer failed to start: " + ex.Message);
        }

        var log = ReadLogTail();
        _logger.Info("AEHD", "Installer finished. " + (log is null ? "No installer output was captured." : "Output: " + log.Replace("\r", " ").Replace("\n", " | ")));

        // 3. Verify, and start the service if it is registered but stopped.
        var registered = IsServiceRegistered();
        var running = await TryStartServiceAsync(ct).ConfigureAwait(false);

        if (running && registered)
        {
            return new AcceleratorInstallResult(true, true, true, false,
                "The Android Emulator Hypervisor Driver (AEHD) is installed and running. Press Start again — no reboot is needed.", log);
        }

        if (registered)
        {
            return new AcceleratorInstallResult(true, true, false, true,
                "The driver is installed but the 'aehd' service could not be started yet (Windows usually needs one reboot after a kernel driver install). Reboot, then press Start again.", log);
        }

        // The installer ran but nothing was registered: the usual cause is VT-x/AMD-V switched off
        // in the firmware, or another hypervisor (Hyper-V / VBS) holding the CPU virtualization
        // extensions. Both are reported precisely so the next step is obvious.
        var hint = File.Exists(LogFile) ? " The installer log is at " + LogFile + "." : string.Empty;
        return new AcceleratorInstallResult(false, false, false, true,
            "The installer finished but the 'aehd' service was not registered. This normally means Intel VT-x / AMD-V is switched off in the firmware (BIOS) or another hypervisor is holding it. " +
            "Enable 'Intel Virtualization Technology' (VT-x) / 'SVM Mode' in the BIOS, or turn off Hyper-V / Memory Integrity, then install again." + hint, log);
    }


    /// <summary>
    /// Enables the "Windows Hypervisor Platform" optional Windows feature (WHPX) with DISM in one
    /// elevated call. This is the second accelerator path: it is needed when AEHD cannot be loaded
    /// (for example because Hyper-V / VBS is active and owns the CPU virtualization extensions).
    /// A reboot is always required afterwards.
    /// </summary>
    public async Task<(bool Success, bool RebootRequired, string Message)> EnableWhpxFeatureAsync(CancellationToken ct = default)
    {
        var log = Path.Combine(Path.GetTempPath(), "picxy-whpx-enable.log");
        try { if (File.Exists(log)) File.Delete(log); } catch { /* best effort */ }

        _logger.Info("WHPX", "Enabling the 'HypervisorPlatform' Windows optional feature with DISM.");
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                // /norestart: PICXY never reboots the machine by itself. Exit code 3010 = success, reboot needed.
                Arguments = $"/c \"dism.exe /online /enable-feature /featurename:HypervisorPlatform /all /norestart > \"{log}\" 2>&1\"",
                Verb = "runas",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var process = Process.Start(psi);
            if (process is null)
                return (false, false, "The Windows feature installer could not be started.");
            await process.WaitForExitAsync(ct).ConfigureAwait(false);

            var code = process.ExitCode;
            var text = File.Exists(log) ? File.ReadAllText(log) : string.Empty;
            _logger.Info("WHPX", $"DISM finished with exit code {code}. " + text.Replace("\r", " ").Replace("\n", " | "));

            // 0 = success, 3010 = success but a restart is required. 740 = elevation was refused.
            if (code is 0 or 3010)
            {
                return (true, true, "The 'Windows Hypervisor Platform' feature is now enabled. Reboot Windows, then press Start again — PICXY will use WHPX.");
            }
            if (code == 740)
            {
                return (false, false, "Administrator rights are required to enable the 'Windows Hypervisor Platform' feature.");
            }
            return (false, false, $"Windows refused to enable the 'Windows Hypervisor Platform' feature (DISM exit code {code}). The full DISM log is at {log}.");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, false, "Enabling the 'Windows Hypervisor Platform' feature was cancelled at the administrator prompt.");
        }
        catch (Exception ex)
        {
            _logger.Warn("WHPX", $"Could not enable the feature: {ex.Message}");
            return (false, false, "Could not enable the 'Windows Hypervisor Platform' feature: " + ex.Message);
        }
    }

    /// <summary>Starts the service (elevated if needed) and reports whether it is running.</summary>
    private async Task<bool> TryStartServiceAsync(CancellationToken ct)
    {
        if (await IsRunningAsync(ct).ConfigureAwait(false)) return true;
        if (!IsServiceRegistered()) return false;

        // `sc start aehd` needs administrator rights; run it elevated through the same pattern.
        try
        {
            var log = Path.Combine(Path.GetTempPath(), "picxy-aehd-start.log");
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"sc start {ServiceName} > \"{log}\" 2>&1\"",
                Verb = "runas",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var p = Process.Start(psi);
            if (p is not null) await p.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.Warn("AEHD", $"Could not start the service: {ex.Message}");
        }

        await Task.Delay(700, ct).ConfigureAwait(false);
        return await IsRunningAsync(ct).ConfigureAwait(false);
    }

    /// <summary>True when `sc query aehd` reports STATE 4 (RUNNING).</summary>
    public static async Task<bool> IsRunningAsync(CancellationToken ct = default)
    {
        try
        {
            var psi = new ProcessStartInfo("sc.exe", $"query {ServiceName}")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p is null) return false;
            var output = await p.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
            await p.WaitForExitAsync(ct).ConfigureAwait(false);
            return p.ExitCode == 0 && output.Contains("RUNNING", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static string? ReadLogTail()
    {
        try
        {
            if (!File.Exists(LogFile)) return null;
            var bytes = File.ReadAllBytes(LogFile);
            var text = System.Text.Encoding.UTF8.GetString(bytes);
            // The installer writes a handful of lines; keep the last 600 characters.
            return text.Length <= 600 ? text.Trim() : text[^600..].Trim();
        }
        catch { return null; }
    }
}
