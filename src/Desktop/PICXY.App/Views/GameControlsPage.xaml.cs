using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PICXY.App.Services;
using PICXY.Core.Models;

namespace PICXY.App.Views;

/// <summary>
/// Game Controls: real gaming profile settings applied to a device (resolution, refresh rate, FPS cap,
/// GPU renderer, fullscreen, keyboard passthrough), pointer sensitivity, and a live Windows gamepad scan
/// using documented <c>winmm</c> joystick APIs.
/// </summary>
public sealed partial class GameControlsPage : UserControl
{
    private AppServices? _services;
    private List<Instance> _devices = [];
    private bool _loading;

    public GameControlsPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            // Loaded fires for the child pages before MainWindow.Attach()/WirePages() runs, so the
            // combo contents must be (re)applied here as well as from Attach().
            EnsureChoices();
            _ = RefreshAsync();
        };
    }

    public void Attach(AppServices services)
    {
        _services = services;
        EnsureChoices();
        // Instances are loaded asynchronously by the shell after Attach(); without this event the
        // device list stayed empty when the page was opened before the store finished loading.
        services.Instances.InstancesChanged += () =>
        {
            if (DispatcherQueue.HasThreadAccess) _ = RefreshAsync();
            else DispatcherQueue.TryEnqueue(() => _ = RefreshAsync());
        };
        _ = RefreshAsync();
    }

    /// <summary>Creates the option lists once. Safe to call repeatedly.</summary>
    private void EnsureChoices()
    {
        if (ResolutionBox.Items.Count > 0) return;
        ResolutionBox.ItemsSource = new[] { "Native (profile)", "1280x720", "1600x900", "1920x1080", "2560x1440" };
        RefreshBox.ItemsSource = new[] { "60", "90", "120" };
        FpsBox.ItemsSource = new[] { "30", "60", "90", "120", "Unlimited (240)" };
        GpuBox.ItemsSource = new[] { "Auto (recommended)", "Host (hardware GPU)", "ANGLE (Direct3D 11)", "SwiftShader (software)" };
        ResolutionBox.SelectedIndex = 0;
        RefreshBox.SelectedIndex = 0;
        FpsBox.SelectedIndex = 1;
        GpuBox.SelectedIndex = 0;
    }

    public Task RefreshAsync()
    {
        if (_services is null) return Task.CompletedTask;
        _loading = true;
        try
        {
            var previouslySelected = (DeviceBox.SelectedItem as DeviceItem)?.Instance.Id;
            _devices = _services.Instances.Instances.ToList();
            // Items are DeviceItem objects; ToString() is the label (DisplayMemberPath set after
            // ItemsSource is ignored by the WinUI ComboBox, which left the list looking empty).
            DeviceBox.ItemsSource = _devices.Select(i => new DeviceItem(i)).ToList();
            DeviceBox.DisplayMemberPath = "Label";
            var index = _devices.FindIndex(i => i.Id == previouslySelected);
            DeviceBox.SelectedIndex = index >= 0 ? index : (_devices.Count > 0 ? 0 : -1);
            if (_devices.Count == 0) ResultText.Text = "No devices yet. Create one first.";
        }
        finally { _loading = false; }
        LoadDeviceIntoForm();
        return Task.CompletedTask;
    }

    private sealed class DeviceItem(Instance instance)
    {
        public Instance Instance { get; } = instance;
        public string Label => $"{Instance.Name} · {Instance.Status}";
        // WinUI shows ToString() when the item template cannot resolve a property; keep both in sync.
        public override string ToString() => Label;
    }

    private Instance? SelectedDevice => (DeviceBox.SelectedItem as DeviceItem)?.Instance;

    private void OnDeviceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        LoadDeviceIntoForm();
    }

    private void LoadDeviceIntoForm()
    {
        var device = SelectedDevice;
        if (device is null) return;
        _loading = true;
        try
        {
            ResolutionBox.SelectedIndex = device.Width == 1280 ? 1 : device.Width == 1600 ? 2 : device.Width == 1920 ? 3 : device.Width == 2560 ? 4 : 0;
            Select(RefreshBox, device.RefreshRate.ToString(CultureInfo.InvariantCulture));
            FpsBox.SelectedIndex = device.FpsLimit switch { 30 => 0, 60 => 1, 90 => 2, 120 => 3, _ => 4 };
            GpuBox.SelectedIndex = device.GpuMode switch { GpuMode.Host => 1, GpuMode.AngleIndirect or GpuMode.AngleD3D11 => 2, GpuMode.SwiftShader => 3, _ => 0 };
            VsyncSwitch.IsOn = device.EnableVsync;
            SensitivitySlider.Value = _services?.Settings.MouseSensitivity ?? 50;
            FullscreenSwitch.IsOn = _services?.Settings.StartInFullscreen ?? false;
            KeyboardSwitch.IsOn = _services?.Settings.EnableKeyboardMapping ?? true;
            DpadSwitch.IsOn = false;
        }
        finally { _loading = false; }
    }

    private static void Select(ComboBox box, string value)
    {
        if (box.ItemsSource is IEnumerable<string> items)
        {
            var index = items.ToList().IndexOf(value);
            if (index >= 0) box.SelectedIndex = index;
        }
    }

    private async void OnApplyClick(object sender, RoutedEventArgs e)
    {
        if (_services is null) return;
        var device = SelectedDevice;
        if (device is null) return;
        if (device.Status is InstanceStatus.Running or InstanceStatus.Starting)
        {
            ResultText.Text = "Stop the device before changing its gaming profile — the configuration is applied at start-up.";
            return;
        }

        ApplyButton.IsEnabled = false;
        try
        {
            var profile = DeviceProfileCatalog.Find(device.DeviceProfileId);
            switch (ResolutionBox.SelectedIndex)
            {
                case 1: device.Width = 1280; device.Height = 720; break;
                case 2: device.Width = 1600; device.Height = 900; break;
                case 3: device.Width = 1920; device.Height = 1080; break;
                case 4: device.Width = 2560; device.Height = 1440; break;
                default:
                    if (profile is not null) { device.Width = profile.Width; device.Height = profile.Height; }
                    break;
            }
            device.RefreshRate = int.TryParse(RefreshBox.SelectedItem as string, out var refresh) ? refresh : 60;
            device.FpsLimit = FpsBox.SelectedIndex switch { 0 => 30, 1 => 60, 2 => 90, 3 => 120, _ => 240 };
            device.GpuMode = GpuBox.SelectedIndex switch { 1 => GpuMode.Host, 2 => GpuMode.AngleIndirect, 3 => GpuMode.SwiftShader, _ => GpuMode.Auto };
            device.EnableVsync = VsyncSwitch.IsOn;

            await _services.Instances.UpdateAsync(device);

            _services.Settings.MouseSensitivity = (int)SensitivitySlider.Value;
            _services.Settings.StartInFullscreen = FullscreenSwitch.IsOn;
            _services.Settings.EnableKeyboardMapping = KeyboardSwitch.IsOn;
            await _services.SaveSettingsAsync();

            ResultText.Text = $"Gaming profile applied to '{device.Name}': {device.Width}x{device.Height} @{device.RefreshRate} Hz, {device.FpsLimit} FPS cap, GPU {device.GpuMode}.";
            App.MainWindowInstance?.SetStatus(ResultText.Text);
        }
        catch (Exception ex)
        {
            _services.Logger.Error("GameControls", "Apply failed", ex);
            ResultText.Text = "Apply failed: " + ex.Message;
        }
        finally { ApplyButton.IsEnabled = true; }
    }

    private void OnResetClick(object sender, RoutedEventArgs e)
    {
        var device = SelectedDevice;
        if (device is null) return;
        var profile = DeviceProfileCatalog.Find(device.DeviceProfileId);
        ResolutionBox.SelectedIndex = 0;
        RefreshBox.SelectedIndex = 0;
        FpsBox.SelectedIndex = 1;
        GpuBox.SelectedIndex = 0;
        SensitivitySlider.Value = 50;
        VsyncSwitch.IsOn = true;
        FullscreenSwitch.IsOn = false;
        KeyboardSwitch.IsOn = true;
        DpadSwitch.IsOn = false;
        ResultText.Text = profile is null ? "Defaults restored." : $"Defaults restored (profile {profile.Name}: {profile.Width}x{profile.Height}).";
    }

    // ── Gamepad scan (winmm) ──────────────────────────────────────────────────────────────
    private const int MaxJoy = 16;

    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    private static extern int joyGetNumDevs();

    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    private static extern uint joyGetDevCaps(IntPtr uJoyID, ref JOYCAPSW pjc, int cbjc);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct JOYCAPSW
    {
        public ushort wMid;
        public ushort wPid;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szPname;
        public uint wXmin, wXmax, wYmin, wYmax, wZmin, wZmax;
        public uint wNumButtons, wPeriodMin, wPeriodMax;
        public uint wRmin, wRmax, wUmin, wUmax, wVmin, wVmax;
        public uint wCaps, wMaxAxes, wMaxButtons;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szRegKey;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szOEMVxD;
    }

    private void OnScanGamepadsClick(object sender, RoutedEventArgs e)
    {
        GamepadPanel.Children.Clear();
        try
        {
            var count = joyGetNumDevs();
            var found = 0;
            for (var i = 0; i < Math.Min(count, MaxJoy); i++)
            {
                var caps = new JOYCAPSW();
                if (joyGetDevCaps((IntPtr)i, ref caps, Marshal.SizeOf<JOYCAPSW>()) == 0)
                {
                    found++;
                    GamepadPanel.Children.Add(new TextBlock
                    {
                        Text = $"Controller {found}: {caps.szPname} · {caps.wNumButtons} buttons · {caps.wMaxAxes} axes",
                        Style = (Style)Application.Current.Resources["PicxyBodyText"],
                        Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["PicxyWhitePrimaryBrush"]
                    });
                }
            }
            if (found == 0)
                GamepadPanel.Children.Add(new TextBlock { Text = "No controller detected by Windows. Connect a gamepad and scan again.", Style = (Style)Application.Current.Resources["PicxyBodyText"] });
        }
        catch (Exception ex)
        {
            GamepadPanel.Children.Add(new TextBlock { Text = "Controller scan failed: " + ex.Message, Style = (Style)Application.Current.Resources["PicxyBodyText"] });
        }
    }
}
