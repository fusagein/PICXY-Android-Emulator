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

        var version = AndroidCatalog.Find(instance.AndroidVersionId)
            ?? throw new InvalidOperationException($"Unknown Android version '{instance.AndroidVersionId}'.");

        if (!_services.Engine.IsSystemImageInstalled(version.SystemImagePackage))
        {
            var installed = AndroidCatalog.Supported
                .Where(v => _services.Engine.IsSystemImageInstalled(v.SystemImagePackage))
                .Select(v => v.DisplayName)
                .ToList();
            var available = installed.Count == 0
                ? "No system image is installed on this PC."
                : "Installed here: " + string.Join(", ", installed) + ".";
            throw new InvalidOperationException(
                $"'{instance.Name}' is configured for {version.DisplayName}, but that system image is not installed. {available} " +
                $"Press 'Configure' and pick an installed version, or install {version.DisplayName} from Diagnostics (~1.6 GB).");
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

        // Materialise the AVD definition before every start so config changes always apply.
        _services.Avd.Write(instance);
        var serial = SerialFor(instance);

        var result = await _services.Emulators.StartAsync(instance, _services.Engine.EmulatorExecutable).ConfigureAwait(false);
        if (!result.Success)
        {
            instance.Status = InstanceStatus.Crashed;
            instance.LastError = result.Error;
            _services.Logger.Error("Instances", $"Failed to start '{instance.Name}': {result.Error}");
            InstanceStateChanged?.Invoke(instance);
            throw new InvalidOperationException(result.Error ?? "The emulator process could not be started.");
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
                    MarkCrashed(instance, "The emulator process exited before Android finished booting." + EmulatorOutputHint(instance));
                    return;
                }
                var connect = await _services.Adb.ConnectAsync(serial).ConfigureAwait(false);
                if (connect.Combined.Contains("connected", StringComparison.OrdinalIgnoreCase) &&
                    !connect.Combined.Contains("cannot", StringComparison.OrdinalIgnoreCase) &&
                    !connect.Combined.Contains("refused", StringComparison.OrdinalIgnoreCase))
                    break;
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
            }
        }
        catch (Exception ex)
        {
            _services.Logger.Error("Instances", $"Boot wait failed for '{instance.Name}'", ex);
        }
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
            instance.LastError = $"Emulator exited with code {code}. {info.LastOutputLine}";
            instance.ProcessId = null;
        }
        else
        {
            instance.Status = InstanceStatus.Stopped;
            instance.ProcessId = null;
            instance.StartedUtc = null;
        }

        if (info.ExitCode is int exitCode) _services.Logger.Info("Instances", $"'{instance.Name}' process exited with code {exitCode}.");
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

    private async Task PollTelemetryAsync()
    {
        if (_telemetryBusy) return;
        _telemetryBusy = true;
        try
        {
            var running = Instances.Where(i => i.ProcessId is not null && i.Status is InstanceStatus.Running or InstanceStatus.Starting).ToList();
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

                if (instance.Status == InstanceStatus.Running)
                {
                    try
                    {
                        var (guestFps, guestFrame) = await _services.Monitor.SampleGuestFpsAsync(SerialFor(instance)).ConfigureAwait(false);
                        if (guestFps is not null) { fps = guestFps; frameMs = guestFrame; }
                    }
                    catch { /* device may be mid-transition */ }
                }
                storage = _services.Monitor.DirectorySize(_services.Paths.InstanceDirectory(instance.Id));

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
