using PICXY.ADB;

namespace PICXY.Monitoring;

public sealed record InstanceTelemetry(
    Guid InstanceId,
    int? ProcessId,
    double CpuPercent,
    long RamBytes,
    int? Fps,
    double? FrameTimeMs,
    long StorageBytes,
    DateTimeOffset TimestampUtc)
{
    public static InstanceTelemetry Empty(Guid id) => new(id, null, 0, 0, null, null, 0, DateTimeOffset.UtcNow);
}

/// <summary>
/// Aggregates emulator process metrics, guest FPS/frame time (via <c>dumpsys SurfaceFlinger --latency</c>
/// when the device is online) and disk usage of the instance directory.
/// GPU utilisation is reported as unavailable: a reliable, non-Elevated cross-vendor GPU utilisation API
/// does not exist on Windows without PDH counter names that differ per vendor, so PICXY does not
/// fabricate a number (see docs/ARCHITECTURE.md § Monitoring).
/// </summary>
public sealed class PerformanceMonitor
{
    private readonly SystemMetricsSampler _sampler = new();
    private readonly AdbClient? _adb;

    public PerformanceMonitor(AdbClient? adb = null) => _adb = adb;

    public SystemMetrics SampleSystem() => _sampler.SampleSystem();

    public ProcessMetrics? SampleProcess(int processId) => _sampler.SampleProcess(processId);
    public void Forget(int processId) => _sampler.Forget(processId);

    public long DirectorySize(string path)
    {
        try
        {
            if (!Directory.Exists(path)) return 0;
            return Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Sum(f =>
            {
                try { return new FileInfo(f).Length; } catch { return 0L; }
            });
        }
        catch { return 0; }
    }

    /// <summary>Reads the most recent frame time from SurfaceFlinger latency data for the given serial.</summary>
    public async Task<(int? Fps, double? FrameTimeMs)> SampleGuestFpsAsync(string serial, CancellationToken ct = default)
    {
        if (_adb is null) return (null, null);
        var result = await _adb.ShellAsync(serial, "dumpsys", "SurfaceFlinger", "--latency").ConfigureAwait(false);
        if (!result.Success) return (null, null);
        var lines = result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length < 3) return (null, null);
        // First line: refresh period in ns; following lines: 128 columns, column 1 = actual present timestamp (ns).
        var timestamps = new List<long>();
        foreach (var line in lines.Skip(1))
        {
            var cols = line.Split('\t', StringSplitOptions.None);
            if (cols.Length < 2) continue;
            if (long.TryParse(cols[1].Trim(), out var ts) && ts > 0) timestamps.Add(ts);
        }
        if (timestamps.Count < 5) return (null, null);
        timestamps.Sort();
        var deltas = new List<double>();
        for (var i = 1; i < timestamps.Count; i++)
        {
            var deltaMs = (timestamps[i] - timestamps[i - 1]) / 1_000_000.0;
            if (deltaMs is > 0.5 and < 1000) deltas.Add(deltaMs);
        }
        if (deltas.Count == 0) return (null, null);
        var average = deltas.Average();
        return (average > 0 ? (int)Math.Round(1000.0 / average) : null, average);
    }
}
