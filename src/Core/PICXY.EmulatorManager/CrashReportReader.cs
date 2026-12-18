using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;

namespace PICXY.EmulatorManager;

/// <summary>Faulting application details read from the Windows Application event log.</summary>
public sealed record CrashDetail(string FaultingApplication, string FaultingModule, string ExceptionCode, string Offset, DateTimeOffset WhenUtc)
{
    public override string ToString()
        => $"{FaultingApplication} crashed in {FaultingModule} ({ExceptionCode} at offset {Offset})";
}

/// <summary>
/// Reads the "Application Error" entries Windows writes when a process dies with an access
/// violation or a similar native exception. The Android Emulator itself prints nothing but its
/// banner before such a crash (the renderer aborts inside a DLL), so the event log is the only
/// place that names the module that failed — for example <c>libgfxstream_backend.dll</c>,
/// <c>vulkan-1.dll</c>, <c>libGLESv2.dll</c> or <c>aehd.sys</c>.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class CrashReportReader
{
    private static readonly Regex ModuleRegex = new(@"Faulting module name:\s*(.+?)[,\r\n]", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex AppRegex = new(@"Faulting application name:\s*(.+?)[,\r\n]", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex CodeRegex = new(@"Exception code:\s*(0x[0-9a-fA-F]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex OffsetRegex = new(@"Fault offset:\s*(0x[0-9a-fA-F]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly TimeSpan _maxAge;

    public CrashReportReader(TimeSpan? maxAge = null) => _maxAge = maxAge ?? TimeSpan.FromMinutes(3);

    /// <summary>
    /// Latest "Application Error" event for <paramref name="processName"/> written after
    /// <paramref name="notBefore"/>, or null when Windows logged none (or the log is unreadable).
    /// </summary>
    public CrashDetail? FindLatest(string processName, DateTimeOffset notBefore)
    {
        if (string.IsNullOrWhiteSpace(processName)) return null;
        try
        {
            // Never look further back than _maxAge, so an old crash of another process is not reported.
            var floor = DateTime.UtcNow - _maxAge;
            var since = notBefore.UtcDateTime < floor ? floor : notBefore.UtcDateTime;
            var sinceLocal = since.ToLocalTime().ToString("yyyy-MM-ddTHH:mm:ss");

            var psi = new ProcessStartInfo
            {
                FileName = "wevtutil.exe",
                Arguments = $"qe Application /q:\"*[System[(EventID=1000) and TimeCreated[@SystemTime>='{sinceLocal}']]]\" /c:6 /rd:true /f:text",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = Process.Start(psi);
            if (process is null) return null;
            var output = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(3500)) { try { process.Kill(true); } catch { } return null; }
            if (string.IsNullOrWhiteSpace(output)) return null;

            foreach (var block in output.Split("Event[", StringSplitOptions.RemoveEmptyEntries))
            {
                if (!block.Contains(processName, StringComparison.OrdinalIgnoreCase)) continue;
                var module = ModuleRegex.Match(block);
                if (!module.Success) continue;
                var app = AppRegex.Match(block);
                var code = CodeRegex.Match(block);
                var offset = OffsetRegex.Match(block);
                return new CrashDetail(
                    app.Success ? app.Groups[1].Value.Trim() : processName,
                    module.Groups[1].Value.Trim(),
                    code.Success ? code.Groups[1].Value.Trim() : "unknown",
                    offset.Success ? offset.Groups[1].Value.Trim() : "unknown",
                    notBefore);
            }
        }
        catch { /* the event log is a diagnostic aid, never a hard dependency */ }
        return null;
    }
}
