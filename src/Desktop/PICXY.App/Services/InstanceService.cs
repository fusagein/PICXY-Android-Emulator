using PICXY.ADB;
using PICXY.Core.Abstractions;
using PICXY.Core.Models;
using PICXY.EmulatorManager;
using PICXY.Monitoring;

namespace PICXY.App.Services;

/// <summary>
/// Orchestrates the full lifecycle of every virtual device: persistence, AVD materialisation,
/// emulator process launch, ADB boot-wait, graceful shutdown and telemetry. This is the single
/// place the UI talks to for anything that changes an instance.
/// </summary>
public sealed class InstanceService
{
    private readonly AppServices _services;
    private readonly List<Instance> _instances = [];
    private readonly Dictionary<Guid, InstanceTelemetry> _telemetry = new();
    private readonly object _sync = new();
    private Timer? _telemetryTimer;
    private bool _telemetryBusy;

    public InstanceService(AppServices services) => _services = services;

    public event Action? InstancesChanged;
    public event Action<Instance>? InstanceStateChanged;
    public event Action<string>? BootProgress;   // human-readable progress lines
    /// <summary>
    /// Fired the moment the emulator process exists (first successful launch, before the 15 s
    /// renderer-liveness wait). The PICXY frame is created off this event so the emulator's own raw
    /// window is claimed and hidden within one frame of appearing instead of after the renderer
    /// ladder has settled — which is what left two windows on screen for the first seconds.
    /// </summary>
    public event Action<Instance>? EmulatorLaunched;
    public event Action<Guid, InstanceTelemetry>? TelemetryUpdated;

    public IReadOnlyList<Instance> Instances
    {
        get { lock (_sync) return _instances.ToList(); }
    }

    public int RunningCount => Instances.Count(i => i.Status is InstanceStatus.Running or InstanceStatus.Starting);

    public string SerialFor(Instance instance) => $"emulator-{instance.AdbPort - 1}";

    public async Task InitializeAsync()
    {
        var loaded = await _services.Store.LoadAllAsync().ConfigureAwait(false);
        lock (_sync)
        {
            _instances.Clear();
            _instances.AddRange(loaded);
        }

        // Reconcile persisted Running status after a crash/restart: nothing is actually running yet.
        var changed = false;
        foreach (var instance in Instances)
        {
            if (instance.Status != InstanceStatus.Stopped)
            {
                instance.Status = InstanceStatus.Stopped;
                instance.ProcessId = null;
                instance.StartedUtc = null;
                await _services.Store.SaveAsync(instance).ConfigureAwait(false);
                changed = true;
            }
        }
        if (changed) InstancesChanged?.Invoke();

        _telemetryTimer = new Timer(_ => _ = PollTelemetryAsync(), null, 1500, Math.Max(500, _services.Settings.TelemetryPollIntervalMs));
    }

    public InstanceTelemetry TelemetryFor(Guid id) =>
        _telemetry.TryGetValue(id, out var t) ? t : InstanceTelemetry.Empty(id);

    public string NextAvailableName(string prefix = "PICXY Device")
    {
        var existing = Instances.Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!existing.Contains(prefix)) return prefix;
        for (var n = 2; n < 1000; n++)
        {
            var candidate = $"{prefix} {n}";
            if (!existing.Contains(candidate)) return candidate;
        }
        return $"{prefix} {Guid.NewGuid():N}"[..40];
    }

    public int NextAvailableAdbPort()
    {
        var used = Instances.Select(i => i.AdbPort).ToHashSet();
        for (var port = 5555; port <= 5585; port += 2)
            if (!used.Contains(port)) return port;
        return 5555;
    }

    public async Task<Instance> CreateAsync(Instance draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        draft.Name = UniqueName(draft.Name);
        // Instance.AdbPort defaults to 5555, so every freshly created device used to claim the same
        // console/ADB port pair and the second device could never start. Give a free port whenever
        // the requested one is unset or already taken.
        if (draft.AdbPort <= 0 || Instances.Any(i => i.AdbPort == draft.AdbPort))
            draft.AdbPort = NextAvailableAdbPort();

        var errors = draft.Validate();
        if (errors.Count > 0) throw new InvalidDataException("Invalid device configuration: " + string.Join(" ", errors));

        draft.Id = Guid.NewGuid();
        draft.Status = InstanceStatus.Stopped;
        draft.CreatedUtc = DateTimeOffset.UtcNow;

        await _services.Store.SaveAsync(draft).ConfigureAwait(false);
        try { _services.Avd.Write(draft); }
        catch (Exception ex) { _services.Logger.Warn("Instances", $"AVD definition could not be written yet: {ex.Message}"); }

        lock (_sync) _instances.Insert(0, draft);
        _services.Logger.Info("Instances", $"Created device '{draft.Name}' ({draft.Id:N}) — {draft.AndroidVersionId}, {draft.CpuCores} cores, {draft.RamMegabytes} MB RAM.");
        InstancesChanged?.Invoke();
        return draft;
    }

    public async Task UpdateAsync(Instance instance)
    {
        var errors = instance.Validate();
        if (errors.Count > 0) throw new InvalidDataException("Invalid device configuration: " + string.Join(" ", errors));

        if (instance.Status == InstanceStatus.Stopped)
        {
            try { _services.Avd.Write(instance); }
            catch (Exception ex) { _services.Logger.Warn("Instances", $"AVD definition update failed: {ex.Message}"); }
        }
        await _services.Store.SaveAsync(instance).ConfigureAwait(false);
        InstancesChanged?.Invoke();
    }

    public async Task RenameAsync(Instance instance, string newName)
    {
        if (string.IsNullOrWhiteSpace(newName)) throw new ArgumentException("Name is required.", nameof(newName));
        instance.Name = UniqueName(newName.Trim(), instance.Id);
        await UpdateAsync(instance).ConfigureAwait(false);
        _services.Logger.Info("Instances", $"Renamed device to '{instance.Name}'.");
    }

    public async Task<Instance> CloneAsync(Instance source)
    {
        var copy = source.Clone(UniqueName(source.Name + " Copy"));
        copy.AdbPort = NextAvailableAdbPort();
        await CreateAsync(copy).ConfigureAwait(false);
        _services.Logger.Info("Instances", $"Cloned '{source.Name}' -> '{copy.Name}' (configuration only; storage starts fresh).");
        return copy;
    }

    public async Task DeleteAsync(Instance instance)
    {
        if (instance.Status == InstanceStatus.Running || instance.Status == InstanceStatus.Starting)
            await StopAsync(instance).ConfigureAwait(false);

        await _services.Store.DeleteAsync(instance.Id).ConfigureAwait(false);
        _services.Avd.Delete(instance);
        try
        {
            var dir = _services.Paths.InstanceDirectory(instance.Id);
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch (Exception ex) { _services.Logger.Warn("Instances", $"Instance directory could not be fully removed: {ex.Message}"); }

        lock (_sync) _instances.RemoveAll(i => i.Id == instance.Id);
        _telemetry.Remove(instance.Id);
        _services.Logger.Info("Instances", $"Deleted device '{instance.Name}' ({instance.Id:N}).");
        InstancesChanged?.Invoke();
    }

    public async Task StartAsync(Instance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        if (instance.Status is InstanceStatus.Running or InstanceStatus.Starting) return;

        if (!_services.Engine.IsEmulatorInstalled)
            throw new InvalidOperationException("The Android Emulator engine is not installed yet. Open Diagnostics and click 'Install Emulator Engine'.");

        // There is exactly one Android release in PICXY: Android 14 (API 34, Google APIs, x86_64).
        // Every device uses it, whatever an older build may have saved in the instance file.
        var version = AndroidCatalog.Default;

        var imageInstalled = _services.Engine.IsSystemImageInstalled(version.SystemImagePackage);
        if (!imageInstalled)
        {
            // Last resort when the offline bundle has not been unpacked yet: run the provisioner once,
            // which inflates the bundled 4 GB image. Only then fail, with a real instruction.
            BootProgress?.Invoke($"Preparing the bundled {version.DisplayName} system image…");
            var progress = new Progress<(string Message, double Percent)>(p => BootProgress?.Invoke(p.Message));
            var ready = await _services.Provisioner.ProvisionAsync(progress).ConfigureAwait(false);
            imageInstalled = ready && _services.Engine.IsSystemImageInstalled(version.SystemImagePackage);
        }

        if (!imageInstalled)
        {
            throw new InvalidOperationException(
                $"'{instance.Name}' cannot start: the bundled {version.DisplayName} system image is not on disk yet. " +
                "Open Diagnostics and run the engine repair, then press Start again.");
        }

        var errors = instance.Validate();
        if (errors.Count > 0) throw new InvalidDataException(string.Join(" ", errors));

        // Every instance needs a CPU accelerator: software CPU emulation (TCG) cannot boot an x86_64
        // Android image on Windows with emulator 37.x - QEMU aborts with an access violation. Instances
        // created by earlier builds were saved with the switch off whenever WHPX was missing, so the
        // flag is repaired instead of letting those devices fail forever.
        if (!instance.UseHardwareAcceleration)
        {
            instance.UseHardwareAcceleration = true;
            _services.Logger.Info("Instances", $"Re-enabled hardware acceleration for '{instance.Name}': software CPU emulation cannot boot this image.");
        }

        // ── CPU accelerator: install it on demand, never fail with a dead end ────────────────
        // The Android emulator cannot boot an x86_64 image without a hardware accelerator, and the
        // only two accelerators on Windows are WHPX (a Windows optional feature + Hyper-V) and
        // Google's AEHD driver (works without Hyper-V, ships inside the product). When neither is
        // present PICXY installs one itself — AEHD first (no reboot needed), then the WHPX feature —
        // and continues with the boot. The user never has to leave the app.
        {
            var hardware = await _services.RefreshHardwareAsync().ConfigureAwait(false);
            if (!hardware.AccelerationAvailable)
            {
                if (!hardware.CpuSupportsHardwareVirtualization)
                {
                    throw new InvalidOperationException(
                        $"'{instance.Name}' cannot start: this processor reports no Intel VT-x / AMD-V capability, " +
                        "so no hardware CPU accelerator can exist on this machine.");
                }

                BootProgress?.Invoke("Installing the CPU accelerator (AEHD driver)…");
                _services.Logger.Info("Instances", "No WHPX and no AEHD: installing the bundled AEHD driver before starting the instance.");
                var install = await _services.Accelerator.InstallAsync().ConfigureAwait(false);
                _services.Logger.Info("Accelerator", $"AEHD install: success={install.Success}, registered={install.ServiceRegistered}, running={install.ServiceRunning}, reboot={install.RebootRequired}. {install.Message}");
                BootProgress?.Invoke(install.Message);

                hardware = await _services.RefreshHardwareAsync().ConfigureAwait(false);
                if (!hardware.AccelerationAvailable)
                {
                    // AEHD did not come up. Two possible reasons, each with exactly one fix:
                    //  a) Hyper-V / VBS is running: WHPX is then the right accelerator -> enable the feature.
                    //  b) VT-x/AMD-V is switched off in the firmware: nothing can be installed until
                    //     the user turns it on in the BIOS.
                    if (hardware.HypervisorPresent)
                    {
                        BootProgress?.Invoke("AEHD is unavailable while Hyper-V is active — enabling the Windows Hypervisor Platform (WHPX) feature…");
                        var whpx = await _services.Accelerator.EnableWhpxFeatureAsync().ConfigureAwait(false);
                        _services.Logger.Info("Accelerator", $"WHPX feature enable: success={whpx.Success}, reboot={whpx.RebootRequired}. {whpx.Message}");
                        throw new InvalidOperationException($"'{instance.Name}' cannot start yet. {whpx.Message}");
                    }

                    if (!hardware.VirtualizationFirmwareEnabled)
                    {
                        throw new InvalidOperationException(
                            $"'{instance.Name}' cannot start yet: Intel VT-x / AMD-V is switched OFF in the firmware (BIOS). " +
                            "Enable 'Intel Virtualization Technology' (VT-x) / 'SVM Mode' in the BIOS setup, save and reboot. " +
                            "PICXY installs the AEHD driver automatically on the next Start — nothing else is needed.");
                    }

                    throw new InvalidOperationException($"'{instance.Name}' cannot start yet. {install.Message}");
                }
            }
        }

        instance.Status = InstanceStatus.Starting;
        instance.LastError = null;
        InstanceStateChanged?.Invoke(instance);

        // Contract check the emulator launcher performs silently: ANDROID_SDK_ROOT must contain a
        // platform-tools directory, otherwise the launcher crashes with an access violation before
        // Android starts. Cheap (one Directory.Exists when already satisfied).
        if (!Directory.Exists(Path.Combine(_services.Paths.EngineRoot, "platform-tools")))
            _services.Bundle.EnsureSdkRootPlatformTools();

        // Materialise the AVD definition before every start so config changes always apply.
        _services.Avd.Write(instance);
        var serial = SerialFor(instance);

        // ── Renderer ladder ────────────────────────────────────────────────────────────────────
        // emulator 37.x picks its GPU renderer inside the process and aborts with 0xC0000005 when
        // that renderer cannot be initialised (typical on a machine without a real GPU, or with an
        // old integrated driver). The emulator prints only "Graphics backend: gfxstream" and dies, so
        // the failure is invisible. PICXY therefore starts with the configured renderer, and if the
        // process dies within 15 seconds it retries the remaining valid software renderers in order
        // ("auto" is deliberately not in that list: auto resolves to the host GPU that just crashed).
        var candidates = new List<string?> { null };   // null = as configured
        if (instance.GpuMode is GpuMode.Auto or GpuMode.Host or GpuMode.AngleIndirect or GpuMode.AngleD3D11)
            candidates.AddRange(EmulatorProcessManager.SoftwareRenderers);
        else
            candidates.AddRange(EmulatorProcessManager.SoftwareRenderers.Where(r => !string.Equals(r, RendererArgument(instance), StringComparison.OrdinalIgnoreCase)));

        EmulatorLaunchResult? result = null;
        string? lastRenderer = null;
        for (var attempt = 0; attempt < candidates.Count; attempt++)
        {
            var gpu = candidates[attempt];
            lastRenderer = gpu ?? RendererArgument(instance);
            result = await _services.Emulators.StartAsync(instance, _services.Engine.EmulatorExecutable, gpuOverride: gpu).ConfigureAwait(false);
            if (!result.Success) break;

            // Publish the pid immediately: the frame needs it to find and hide the emulator's own
            // window. Waiting until after the liveness check below left that window on screen.
            instance.ProcessId = result.ProcessId;
            EmulatorLaunched?.Invoke(instance);

            if (attempt == candidates.Count - 1) break;   // last chance: keep it even if it dies

            // Wait a short while: a renderer that cannot be initialised kills the process almost at once.
            // A renderer that DID initialise keeps a healthy process running (QEMU + the guest kernel);
            // only a process that dies is retried, so a slow first cold boot is never interrupted.
            var alive = await WaitBrieflyAsync(instance.Id, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
            if (alive) break;

            _services.Logger.Info("Instances", $"Renderer '{lastRenderer}' did not survive the first 15 s for '{instance.Name}' (exit {LastExitCode(instance.Id)}) — trying the next one.");
            BootProgress?.Invoke($"Renderer '{lastRenderer}' failed — retrying with software rendering…");
            await Task.Delay(1200).ConfigureAwait(false);
        }

        if (result is null || !result.Success)
        {
            var error = result?.Error ?? "The emulator process could not be started.";
            instance.Status = InstanceStatus.Crashed;
            instance.LastError = error;
            _services.Logger.Error("Instances", $"Failed to start '{instance.Name}': {error}");
            InstanceStateChanged?.Invoke(instance);
            throw new InvalidOperationException(error);
        }

        if (lastRenderer is not null && !string.Equals(lastRenderer, RendererArgument(instance), StringComparison.OrdinalIgnoreCase))
        {
            // The renderer that worked is remembered on the instance so the next start is instant.
            _services.Logger.Info("Instances", $"'{instance.Name}' is running with the '{lastRenderer}' renderer; saving it.");
            instance.GpuMode = lastRenderer switch
            {
                "host" => GpuMode.Host,
                "swangle" => GpuMode.AngleIndirect,
                _ => GpuMode.SwiftShader
            };
        }

        instance.ProcessId = result.ProcessId;
        instance.StartedUtc = DateTimeOffset.UtcNow;
        instance.LastLaunchedUtc = DateTimeOffset.UtcNow;
        await _services.Store.SaveAsync(instance).ConfigureAwait(false);
        if (!_telemetry.ContainsKey(instance.Id)) _telemetry[instance.Id] = InstanceTelemetry.Empty(instance.Id);
        InstanceStateChanged?.Invoke(instance);
        InstancesChanged?.Invoke();

        _ = Task.Run(() => WaitForBootAsync(instance, serial));
    }

    /// <summary>The renderer flag value PICXY would pass for this instance's configured GPU mode.</summary>
    private static string RendererArgument(Instance instance) => instance.GpuMode switch
    {
        GpuMode.Host => "host",
        GpuMode.AngleIndirect => "swangle",
        GpuMode.AngleD3D11 => "swangle",
        GpuMode.SwiftShader => "swiftshader",
        _ => "auto"
    };

    /// <summary>Polls the process for a short window: true when it is still alive at the end.</summary>
    private async Task<bool> WaitBrieflyAsync(Guid instanceId, TimeSpan window)
    {
        var until = DateTimeOffset.UtcNow.Add(window);
        while (DateTimeOffset.UtcNow < until)
        {
            if (!_services.Emulators.IsRunning(instanceId)) return false;
            await Task.Delay(700).ConfigureAwait(false);
        }
        return _services.Emulators.IsRunning(instanceId);
    }

    private int? LastExitCode(Guid instanceId)
        => _lastExitCode.TryGetValue(instanceId, out var code) ? code : null;

    private readonly Dictionary<Guid, int?> _lastExitCode = new();

    private async Task WaitForBootAsync(Instance instance, string serial)
    {
        try
        {
            BootProgress?.Invoke($"Instance '{instance.Name}': waiting for ADB endpoint {serial}…");
            var deadline = DateTimeOffset.UtcNow.AddSeconds(120);
            while (DateTimeOffset.UtcNow < deadline)
            {
                if (!_services.Emulators.IsRunning(instance.Id))
                {
                    // A process that ended on its own with exit code 0 did not crash: it shut down
                    // (window closed, console kill). Reporting that as a crash told the user Android
                    // had died when it had simply been closed, so the two cases are distinguished.
                    var code = LastExitCode(instance.Id);
                    if (code == 0)
                    {
                        MarkStopped(instance, "The emulator window was closed before Android finished booting." + EmulatorOutputHint(instance));
                    }
                    else
                    {
                        MarkCrashed(instance, "The emulator process exited before Android finished booting." + EmulatorOutputHint(instance) + DescribeCrash(instance.Name));
                    }
                    return;
                }
                // "adb connect" only succeeds once the guest's adbd is listening, i.e. the kernel and
                // init are up. Ask adb devices for the real state instead of parsing the connect text:
                // the emulator's own adb bridge already registers emulator-<port> when adbd starts.
                try
                {
                    var devices = await _services.Adb.GetDevicesAsync().ConfigureAwait(false);
                    if (devices.Any(d => string.Equals(d.Serial, serial, StringComparison.OrdinalIgnoreCase)))
                    {
                        BootProgress?.Invoke($"Instance '{instance.Name}': {serial} is online — Android is booting…");
                        break;
                    }
                }
                catch { /* adb may not be ready yet */ }
                await Task.Delay(2000).ConfigureAwait(false);
            }

            var booted = await _services.Adb.WaitForBootAsync(serial, TimeSpan.FromMinutes(5), new Progress<string>(p => BootProgress?.Invoke($"Instance '{instance.Name}': {p}"))).ConfigureAwait(false);
            if (!booted)
            {
                MarkCrashed(instance, "Android did not finish booting within 5 minutes." + EmulatorOutputHint(instance));
                return;
            }

            if (_services.Emulators.IsRunning(instance.Id))
            {
                instance.Status = InstanceStatus.Running;
                instance.LastError = null;
                await _services.Store.SaveAsync(instance).ConfigureAwait(false);
                _services.Logger.Info("Instances", $"Instance '{instance.Name}' is running ({serial}).");
                InstanceStateChanged?.Invoke(instance);
                InstancesChanged?.Invoke();
                BootProgress?.Invoke($"Instance '{instance.Name}': Android is ready.");

                // Self-healing picture: the Android UI is up (boot completed) but the emulator window
                // can still be black when the host GL/Vulkan path failed to present frames
                // ("Software OpenGL failed", "wglReleasePbufferDC failed", UpdateLayeredWindowIndirect).
                // A screencap goes straight through the guest framebuffer, so it tells the host
                // renderer apart from the guest: if the PNG is essentially one colour the window is
                // not showing Android, and the next start is moved to the software renderer.
                // Post-boot tuning: halve the Android animation scales and silence the ANR dialog
                // so the freshly booted device responds instead of sinking its first seconds into
                // transitions and a modal "System UI isn't responding" box. Best-effort and off the
                // UI thread; a device that rejects a setting is still perfectly usable.
                if (_services.Settings.TuneGuestOnBoot)
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var identity = AndroidCatalog.DeviceIdentityPresets.FirstOrDefault(p =>
                            string.Equals(p.Id, instance.DeviceIdentityId, StringComparison.OrdinalIgnoreCase));
                        var tuner = new GuestTuner(_services.Adb, (level, message) =>
                        {
                            if (level == "Info") _services.Logger.Info("GuestTuner", message);
                            else _services.Logger.Debug("GuestTuner", message);
                        });
                        tuner.PendingIdentityName = string.IsNullOrEmpty(identity.Id) ? null : identity.Model;
                        await tuner.ApplyAsync(serial).ConfigureAwait(false);
                        await tuner.ApplyIdentityAsync(serial).ConfigureAwait(false);
                        if (_services.Settings.RemoveBloatwareOnBoot)
                            await tuner.RemoveBloatwareAsync(serial).ConfigureAwait(false);
                        if (_services.Settings.EnrollFingerprintOnBoot)
                            await tuner.EnrollFingerprintAsync(serial).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _services.Logger.Debug("GuestTuner", $"'{instance.Name}' tuning failed: {ex.Message}");
                    }
                });

                _ = Task.Run(() => CheckPictureAsync(instance, serial));
            }
        }
        catch (Exception ex)
        {
            _services.Logger.Error("Instances", $"Boot wait failed for '{instance.Name}'", ex);
        }
    }

    /// <summary>
    /// Booted-but-black detector. Runs once per successful boot, 6 s after sys.boot_completed.
    /// A screenshot that is 99 % a single colour (pure black, typical of a dead host GL surface)
    /// switches the instance to the next software renderer so the following start shows Android,
    /// and tells the user in the log instead of leaving them in front of a black rectangle.
    /// </summary>
    private async Task CheckPictureAsync(Instance instance, string serial)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(6)).ConfigureAwait(false);
            if (!_services.Emulators.IsRunning(instance.Id)) return;
            var first = await _services.Adb.CaptureScreenshotAsync(serial).ConfigureAwait(false);
            if (first is null || first.Length < 1000) return;

            // Uniformity test on the compressed PNG payload: a flat-colour frame (the black rectangle
            // users see when the host GL/Vulkan surface never receives the guest frames) compresses to
            // almost nothing - a 1080x2400 pure-colour PNG is ~5-8 KB. A real Android frame, even a
            // sparse notification shade, is tens to hundreds of KB. 8 KB therefore separates a truly
            // dead surface from a live but simple screen, and a healthy device is never restarted.
            var flat = first.Length < 8_000;
            if (flat)
            {
                // One flat frame can be a transient (screen-off, a transition). Sample again 4 s later
                // and only act when the picture is still flat, so a healthy device is never restarted.
                await Task.Delay(TimeSpan.FromSeconds(4)).ConfigureAwait(false);
                if (!_services.Emulators.IsRunning(instance.Id)) return;
                var second = await _services.Adb.CaptureScreenshotAsync(serial).ConfigureAwait(false);
                flat = second is not null && second.Length < 8_000;
                _services.Logger.Info("Instances", $"'{instance.Name}' picture check: screencap {first.Length} B then {second?.Length ?? 0} B ({(flat ? "flat/black frame twice" : "real content on the second sample")}).");
            }
            else
            {
                _services.Logger.Info("Instances", $"'{instance.Name}' picture check: screencap {first.Length} bytes (real content).");
            }
            if (!flat) return;

            var current = RendererArgument(instance);
            // Only a host/auto renderer is to blame: with a software renderer already in use the
            // picture problem is not the renderer, and switching again would just loop.
            if (current is not ("auto" or "host")) return;

            // swangle (ANGLE + SwiftShader) presents through D3D11/WARP and is the most reliable way to
            // get the guest picture onto a Windows desktop; swiftshader is the fallback ladder entry.
            var next = EmulatorProcessManager.SoftwareRenderers.FirstOrDefault(r => r == "swangle")
                       ?? EmulatorProcessManager.SoftwareRenderers.FirstOrDefault();
            if (next is null) return;

            _services.Logger.Warn("Instances", $"'{instance.Name}' booted but the window shows a flat frame with renderer '{current}' — switching to '{next}' and restarting the emulator once.");
            BootProgress?.Invoke($"'{instance.Name}': the picture was black with '{current}'. Restarting with the '{next}' renderer…");
            instance.GpuMode = next switch
            {
                "host" => GpuMode.Host,
                "swangle" => GpuMode.AngleIndirect,
                _ => GpuMode.SwiftShader
            };
            await _services.Store.SaveAsync(instance).ConfigureAwait(false);
            InstanceStateChanged?.Invoke(instance);
            await Task.Delay(500).ConfigureAwait(false);
            await RestartAsync(instance).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _services.Logger.Warn("Instances", $"Picture check failed for '{instance.Name}': {ex.Message}");
        }
    }

    /// <summary>
    /// Reads the Windows "Application Error" event for the emulator process: it names the DLL that
    /// aborted (for example libgfxstream_backend.dll or vulkan-1.dll). The emulator prints nothing
    /// itself before an access violation, so this is what turns "exited with -1073741819" into a
    /// diagnosis. Logged at INFO and appended to the user-facing message.
    /// </summary>
    private string DescribeCrash(string instanceName)
    {
        try
        {
            var detail = _services.Crashes.FindLatest("qemu-system-x86_64.exe", DateTimeOffset.UtcNow.AddSeconds(-40))
                         ?? _services.Crashes.FindLatest("emulator.exe", DateTimeOffset.UtcNow.AddSeconds(-40));
            if (detail is null) return string.Empty;
            _services.Logger.Info("Crash", $"'{instanceName}': {detail}");
            return $" The graphics renderer aborted inside {detail.FaultingModule} ({detail.ExceptionCode}).";
        }
        catch { return string.Empty; }
    }

    /// <summary>Last meaningful emulator log line, appended to boot failures so the UI explains what the
    /// emulator actually said instead of only "it failed".</summary>
    private string EmulatorOutputHint(Instance instance)
    {
        var tail = _services.Emulators.GetOutputTail(instance.Id);
        var line = tail.LastOrDefault(l => !string.IsNullOrWhiteSpace(l) && l.Length > 8);
        return string.IsNullOrWhiteSpace(line) ? string.Empty : $" Emulator said: {line.Trim()}";
    }

    /// <summary>Called by the shell when the emulator process exits on its own (crash or ADB emu kill).</summary>
    public void HandleProcessExit(EmulatorExitInfo info)
    {
        var instance = Instances.FirstOrDefault(i => i.Id == info.InstanceId);
        if (instance is null) return;

        if (instance.Status == InstanceStatus.Stopping)
        {
            instance.Status = InstanceStatus.Stopped;
            instance.ProcessId = null;
            instance.StartedUtc = null;
        }
        else if (info.ExitCode is int code && code != 0)
        {
            instance.Status = InstanceStatus.Crashed;
            instance.LastError = $"Emulator exited with code {code}. {info.LastOutputLine}{DescribeCrash(instance.Name)}";
            instance.ProcessId = null;
        }
        else
        {
            instance.Status = InstanceStatus.Stopped;
            instance.ProcessId = null;
            instance.StartedUtc = null;
        }

        try { lock (_lastExitCode) _lastExitCode[info.InstanceId] = info.ExitCode; } catch { /* diagnostic only */ }
        if (info.ExitCode is int exitCode) _services.Logger.Info("Instances", $"'{instance.Name}' process exited with code {exitCode}.");
        _ = _services.Store.SaveAsync(instance);
        InstanceStateChanged?.Invoke(instance);
        InstancesChanged?.Invoke();
    }

    /// <summary>Marks an instance whose emulator process ended on its own with a clean exit code.</summary>
    private void MarkStopped(Instance instance, string message)
    {
        instance.Status = InstanceStatus.Stopped;
        instance.ProcessId = null;
        instance.StartedUtc = null;
        instance.LastError = null;
        _services.Logger.Info("Instances", $"'{instance.Name}': {message}");
        _ = _services.Store.SaveAsync(instance);
        InstanceStateChanged?.Invoke(instance);
        InstancesChanged?.Invoke();
    }

    private void MarkCrashed(Instance instance, string message)
    {
        instance.Status = InstanceStatus.Crashed;
        instance.LastError = message;
        _services.Logger.Error("Instances", $"'{instance.Name}': {message}");
        InstanceStateChanged?.Invoke(instance);
        InstancesChanged?.Invoke();
    }

    public async Task StopAsync(Instance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        if (instance.Status is InstanceStatus.Stopped || instance.Status is InstanceStatus.Stopping) return;

        instance.Status = InstanceStatus.Stopping;
        InstanceStateChanged?.Invoke(instance);

        var serial = SerialFor(instance);
        // Preferred: ask Android to shut down cleanly through the emulator console so that a
        // quick-boot snapshot is saved. Falls back to terminating the process tree.
        try { await _services.Adb.EmuKillAsync(serial).ConfigureAwait(false); } catch { /* adb may be unavailable */ }
        if (instance.ColdBootOnExit)
        {
            // Cold boot on exit: drop the snapshots so the next Start is a clean boot.
            try
            {
                var snapshots = Path.Combine(_services.Avd.AvdDirectory(instance), "snapshots");
                if (Directory.Exists(snapshots)) Directory.Delete(snapshots, recursive: true);
            }
            catch (Exception ex) { _services.Logger.Warn("Instances", $"Snapshot cleanup failed: {ex.Message}"); }
        }

        var exited = await WaitForProcessExitAsync(instance.Id, TimeSpan.FromSeconds(45)).ConfigureAwait(false);
        if (!exited)
        {
            await _services.Emulators.StopAsync(instance.Id, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            await WaitForProcessExitAsync(instance.Id, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }

        instance.Status = InstanceStatus.Stopped;
        instance.ProcessId = null;
        instance.StartedUtc = null;
        await _services.Store.SaveAsync(instance).ConfigureAwait(false);
        _services.Logger.Info("Instances", $"Instance '{instance.Name}' stopped.");
        InstanceStateChanged?.Invoke(instance);
        InstancesChanged?.Invoke();
    }

    private async Task<bool> WaitForProcessExitAsync(Guid instanceId, TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (!_services.Emulators.IsRunning(instanceId)) return true;
            await Task.Delay(400).ConfigureAwait(false);
        }
        return !_services.Emulators.IsRunning(instanceId);
    }

    public async Task RestartAsync(Instance instance)
    {
        await StopAsync(instance).ConfigureAwait(false);
        await Task.Delay(800).ConfigureAwait(false);
        await StartAsync(instance).ConfigureAwait(false);
    }

    private string UniqueName(string desired, Guid? ignoreId = null)
    {
        var name = string.IsNullOrWhiteSpace(desired) ? "PICXY Device" : desired.Trim();
        if (name.Length > 64) name = name[..64];
        var existing = Instances.Where(i => i.Id != ignoreId).Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!existing.Contains(name)) return name;
        for (var n = 2; n < 1000; n++)
        {
            var candidate = $"{name} {n}";
            if (!existing.Contains(candidate)) return candidate.Length > 64 ? candidate[..64] : candidate;
        }
        return name;
    }

    private readonly Dictionary<Guid, DateTimeOffset> _lastGuestSample = new();
    private readonly Dictionary<Guid, (DateTimeOffset When, long Bytes)> _lastStorageScan = new();

    private async Task PollTelemetryAsync()
    {
        if (_telemetryBusy) return;
        _telemetryBusy = true;
        try
        {
            // Only fully booted devices are sampled. While a device is Starting, the emulator needs
            // every CPU cycle for the guest kernel/service start-up; polling it there was measurably
            // adding to startup lag. The 1.5 s initial delay + 1 s cadence above still keeps a
            // just-booted device's numbers fresh within a second of becoming Running.
            var running = Instances.Where(i => i.ProcessId is not null && i.Status == InstanceStatus.Running).ToList();
            foreach (var instance in running)
            {
                var pid = instance.ProcessId!.Value;
                ProcessMetrics? processMetrics = null;
                try { processMetrics = _services.Monitor.SampleProcess(pid); } catch { }
                if (processMetrics is null)
                {
                    _services.Monitor.Forget(pid);
                    continue;
                }

                var previous = TelemetryFor(instance.Id);
                int? fps = previous.Fps;
                double? frameMs = previous.FrameTimeMs;
                long storage = previous.StorageBytes;

                // Guest FPS is read with "adb shell dumpsys SurfaceFlinger --latency", which runs a
                // shell command inside the guest. Doing that every poll tick (0.5 s) competed with
                // the emulator for CPU and made the Android UI stutter, so it is sampled at most once
                // every 3 s; the host-side CPU/RAM numbers are still refreshed on every tick.
                var now = DateTimeOffset.UtcNow;
                if (instance.Status == InstanceStatus.Running &&
                    (!_lastGuestSample.TryGetValue(instance.Id, out var lastGuest) || now - lastGuest >= TimeSpan.FromSeconds(3)))
                {
                    _lastGuestSample[instance.Id] = now;
                    try
                    {
                        var (guestFps, guestFrame) = await _services.Monitor.SampleGuestFpsAsync(SerialFor(instance)).ConfigureAwait(false);
                        if (guestFps is not null) { fps = guestFps; frameMs = guestFrame; }
                    }
                    catch { /* device may be mid-transition */ }
                }

                // Walking the instance directory (a 4 GB userdata image plus snapshots) is IO the
                // guest also needs; rescan at most once every 15 s.
                if (!_lastStorageScan.TryGetValue(instance.Id, out var lastScan) || now - lastScan.When >= TimeSpan.FromSeconds(15))
                {
                    storage = _services.Monitor.DirectorySize(_services.Paths.InstanceDirectory(instance.Id));
                    _lastStorageScan[instance.Id] = (now, storage);
                }
                else storage = lastScan.Bytes;

                var telemetry = new InstanceTelemetry(
                    instance.Id,
                    pid,
                    processMetrics.CpuPercentOfSystem,
                    processMetrics.WorkingSetBytes,
                    fps,
                    frameMs,
                    storage,
                    DateTimeOffset.UtcNow);
                _telemetry[instance.Id] = telemetry;
                TelemetryUpdated?.Invoke(instance.Id, telemetry);
            }
        }
        catch (Exception ex)
        {
            _services.Logger.Debug("Telemetry", $"Poll failed: {ex.Message}");
        }
        finally { _telemetryBusy = false; }
    }
}
