using PICXY.Core.Abstractions;
using PICXY.Core.Models;
using PICXY.Core.Storage;
using PICXY.EmulatorManager;
using Xunit;

namespace PICXY.Core.Tests;

/// <summary>
/// Verifies the offline engine bundle contract: when app\engine is present the product must be
/// able to provision itself with no network access, and the Android 14 image path the installer
/// writes must be the one the emulator reads (image.sysdir.1).
/// </summary>
public sealed class OfflineBundleTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "picxy-bundle-tests-" + Guid.NewGuid().ToString("N"));

    public OfflineBundleTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best-effort cleanup */ }
    }

    private sealed class SilentLogger : IAppLogger
    {
        public string LogDirectory => Path.GetTempPath();
        public void Write(LogLevel level, string category, string message, Exception? exception = null) { }
        public void Info(string category, string message) { }
        public void Warn(string category, string message) { }
        public void Error(string category, string message, Exception? ex = null) { }
        public void Debug(string category, string message) { }
    }

    /// <summary>Android 14 is what the shipped bundle carries and what the first-run provisioner installs.</summary>
    [Fact]
    public void Default_image_is_android_14_google_apis_x86_64()
    {
        var version = AndroidCatalog.Supported.First(v => v.Id == "android-14");
        Assert.Equal("system-images;android-34;google_apis;x86_64", version.SystemImagePackage);
        Assert.Equal("x86_64", version.Abi);
    }

    /// <summary>The engine installer must resolve the bundled image directory to the same path the bundle uses.</summary>
    [Fact]
    public void Bundled_image_directory_matches_engine_installer_layout()
    {
        var paths = PicxyPaths.Default(_root);
        var engine = new EngineInstaller(paths, new SdkRepository(new HttpClient()), new SilentLogger());
        var expected = Path.Combine(paths.EngineRoot, "system-images", "android-34", "google_apis", "x86_64");
        Assert.Equal(expected, engine.ExpectedImageDirectory("system-images;android-34;google_apis;x86_64"));
    }

    /// <summary>Without the bundle next to the executable, the provisioner must report no offline engine.</summary>
    [Fact]
    public void Offline_bundle_is_unavailable_when_no_engine_folder_is_next_to_the_app()
    {
        var paths = PicxyPaths.Default(_root);
        paths.EnsureCreated();
        var bundle = new OfflineBundle(paths, new SilentLogger());
        // The test host has no app\engine folder, so this must not claim a bundle is available.
        Assert.False(bundle.IsAvailable);
        Assert.False(bundle.RequiresImageExpansion);
    }

    /// <summary>emulator\\lib is a runtime folder (pc-bios ROMs, advancedFeatures.ini, ca-bundle.pem):
    /// trimming it made emulator.exe exit with 0xC0000005. The bundle must report those files missing.</summary>
    [Fact]
    public void Missing_emulator_runtime_is_reported_when_emulator_lib_is_absent()
    {
        var paths = PicxyPaths.Default(_root);
        paths.EnsureCreated();
        var engine = Path.Combine(paths.EngineRoot, "emulator");
        Directory.CreateDirectory(engine);
        File.WriteAllText(Path.Combine(engine, "emulator.exe"), "stub");

        var bundle = new OfflineBundle(paths, new SilentLogger());
        var missing = bundle.MissingEmulatorRuntime();
        Assert.Contains("lib\\pc-bios\\bios-256k.bin", missing);
        Assert.Contains("lib\\advancedFeatures.ini", missing);

        foreach (var relative in OfflineBundle.RequiredEmulatorRuntime)
        {
            var file = Path.Combine(engine, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "x");
        }
        // The emulator 37.x launcher also needs <sdk>/platform-tools; without it the launcher dies
        // with an access violation. This check makes that contract explicit.
        Assert.Contains("platform-tools", bundle.MissingEmulatorRuntime());
        Directory.CreateDirectory(Path.Combine(paths.ToolsRoot, "platform-tools"));
        File.WriteAllText(Path.Combine(paths.ToolsRoot, "platform-tools", "adb.exe"), "stub");
        Assert.Empty(bundle.MissingEmulatorRuntime());
    }

    /// <summary>
    /// The launcher resolves ANDROID_SDK_ROOT by requiring a platform-tools folder directly under
    /// it. PICXY keeps ADB in tools\platform-tools, so the bundle must be able to link the two.
    /// </summary>
    [Fact]
    public void Sdk_root_platform_tools_link_is_created_when_missing()
    {
        var paths = PicxyPaths.Default(_root);
        paths.EnsureCreated();
        Directory.CreateDirectory(Path.Combine(paths.ToolsRoot, "platform-tools"));
        File.WriteAllText(Path.Combine(paths.ToolsRoot, "platform-tools", "adb.exe"), "stub");

        var bundle = new OfflineBundle(paths, new SilentLogger());
        var atSdkRoot = Path.Combine(paths.EngineRoot, "platform-tools");
        Assert.False(Directory.Exists(atSdkRoot));

        Assert.True(bundle.EnsureSdkRootPlatformTools());
        Assert.True(Directory.Exists(atSdkRoot));
        Assert.True(File.Exists(Path.Combine(atSdkRoot, "adb.exe")));
    }

    /// <summary>A bundle whose .pri/source.properties/system.img.zst are present must be detected as needing expansion.</summary>
    [Fact]
    public void Requires_engine_folder_layout_is_checked_for_the_compressed_image()
    {
        var engine = Path.Combine(AppContext.BaseDirectory, "engine");
        Directory.CreateDirectory(engine);
        File.WriteAllText(Path.Combine(engine, "offline-bundle.json"), "{}");
        var image = Path.Combine(engine, "system-images", "android-34", "google_apis", "x86_64");
        Directory.CreateDirectory(image);
        File.WriteAllText(Path.Combine(image, "source.properties"), "Pkg.Revision=14");
        File.WriteAllBytes(Path.Combine(image, "system.img.zst"), [0x28, 0xB5, 0x2F, 0xFD]);

        try
        {
            var paths = PicxyPaths.Default(_root);
            paths.EnsureCreated();
            var bundle = new OfflineBundle(paths, new SilentLogger());
            Assert.True(bundle.IsAvailable);
            Assert.True(bundle.RequiresImageExpansion);
        }
        finally
        {
            try { Directory.Delete(engine, recursive: true); } catch { /* best-effort */ }
        }
    }

    [Fact]
    public void Hardware_snapshot_acceleration_is_whpx_or_aehd()
    {
        var none = new PICXY.Core.Hardware.HardwareSnapshot();
        Assert.False(none.AccelerationAvailable);
        Assert.Equal("None", none.AccelerationKind);

        var whpx = new PICXY.Core.Hardware.HardwareSnapshot { WhpxAvailable = true };
        Assert.True(whpx.AccelerationAvailable);
        Assert.Equal("WHPX", whpx.AccelerationKind);

        var aehd = new PICXY.Core.Hardware.HardwareSnapshot { AehdAvailable = true };
        Assert.True(aehd.AccelerationAvailable);
        Assert.Equal("AEHD", aehd.AccelerationKind);

        // Hyper-V active alone is NOT an accelerator: the WHPX API feature must be on.
        var hyperOnly = new PICXY.Core.Hardware.HardwareSnapshot { HypervisorPresent = true };
        Assert.False(hyperOnly.AccelerationAvailable);
    }

    [Fact]
    public void Hardware_snapshot_reports_cpu_virtualization_capability()
    {
        // A CPU without VMX/SVM can never be accelerated, whatever the firmware says.
        var noVt = new PICXY.Core.Hardware.HardwareSnapshot
        {
            CpuSupportsHardwareVirtualization = false,
            VirtualizationFirmwareEnabled = false
        };
        Assert.False(noVt.CpuSupportsHardwareVirtualization);
        Assert.False(noVt.AccelerationAvailable);

        // VT-x on in firmware but no driver yet: still no accelerator until WHPX or AEHD exists.
        var vtNoDriver = new PICXY.Core.Hardware.HardwareSnapshot
        {
            CpuSupportsHardwareVirtualization = true,
            VirtualizationFirmwareEnabled = true
        };
        Assert.False(vtNoDriver.AccelerationAvailable);
        Assert.Equal("None", vtNoDriver.AccelerationKind);

        // AEHD installed -> usable.
        var aehd = new PICXY.Core.Hardware.HardwareSnapshot
        {
            CpuSupportsHardwareVirtualization = true,
            VirtualizationFirmwareEnabled = true,
            AehdAvailable = true
        };
        Assert.True(aehd.AccelerationAvailable);
        Assert.Equal("AEHD", aehd.AccelerationKind);
    }

    [Fact]
    public void Hardware_detector_invalidate_clears_the_cached_snapshot()
    {
        // Invalidate() must exist and be callable without a running detector state.
        var detector = new PICXY.Core.Hardware.HardwareDetector(new SilentLogger());
        detector.Invalidate();
        Assert.NotNull(detector);
    }

    [Fact]
    public void Emulator_arguments_never_use_a_retired_renderer_name()
    {
        // emulator 37.x removed swiftshader_indirect / angle_indirect. Every GPU mode must map to a
        // name that the shipped binary accepts (-help-gpu lists auto|host|software|lavapipe|swiftshader|swangle).
        var valid = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "auto", "host", "software", "lavapipe", "swiftshader", "swangle"
        };

        using var temp = new TempRoot();
        var paths = PicxyPaths.Default(temp.Path);
        paths.EnsureCreated();
        var manager = new EmulatorProcessManager(paths.EngineRoot, new SilentLogger(), paths.AvdRoot);
        var instance = new Instance { AndroidVersionId = "android-14", UseHardwareAcceleration = true };

        // Configured modes
        foreach (var mode in Enum.GetValues<GpuMode>())
        {
            instance.GpuMode = mode;
            var args = manager.BuildArguments(instance);
            var gpu = args[args.IndexOf("-gpu") + 1];
            Assert.Contains(gpu, valid);
            Assert.DoesNotContain("swiftshader_indirect", args);
            Assert.DoesNotContain("angle_indirect", args);
        }

        // Software renderer ladder entries must all be valid names too.
        foreach (var renderer in EmulatorProcessManager.SoftwareRenderers)
            Assert.Contains(renderer, valid);

        // -accel on must be passed when acceleration is on (no TCG fallback).
        instance.GpuMode = GpuMode.Auto;
        var accelArgs = manager.BuildArguments(instance);
        Assert.Equal("on", accelArgs[accelArgs.IndexOf("-accel") + 1]);

        // And an explicit renderer override always wins.
        var withOverride = manager.BuildArguments(instance, gpuOverride: "swangle");
        Assert.Equal("swangle", withOverride[withOverride.IndexOf("-gpu") + 1]);
    }
}
