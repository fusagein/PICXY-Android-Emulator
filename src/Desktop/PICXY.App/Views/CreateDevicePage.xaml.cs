using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PICXY.App.Services;
using PICXY.Core.Models;

namespace PICXY.App.Views;

/// <summary>Create Device / Configure Device form. Validates against <see cref="Instance.Validate"/> before saving.</summary>
public sealed partial class CreateDevicePage : UserControl
{
    private AppServices? _services;
    private Action<string>? _navigate;
    private Instance? _editing;
    private bool _initialising;

    public CreateDevicePage()
    {
        InitializeComponent();
        Loaded += (_, _) => Initialise();
    }

    public void Attach(AppServices services, Action<string> navigate)
    {
        _services = services;
        _navigate = navigate;
    }

    private void Initialise()
    {
        if (_services is null || _initialising || VersionBox.Items.Count > 0) return;
        _initialising = true;
        try
        {
            VersionBox.ItemsSource = AndroidCatalog.Supported.Select(v => v.DisplayName).ToList();
            VersionBox.SelectedIndex = 1; // Android 14

            ProfileBox.ItemsSource = DeviceProfileCatalog.Profiles.Select(p => p.Name).ToList();
            ProfileBox.SelectedIndex = 0;

            CoresBox.ItemsSource = Enumerable.Range(1, 8).Select(n => n.ToString(CultureInfo.InvariantCulture)).ToList();
            RamBox.ItemsSource = new[] { "1024", "1536", "2048", "3072", "4096", "6144", "8192", "12288", "16384" };
            StorageBox.ItemsSource = new[] { "4096", "8192", "16384", "32768", "65536" };
            RefreshBox.ItemsSource = new[] { "60", "90", "120" };
            GpuBox.ItemsSource = new[] { "Auto (recommended)", "Host (hardware GPU)", "ANGLE (Direct3D 11)", "SwiftShader (software)" };

            CoresBox.SelectedIndex = 3;
            RamBox.SelectedIndex = 4;
            StorageBox.SelectedIndex = 1;
            RefreshBox.SelectedIndex = 0;
            GpuBox.SelectedIndex = 0;

            QuickBootSwitch.IsOn = true;
            AccelerationSwitch.IsOn = true;
            AudioSwitch.IsOn = true;
            WifiSwitch.IsOn = true;
            HeadlessSwitch.IsOn = false;

            ApplyProfileSelection();
            if (DevicePreselection.Editing is { } editing)
            {
                LoadInstance(editing);
                DevicePreselection.Editing = null;
            }
            else
            {
                NameBox.Text = _services.Instances.NextAvailableName();
                FormTitle.Text = "New device";
                SaveButton.Content = "Create device";
            }
        }
        finally { _initialising = false; }
    }

    private void LoadInstance(Instance instance)
    {
        _editing = instance;
        FormTitle.Text = $"Configure — {instance.Name}";
        SaveButton.Content = "Save changes";
        CancelButton.Content = "Cancel edit";

        NameBox.Text = instance.Name;
        var versionIndex = AndroidCatalog.Supported.ToList().FindIndex(v => v.Id == instance.AndroidVersionId);
        if (versionIndex >= 0) VersionBox.SelectedIndex = versionIndex;
        var profileIndex = DeviceProfileCatalog.Profiles.ToList().FindIndex(p => p.Id == instance.DeviceProfileId);
        if (profileIndex >= 0) ProfileBox.SelectedIndex = profileIndex;

        SelectString(CoresBox, instance.CpuCores.ToString(CultureInfo.InvariantCulture));
        SelectString(RamBox, instance.RamMegabytes.ToString(CultureInfo.InvariantCulture));
        SelectString(StorageBox, instance.InternalStorageMegabytes.ToString(CultureInfo.InvariantCulture));
        SelectString(RefreshBox, instance.RefreshRate.ToString(CultureInfo.InvariantCulture));
        ResolutionBox.Text = $"{instance.Width}x{instance.Height}";
        DpiBox.Text = instance.Dpi.ToString(CultureInfo.InvariantCulture);

        GpuBox.SelectedIndex = instance.GpuMode switch
        {
            GpuMode.Host => 1,
            GpuMode.AngleIndirect or GpuMode.AngleD3D11 => 2,
            GpuMode.SwiftShader => 3,
            _ => 0
        };

        QuickBootSwitch.IsOn = instance.QuickBoot;
        AccelerationSwitch.IsOn = instance.UseHardwareAcceleration;
        AudioSwitch.IsOn = instance.EnableAudio;
        WifiSwitch.IsOn = instance.EnableWifi;
        HeadlessSwitch.IsOn = instance.HeadlessStart;
        FpsBox.Value = instance.FpsLimit;
    }

    private static void SelectString(ComboBox box, string value)
    {
        if (box.ItemsSource is IEnumerable<string> items)
        {
            var index = items.ToList().IndexOf(value);
            if (index >= 0) box.SelectedIndex = index;
        }
    }

    private void OnVersionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initialising) return;
        var selected = VersionBox.SelectedIndex >= 0 ? AndroidCatalog.Supported[VersionBox.SelectedIndex] : null;
        if (selected is null) return;
        RamLabel.Text = $"RAM (MB) — {selected.DisplayName}";
    }

    private void OnProfileChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initialising) return;
        ApplyProfileSelection();
    }

    private void ApplyProfileSelection()
    {
        if (ProfileBox.SelectedIndex < 0 || ProfileBox.SelectedIndex >= DeviceProfileCatalog.Profiles.Count) return;
        var profile = DeviceProfileCatalog.Profiles[ProfileBox.SelectedIndex];
        ResolutionBox.Text = $"{profile.Width}x{profile.Height}";
        DpiBox.Text = profile.Dpi.ToString(CultureInfo.InvariantCulture);
        SelectString(RefreshBox, profile.RefreshRate.ToString(CultureInfo.InvariantCulture));
    }

    private Instance BuildInstance()
    {
        var version = AndroidCatalog.Supported[Math.Max(0, VersionBox.SelectedIndex)];
        var profile = DeviceProfileCatalog.Profiles[Math.Max(0, ProfileBox.SelectedIndex)];

        var (width, height) = ParseResolution(ResolutionBox.Text, profile.Width, profile.Height);
        var dpi = int.TryParse(DpiBox.Text, out var parsedDpi) ? parsedDpi : profile.Dpi;

        int cores = int.TryParse(CoresBox.SelectedItem as string, out var c) ? c : 4;
        int ram = int.TryParse(RamBox.SelectedItem as string, out var r) ? r : 4096;
        int storage = int.TryParse(StorageBox.SelectedItem as string, out var s) ? s : 8192;
        int refresh = int.TryParse(RefreshBox.SelectedItem as string, out var rfh) ? rfh : 60;

        var instance = _editing ?? new Instance();
        instance.Name = string.IsNullOrWhiteSpace(NameBox.Text) ? "PICXY Device" : NameBox.Text.Trim();
        instance.AndroidVersionId = version.Id;
        instance.DeviceProfileId = profile.Id;
        instance.CpuCores = cores;
        instance.RamMegabytes = ram;
        instance.InternalStorageMegabytes = storage;
        instance.Width = width;
        instance.Height = height;
        instance.Dpi = dpi;
        instance.RefreshRate = refresh;
        instance.GpuMode = GpuBox.SelectedIndex switch
        {
            1 => GpuMode.Host,
            2 => GpuMode.AngleIndirect,
            3 => GpuMode.SwiftShader,
            _ => GpuMode.Auto
        };
        instance.QuickBoot = QuickBootSwitch.IsOn;
        instance.UseHardwareAcceleration = AccelerationSwitch.IsOn;
        instance.EnableAudio = AudioSwitch.IsOn;
        instance.EnableWifi = WifiSwitch.IsOn;
        instance.HeadlessStart = HeadlessSwitch.IsOn;
        instance.FpsLimit = double.IsNaN(FpsBox.Value) ? 60 : (int)FpsBox.Value;
        instance.EnableVsync = true;
        return instance;
    }

    private static (int Width, int Height) ParseResolution(string? text, int fallbackWidth, int fallbackHeight)
    {
        if (string.IsNullOrWhiteSpace(text)) return (fallbackWidth, fallbackHeight);
        var parts = text.ToLowerInvariant().Replace("×", "x").Split('x', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 2 && int.TryParse(parts[0], out var w) && int.TryParse(parts[1], out var h) && w > 0 && h > 0)
            return (w, h);
        return (fallbackWidth, fallbackHeight);
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (_services is null) return;
        SaveButton.IsEnabled = false;
        try
        {
            var candidate = BuildInstance();
            var errors = candidate.Validate().ToList();
            ShowValidation(errors);
            if (errors.Count > 0) return;

            if (_editing is null)
            {
                var created = await _services.Instances.CreateAsync(candidate);
                App.MainWindowInstance?.SetStatus($"Device '{created.Name}' created.");
            }
            else
            {
                await _services.Instances.UpdateAsync(candidate);
                App.MainWindowInstance?.SetStatus($"Device '{candidate.Name}' updated.");
                _editing = null;
            }
            ResetForm();
            _navigate?.Invoke("devices");
        }
        catch (Exception ex)
        {
            _services.Logger.Error("CreateDevice", "Save failed", ex);
            ShowValidation([ex.Message]);
        }
        finally { SaveButton.IsEnabled = true; }
    }

    private async void OnRecommendClick(object sender, RoutedEventArgs e)
    {
        if (_services is null) return;
        try
        {
            var hardware = await _services.DetectHardwareAsync();
            var draft = _services.Hardware.ApplyRecommendations(new Instance(), hardware);
            SelectString(CoresBox, draft.CpuCores.ToString(CultureInfo.InvariantCulture));
            SelectString(RamBox, draft.RamMegabytes.ToString(CultureInfo.InvariantCulture));
            SelectString(StorageBox, draft.InternalStorageMegabytes.ToString(CultureInfo.InvariantCulture));
            AccelerationSwitch.IsOn = draft.UseHardwareAcceleration;
            GpuBox.SelectedIndex = draft.GpuMode switch { GpuMode.SwiftShader => 3, _ => 0 };
            App.MainWindowInstance?.SetStatus($"Recommendations applied for {hardware.Cpu.Model} ({hardware.Cpu.LogicalCores} threads, {hardware.TotalRamMegabytes} MB RAM).");
        }
        catch (Exception ex)
        {
            _services.Logger.Error("CreateDevice", "Hardware recommendation failed", ex);
        }
    }

    private void OnResetClick(object sender, RoutedEventArgs e)
    {
        if (_editing is not null)
        {
            LoadInstance(_editing);
            return;
        }
        ResetForm();
    }

    private void ResetForm()
    {
        _initialising = true;
        try
        {
            VersionBox.SelectedIndex = 1;
            ProfileBox.SelectedIndex = 0;
            CoresBox.SelectedIndex = 3;
            RamBox.SelectedIndex = 4;
            StorageBox.SelectedIndex = 1;
            RefreshBox.SelectedIndex = 0;
            GpuBox.SelectedIndex = 0;
            QuickBootSwitch.IsOn = true;
            AccelerationSwitch.IsOn = true;
            AudioSwitch.IsOn = true;
            WifiSwitch.IsOn = true;
            HeadlessSwitch.IsOn = false;
            FpsBox.Value = 60;
            NameBox.Text = _services?.Instances.NextAvailableName() ?? "PICXY Device";
            ApplyProfileSelection();
            ShowValidation([]);
            _editing = null;
            FormTitle.Text = "New device";
            SaveButton.Content = "Create device";
            CancelButton.Content = "Reset";
        }
        finally { _initialising = false; }
    }

    private void ShowValidation(IReadOnlyList<string> errors)
    {
        ValidationList.Children.Clear();
        ValidationBox.Visibility = errors.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var error in errors)
            ValidationList.Children.Add(new TextBlock { Text = "• " + error, Style = (Style)Application.Current.Resources["PicxyBodyText"] });
    }
}
