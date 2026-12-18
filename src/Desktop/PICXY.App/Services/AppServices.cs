using PICXY.ADB;
using PICXY.Core.Abstractions;
using PICXY.Core.Hardware;
using PICXY.Core.Models;
using PICXY.Core.Storage;
using PICXY.EmulatorManager;
using PICXY.Monitoring;

namespace PICXY.App.Services;

/// <summary>
/// Composition root: one instance owns the paths, the logger, the stores, the hardware detector,
/// the emulator engine wrapper, the ADB client and the telemetry sampler. Created once in App.OnLaunched.
/// </summary>
public sealed class AppServices : IDisposable
{
    public PicxyPaths Paths { get; }
    public FileLogger Logger { get; }
    public IInstanceStore Store { get; }
    public ISettingsStore SettingsStore { get; }
    public AppSettings Settings { get; private set; }
    public HardwareDetector Hardware { get; }
    public SdkRepository Repository { get; }
    public EngineInstaller Engine { get; }
    public AvdConfigWriter Avd { get; }
    public EmulatorProcessManager Emulators { get; }
    public AdbClient Adb { get; }
    public PerformanceMonitor Monitor { get; }
    public InstanceService Instances { get; }
    public FirstRunProvisioner Provisioner { get; }
    public OfflineBundle Bundle { get; }
    public AcceleratorInstaller Accelerator { get; }
    public CrashReportReader Crashes { get; } = new();

    /// <summary>Hardware probe result, loaded lazily once and shared by the whole app.</summary>
    public HardwareSnapshot? HostHardware { get; private set; }

    public AppServices()
    {
        Paths = PicxyPaths.Default();
        Paths.EnsureCreated();

        // Settings are read before the logger so that log rotation limits come from user settings.
        var bootstrapStore = new JsonSettingsStore(Paths);
        Settings = bootstrapStore.LoadAsync().GetAwaiter().GetResult();

        Logger = new FileLogger(Paths, Settings.MaxLogFileMegabytes, Settings.MaxLogFiles);
        SettingsStore = bootstrapStore;
        Store = new JsonInstanceStore(Paths);
        Hardware = new HardwareDetector(Logger);
        Repository = new SdkRepository(new HttpClient { Timeout = TimeSpan.FromSeconds(30) });
        Engine = new EngineInstaller(Paths, Repository, Logger);
        Avd = new AvdConfigWriter(Paths.EngineRoot, Paths.AvdRoot, Paths.InstancesRoot);
        Emulators = new EmulatorProcessManager(Paths.EngineRoot, Logger, Paths.AvdRoot);
        Adb = new AdbClient(string.IsNullOrWhiteSpace(Settings.CustomAdbPath) ? Engine.AdbExecutable : Settings.CustomAdbPath!);
        Monitor = new PerformanceMonitor(Adb);
        Instances = new InstanceService(this);
        Bundle = new OfflineBundle(Paths, Logger);
        Accelerator = new AcceleratorInstaller(Paths, Logger, Bundle.BundleRoot);
        Provisioner = new FirstRunProvisioner(this);

        Emulators.ProcessExited += info => Instances.HandleProcessExit(info);
        Emulators.OutputReceived += (id, line) => Logger.Debug("EngineOutput", $"[{id:N}] {line}");

        Logger.Info("App", $"PICXY Android Emulator {typeof(AppServices).Assembly.GetName().Version} starting. Root: {Paths.Root}");
    }

    public async Task<HardwareSnapshot> DetectHardwareAsync()
    {
        HostHardware ??= await Hardware.DetectAsync().ConfigureAwait(false);
        return HostHardware;
    }

    /// <summary>
    /// Re-reads the hardware state from scratch (driver installed, Windows feature enabled, reboot).
    /// The snapshot is cached for the whole session, so without a refresh the app kept reporting
    /// "no CPU accelerator" after AEHD had been installed and was already running.
    /// </summary>
    public async Task<HardwareSnapshot> RefreshHardwareAsync()
    {
        Hardware.Invalidate();
        HostHardware = await Hardware.DetectAsync().ConfigureAwait(false);
        return HostHardware;
    }

    public void Dispose()
    {
        try { Emulators.Dispose(); } catch { }
        try { Logger.Dispose(); } catch { }
    }

    public async Task SaveSettingsAsync()
    {
        var errors = Settings.Validate().ToList();
        if (errors.Count > 0) throw new InvalidDataException(string.Join(" ", errors));
        await SettingsStore.SaveAsync(Settings).ConfigureAwait(false);
        Logger.Info("Settings", "Settings saved.");
    }
}
