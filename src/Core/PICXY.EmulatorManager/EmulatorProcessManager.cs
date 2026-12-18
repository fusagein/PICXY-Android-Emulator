using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using PICXY.Core.Abstractions;
using PICXY.Core.Models;

namespace PICXY.EmulatorManager;

public sealed record EmulatorLaunchResult(bool Success, int? ProcessId, string CommandLine, string? Error);

/// <summary>Raised when an emulator process exits (status is the x64 exit code, or null when killed by PICXY).</summary>
public sealed record EmulatorExitInfo(Guid InstanceId, int? ExitCode, DateTimeOffset ExitedUtc, string? LastOutputLine);

/// <summary>
/// Owns the lifecycle of <c>emulator.exe</c> child processes: one process per instance, no shared
/// state, environment isolated per instance (<c>ANDROID_SDK_ROOT</c>, <c>ANDROID_AVD_HOME</c>,
/// <c>ANDROID_USER_HOME</c>). Output is captured line-by-line for the diagnostics log viewer.
/// </summary>
public sealed class EmulatorProcessManager : IDisposable
{
    private sealed class RunningProcess
    {
        public required Process Process { get; init; }
        public required Instance Instance { get; init; }
        public required StringBuilder OutputTail { get; init; }
        public required List<string> Args { get; init; }
        public bool StopRequested { get; set; }
    }

    private readonly ConcurrentDictionary<Guid, RunningProcess> _running = new();
    private readonly IAppLogger _logger;
    private readonly string _sdkRoot;
    private readonly string _avdHome;

    /// <summary>Last 400 log lines emitted by each running instance, keyed by instance id.</summary>
    private readonly ConcurrentDictionary<Guid, LinkedList<string>> _output = new();

    public event Action<Guid, string>? OutputReceived;
    public event Action<EmulatorExitInfo>? ProcessExited;

    public EmulatorProcessManager(string sdkRoot, IAppLogger logger, string? avdHome = null)
    {
        _sdkRoot = sdkRoot;
        _logger = logger;
        // The emulator resolves "-avd <name>" from ANDROID_AVD_HOME. AvdConfigWriter writes the
        // <name>.ini files into PicxyPaths.AvdRoot (instances\avd), so that is the folder the process
        // must be pointed at — pointing it at <engine>\avd made every start fail with
        // "avd 'picxy_…' not found".
        _avdHome = string.IsNullOrWhiteSpace(avdHome) ? Path.Combine(sdkRoot, "avd") : avdHome!;
    }

    /// <summary>Folder the emulator reads AVD definitions from (the same one AvdConfigWriter writes to).</summary>
    public string AvdHome => _avdHome;

    /// <summary>Last meaningful captured output lines, appended to exit log lines for diagnosis.</summary>
    private string TailHint(Guid instanceId)
    {
        if (!_output.TryGetValue(instanceId, out var list)) return string.Empty;
        List<string> tail;
        lock (list) { tail = list.Reverse().Where(l => !string.IsNullOrWhiteSpace(l)).Take(3).ToList(); }
        return tail.Count == 0 ? string.Empty : " Output: " + string.Join(" | ", tail);
    }

    public bool IsRunning(Guid instanceId) => _running.ContainsKey(instanceId);
    public int RunningCount => _running.Count;

    public IReadOnlyList<string> GetOutputTail(Guid instanceId) =>
        _output.TryGetValue(instanceId, out var list) ? list.ToList() : [];

    /// <summary>
    /// Renderer names that emulator 37.x actually accepts (-help-gpu): auto | host | software |
    /// lavapipe | swiftshader | swangle. "swiftshader_indirect" and "angle_indirect" were removed.
    /// </summary>
    /// <remarks>
    /// Ordered by how reliably the guest picture reaches a Windows desktop: "swangle" is ANGLE over
    /// SwiftShader, which presents through D3D11/WARP and survives drivers whose native OpenGL
    /// pbuffer path fails ("wglReleasePbufferDC failed", "Software OpenGL failed"); "swiftshader"
    /// is the pure-CPU fallback; "lavapipe"/"software" are last resorts.
    /// </remarks>
    public static readonly string[] SoftwareRenderers = ["swangle", "swiftshader", "lavapipe", "software"];

    public List<string> BuildArguments(Instance instance, bool forSnapshotLoad = false, string? gpuOverride = null)
    {
        var avdName = AvdConfigWriter.AvdName(instance);
        var args = new List<string>
        {
            "-avd", avdName,
            // NOTE: -no-boot-anim is deliberately NOT passed. With the boot animation disabled the
            // emulator window is a pure black rectangle for the whole first cold boot (60-120 s on a
            // mid-range CPU), which is exactly the "black screen" users reported. The animation is
            // the only visual feedback that the guest is alive and progressing.
            "-netdelay", "none",
            "-netspeed", "full",
            // GPU renderer names changed in emulator 37.x: "swiftshader_indirect" / "angle_indirect"
            // are no longer valid values (-help-gpu lists auto|host|software|lavapipe|swiftshader|swangle).
            // Passing a retired value makes the emulator silently fall back to "auto", which then picks the
            // host GPU - and on a host without a usable GPU (or without WHPX) that renderer crashes.
            "-gpu", gpuOverride ?? instance.GpuMode switch
            {
                GpuMode.Host => "host",
                GpuMode.AngleIndirect => "swangle",
                GpuMode.AngleD3D11 => "swangle",
                GpuMode.SwiftShader => "swiftshader",
                // Auto: let the emulator choose, but never through a retired renderer name.
                _ => "auto"
            }
        };

        // System image directory: config.ini already carries image.sysdir.1, but resolving it depends on
        // ANDROID_SDK_ROOT being picked up correctly. Passing -sysdir removes that dependency entirely.
        var sysDir = SystemImageDirectory(instance);
        if (!string.IsNullOrEmpty(sysDir))
        {
            args.Add("-sysdir");
            args.Add(sysDir);
        }

        // RAM and cores are normally read from config.ini; pass them explicitly so the running process
        // matches what the user configured even if config.ini is stale.
        args.Add("-memory"); args.Add(instance.RamMegabytes.ToString());
        args.Add("-cores"); args.Add(instance.CpuCores.ToString());

        // Device identity: the emulator's -prop sets boot-time system properties. Only the
        // ro.product.* family is accepted for "-prop qemu_prop" and it is exactly what
        // Settings → About device (and Build.MODEL / Build.BRAND / Build.MANUFACTURER) reads. The
        // image's own sdk_gphone64_x86_64 identity stays in the other build.prop partitions, so
        // this is presentation only — a real Play-certified fingerprint cannot be faked by flags.
        var identity = AndroidCatalog.DeviceIdentityPresets
            .FirstOrDefault(p => string.Equals(p.Id, instance.DeviceIdentityId, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(identity.Id))
        {
            args.Add("-prop"); args.Add($"ro.product.model={identity.Model}");
            args.Add("-prop"); args.Add($"ro.product.brand={identity.Brand}");
            args.Add("-prop"); args.Add($"ro.product.manufacturer={identity.Manufacturer}");
        }

        // Fixed console/ADB port per instance: console = AdbPort - 1 (5554), ADB = AdbPort (5555).
        // This makes the adb serial (emulator-5554) deterministic for every PCIXY instance.
        args.Add("-port"); args.Add((instance.AdbPort - 1).ToString());

        // Hardware acceleration:
        //   on  -> -accel on   (WHPX / AEHD; the emulator refuses to start if no accelerator exists)
        //   off -> -accel off  + ANDROID_I_WANT_MY_TCG=yes (software TCG; slow, but it does boot)
        // Note: since emulator 33.x '-accel off' is rejected unless ANDROID_I_WANT_MY_TCG=yes is set
        // in the environment - the flag alone made the process exit with code 1 immediately.
        args.Add("-accel");
        args.Add(instance.UseHardwareAcceleration ? "on" : "off");

        // Snapshots (quick boot).
        //  * A device that has never booted has no `default_boot` snapshot. Asking for one produced
        //    "Device 'cache' does not have the requested snapshot 'default_boot'" and
        //    "The emulator hardware cannot load snapshot" on the very first start, so a missing
        //    snapshot is detected here and -no-snapshot-load is passed instead.
        //  * When a snapshot does exist, the default start loads it (real quick boot) and a clean
        //    exit saves it again.
        //  * Quick boot off / cold-boot-on-exit: snapshots are disabled entirely (-no-snapshot).
        if (!instance.QuickBoot || instance.ColdBootOnExit)
        {
            args.Add("-no-snapshot");
        }
        else if (forSnapshotLoad)
        {
            args.Add("-snapshot");
            args.Add("default_boot");
        }
        else if (!DefaultBootSnapshotExists(instance))
        {
            // Cold boot, but keep save-on-exit so the next start can quick boot.
            args.Add("-no-snapshot-load");
        }

        // Usage metrics are Google Analytics traffic; there is no reason to phone home from a
        // desktop product and the emulator's first launch otherwise shows a blocking metrics prompt.
        args.Add("-no-metrics");

        // The emulator's own "Compatibility Warnings" modal is what blocked the very first boot:
        // "Update to Windows Hypervisor Platform (WHPX) ... Android Emulator hypervisor driver
        // support ends Jan 1, 2027" (USER_WARNING raised by hasCompatibleHypervisor whenever AEHD is
        // the accelerator). It is informational only - the boot works - but the Qt dialog waits on
        // the user, so Android never appears. The nested-virtualization warning is suppressed with
        // its dedicated flag; the compatibility box is suppressed in SuppressCompatibilityWarnings().
        args.Add("-no-nested-warnings");

        if (instance.HeadlessStart)
            args.Add("-no-window");

        if (!instance.EnableAudio)
            args.Add("-no-audio");

        if (!instance.EnableWifi)
        {
            args.Add("-feature");
            args.Add("-Wifi");
        }

        // Hardware keyboard forwarding. advancedFeatures.ini ships "QtRawKeyboardInput = off", which
        // sends key events through the legacy path; with a virtio-input guest (Android 14) the
        // reliable path is keycode forwarding. Both are forced on so the Windows keyboard types into
        // Android fields, and "show_ime_with_hard_keyboard 0" (GuestTuner) keeps the soft IME from
        // covering the screen while it does.
        args.Add("-feature");
        args.Add("KeycodeForwarding");

        // Display refresh rate. The emulator has no "-fps" flag; a guest cannot draw more frames
        // than its display refreshes, so the refresh rate IS the FPS ceiling. -vsync-rate tells the
        // emulator (and through it the guest display) the rate to run at — passing it is what makes
        // 90/120/144/240 Hz selections real instead of cosmetic.
        args.Add("-vsync-rate");
        args.Add(instance.RefreshRate.ToString());

        return args;
    }

    /// <summary>Absolute folder of the system image for this instance, or null when it is not installed.
    /// Mirrors <c>EngineInstaller.ExpectedImageDirectory</c>: engine/system-images/&lt;api&gt;/&lt;tag&gt;/&lt;abi&gt;.</summary>
    private string? SystemImageDirectory(Instance instance)
    {
        var version = AndroidCatalog.Find(instance.AndroidVersionId);
        if (version is null) return null;
        var relative = version.SystemImagePackage.Split(';', StringSplitOptions.RemoveEmptyEntries).Skip(1);
        var dir = Path.Combine(new[] { _sdkRoot, "system-images" }.Concat(relative).ToArray());
        return File.Exists(Path.Combine(dir, "system.img")) ? dir : null;
    }

    /// <summary>
    /// True when the per-instance AVD already holds a usable <c>default_boot</c> snapshot
    /// (&lt;avd&gt;/snapshots/default_boot/snapshot.pb). The AVD folder is located through the .ini file the
    /// launcher itself reads, so this can never disagree with what the emulator will look at.
    /// </summary>
    public bool DefaultBootSnapshotExists(Instance instance)
    {
        try
        {
            var avdDir = AvdDirectoryFromIni(instance);
            if (avdDir is null) return false;
            return File.Exists(Path.Combine(avdDir, "snapshots", "default_boot", "snapshot.pb"));
        }
        catch { return false; }
    }

    /// <summary>Reads <c>path=</c> from &lt;avdHome&gt;/&lt;avd&gt;.ini; null when the definition is missing.</summary>
    private string? AvdDirectoryFromIni(Instance instance)
    {
        var ini = Path.Combine(_avdHome, AvdConfigWriter.AvdName(instance) + ".ini");
        if (!File.Exists(ini)) return null;
        foreach (var line in File.ReadLines(ini))
        {
            if (!line.StartsWith("path=", StringComparison.OrdinalIgnoreCase)) continue;
            var path = line[5..].Trim();
            if (path.Length > 0) return path;
        }
        return null;
    }

    public async Task<EmulatorLaunchResult> StartAsync(Instance instance, string emulatorExe, bool forSnapshotLoad = false, CancellationToken ct = default, string? gpuOverride = null)
    {
        ArgumentNullException.ThrowIfNull(instance);
        if (_running.ContainsKey(instance.Id))
            return new EmulatorLaunchResult(false, null, string.Empty, "An emulator process is already running for this instance.");
        if (!File.Exists(emulatorExe))
            return new EmulatorLaunchResult(false, null, string.Empty, $"Android Emulator binary not found at {emulatorExe}. Install the engine from Diagnostics first.");

        // The emulator's Qt "Compatibility Warnings" box (WHPX / AEHD sunset notice) is modal and
        // blocks the first boot behind a black window. Silence it for this AVD before every start.
        try { EmulatorUiSettings.Suppress(AvdConfigWriter.AvdName(instance), _logger); }
        catch (Exception ex) { _logger.Warn("Emulator", $"Could not silence the emulator warning dialogs: {ex.Message}"); }

        var args = BuildArguments(instance, forSnapshotLoad, gpuOverride);
        var commandLine = $"{Quote(emulatorExe)} {string.Join(' ', args.Select(Quote))}";
        var startInfo = new ProcessStartInfo
        {
            FileName = emulatorExe,
            WorkingDirectory = Path.GetDirectoryName(emulatorExe) ?? _sdkRoot,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false
        };
        foreach (var arg in args) startInfo.ArgumentList.Add(arg);

        // Isolated per-instance environment.
        startInfo.Environment["ANDROID_SDK_ROOT"] = _sdkRoot;
        startInfo.Environment["ANDROID_HOME"] = _sdkRoot;
        startInfo.Environment["ANDROID_AVD_HOME"] = _avdHome;
        startInfo.Environment["ANDROID_USER_HOME"] = _avdHome;
        if (!instance.UseHardwareAcceleration)
        {
            // Required for '-accel off' (software CPU emulation) on emulator 33+.
            startInfo.Environment["ANDROID_I_WANT_MY_TCG"] = "yes";
            // Let the guest render in software too: a host GPU is usually absent when there is no
            // hypervisor, and forcing host GPU there crashes the renderer.
            startInfo.Environment["LIBGL_ALWAYS_SOFTWARE"] = "1";
        }

        try
        {
            var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            var entry = new RunningProcess
            {
                Process = process,
                Instance = instance,
                OutputTail = new StringBuilder(),
                Args = args
            };

            process.OutputDataReceived += (_, e) => HandleOutput(instance.Id, e.Data);
            process.ErrorDataReceived += (_, e) => HandleOutput(instance.Id, e.Data);
            process.Exited += (_, _) => HandleExit(entry);

            // The per-instance output buffer must exist BEFORE the process starts: emulator.exe
            // writes its banner and any FATAL reason to stderr within milliseconds.
            _output[instance.Id] = new LinkedList<string>();

            if (!process.Start())
                return new EmulatorLaunchResult(false, null, commandLine, "The operating system refused to start the emulator process.");

            // Start the asynchronous readers AFTER the process exists. Calling
            // StandardOutput.ReadLineAsync() before Start() throws InvalidOperationException
            // ("StandardOut has not been redirected or the process hasn't started yet"), which the
            // old catch block swallowed silently - so NO emulator output was ever captured and every
            // failed start was undiagnosable. Use the event-based readers (BeginOutputReadLine) plus
            // the DataReceived handlers registered above; they must be started after Start().
            try
            {
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
            }
            catch (Exception ex)
            {
                _logger.Warn("Emulator", $"Could not attach to the emulator output stream: {ex.Message}");
            }

            _running[instance.Id] = entry;
            _logger.Info("Emulator", $"Started instance {instance.Name} ({instance.Id:N}) pid={process.Id}: {commandLine}");
            return new EmulatorLaunchResult(true, process.Id, commandLine, null);
        }
        catch (Exception ex)
        {
            _logger.Error("Emulator", $"Failed to start emulator for {instance.Name}", ex);
            return new EmulatorLaunchResult(false, null, commandLine, ex.Message);
        }
    }

    /// <summary>Sends the emulator console <c>kill</c> command (clean shutdown, saves snapshot when quick boot is on).</summary>
    public async Task<bool> StopAsync(Guid instanceId, TimeSpan gracefulTimeout, CancellationToken ct = default)
    {
        if (!_running.TryGetValue(instanceId, out var entry)) return false;
        entry.StopRequested = true;

        try
        {
            // The Android Emulator listens for "kill" on its console TCP port (5554 + index) but the
            // supported, auth-free way to request a clean shutdown from a host process is
            // "adb -s emulator-<port> emu kill", issued by the caller through AdbClient.
            entry.Process.CloseMainWindow();
        }
        catch { /* the emulator has no main window when started headless */ }

        var exited = await WaitForExitAsync(entry.Process, gracefulTimeout, ct).ConfigureAwait(false);
        if (!exited)
        {
            _logger.Warn("Emulator", $"Instance {instanceId:N} did not exit within {gracefulTimeout.TotalSeconds:F0}s; terminating the process tree.");
            try { entry.Process.Kill(entireProcessTree: true); } catch (Exception ex) { _logger.Warn("Emulator", $"Kill failed: {ex.Message}"); }
            await WaitForExitAsync(entry.Process, TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
        }
        return true;
    }

    private static async Task<bool> WaitForExitAsync(Process process, TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch { return true; }
    }

    private void HandleOutput(Guid instanceId, string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        if (_output.TryGetValue(instanceId, out var list))
        {
            lock (list)
            {
                list.AddLast(line);
                while (list.Count > 400) list.RemoveFirst();
            }
        }
        // Emulator banners, FATALs and errors are the ones that explain a failed start: write them at
        // INFO so they end up in app.log (the log file only carries INFO and above).
        if (line.Contains("FATAL", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("ERROR", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("emulator:", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("PANIC", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("Failed", StringComparison.OrdinalIgnoreCase))
        {
            _logger.Info("EmulatorOutput", line.Trim());
        }
        OutputReceived?.Invoke(instanceId, line);
    }

    private void HandleExit(RunningProcess entry)
    {
        int? code = null;
        try { code = entry.Process.ExitCode; } catch { }
        _running.TryRemove(entry.Instance.Id, out _);
        var last = string.Empty;
        if (_output.TryGetValue(entry.Instance.Id, out var list))
        {
            lock (list) { last = list.Last?.Value ?? string.Empty; }
        }
        _logger.Info("Emulator", $"Instance {entry.Instance.Name} exited (code={(code?.ToString() ?? "n/a")}, stopRequested={entry.StopRequested}).{TailHint(entry.Instance.Id)}");
        ProcessExited?.Invoke(new EmulatorExitInfo(entry.Instance.Id, entry.StopRequested ? null : code, DateTimeOffset.UtcNow, last));
        entry.Process.Dispose();
    }

    private static string Quote(string value) => value.Contains(' ') ? $"\"{value}\"" : value;

    public void Dispose()
    {
        foreach (var entry in _running.Values)
        {
            try { if (!entry.Process.HasExited) entry.Process.Kill(entireProcessTree: true); } catch { /* best effort */ }
            try { entry.Process.Dispose(); } catch { }
        }
        _running.Clear();
    }
}
