using PICXY.Core.Models;
using PICXY.Core.Storage;
using PICXY.EmulatorManager;
using Xunit;

namespace PICXY.Core.Tests;

public sealed class TempRoot : IDisposable
{
    public string Path { get; }

    public TempRoot()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "picxy-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true); } catch { /* best effort */ }
    }
}

public class InstanceStoreTests
{
    [Fact]
    public async Task Save_then_load_roundtrip_preserves_all_settings()
    {
        using var temp = new TempRoot();
        var paths = PicxyPaths.Default(temp.Path);
        paths.EnsureCreated();
        var store = new JsonInstanceStore(paths);

        var instance = new Instance
        {
            Name = "Roundtrip",
            AndroidVersionId = "android-15",
            CpuCores = 6,
            RamMegabytes = 6144,
            Width = 1920,
            Height = 1080,
            Dpi = 320,
            RefreshRate = 120,
            GpuMode = GpuMode.AngleIndirect,
            FpsLimit = 120,
            AdbPort = 5557
        };
        await store.SaveAsync(instance);

        var loaded = await store.FindAsync(instance.Id);
        Assert.NotNull(loaded);
        Assert.Equal(instance.Name, loaded!.Name);
        Assert.Equal("android-15", loaded.AndroidVersionId);
        Assert.Equal(6, loaded.CpuCores);
        Assert.Equal(GpuMode.AngleIndirect, loaded.GpuMode);
        Assert.Equal(5557, loaded.AdbPort);
    }

    [Fact]
    public async Task LoadAll_returns_instances_ordered_by_recency()
    {
        using var temp = new TempRoot();
        var paths = PicxyPaths.Default(temp.Path);
        paths.EnsureCreated();
        var store = new JsonInstanceStore(paths);

        var older = new Instance { Name = "Older", LastLaunchedUtc = DateTimeOffset.UtcNow.AddDays(-2) };
        var newer = new Instance { Name = "Newer", LastLaunchedUtc = DateTimeOffset.UtcNow };
        await store.SaveAsync(older);
        await store.SaveAsync(newer);

        var all = await store.LoadAllAsync();
        Assert.Equal(2, all.Count);
        Assert.Equal("Newer", all[0].Name);
    }

    [Fact]
    public async Task Corrupt_device_file_is_quarantined_and_does_not_break_loading()
    {
        using var temp = new TempRoot();
        var paths = PicxyPaths.Default(temp.Path);
        paths.EnsureCreated();
        var store = new JsonInstanceStore(paths);

        var good = new Instance { Name = "Good" };
        await store.SaveAsync(good);

        var corruptDir = Path.Combine(paths.InstancesRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(corruptDir);
        await File.WriteAllTextAsync(Path.Combine(corruptDir, "device.json"), "{ this is not json");

        var all = await store.LoadAllAsync();
        Assert.Single(all);
        Assert.Equal("Good", all[0].Name);
        Assert.NotEmpty(Directory.GetFiles(corruptDir, "device.corrupt.*.json"));
    }

    [Fact]
    public async Task Delete_removes_the_device_record()
    {
        using var temp = new TempRoot();
        var paths = PicxyPaths.Default(temp.Path);
        paths.EnsureCreated();
        var store = new JsonInstanceStore(paths);
        var instance = new Instance { Name = "ToDelete" };
        await store.SaveAsync(instance);

        await store.DeleteAsync(instance.Id);

        Assert.Null(await store.FindAsync(instance.Id));
    }

    [Fact]
    public async Task Settings_store_rejects_invalid_values()
    {
        using var temp = new TempRoot();
        var paths = PicxyPaths.Default(temp.Path);
        var store = new JsonSettingsStore(paths);
        var settings = new AppSettings { TelemetryPollIntervalMs = 1 };

        await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(settings));
    }

    [Fact]
    public async Task Settings_store_roundtrips_valid_values()
    {
        using var temp = new TempRoot();
        var paths = PicxyPaths.Default(temp.Path);
        var store = new JsonSettingsStore(paths);
        var settings = new AppSettings { DefaultFpsLimit = 120, EnableVsync = false, UpdateChannel = "beta" };

        await store.SaveAsync(settings);
        var loaded = await store.LoadAsync();

        Assert.Equal(120, loaded.DefaultFpsLimit);
        Assert.False(loaded.EnableVsync);
        Assert.Equal("beta", loaded.UpdateChannel);
    }
}

public class InstanceExporterTests
{
    [Fact]
    public async Task Export_then_import_produces_a_valid_device_with_new_id()
    {
        using var temp = new TempRoot();
        var source = new Instance { Name = "Portable Device", CpuCores = 2, RamMegabytes = 2048, AdbPort = 5561 };
        var file = Path.Combine(temp.Path, "device.picxydevice");

        await InstanceExporter.ExportAsync(source, file);
        var imported = await InstanceExporter.ImportAsync(file);

        Assert.NotEqual(source.Id, imported.Id);
        Assert.Equal("Portable Device", imported.Name);
        Assert.Equal(2, imported.CpuCores);
        Assert.Equal(InstanceStatus.Stopped, imported.Status);
        Assert.Empty(imported.Validate());
    }

    [Fact]
    public async Task Import_rejects_a_non_archive_file()
    {
        using var temp = new TempRoot();
        var file = Path.Combine(temp.Path, "not-an-archive.picxydevice");
        await File.WriteAllTextAsync(file, "hello");

        await Assert.ThrowsAnyAsync<Exception>(() => InstanceExporter.ImportAsync(file));
    }

    [Fact]
    public async Task Import_validates_the_restored_device()
    {
        using var temp = new TempRoot();
        var invalid = new Instance { Name = "Bad", CpuCores = 99 };
        var file = Path.Combine(temp.Path, "bad.picxydevice");
        await InstanceExporter.ExportAsync(invalid, file);

        await Assert.ThrowsAsync<InvalidDataException>(() => InstanceExporter.ImportAsync(file));
    }
}

public class AvdConfigWriterTests
{
    private static (AvdConfigWriter Writer, Instance Instance, TempRoot Root) Setup()
    {
        var temp = new TempRoot();
        var writer = new AvdConfigWriter(
            Path.Combine(temp.Path, "engine"),
            Path.Combine(temp.Path, "instances", "avd"),
            Path.Combine(temp.Path, "instances"));
        return (writer, new Instance { Name = "AVD Test", AndroidVersionId = "android-14" }, temp);
    }

    [Fact]
    public void Write_creates_ini_and_config_files()
    {
        var (writer, instance, temp) = Setup();
        using var _ = temp;

        writer.Write(instance);

        Assert.True(File.Exists(writer.AvdIniFile(instance)));
        Assert.True(File.Exists(Path.Combine(writer.AvdDirectory(instance), "config.ini")));
    }

    [Fact]
    public void Config_contains_the_configured_hardware()
    {
        var (writer, instance, temp) = Setup();
        using var _ = temp;
        instance.CpuCores = 6;
        instance.RamMegabytes = 6144;
        instance.Width = 1920;
        instance.Height = 1080;
        instance.Dpi = 320;
        instance.InternalStorageMegabytes = 16384;
        instance.GpuMode = GpuMode.SwiftShader;

        writer.Write(instance);
        var config = File.ReadAllText(Path.Combine(writer.AvdDirectory(instance), "config.ini"));

        Assert.Contains("hw.cpu.ncore=6", config);
        Assert.Contains("hw.ramSize=6144", config);
        Assert.Contains("hw.lcd.width=1920", config);
        Assert.Contains("hw.lcd.height=1080", config);
        Assert.Contains("hw.lcd.density=320", config);
        Assert.Contains("disk.dataPartition.size=16384M", config);
        // Emulator 37.x: the SwiftShader renderer is called "swiftshader" (swiftshader_indirect was removed).
        Assert.Contains("hw.gpu.mode=swiftshader", config);
        Assert.Contains("image.sysdir.1=system-images/android-34/google_apis/x86_64/", config);
        Assert.Contains("abi.type=x86_64", config);
    }

    [Fact]
    public void Ini_points_at_the_instance_avd_directory()
    {
        var (writer, instance, temp) = Setup();
        using var _ = temp;

        writer.Write(instance);
        var ini = File.ReadAllText(writer.AvdIniFile(instance));

        Assert.Contains("path=" + writer.AvdDirectory(instance), ini);
        // The AVD ini `target` is the API level (android-34 for Android 14), not the catalogue id.
        Assert.Contains("target=android-34", ini);
        Assert.DoesNotContain("target=android-14", ini);
    }

    [Fact]
    public void Quick_boot_settings_map_to_fastboot_keys()
    {
        var (writer, instance, temp) = Setup();
        using var _ = temp;

        instance.QuickBoot = false;
        writer.Write(instance);
        var config = File.ReadAllText(Path.Combine(writer.AvdDirectory(instance), "config.ini"));
        Assert.Contains("fastboot.forceColdBoot=yes", config);
        Assert.Contains("fastboot.forceFastBoot=no", config);

        instance.QuickBoot = true;
        writer.Write(instance);
        config = File.ReadAllText(Path.Combine(writer.AvdDirectory(instance), "config.ini"));
        Assert.Contains("fastboot.forceColdBoot=no", config);
        Assert.Contains("fastboot.forceFastBoot=yes", config);
    }

    [Fact]
    public void Each_instance_gets_its_own_avd_directory()
    {
        var (writer, a, temp) = Setup();
        using var _ = temp;
        var b = new Instance { Name = "Second" };

        writer.Write(a);
        writer.Write(b);

        Assert.NotEqual(writer.AvdDirectory(a), writer.AvdDirectory(b));
        Assert.NotEqual(AvdConfigWriter.AvdName(a), AvdConfigWriter.AvdName(b));
    }

    [Fact]
    public void Unknown_android_version_throws()
    {
        var (writer, instance, temp) = Setup();
        using var _ = temp;
        instance.AndroidVersionId = "android-99";
        Assert.Throws<InvalidOperationException>(() => writer.Write(instance));
    }

    [Fact]
    public void ListSnapshots_returns_named_snapshots_but_not_default_boot()
    {
        var (writer, instance, temp) = Setup();
        using var _ = temp;
        writer.Write(instance);

        var snapshots = Path.Combine(writer.AvdDirectory(instance), "snapshots");
        Directory.CreateDirectory(Path.Combine(snapshots, "default_boot"));
        File.WriteAllText(Path.Combine(snapshots, "default_boot", "snapshot.pb"), "x");
        Directory.CreateDirectory(Path.Combine(snapshots, "before-update"));
        File.WriteAllText(Path.Combine(snapshots, "before-update", "snapshot.pb"), "x");
        Directory.CreateDirectory(Path.Combine(snapshots, "incomplete"));

        var list = writer.ListSnapshots(instance);
        Assert.Single(list);
        Assert.Equal("before-update", list[0]);
    }
}

public class EmulatorArgumentTests
{
    private static EmulatorProcessManager Manager(string root = "/tmp/picxy-args")
    {
        Directory.CreateDirectory(root);
        var paths = PicxyPaths.Default(root);
        return new EmulatorProcessManager(paths.EngineRoot, new NullLogger());
    }

    private sealed class NullLogger : PICXY.Core.Abstractions.IAppLogger
    {
        public string LogDirectory => "/tmp";
        public void Write(PICXY.Core.Abstractions.LogLevel level, string category, string message, Exception? exception = null) { }
        public void Info(string category, string message) { }
        public void Warn(string category, string message) { }
        public void Error(string category, string message, Exception? ex = null) { }
        public void Debug(string category, string message) { }
    }

    [Fact]
    public void AvdHome_defaults_to_engine_avd_and_accepts_the_instances_avd_root()
    {
        using var defaulted = Manager();
        Assert.Equal(Path.Combine("/tmp/picxy-args", "engine", "avd"), defaulted.AvdHome);

        var paths = PicxyPaths.Default(Path.Combine(Path.GetTempPath(), "picxy-avdhome-" + Guid.NewGuid().ToString("N")));
        using var custom = new EmulatorProcessManager(paths.EngineRoot, new NullLogger(), paths.AvdRoot);
        Assert.Equal(paths.AvdRoot, custom.AvdHome);
    }

    [Fact]
    public void Avd_ini_written_by_the_writer_lives_in_the_folder_the_emulator_is_pointed_at()
    {
        var root = Path.Combine(Path.GetTempPath(), "picxy-avd-match-" + Guid.NewGuid().ToString("N"));
        var paths = PicxyPaths.Default(root);
        paths.EnsureCreated();
        var writer = new AvdConfigWriter(paths.EngineRoot, paths.AvdRoot, paths.InstancesRoot);
        using var manager = new EmulatorProcessManager(paths.EngineRoot, new NullLogger(), paths.AvdRoot);

        var instance = new Instance { AndroidVersionId = "android-14" };
        writer.Write(instance);

        var ini = writer.AvdIniFile(instance);
        Assert.True(File.Exists(ini));
        // The emulator resolves "-avd <name>" from ANDROID_AVD_HOME (manager.AvdHome), so the .ini
        // must sit directly in that folder - this was the bug that stopped every boot.
        Assert.Equal(Path.GetFullPath(manager.AvdHome), Path.GetFullPath(Path.GetDirectoryName(ini)!));
        Assert.Contains("path=" + writer.AvdDirectory(instance), File.ReadAllText(ini));
        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public void Arguments_include_avd_memory_cores_port_and_gpu()
    {
        using var manager = Manager();
        var instance = new Instance { CpuCores = 3, RamMegabytes = 3072, AdbPort = 5555, GpuMode = GpuMode.Host };
        var args = manager.BuildArguments(instance);

        Assert.Contains("-avd", args);
        Assert.Contains(AvdConfigWriter.AvdName(instance), args);
        Assert.Equal("3072", args[args.IndexOf("-memory") + 1]);
        Assert.Equal("3", args[args.IndexOf("-cores") + 1]);
        Assert.Equal("5554", args[args.IndexOf("-port") + 1]);
        Assert.Equal("host", args[args.IndexOf("-gpu") + 1]);
        Assert.Equal("on", args[args.IndexOf("-accel") + 1]);
    }

    [Fact]
    public void Software_acceleration_and_no_snapshot_are_honoured()
    {
        using var manager = Manager("/tmp/picxy-args2");
        var instance = new Instance { UseHardwareAcceleration = false, QuickBoot = false };
        var args = manager.BuildArguments(instance);

        Assert.Equal("off", args[args.IndexOf("-accel") + 1]);
        Assert.Contains("-no-snapshot", args);
    }

    [Fact]
    public void Headless_and_audio_and_wifi_toggles_map_to_flags()
    {
        using var manager = Manager("/tmp/picxy-args3");
        var instance = new Instance { HeadlessStart = true, EnableAudio = false, EnableWifi = false };
        var args = manager.BuildArguments(instance);

        Assert.Contains("-no-window", args);
        Assert.Contains("-no-audio", args);
        Assert.Contains("-feature", args);
        Assert.Contains("-Wifi", args);
    }

    [Fact]
    public void Fresh_device_does_not_ask_for_a_snapshot_that_does_not_exist_and_disables_metrics()
    {
        // A fresh AVD has no default_boot snapshot: asking for it logged
        // "Device 'cache' does not have the requested snapshot 'default_boot'" and
        // "The emulator hardware cannot load snapshot" on the very first start. A missing snapshot is
        // detected from the AVD definition, so the start passes -no-snapshot-load (cold boot) and
        // keeps save-on-exit: the second start then quick boots.
        using var manager = Manager("/tmp/picxy-args6");
        var instance = new Instance { QuickBoot = true, ColdBootOnExit = false };
        var args = manager.BuildArguments(instance);

        Assert.Contains("-no-snapshot-load", args);
        Assert.DoesNotContain("-no-snapshot-save", args);
        Assert.DoesNotContain("-no-snapshot", args);
        Assert.DoesNotContain("-snapshot", args);
        Assert.Contains("-no-metrics", args);
        Assert.Contains("-no-nested-warnings", args);
    }

    [Fact]
    public void Default_start_loads_the_snapshot_once_it_exists()
    {
        var root = Path.Combine(Path.GetTempPath(), "picxy-snap-" + Guid.NewGuid().ToString("N"));
        var paths = PicxyPaths.Default(root);
        paths.EnsureCreated();
        var writer = new AvdConfigWriter(paths.EngineRoot, paths.AvdRoot, paths.InstancesRoot);
        using var manager = new EmulatorProcessManager(paths.EngineRoot, new NullLogger(), paths.AvdRoot);

        var instance = new Instance { AndroidVersionId = "android-14", QuickBoot = true };
        writer.Write(instance);
        Assert.False(manager.DefaultBootSnapshotExists(instance));

        var snapDir = Path.Combine(writer.AvdDirectory(instance), "snapshots", "default_boot");
        Directory.CreateDirectory(snapDir);
        File.WriteAllBytes(Path.Combine(snapDir, "snapshot.pb"), [1, 2, 3]);
        Assert.True(manager.DefaultBootSnapshotExists(instance));

        var args = manager.BuildArguments(instance);
        Assert.DoesNotContain("-no-snapshot-load", args);
        Assert.DoesNotContain("-snapshot", args);   // the launcher picks default_boot itself

        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public void Cold_boot_on_exit_disables_snapshots_entirely()
    {
        using var manager = Manager("/tmp/picxy-args7");
        var instance = new Instance { QuickBoot = true, ColdBootOnExit = true };
        var args = manager.BuildArguments(instance);
        Assert.Contains("-no-snapshot", args);
        Assert.DoesNotContain("-no-snapshot-save", args);
    }

    [Fact]
    public void Avd_writer_creates_the_quickboot_choice_ini_the_launcher_reads()
    {
        var root = Path.Combine(Path.GetTempPath(), "picxy-qbc-" + Guid.NewGuid().ToString("N"));
        var paths = PicxyPaths.Default(root);
        paths.EnsureCreated();
        var writer = new AvdConfigWriter(paths.EngineRoot, paths.AvdRoot, paths.InstancesRoot);

        var quick = new Instance { AndroidVersionId = "android-14", QuickBoot = true };
        writer.Write(quick);
        var choice = Path.Combine(writer.AvdDirectory(quick), "quickbootChoice.ini");
        Assert.True(File.Exists(choice));
        Assert.Contains("saveOnExit=true", File.ReadAllText(choice));
        Assert.DoesNotContain("[General]", File.ReadAllText(choice));

        var cold = new Instance { AndroidVersionId = "android-14", QuickBoot = false };
        writer.Write(cold);
        var coldChoice = Path.Combine(writer.AvdDirectory(cold), "quickbootChoice.ini");
        Assert.Contains("saveOnExit=false", File.ReadAllText(coldChoice));

        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public void Emulator_ui_settings_disable_the_compatibility_warning_in_the_ini_file()
    {
        // The emulator's QSettings key for the modal "Compatibility Warnings" box is
        // showCompatibilityWarning_<avd-name>; false hides it. Verified against the AOSP emulator
        // sources (emulator-qt-window.cpp displayCheckWarnings / qt-settings.h).
        var root = Path.Combine(Path.GetTempPath(), "picxy-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var conf = Path.Combine(root, "Android Open Source Project", "Emulator.conf");

        var first = EmulatorUiSettings.Suppress("picxy_test", logger: null, configRoot: root);
        Assert.True(first > 0);
        var text = File.ReadAllText(conf);
        Assert.Contains("showCompatibilityWarning_picxy_test=false", text);
        Assert.Contains("showGpuWarning=false", text);
        Assert.Contains("showNestedWarning=false", text);
        Assert.Contains("[General]", text);

        // Second call is a no-op: the values are already there.
        var second = EmulatorUiSettings.Suppress("picxy_test", logger: null, configRoot: root);
        Assert.Equal(0, second);

        // Another AVD adds its own per-AVD key without duplicating the global ones.
        EmulatorUiSettings.Suppress("picxy_other", logger: null, configRoot: root);
        var after = File.ReadAllLines(conf);
        Assert.Equal(1, after.Count(l => l.Trim() == "showCompatibilityWarning_picxy_test=false"));
        Assert.Equal(1, after.Count(l => l.Trim() == "showGpuWarning=false"));
        Assert.Contains("showCompatibilityWarning_picxy_other=false", after);

        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public void Snapshot_load_requests_the_default_boot_snapshot()
    {
        using var manager = Manager("/tmp/picxy-args4");
        var instance = new Instance { QuickBoot = true };
        var args = manager.BuildArguments(instance, forSnapshotLoad: true);

        Assert.Equal("default_boot", args[args.IndexOf("-snapshot") + 1]);
    }

    [Fact]
    public async Task Start_fails_cleanly_when_the_binary_is_missing()
    {
        using var manager = Manager("/tmp/picxy-args5");
        var result = await manager.StartAsync(new Instance(), "/definitely/not/here/emulator.exe");

        Assert.False(result.Success);
        Assert.Contains("not found", result.Error, StringComparison.OrdinalIgnoreCase);
    }
}
