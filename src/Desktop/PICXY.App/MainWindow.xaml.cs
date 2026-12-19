using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PICXY.App.Services;
using PICXY.Core.Models;
using PICXY.Core.Storage;

namespace PICXY.App;

/// <summary>Shell window: sidebar navigation, page host and status bar.</summary>
public sealed partial class MainWindow : Window
{
    private sealed record NavEntry(string Key, string Title, string Subtitle, string Glyph);

    private static readonly NavEntry[] Navigation =
    [
        new("devices",       "My Devices",       "Create, run and manage Android devices",        "\uE7F8"),
        new("apps",          "App Manager",      "Install, launch and remove Android apps",       "\uE71D"),
        new("controls",      "Game Controls",    "Keyboard, mouse and gamepad mapping",           "\uE7FC"),
        new("settings",      "Settings",         "Configure PICXY and the emulator engine",       "\uE713"),
        new("diagnostics",   "Diagnostics",      "Hardware, virtualization, logs and repair",     "\uE9D5")
    ];

    private readonly AppServices _services = App.Services;
    private readonly DispatcherQueueTimer _clockTimer;
    private string _currentKey = "dashboard";

    public MainWindow()
    {
        InitializeComponent();
        Title = "PICXY Android Emulator";
        // Window title bar icon (AppWindow.SetIcon above sets the taskbar/alt-tab icon as well).
        ExtendsContentIntoTitleBar = false;

        // Window + taskbar icon from the packaged brand mark (Assets\picxy.ico, copied by the csproj).
        try
        {
            var icon = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "picxy.ico");
            if (System.IO.File.Exists(icon)) AppWindow.SetIcon(icon);
        }
        catch { /* icon is cosmetic */ }

        BuildNavigation();

        // Timers: a lightweight 1 s clock for the status bar and engine indicator.
        _clockTimer = DispatcherQueue.CreateTimer();
        _clockTimer.Interval = TimeSpan.FromSeconds(2);
        _clockTimer.Tick += (_, _) => RefreshShellIndicators();
        _clockTimer.Start();

        _services.Instances.InstancesChanged += () => DispatcherQueue.TryEnqueue(RefreshShellIndicators);
        _services.Instances.InstanceStateChanged += instance => DispatcherQueue.TryEnqueue(() => SyncEmulatorFrame(instance));
        _services.Instances.EmulatorLaunched += instance => DispatcherQueue.TryEnqueue(() => SyncEmulatorFrame(instance));
        _services.Instances.BootProgress += message => DispatcherQueue.TryEnqueue(() => StatusBarText.Text = message);

        // WinUI 3 Window has no Loaded event; the root Grid does.
        RootGrid.Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            WirePages();
            await _services.Instances.InitializeAsync();
            RefreshShellIndicators();
            Navigate("devices");
            StatusBarText.Text = "Ready. PICXY Android Emulator " + "v" + typeof(App).Assembly.GetName().Version?.ToString(3);
        }
        catch (Exception ex)
        {
            _services.Logger.Error("Shell", "Initialisation failed", ex);
            StatusBarText.Text = "Initialisation error: " + ex.Message;
        }
    }

    private void WirePages()
    {
        DashboardView.Attach(_services, Navigate, CreateDeviceQuick);
        DevicesView.Attach(_services, Navigate, CreateDeviceQuick);
        CreateDeviceView.Attach(_services, Navigate);
        AppManagerView.Attach(_services);
        GameControlsView.Attach(_services);
        PerformanceView.Attach(_services);
        MultiInstanceView.Attach(_services, Navigate);
        SettingsView.Attach(_services);
        DiagnosticsView.Attach(_services);
    }

    private void BuildNavigation()
    {
        NavPanel.Children.Clear();
        foreach (var entry in Navigation)
        {
            var button = new Button
            {
                Style = (Style)Application.Current.Resources["PictureNavItemStyle"],
                Tag = entry.Key
            };
            var stack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            stack.Children.Add(new FontIcon { Glyph = entry.Glyph, FontSize = 15, Foreground = (Brush)Application.Current.Resources["PicxyWhiteSoftBrush"] });
            stack.Children.Add(new TextBlock { Text = entry.Title, VerticalAlignment = VerticalAlignment.Center });
            button.Content = stack;
            button.Click += (_, _) => Navigate(entry.Key);
            NavPanel.Children.Add(button);
        }
    }

    public void Navigate(string key)
    {
        _currentKey = key;
        DashboardView.Visibility = key == "dashboard" ? Visibility.Visible : Visibility.Collapsed;
        DevicesView.Visibility = key == "devices" ? Visibility.Visible : Visibility.Collapsed;
        CreateDeviceView.Visibility = key == "create" ? Visibility.Visible : Visibility.Collapsed;
        AppManagerView.Visibility = key == "apps" ? Visibility.Visible : Visibility.Collapsed;
        GameControlsView.Visibility = key == "controls" ? Visibility.Visible : Visibility.Collapsed;
        PerformanceView.Visibility = key == "performance" ? Visibility.Visible : Visibility.Collapsed;
        MultiInstanceView.Visibility = key == "instances" ? Visibility.Visible : Visibility.Collapsed;
        SettingsView.Visibility = key == "settings" ? Visibility.Visible : Visibility.Collapsed;
        DiagnosticsView.Visibility = key == "diagnostics" ? Visibility.Visible : Visibility.Collapsed;

        // "create" is not a sidebar tab any more (the user removed the Create Device tab) but My
        // Devices still opens the form through Navigate("create"); give it its own title.
        var entry = key == "create"
            ? new NavEntry("create", "Create Device", "Configure a new virtual Android device", "\uE710")
            : Navigation.FirstOrDefault(n => n.Key == key) ?? Navigation[0];
        PageTitle.Text = entry.Title;
        PageSubtitle.Text = entry.Subtitle;

        foreach (var child in NavPanel.Children.OfType<Button>())
        {
            var selected = (string?)child.Tag == key;
            child.Background = selected
                ? (Brush)Application.Current.Resources["PicxyPressedBrush"]
                : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            child.Foreground = selected
                ? (Brush)Application.Current.Resources["PicxyWhitePrimaryBrush"]
                : (Brush)Application.Current.Resources["PicxyWhiteSoftBrush"];
        }

        // The Create Device page is a persistent control, so it needs an explicit "navigated to" hook.
        if (key == "create") CreateDeviceView.OnNavigatedTo();

        // Refresh on navigation so pages always show current state.
        _ = _currentKey switch
        {
            "devices" => DevicesView.RefreshAsync(),
            "controls" => GameControlsView.RefreshAsync(),
            "apps" => AppManagerView.RefreshAsync(),
            "performance" => PerformanceView.RefreshAsync(),
            "instances" => MultiInstanceView.RefreshAsync(),
            "diagnostics" => DiagnosticsView.RefreshAsync(),
            _ => Task.CompletedTask
        };
        _ = entry;
    }

    private readonly Dictionary<Guid, EmulatorFrameWindow> _frames = new();

    /// <summary>
    /// Keeps one PICXY emulator frame per running device: opens it when the device reaches Running
    /// and closes it when the device stops or crashes. The frame hosts the emulator window without
    /// its Windows title bar and border (EmulatorFrameWindow).
    /// </summary>
    private void SyncEmulatorFrame(Instance instance)
    {
        try
        {
            var running = instance.Status is InstanceStatus.Running or InstanceStatus.Starting;
            if (running && !_frames.ContainsKey(instance.Id))
            {
                var frame = new EmulatorFrameWindow(_services, instance);
                _frames[instance.Id] = frame;
                frame.Activate();
                return;
            }
            if (!running && _frames.TryGetValue(instance.Id, out var existing))
            {
                _frames.Remove(instance.Id);
                existing.Detach();
                try { existing.Close(); } catch { /* already gone */ }
            }
        }
        catch (Exception ex)
        {
            _services.Logger.Error("EmulatorFrame", "Frame sync failed", ex);
        }
    }

    private void CreateDeviceQuick()
    {
        Navigate("create");
    }

    private void RefreshShellIndicators()
    {
        var running = _services.Instances.RunningCount;
        var total = _services.Instances.Instances.Count;
        RunningBadgeText.Text = $"{running} running · {total} total";
        RunningDot.Fill = running > 0
            ? (Brush)Application.Current.Resources["PicxyWhitePrimaryBrush"]
            : (Brush)Application.Current.Resources["PicxySubtleBrush"];

        var engineReady = _services.Engine.IsEmulatorInstalled;
        SidebarEngineStatus.Text = engineReady
            ? (_services.Engine.IsAdbInstalled ? "Engine: installed" : "Engine: installed (ADB missing)")
            : "Engine: not installed";

        var memory = _services.Monitor.SampleSystem();
        StatusBarRight.Text = memory.TotalRamBytes > 0
            ? $"Host RAM {memory.UsedRamBytes / 1073741824.0:F1} / {memory.TotalRamBytes / 1073741824.0:F1} GB"
            : string.Empty;
    }

    public void SetStatus(string text) => StatusBarText.Text = text;

    public static void OpenInExplorer(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
            else if (File.Exists(path))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch { /* explorer unavailable */ }
    }
}
