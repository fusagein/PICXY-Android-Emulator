using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;

namespace PICXY.App;

/// <summary>Application entry point. Creates the service host and the main window.</summary>
public partial class App : Application
{
    public static MainWindow? MainWindowInstance { get; private set; }
    public static PICXY.App.Services.AppServices Services { get; private set; } = null!;

    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledException;
    }

    // A second crash guard for exceptions raised inside the XAML dispatcher after startup.
    static App()
    {
        AppDomain.CurrentDomain.FirstChanceException += (_, e) =>
        {
            if (e.Exception is BadImageFormatException or DllNotFoundException or TypeInitializationException or COMException)
            {
                try
                {
                    var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PICXY", "Emulator", "logs");
                    Directory.CreateDirectory(dir);
                    File.AppendAllText(Path.Combine(dir, "startup-crash.log"),
                        $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}] FirstChance {e.Exception.GetType().Name}: {e.Exception.Message}{Environment.NewLine}");
                }
                catch { /* never throw from the crash guard */ }
            }
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Services = new PICXY.App.Services.AppServices();
        MainWindowInstance = new MainWindow();
        MainWindowInstance.Activate();
    }

    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        // Log, mark handled and keep the UI alive: a single failed view must not terminate running emulators.
        try { Services?.Logger.Error("Unhandled", e.Message, e.Exception); } catch { /* ignore */ }
        e.Handled = true;
    }
}
