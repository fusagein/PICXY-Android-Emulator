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
