using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PICXY.App.Services;
using PICXY.Core.Models;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace PICXY.App.Views;

/// <summary>
/// Settings: 13 categories backed by <see cref="AppSettings"/>. Every control writes to the live
/// settings object and nothing is persisted until the user presses Save.
/// </summary>
public sealed partial class SettingsPage : UserControl
{
    private static readonly string[] Categories =
    [
        "General", "Performance", "Graphics", "Display", "Audio", "Network", "Storage",
        "ADB", "Shared Folders", "Input", "Virtualization", "Advanced", "Updates"
    ];

    private AppServices? _services;
    private readonly Dictionary<string, Button> _categoryButtons = new();
    private string _active = "General";

    public SettingsPage()
    {
        InitializeComponent();
        Loaded += (_, _) => BuildCategories();
    }

    public void Attach(AppServices services)
    {
        _services = services;
        if (_categoryButtons.Count > 0) ShowCategory(_active);
    }

    private void BuildCategories()
    {
        CategoryPanel.Children.Clear();
        _categoryButtons.Clear();
        foreach (var category in Categories)
        {
            var button = new Button
            {
                Content = category,
                Style = (Style)Application.Current.Resources["PictureNavItemStyle"],
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            button.Click += (_, _) => ShowCategory(category);
            _categoryButtons[category] = button;
            CategoryPanel.Children.Add(button);
        }
        ShowCategory(_active);
    }

    private void ShowCategory(string category)
    {
        _active = category;
        foreach (var (name, button) in _categoryButtons)
        {
            var selected = name == category;
            button.Background = selected ? (Brush)Application.Current.Resources["PicxyPressedBrush"] : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            button.Foreground = selected ? (Brush)Application.Current.Resources["PicxyWhitePrimaryBrush"] : (Brush)Application.Current.Resources["PicxyWhiteSoftBrush"];
        }

        SettingsPanel.Children.Clear();
        if (_services is null) return;
        var s = _services.Settings;

        switch (category)
        {
            case "General":
                AddToggle("Check for updates on startup", "Queries the PICXY release feed once at launch.", s.CheckForUpdatesOnStartup, v => s.CheckForUpdatesOnStartup = v);
                AddToggle("Restore window position on launch", "Re-open at the last window size and location.", s.RestoreWindowOnLaunch, v => s.RestoreWindowOnLaunch = v);
                AddToggle("Minimize to notification area", "Keep PICXY running in the tray when the window is closed.", s.MinimizeToTray, v => s.MinimizeToTray = v);
                AddToggle("Send anonymous diagnostics", "Off by default. Nothing leaves your machine unless you enable this.", s.SendAnonymousDiagnostics, v => s.SendAnonymousDiagnostics = v);
                AddChoice("Telemetry verbosity", "How much runtime detail PICXY records.", ["Minimal", "Normal", "Verbose"], (int)s.TelemetryVerbosity, i => s.TelemetryVerbosity = (TelemetryVerbosity)i);
                break;

            case "Performance":
                AddToggle("Quick boot by default", "New devices load their last clean-shutdown snapshot instead of cold booting.", s.DefaultQuickBoot, v => s.DefaultQuickBoot = v);
                AddToggle("FPS limiter", "Caps the frame rate at the device's FPS limit.", s.EnableFpsLimiter, v => s.EnableFpsLimiter = v);
                AddToggle("VSync", "Synchronise rendering with the display refresh.", s.EnableVsync, v => s.EnableVsync = v);
                AddNumber("Default FPS limit", "15–240. Applied to newly created devices.", s.DefaultFpsLimit, 15, 240, 15, v => s.DefaultFpsLimit = (int)v);
                AddNumber("Telemetry poll interval (ms)", "How often CPU/RAM/FPS are sampled. 250–10000.", s.TelemetryPollIntervalMs, 250, 10000, 250, v => s.TelemetryPollIntervalMs = (int)v);
                AddToggle("Tune Android on boot (recommended)", "Halves the three animation scales and hides the \"System UI isn't responding\" dialog on every fresh boot. The single biggest speed win on an emulator.", s.TuneGuestOnBoot, v => s.TuneGuestOnBoot = v);
                AddToggle("Remove Android bloatware on boot", "Uninstalls Google Maps, YouTube Music, Digital Wellbeing and Emergency for the device user (pm uninstall --user 0). They return only after a factory reset.", s.RemoveBloatwareOnBoot, v => s.RemoveBloatwareOnBoot = v);
                AddToggle("Enroll a fingerprint on boot", "Sets a device PIN (1234) and enrolls fingerprint 1 through the emulator sensor, so Settings → Security → Fingerprint works like a real phone.", s.EnrollFingerprintOnBoot, v => s.EnrollFingerprintOnBoot = v);
                break;

            case "Graphics":
                // The old option list repeated "ANGLE (D3D11)" and mapped the index straight onto the
                // GpuMode enum, so picking "Host GPU" or "SwiftShader" saved the wrong renderer.
                AddChoice("Default GPU renderer", "Hardware GPU, ANGLE over Direct3D 11 (swangle), or SwiftShader software rendering.",
                    ["Auto", "Host GPU", "ANGLE over Direct3D 11", "SwiftShader"], GpuChoiceIndex(s.DefaultGpuMode),
                    i => s.DefaultGpuMode = i switch
                    {
                        1 => GpuMode.Host,
                        2 => GpuMode.AngleD3D11,
                        3 => GpuMode.SwiftShader,
                        _ => GpuMode.Auto
                    });
                AddNumber("Resolution scale (%)", "Internal render scale of the guest display. 25–200.", s.ResolutionScalePercent, 25, 200, 5, v => s.ResolutionScalePercent = (int)v);
                break;

            case "Display":
                AddToggle("Start devices in fullscreen", "The emulator window opens fullscreen.", s.StartInFullscreen, v => s.StartInFullscreen = v);
                AddToggle("Auto-rotate guest display", "Allow Android to rotate its own orientation.", s.AutoRotate, v => s.AutoRotate = v);
                break;

            case "Audio":
                AddToggle("Enable audio", "Forward Android audio to the Windows audio device.", s.EnableAudio, v => s.EnableAudio = v);
                AddNumber("Audio buffer (ms)", "10–500. Larger buffers are more tolerant of slow disks.", s.AudioBufferMs, 10, 500, 10, v => s.AudioBufferMs = (int)v);
                break;

            case "Network":
                AddToggle("Enable network", "Give the guest network access through the emulator's NAT.", s.EnableNetwork, v => s.EnableNetwork = v);
                AddToggle("Enable ADB bridge", "Allow PICXY to talk to devices over ADB.", s.EnableAdbBridge, v => s.EnableAdbBridge = v);
                break;

            case "Storage":
                AddNumber("Disk cache (MB)", "64–16384 MB used to cache system image reads.", s.DiskCacheMegabytes, 64, 16384, 64, v => s.DiskCacheMegabytes = (int)v);
                AddText("Custom storage root", "Leave empty for %LOCALAPPDATA%\\PICXY\\Emulator.", s.CustomStorageRoot ?? string.Empty, v => s.CustomStorageRoot = string.IsNullOrWhiteSpace(v) ? null : v);
                AddInfo("Current storage root", _services.Paths.Root);
                break;

            case "ADB":
                AddText("Custom adb.exe path", "Leave empty to use the platform-tools installed by PICXY.", s.CustomAdbPath ?? string.Empty, v => s.CustomAdbPath = string.IsNullOrWhiteSpace(v) ? null : v);
                AddToggle("Auto-connect on start", "Run 'adb connect' as soon as an emulator process starts.", s.AutoConnectOnStart, v => s.AutoConnectOnStart = v);
                AddInfo("Resolved adb path", _services.Adb.AdbPath);
                AddInfo("Platform tools installed", _services.Engine.IsAdbInstalled ? "yes" : "no — install from Diagnostics");
                break;

            case "Shared Folders":
                AddSharedFolders(s);
                break;

            case "Input":
                AddNumber("Mouse sensitivity", "1–100. Applies to pointer-to-touch translation.", s.MouseSensitivity, 1, 100, 1, v => s.MouseSensitivity = (int)v);
                AddToggle("Enable keyboard mapping", "Pass WASD and arrow keys to Android as hardware keys.", s.EnableKeyboardMapping, v => s.EnableKeyboardMapping = v);
                AddToggle("Enable gamepad", "Forward connected Windows gamepads to the emulator.", s.EnableGamepad, v => s.EnableGamepad = v);
                break;

            case "Virtualization":
                AddToggle("Prefer WHPX", "Use Windows Hypervisor Platform hardware acceleration when available.", s.PreferWhpx, v => s.PreferWhpx = v);
                AddToggle("Warn when virtualization is unavailable", "Show a clear warning instead of silently falling back.", s.WarnOnMissingVirtualization, v => s.WarnOnMissingVirtualization = v);
                AddToggle("Allow software emulation fallback", "Off by default. Software TCG is extremely slow and only useful for diagnosing.", s.AllowSoftwareFallback, v => s.AllowSoftwareFallback = v);
                AddInfo("Policy", "PICXY never disables Hyper-V, VBS, Memory Integrity or Defender, and never changes Windows settings without asking.");
                break;

            case "Advanced":
                AddToggle("Verbose logging", "Include debug-level messages in the log file.", s.VerboseLogging, v => s.VerboseLogging = v);
                AddNumber("Max log file size (MB)", "1–512.", s.MaxLogFileMegabytes, 1, 512, 1, v => s.MaxLogFileMegabytes = (int)v);
                AddNumber("Max rotated log files", "1–50.", s.MaxLogFiles, 1, 50, 1, v => s.MaxLogFiles = (int)v);
                break;

            case "Updates":
                AddChoice("Update channel", "Stable receives tested builds only.", ["stable", "beta"], s.UpdateChannel == "beta" ? 1 : 0, i => s.UpdateChannel = i == 1 ? "beta" : "stable");
                AddInfo("Current version", "0.1.0-alpha");
                AddInfo("Update policy", "Updates are downloaded from the official PICXY release feed over HTTPS and verified before installation.");
                break;
        }
    }

    private static int GpuChoiceIndex(GpuMode mode) => mode switch
    {
        GpuMode.Host => 1,
        GpuMode.AngleD3D11 or GpuMode.AngleIndirect => 2,
        GpuMode.SwiftShader => 3,
        _ => 0
    };

    // ── Row builders ─────────────────────────────────────────────────────────────
    private Grid Row(string title, string description, FrameworkElement control)
    {
        var grid = new Grid { Padding = new Thickness(16, 12, 16, 12), ColumnSpacing = 16, BorderBrush = (Brush)Application.Current.Resources["PicxyHairlineBrush"], BorderThickness = new Thickness(0, 0, 0, 1) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var stack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(new TextBlock { Text = title, Style = (Style)Application.Current.Resources["PicxyBodyText"], Foreground = (Brush)Application.Current.Resources["PicxyWhitePrimaryBrush"] });
        stack.Children.Add(new TextBlock { Text = description, Style = (Style)Application.Current.Resources["PicxyCaptionText"], MaxWidth = 560 });
        grid.Children.Add(stack);

        control.VerticalAlignment = VerticalAlignment.Center;
        if (control is not TextBlock) control.MinWidth = 180;
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        return grid;
    }

    private void AddToggle(string title, string description, bool value, Action<bool> setter)
    {
        var toggle = new ToggleSwitch { IsOn = value, OnContent = "On", OffContent = "Off", MinWidth = 0, Foreground = (Brush)Application.Current.Resources["PicxyWhitePrimaryBrush"] };
        toggle.Toggled += (_, _) => setter(toggle.IsOn);
        SettingsPanel.Children.Add(Row(title, description, toggle));
    }

    private void AddNumber(string title, string description, double value, double min, double max, double step, Action<double> setter)
    {
        var box = new NumberBox
        {
            Value = value,
            Minimum = min,
            Maximum = max,
            SmallChange = step,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            Width = 140,
            // PICXY palette instead of the default WinUI greys so the row matches the rest of the page.
            Background = (Brush)Application.Current.Resources["PicxyInnerBrush"],
            Foreground = (Brush)Application.Current.Resources["PicxyWhitePrimaryBrush"],
            BorderBrush = (Brush)Application.Current.Resources["PicxyHairlineBrush"],
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6)
        };
        box.ValueChanged += (_, e) => { if (!double.IsNaN(e.NewValue)) setter(e.NewValue); };
        SettingsPanel.Children.Add(Row(title, description, box));
    }

    private void AddText(string title, string description, string value, Action<string> setter)
    {
        var box = new TextBox
        {
            Text = value,
            Width = 260,
            Background = (Brush)Application.Current.Resources["PicxyInnerBrush"],
            Foreground = (Brush)Application.Current.Resources["PicxyWhitePrimaryBrush"],
            BorderBrush = (Brush)Application.Current.Resources["PicxyHairlineBrush"],
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6)
        };
        box.TextChanged += (_, _) => setter(box.Text);
        SettingsPanel.Children.Add(Row(title, description, box));
    }

    private void AddChoice(string title, string description, string[] options, int selected, Action<int> setter)
    {
        var combo = new ComboBox
        {
            ItemsSource = options,
            SelectedIndex = Math.Clamp(selected, 0, options.Length - 1),
            Width = 200
        };
        // Use the same combo style as Create Device so no category falls back to the stock WinUI look.
        if (Application.Current.Resources.TryGetValue("PicxyComboBoxStyle", out var comboStyle) && comboStyle is Style cs)
            combo.Style = cs;
        combo.SelectionChanged += (_, _) => { if (combo.SelectedIndex >= 0) setter(combo.SelectedIndex); };
        SettingsPanel.Children.Add(Row(title, description, combo));
    }

    private void AddInfo(string title, string value)
    {
        var block = new TextBlock
        {
            Text = value,
            Style = (Style)Application.Current.Resources["PicxyCaptionText"],
            MaxWidth = 420,
            TextWrapping = TextWrapping.Wrap
        };
        SettingsPanel.Children.Add(Row(title, string.Empty, block));
    }

    private void AddSharedFolders(AppSettings settings)
    {
        AddText("Add shared folder", "Windows path to share with Android. Press Enter or click Add.", string.Empty, _ => { });
        // The text row above is replaced by an explicit add control for clarity.
        SettingsPanel.Children.RemoveAt(SettingsPanel.Children.Count - 1);

        var input = new TextBox { PlaceholderText = @"C:\Users\you\Downloads", Width = 300 };
        var add = new Button { Content = "Add", Style = (Style)Application.Current.Resources["PicxySecondaryButtonStyle"] };
        add.Click += async (_, _) =>
        {
            var path = input.Text?.Trim();
            if (string.IsNullOrWhiteSpace(path)) return;
            if (!Directory.Exists(path))
            {
                SaveStatusText.Text = "Folder does not exist: " + path;
                return;
            }
            if (settings.SharedFolders.Contains(path, StringComparer.OrdinalIgnoreCase)) return;
            settings.SharedFolders.Add(path);
            await _services!.SaveSettingsAsync();
            input.Text = string.Empty;
            ShowCategory("Shared Folders");
        };
        var addRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        addRow.Children.Add(input);
        addRow.Children.Add(add);
        SettingsPanel.Children.Add(Row("Add shared folder", "Shared folders are exposed to Android through ADB push/pull and the emulator's shared-folder support.", addRow));

        if (settings.SharedFolders.Count == 0)
        {
            AddInfo("Shared folders", "None configured.");
            return;
        }
        foreach (var folder in settings.SharedFolders.ToList())
        {
            var remove = new Button { Content = "Remove", Style = (Style)Application.Current.Resources["PicxyDangerButtonStyle"] };
            remove.Click += async (_, _) =>
            {
                settings.SharedFolders.Remove(folder);
                await _services!.SaveSettingsAsync();
                ShowCategory("Shared Folders");
            };
            SettingsPanel.Children.Add(Row(folder, Directory.Exists(folder) ? "Exists" : "Folder is missing on disk", remove));
        }
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (_services is null) return;
        try
        {
            await _services.SaveSettingsAsync();
            SaveStatusText.Text = "Settings saved at " + DateTime.Now.ToString("HH:mm:ss") + ".";
            App.MainWindowInstance?.SetStatus("Settings saved.");
        }
        catch (Exception ex)
        {
            _services.Logger.Error("Settings", "Save failed", ex);
            SaveStatusText.Text = "Save failed: " + ex.Message;
        }
    }

    private void OnOpenFolderClick(object sender, RoutedEventArgs e)
    {
        if (_services is not null) MainWindow.OpenInExplorer(_services.Paths.Root);
    }
}
