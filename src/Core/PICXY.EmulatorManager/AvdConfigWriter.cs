using System.Globalization;
using System.Text;
using PICXY.Core.Models;

namespace PICXY.EmulatorManager;

/// <summary>
/// Writes the Android Virtual Device (AVD) definition consumed by the official Android Emulator.
/// Each PICXY instance owns a self-contained AVD directory (<c>instances/{id}/device.avd</c>) and an
/// AVD ini file declared in <c>instances/avd/PICXY_{id}.ini</c>; nothing is shared between instances,
/// so storage, snapshots and settings stay independent.
/// </summary>
public sealed class AvdConfigWriter
{
    private readonly string _engineRoot;   // used as ANDROID_SDK_ROOT: contains emulator/ and system-images/
    private readonly string _avdHome;      // used as ANDROID_AVD_HOME
    private readonly string _instancesRoot;

    public AvdConfigWriter(string engineRoot, string avdHome, string instancesRoot)
    {
        _engineRoot = engineRoot;
        _avdHome = avdHome;
        _instancesRoot = instancesRoot;
    }

    public static string AvdName(Instance instance) => $"picxy_{instance.Id:N}";

    public string AvdRootDirectory(Instance instance) => Path.Combine(_instancesRoot, instance.Id.ToString("N"));

    public string AvdDirectory(Instance instance) => Path.Combine(AvdRootDirectory(instance), "device.avd");

    public string AvdIniFile(Instance instance) => Path.Combine(_avdHome, AvdName(instance) + ".ini");

    /// <summary>Creates or refreshes the AVD definition from the instance settings. Existing user data is preserved.</summary>
    public void Write(Instance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var version = AndroidCatalog.Find(instance.AndroidVersionId)
            ?? throw new InvalidOperationException($"Unknown Android version '{instance.AndroidVersionId}'.");

        var avdDir = AvdDirectory(instance);
        Directory.CreateDirectory(avdDir);
        Directory.CreateDirectory(_avdHome);
        Directory.CreateDirectory(AvdRootDirectory(instance));

        // The .ini values follow the AVD contract used by avdmanager: `target` is the target name
        // with the API level - "android-34" for Android 14, NOT "android-14" (which reads as API 14,
        // i.e. Android 4.0, and made the emulator reject the boot configuration).
        var ini = new StringBuilder()
            .AppendLine("avd.ini.encoding=UTF-8")
            .Append("path=").AppendLine(avdDir)
            .Append("path.rel=avd/").AppendLine(AvdName(instance) + ".avd")
            .Append("target=android-").AppendLine(version.ApiLevel.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .Append("avd.id=").AppendLine(AvdName(instance))
            .Append("avd.name=").AppendLine(instance.Name)
            .ToString();
        File.WriteAllText(AvdIniFile(instance), ini, new UTF8Encoding(false));

        // Preserve emulator-generated state (encryption keys, snapshots, userdata) by only regenerating config.ini.
        var config = BuildConfig(instance, version, avdDir);
        File.WriteAllText(Path.Combine(avdDir, "config.ini"), config, new UTF8Encoding(false));

        // The launcher reads <avd>/quickbootChoice.ini on every start. PICXY never created it, so the
        // log carried "Failed to process .ini file ...\quickbootChoice.ini for reading." on every
        // boot. The file holds one boolean: saveOnExit (android/snapshot/Quickboot.cpp). Write it
        // explicitly: quick boot on -> save on exit; cold-boot-on-exit or quick boot off -> don't.
        var saveOnExit = instance.QuickBoot && !instance.ColdBootOnExit;
        var choicePath = Path.Combine(avdDir, "quickbootChoice.ini");
        // Format: plain key=value, no section header - android::base::IniFile skips lines that do
        // not start with a key character, so a "[General]" line would be ignored.
        if (!File.Exists(choicePath))
            File.WriteAllText(choicePath, $"saveOnExit={(saveOnExit ? "true" : "false")}\n", new UTF8Encoding(false));
    }

    private string BuildConfig(Instance instance, AndroidVersion version, string avdDir)
    {
        var imageSysDir = string.Join('/', version.SystemImagePackage.Split(';').Skip(1).Prepend("system-images")) + "/";
        var isTablet = DeviceProfileCatalog.Find(instance.DeviceProfileId)?.IsTablet == true;
        // Emulator 37.x renamed the GPU modes: swiftshader_indirect/angle_indirect are gone, the
        // valid set is auto|host|software|lavapipe|swiftshader|swangle.
        // The same canonical names EmulatorProcessManager passes on the command line. The old
        // "angle_indirect" value was retired in emulator 37.x; writing it into config.ini made the
        // emulator fail the renderer lookup and fall back to "auto", which then picked the host GPU
        // and crashed on drivers whose OpenGL pbuffer path is broken.
        var gpuMode = instance.GpuMode switch
        {
            GpuMode.Host => "host",
            GpuMode.AngleIndirect => "swangle",
            GpuMode.AngleD3D11 => "swangle",
            GpuMode.SwiftShader => "swiftshader",
            _ => instance.UseHardwareAcceleration ? "auto" : "swiftshader"
        };
        var fastBoot = instance.QuickBoot;
        var ci = CultureInfo.InvariantCulture;

        var sb = new StringBuilder();
        void Line(string key, string value) => sb.Append(key).Append('=').AppendLine(value);
        string I(int v) => v.ToString(ci);

        Line("AvdId", AvdName(instance));
        Line("PlayStore.enabled", "false");
        Line("abi.type", version.Abi);
        Line("avd.ini.displayname", instance.Name);
        Line("avd.ini.encoding", "UTF-8");
        Line("disk.dataPartition.size", $"{instance.InternalStorageMegabytes}M");
        Line("disk.cachePartition.size", "128M");
        Line("fastboot.forceChosenSnapshotBoot", "no");
        Line("fastboot.forceColdBoot", fastBoot ? "no" : "yes");
        Line("fastboot.forceFastBoot", fastBoot ? "yes" : "no");
        Line("hw.accelerometer", "yes");
        Line("hw.audioInput", instance.EnableAudio ? "yes" : "no");
        Line("hw.audioOutput", instance.EnableAudio ? "yes" : "no");
        Line("hw.battery", "yes");
        Line("hw.camera.back", "virtualscene");
        Line("hw.camera.front", "emulated");
        Line("hw.cpu.arch", version.Abi);
        Line("hw.cpu.ncore", I(instance.CpuCores));
        Line("hw.dPad", "no");
        Line("hw.device.manufacturer", "PICXY");
        Line("hw.gps", "yes");
        Line("hw.gpu.enabled", "yes");
        Line("hw.gpu.mode", gpuMode);
        Line("hw.initialOrientation", isTablet ? "Landscape" : "Portrait");
        Line("hw.keyboard", "yes");
        Line("hw.keyboard.lid", "no");
        Line("hw.keyboard.charmap", "qwerty2");
        Line("hw.lcd.density", I(instance.Dpi));
        Line("hw.lcd.height", I(instance.Height));
        Line("hw.lcd.width", I(instance.Width));
        Line("hw.mainKeys", "no");
        Line("hw.ramSize", I(instance.RamMegabytes));
        Line("hw.sdCard", "no");
        Line("hw.sensors.orientation", "yes");
        Line("hw.sensors.proximity", "yes");
        Line("hw.trackBall", "no");
        Line("image.sysdir.1", imageSysDir);
        Line("runtime.network.latency", "none");
        Line("runtime.network.speed", "full");
        Line("showDeviceFrame", "no");
        Line("tag.display", "Google APIs");
        Line("tag.id", "google_apis");
        Line("vm.heapSize", instance.RamMegabytes >= 4096 ? "512" : "256");
        // A larger framebuffer heap keeps SystemUI from being killed under memory pressure;
        // 512 MB is the AOSP default for 4 GB+ guests, 256 MB for smaller ones.
        Line("hw.lcd.depth", "16");

        // Emulator writes its resolved hardware into hardware-qemu.ini on boot; the snapshot directory
        // is per-instance because the AVD root itself lives inside the instance directory.
        Line("hw.device.name", "picxy_custom");
        return sb.ToString();
    }

    public void Delete(Instance instance)
    {
        try { if (File.Exists(AvdIniFile(instance))) File.Delete(AvdIniFile(instance)); } catch { /* best effort */ }
        try { if (Directory.Exists(AvdDirectory(instance))) Directory.Delete(AvdDirectory(instance), recursive: true); } catch { /* locked files: reported by caller when re-creating */ }
    }

    /// <summary>Lists snapshots captured for this instance (each sub-directory of snapshots/ that contains a snapshot.pb).</summary>
    public IReadOnlyList<string> ListSnapshots(Instance instance)
    {
        var dir = Path.Combine(AvdDirectory(instance), "snapshots");
        if (!Directory.Exists(dir)) return [];
        return Directory.EnumerateDirectories(dir)
            .Where(d => File.Exists(Path.Combine(d, "snapshot.pb")))
            .Select(Path.GetFileName)
            .Where(n => !string.IsNullOrEmpty(n))
            .Select(n => n!)
            .Where(n => !string.Equals(n, "default_boot", StringComparison.OrdinalIgnoreCase))
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
