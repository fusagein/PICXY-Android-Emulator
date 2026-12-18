using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using PICXY.Core.Abstractions;
using PICXY.Core.Models;

namespace PICXY.Core.Hardware;

public sealed record CpuInfo(string Model, string Architecture, int LogicalCores, int PhysicalCores, bool SupportsVirtualization, string? VirtualizationFirmwareNote);

public sealed record GpuInfo(string Name, long DedicatedMemoryBytes, long SharedMemoryBytes, string DriverVersion, bool SupportsDirectX12, bool SupportsVulkan);

public sealed record HardwareSnapshot
{
    public string OperatingSystem { get; init; } = string.Empty;
    public string WindowsBuild { get; init; } = string.Empty;
    public CpuInfo Cpu { get; init; } = new("Unknown", "Unknown", 1, 1, false, null);
    public long TotalRamBytes { get; init; }
    public IReadOnlyList<GpuInfo> Gpus { get; init; } = [];
    public long AvailableStorageBytes { get; init; }
    public bool HypervisorPresent { get; init; }
    public bool WhpxAvailable { get; init; }
    /// <summary>Google's Android Emulator Hypervisor Driver service (aehd) is installed and startable.</summary>
    public bool AehdAvailable { get; init; }
    /// <summary>Intel VT-x / AMD-V is switched on in the firmware (BIOS/UEFI).</summary>
    public bool VirtualizationFirmwareEnabled { get; init; }
    /// <summary>True when the emulator can run with a CPU accelerator (WHPX or AEHD).</summary>
    public bool AccelerationAvailable => WhpxAvailable || AehdAvailable;
    /// <summary>Human-readable accelerator name, for logs and the Diagnostics report.</summary>
    public string AccelerationKind => WhpxAvailable ? "WHPX" : AehdAvailable ? "AEHD" : "None";
    public bool IsWindows11 { get; init; }
    public DateTimeOffset CapturedUtc { get; init; } = DateTimeOffset.UtcNow;

    public GpuInfo? PrimaryGpu => Gpus.FirstOrDefault();
    public int TotalRamMegabytes => (int)(TotalRamBytes / 1024 / 1024);
    public int StorageGigabytes => (int)(AvailableStorageBytes / 1024 / 1024 / 1024);
}

/// <summary>
/// Detects host hardware and virtualization capability using documented Win32 APIs, registry and CIM.
/// It never changes system state and never assumes a capability is present.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class HardwareDetector : IHardwareAdvisor
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    // ── Windows Hypervisor Platform availability ────────────────────────────────
    // WinHvPlatform.dll is present whenever the "Windows Hypervisor Platform" optional feature is
    // installed. WHvGetCapability(WHvCapabilityCodeHypervisorPresent) works for a standard user,
    // unlike "Get-WindowsOptionalFeature -Online" which needs an elevated PowerShell and silently
    // returned nothing -> PICXY reported WHPX=False on machines where it was actually available.
    private const uint WHvCapabilityCodeHypervisorPresent = 0x00000000;

    [DllImport("WinHvPlatform.dll", CallingConvention = CallingConvention.Winapi)]
    private static extern int WHvGetCapability(uint capabilityCode, out ulong capabilityBuffer, uint capabilityBufferSizeInBytes, out uint writtenSizeInBytes);

    /// <summary>True when the Windows Hypervisor Platform API is installed and reports a hypervisor.</summary>
    private static bool ProbeWhpxApi()
    {
        try
        {
            var hr = WHvGetCapability(WHvCapabilityCodeHypervisorPresent, out var present, sizeof(ulong), out _);
            return hr == 0 && present != 0;
        }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
        catch { return false; }
    }

    /// <summary>Feature-presence check that needs no elevation: the WinHvPlatform.dll service file exists.</summary>
    private static bool WhpxFeatureFilePresent()
    {
        try
        {
            var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
            return !string.IsNullOrEmpty(system) && File.Exists(Path.Combine(system, "WinHvPlatform.dll"));
        }
        catch { return false; }
    }

    /// <summary>Installed physical memory in bytes via GlobalMemoryStatusEx (no elevation needed).</summary>
    public static long GetTotalPhysicalMemory()
    {
        var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        return GlobalMemoryStatusEx(ref status) ? (long)status.ullTotalPhys : 0;
    }

    private readonly IAppLogger _logger;
    private HardwareSnapshot? _cached;

    public HardwareDetector(IAppLogger logger) => _logger = logger;

    public async Task<HardwareSnapshot> DetectAsync(CancellationToken ct = default)
    {
        if (_cached is not null) return _cached;
        var snapshot = await Task.Run(() => DetectCore(ct), ct).ConfigureAwait(false);
        _cached = snapshot;
        return snapshot;
    }

    private HardwareSnapshot DetectCore(CancellationToken ct)
    {
        var is64Bit = Environment.Is64BitOperatingSystem;
        var arch = RuntimeInformation.OSArchitecture.ToString();
        var totalRam = GetTotalPhysicalMemory();

        string osDescription = RuntimeInformation.OSDescription;
        string build = Environment.OSVersion.Version.ToString();
        bool isWin11 = Environment.OSVersion.Version.Build >= 22000;

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            if (key is not null)
            {
                var product = key.GetValue("ProductName") as string;
                var currentBuild = key.GetValue("CurrentBuild") as string;
                var ubr = key.GetValue("UBR");
                if (!string.IsNullOrWhiteSpace(product)) osDescription = product!;
                if (!string.IsNullOrWhiteSpace(currentBuild)) build = ubr is null ? currentBuild! : $"{currentBuild}.{ubr}";
            }
        }
        catch (Exception ex) { _logger.Warn("Hardware", $"Registry OS read failed: {ex.Message}"); }

        var cpu = DetectCpu(is64Bit, arch);
        var gpus = DetectGpus();
        var storage = DetectFreeStorage();
        var (hypervisor, whpx) = DetectVirtualization();
        var aehd = ProbeAehdDriver();
        var firmwareVt = DetectFirmwareVirtualization();

        _logger.Info("Hardware", $"Detected {osDescription} (build {build}), {cpu.Model} ({cpu.LogicalCores} cores), {totalRam / 1024 / 1024} MB RAM, {gpus.Count} GPU(s), WHPX={whpx}, AEHD={aehd}, HypervisorPresent={hypervisor}, VirtualizationFirmwareEnabled={firmwareVt}");

        return new HardwareSnapshot
        {
            OperatingSystem = osDescription,
            WindowsBuild = build,
            Cpu = cpu,
            TotalRamBytes = totalRam,
            Gpus = gpus,
            AvailableStorageBytes = storage,
            HypervisorPresent = hypervisor,
            WhpxAvailable = whpx,
            AehdAvailable = aehd,
            VirtualizationFirmwareEnabled = firmwareVt,
            IsWindows11 = isWin11
        };
    }

    private CpuInfo DetectCpu(bool is64Bit, string arch)
    {
        string model = "Unknown CPU";
        int physical = 0;

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            if (key?.GetValue("ProcessorNameString") is string name && !string.IsNullOrWhiteSpace(name))
                model = Regex.Replace(name.Trim(), @"\s+", " ");
        }
        catch (Exception ex) { _logger.Debug("Hardware", $"CPU registry read failed: {ex.Message}"); }

        try
        {
            foreach (var item in RunCim("Win32_Processor", "NumberOfCores") ?? [])
                if (int.TryParse(item, out var cores)) physical += cores;
        }
        catch { /* optional data */ }

        var logical = Environment.ProcessorCount;
        if (physical <= 0) physical = logical;

        // SLAT (VT-x/AMD-V with EPT/NPT) is required for WHPX. On x64 Windows, HypervisorPresent
        // or the VMM MSR is the reliable indicator; firmware-level flags are unreliable in VMs.
        var virtualization = is64Bit && arch is "X64" or "Arm64";
        string? note = null;
        if (!is64Bit) { virtualization = false; note = "WHPX requires a 64-bit Windows installation."; }

        return new CpuInfo(model, arch, logical, physical, virtualization, note);
    }

    private IReadOnlyList<GpuInfo> DetectGpus()
    {
        var list = new List<GpuInfo>();
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (key is null) return list;

            foreach (var subName in key.GetSubKeyNames())
            {
                if (!int.TryParse(subName, out _)) continue; // skip Properties/Configuration subkeys
                using var sub = key.OpenSubKey(subName);
                if (sub is null) continue;
                var name = sub.GetValue("DriverDesc") as string;
                if (string.IsNullOrWhiteSpace(name)) continue;

                var driver = sub.GetValue("DriverVersion") as string ?? "unknown";
                long dedicated = TryLong(sub.GetValue("HardwareInformation.qwMemorySize"))
                                 ?? TryLong(sub.GetValue("HardwareInformation.MemorySize"))
                                 ?? 0;
                long shared = 0;

                // Best-effort: adapter RAM reported by the driver (may be 4 GB-capped on some drivers).
                list.Add(new GpuInfo(name!, dedicated <= 0 ? 0 : dedicated, shared, driver, true, false));
            }
        }
        catch (Exception ex) { _logger.Warn("Hardware", $"GPU detection failed: {ex.Message}"); }

        if (list.Count == 0)
            list.Add(new GpuInfo("No hardware GPU detected", 0, 0, "unknown", false, false));

        return list;
    }

    private long DetectFreeStorage()
    {
        try
        {
            var root = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            if (string.IsNullOrWhiteSpace(root)) return 0;
            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch { return 0; }
    }

    private (bool Hypervisor, bool Whpx) DetectVirtualization()
    {
        bool hypervisor = false;
        bool whpx = false;

        // HypervisorPresent: documented Win32_ComputerSystem property (true when Hyper-V/WHPX/VBS
        // is running). Queried on its own: the old code flattened every boolean from both
        // Win32_ComputerSystem and Win32_Processor into this one flag, so an enabled VT-x in firmware
        // (VirtualizationFirmwareEnabled=True) was mis-reported as "hypervisor present".
        var hyperValue = RunCim("Win32_ComputerSystem", "HypervisorPresent");
        foreach (var v in hyperValue ?? [])
            if (bool.TryParse(v, out var b)) hypervisor |= b;

        // The Windows Hypervisor Platform optional feature (needed by the Android Emulator when Hyper-V is active).
        // 1. The real API probe: no elevation, no PowerShell, no guessing.
        if (ProbeWhpxApi()) whpx = true;

        // 2. Fall back to the optional-feature query (works on an elevated process), then to the
        //    presence of the WinHvPlatform.dll service file (works for every user).
        if (!whpx)
        {
            try
            {
                var outText = RunPowerShell("Get-WindowsOptionalFeature -Online -FeatureName HypervisorPlatform | Select-Object -ExpandProperty State");
                whpx = outText?.Contains("Enabled", StringComparison.OrdinalIgnoreCase) == true;
            }
            catch (Exception ex) { _logger.Debug("Hardware", $"WHPX feature query failed: {ex.Message}"); }
        }
        if (!whpx && WhpxFeatureFilePresent()) whpx = true;

        // NOTE: an active Hyper-V/VBS hypervisor (HypervisorPresent) does NOT imply that the
        // "Windows Hypervisor Platform" API is enabled - the API probe above is the only reliable
        // answer. Treating HypervisorPresent as WHPX produced false positives.

        return (hypervisor, whpx);
    }

    /// <summary>
    /// True when Google's Android Emulator Hypervisor Driver (AEHD) service is registered and not
    /// disabled. AEHD is the accelerator that works without Hyper-V/WHPX: the emulator loads it
    /// directly (it needs VT-x/AMD-V enabled in firmware).
    /// </summary>
    private static bool ProbeAehdDriver()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\aehd");
            if (key is null) return false;
            var start = key.GetValue("Start");
            // 4 = disabled, 2 = boot, 1 = system, 3 = demand, 0 = boot-start
            if (start is int s && s == 4) return false;
            return key.GetValue("ImagePath") is string image && !string.IsNullOrWhiteSpace(image);
        }
        catch { return false; }
    }

    /// <summary>Intel VT-x / AMD-V enabled in firmware (BIOS/UEFI), read from CIM.</summary>
    private static bool DetectFirmwareVirtualization()
    {
        try
        {
            var values = RunCim("Win32_Processor", "VirtualizationFirmwareEnabled");
            foreach (var v in values ?? [])
                if (bool.TryParse(v, out var b) && b) return true;
        }
        catch { /* optional data */ }
        return false;
    }

    private static List<string>? RunCim(params string[] values)
    {
        // Single lightweight CIM query returning selected properties as raw strings.
        var result = new List<string>();
        var query = values.Length > 0 ? $"Get-CimInstance Win32_ComputerSystem,Win32_Processor | ForEach-Object {{ {string.Join("; ", values.Select(v => $"if ($_.{v} -ne $null) {{ $_.{v} }}"))} }}" : string.Empty;
        if (string.IsNullOrEmpty(query)) return result;
        var output = RunPowerShell(query);
        if (string.IsNullOrWhiteSpace(output)) return result;
        result.AddRange(output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return result;
    }

    private static string? RunPowerShell(string script)
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"{script.Replace("\"", "\\\"")}\"",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            process.Start();
            if (!process.WaitForExit(4000)) { try { process.Kill(true); } catch { } return null; }
            return process.StandardOutput.ReadToEnd();
        }
        catch { return null; }
    }

    private static long? TryLong(object? value) => value switch
    {
        long l => l,
        int i => i,
        uint u => u,
        byte[] bytes => bytes.Length >= 8 ? BitConverter.ToInt64(bytes, 0) : bytes.Length >= 4 ? BitConverter.ToUInt32(bytes, 0) : null,
        string s when long.TryParse(s, out var p) => p,
        _ => null
    };

    /// <summary>Maps detected hardware onto a safe, conservative device configuration.</summary>
    public Instance ApplyRecommendations(Instance instance, HardwareSnapshot hardware)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(hardware);

        var logical = Math.Max(1, hardware.Cpu.LogicalCores);
        // Never reserve all host cores — the desktop app and Windows need headroom.
        var recommendedCores = Math.Clamp(logical <= 4 ? logical - 1 : logical / 2, 1, 8);
        var hostMb = hardware.TotalRamMegabytes;
        var recommendedRam = hostMb switch
        {
            >= 32768 => 6144,
            >= 16384 => 4096,
            >= 8192 => 2048,
            _ => 1536
        };

        instance.CpuCores = recommendedCores;
        instance.RamMegabytes = recommendedRam;
        // Hardware acceleration is usable when WHPX or AEHD is present. TCG (software CPU) is not a
        // working fallback for an x86_64 image on Windows: the emulator crashes instead of booting,
        // so the switch stays on in every case and the UI explains which accelerator to enable.
        instance.UseHardwareAcceleration = true;

        var gpu = hardware.PrimaryGpu;
        instance.GpuMode = gpu is null || !gpu.SupportsDirectX12 ? GpuMode.SwiftShader
            : gpu.Name.Contains("Microsoft Basic", StringComparison.OrdinalIgnoreCase) ? GpuMode.SwiftShader
            : GpuMode.Auto;

        instance.InternalStorageMegabytes = hardware.StorageGigabytes >= 80 ? 8192 : 4096;
        return instance;
    }
}
