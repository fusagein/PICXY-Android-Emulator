using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace PICXY.App;

/// <summary>
/// Explicit application entry point (the XAML-generated Main is disabled in the csproj).
///
/// Why it exists:
///   * A self-contained WinUI 3 app can fail *silently* (no window, no visible error) when the
///     native runtime or the XAML host cannot initialise — for example when the Microsoft Visual
///     C++ 2015-2022 (x64) runtime is missing. This entry point installs crash guards, writes
///     every failure to %LOCALAPPDATA%\PICXY\Emulator\logs\startup-crash.log and shows a native
///     message box with the exact reason, so a launch failure is never invisible again.
///   * It sets per-monitor DPI awareness before any window exists.
///
/// Note: PICXY is published self-contained (WindowsAppSDKSelfContained + SelfContained), so the
/// Windows App SDK bootstrapper is intentionally NOT used — the runtime resolves from the app
/// folder. Calling the bootstrapper here would incorrectly fail a self-contained launch.
/// </summary>
public static class Program
{
    private static readonly string CrashLogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PICXY", "Emulator", "logs", "startup-crash.log");

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

    private static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new(-4);

    [STAThread]
    private static int Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => ReportFatal("UnhandledException", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => ReportFatal("UnobservedTaskException", e.Exception);

        try
        {
            try { SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2); }
            catch { /* older Windows builds: the manifest DPI setting still applies */ }

            WinRT.ComWrappersSupport.InitializeComWrappers();
            Application.Start(callbackParams =>
            {
                var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
                SynchronizationContext.SetSynchronizationContext(context);
                _ = new App();
            });
            return 0;
        }
        catch (Exception ex)
        {
            ReportFatal("Startup", ex);
            return 1;
        }
    }

    private static void ReportFatal(string stage, Exception? exception)
    {
        var text = exception is null
            ? "Unknown failure."
            : $"{exception.GetType().FullName}: {exception.Message}{Environment.NewLine}{exception.StackTrace}";
        Report(stage, text);
    }

    private static void Report(string stage, string detail)
    {
        try
        {
            var directory = Path.GetDirectoryName(CrashLogPath)!;
            Directory.CreateDirectory(directory);
            File.AppendAllText(CrashLogPath,
                $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}] {stage}{Environment.NewLine}{detail}{Environment.NewLine}{new string('-', 70)}{Environment.NewLine}");
        }
        catch { /* the crash log must never throw */ }

        try
        {
            MessageBoxW(IntPtr.Zero,
                "PICXY Android Emulator could not start.\n\n" + detail +
                "\n\nDetails were written to:\n" + CrashLogPath +
                "\n\nMost common cause: the Microsoft Visual C++ 2015-2022 (x64) runtime is missing.\n" +
                "Install it from https://aka.ms/vs/17/release/vc_redist.x64.exe and try again.",
                "PICXY Android Emulator", 0x00000010 /* MB_ICONERROR */);
        }
        catch { /* nothing else we can do */ }
    }
}
