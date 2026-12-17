using System.Runtime.InteropServices;

namespace PICXY.Monitoring;

public sealed record ProcessMetrics(
    int ProcessId,
    double CpuPercentOfSystem,
    long WorkingSetBytes,
    long PrivateBytes,
    DateTimeOffset TimestampUtc);

public sealed record SystemMetrics(
    double TotalCpuPercent,
    long TotalRamBytes,
    long UsedRamBytes,
    long FreeRamBytes,
    DateTimeOffset TimestampUtc);

/// <summary>
/// Samples real CPU/RAM usage of emulator processes and the host.
/// Windows: per-process CPU from GetProcessTimes deltas, RAM from Process.WorkingSet64 and
/// GlobalMemoryStatusEx. GPU utilisation is not sampled here (it needs PDH/ETW; see docs).
/// </summary>
public sealed class SystemMetricsSampler
{
    private readonly Dictionary<int, (TimeSpan Kernel, TimeSpan User, DateTime Wall)> _previous = new();
    private readonly object _sync = new();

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

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessTimes(IntPtr hProcess, out long creation, out long exit, out long kernel, out long user);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    public SystemMetrics SampleSystem()
    {
        var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (GlobalMemoryStatusEx(ref status))
        {
            return new SystemMetrics(
                TotalCpuPercent: 0,
                TotalRamBytes: (long)status.ullTotalPhys,
                UsedRamBytes: (long)(status.ullTotalPhys - status.ullAvailPhys),
                FreeRamBytes: (long)status.ullAvailPhys,
                TimestampUtc: DateTimeOffset.UtcNow);
        }
        return new SystemMetrics(0, 0, 0, 0, DateTimeOffset.UtcNow);
    }

    /// <summary>Samples one process. Returns null when the process is gone.</summary>
    public ProcessMetrics? SampleProcess(int processId)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(processId);
            var workingSet = process.WorkingSet64;
            var privateBytes = process.PrivateMemorySize64;

            var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
            if (handle == IntPtr.Zero) return new ProcessMetrics(processId, 0, workingSet, privateBytes, DateTimeOffset.UtcNow);
            try
            {
                if (!GetProcessTimes(handle, out _, out _, out var kernel100ns, out var user100ns))
                    return new ProcessMetrics(processId, 0, workingSet, privateBytes, DateTimeOffset.UtcNow);

                var kernel = TimeSpan.FromTicks(kernel100ns);
                var user = TimeSpan.FromTicks(user100ns);
                var now = DateTime.UtcNow;

                double cpuPercent = 0;
                lock (_sync)
                {
                    if (_previous.TryGetValue(processId, out var previous))
                    {
                        var elapsed = (now - previous.Wall).TotalMilliseconds;
                        if (elapsed > 1)
                        {
                            var cpuMs = ((kernel - previous.Kernel) + (user - previous.User)).TotalMilliseconds;
                            cpuPercent = Math.Clamp(cpuMs / elapsed / Environment.ProcessorCount * 100.0, 0, 100);
                        }
                    }
                    _previous[processId] = (kernel, user, now);
                }
                return new ProcessMetrics(processId, cpuPercent, workingSet, privateBytes, DateTimeOffset.UtcNow);
            }
            finally { CloseHandle(handle); }
        }
        catch { return null; }
    }

    public void Forget(int processId)
    {
        lock (_sync) _previous.Remove(processId);
    }
}
