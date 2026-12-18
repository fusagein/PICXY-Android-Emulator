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
    private bool _initialised;

    public CreateDevicePage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            // WinUI raises Loaded for a page while its parent window is still being set up, i.e. BEFORE
            // MainWindow.WirePages() calls Attach(). Populating the form only from Loaded therefore left
            // every ComboBox empty when the app first opened. EnsureInitialised() is idempotent and is
            // called from both Attach() and Loaded, so whichever happens first wins.
            EnsureInitialised();
            ApplyPendingEditing();
        };
    }

    public void Attach(AppServices services, Action<string> navigate)
    {
        _services = services;
        _navigate = navigate;
        EnsureInitialised();
        ApplyPendingEditing();
    }

    /// <summary>Fills every control once the services are available. Safe to call repeatedly.</summary>
    private void EnsureInitialised()
    {
        if (_services is null || _initialising || _initialised) return;
        _initialising = true;
        try
        {
            ProfileBox.ItemsSource = DeviceProfileCatalog.Profiles.Select(p => p.Name).ToList();
            ProfileBox.SelectedIndex = 0;
            IdentityBox.ItemsSource = AndroidCatalog.DeviceIdentityPresets.Select(p => p.Label).ToList();
            IdentityBox.SelectedIndex = 0;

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
            _ = ShowAccelerationHintAsync();
            WifiSwitch.IsOn = true;
            HeadlessSwitch.IsOn = false;

            ApplyProfileSelection();
            NameBox.Text = _services.Instances.NextAvailableName();
            FormTitle.Text = "New device";
            SaveButton.Content = "Create device";
            _initialised = true;

            // Size the device from the host instead of hard-coded numbers: 4 cores / 4 GB on a
            // 4-thread, 16 GB machine left the guest starved and showed up as "System UI isn't
            // responding". The recommendation (all threads, ~6 GB, GPU mode that matches the card)
            // is applied once the hardware probe returns, and only while the user has not touched
            // the form.
            _ = ApplyHardwareRecommendationsAsync();
        }
        finally { _initialising = false; }
    }

    /// <summary>True when the form still holds the untouched default choices (3 cores / 4096 MB /
    /// 8192 MB / Auto). Only then may the hardware recommendation overwrite them.</summary>
    private bool IsPristineDefaults() =>
        CoresBox.SelectedIndex == 3 && RamBox.SelectedIndex == 4 && StorageBox.SelectedIndex == 1 && GpuBox.SelectedIndex == 0;

    private async Task ApplyHardwareRecommendationsAsync()
    {
        if (_services is null) return;
        try
        {
            var hardware = await _services.DetectHardwareAsync();
            if (!IsPristineDefaults()) return;
            var draft = _services.Hardware.ApplyRecommendations(new Instance(), hardware);
            SelectString(CoresBox, draft.CpuCores.ToString(CultureInfo.InvariantCulture));
            SelectString(RamBox, draft.RamMegabytes.ToString(CultureInfo.InvariantCulture));
            SelectString(StorageBox, draft.InternalStorageMegabytes.ToString(CultureInfo.InvariantCulture));
            AccelerationSwitch.IsOn = draft.UseHardwareAcceleration;
            GpuBox.SelectedIndex = draft.GpuMode switch
            {
                GpuMode.Host => 1,
                GpuMode.AngleIndirect or GpuMode.AngleD3D11 => 2,
                GpuMode.SwiftShader => 3,
                _ => 0
            };
            RecommendationNote.Text = $"Sized for this PC: {draft.CpuCores} cores · {draft.RamMegabytes} MB RAM · " +
                                      $"{hardware.PrimaryGpu?.Name ?? "no dedicated GPU"}.";
        }
        catch (Exception ex)
        {
            _services.Logger.Debug("CreateDevice", $"Hardware sizing skipped: {ex.Message}");
        }
    }



    /// <summary>Applies a device queued by the 'Configure' button on My Devices (may arrive before or after Loaded).</summary>
    private void ApplyPendingEditing()
    {
        if (_services is null || _initialising || !_initialised) return;
        if (DevicePreselection.Editing is not { } editing) return;
        DevicePreselection.Editing = null;
        LoadInstance(editing);
    }

    /// <summary>
    /// Called by the shell every time this page becomes visible. The page lives in the window for the
    /// whole session, so its Loaded event only ever fires once — without this hook the form stayed
    /// blank and 'Configure' never loaded the device it was given.
    /// </summary>
    public void OnNavigatedTo()
    {
        EnsureInitialised();
        if (!_initialised) return;
        // Configure: load the device that was queued.
        if (DevicePreselection.Editing is not null) ApplyPendingEditing();
        // Otherwise leave whatever is in the form alone - a draft the user is still typing must survive
        // a trip to another section and back.
    }

    private void LoadInstance(Instance instance)
    {
        _editing = instance;
        FormTitle.Text = $"Configure — {instance.Name}";
        SaveButton.Content = "Save changes";
        CancelButton.Content = "Cancel edit";

        NameBox.Text = instance.Name;
        var identityIdx = Array.FindIndex(AndroidCatalog.DeviceIdentityPresets,
            p => string.Equals(p.Id, instance.DeviceIdentityId, StringComparison.OrdinalIgnoreCase));
        IdentityBox.SelectedIndex = identityIdx >= 0 ? identityIdx : 0;
        var profileIndex = DeviceProfileCatalog.Profiles.ToList().FindIndex(p => p.Id == instance.DeviceProfileId);
        if (profileIndex >= 0) ProfileBox.SelectedIndex = profileIndex;

        SelectString(CoresBox, instance.CpuCores.ToString(CultureInfo.InvariantCulture));
        UpdateVersionHint();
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

    /// <summary>Explains what the Hardware acceleration switch means on THIS PC, using the real
    /// WHPX probe: with acceleration on and no WHPX the emulator refuses to start.</summary>
    private async Task ShowAccelerationHintAsync()
    {
        if (_services is null || AccelerationHint is null) return;
        try
        {
            var hardware = await _services.Hardware.DetectAsync();
            AccelerationHint.Text = hardware.AccelerationAvailable
                ? $"{hardware.AccelerationKind} is available on this PC — keep this On for near-native speed."
                : "No CPU accelerator on this PC yet. Open Diagnostics and click 'Install acceleration driver (AEHD)', or enable 'Windows Hypervisor Platform' in Windows features and reboot. Software emulation is not a usable fallback for an x86_64 image.";
        }
        catch { /* the hint is cosmetic */ }
    }

    private void UpdateVersionHint()
    {
        var selected = AndroidCatalog.Default;
        RamLabel.Text = $"RAM (MB) — {selected.DisplayName}";
        if (VersionLabel is not null)
            VersionLabel.Text = $"{selected.DisplayName} · API {selected.ApiLevel} · {selected.Abi}";
        if (VersionHint is null) return;
        var installed = _services?.Engine.IsSystemImageInstalled(selected.SystemImagePackage) ?? false;
        VersionHint.Text = installed
            ? "Bundled with PICXY and ready to boot offline — nothing to download."
            : "The bundled image is being unpacked on first start.";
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
        var version = AndroidCatalog.Default;
        var profile = DeviceProfileCatalog.Profiles[Math.Clamp(ProfileBox.SelectedIndex, 0, DeviceProfileCatalog.Profiles.Count - 1)];

        var (width, height) = ParseResolution(ResolutionBox.Text, profile.Width, profile.Height);
        var dpi = int.TryParse(DpiBox.Text, out var parsedDpi) ? parsedDpi : profile.Dpi;

        int cores = int.TryParse(CoresBox.SelectedItem as string, out var c) ? c : 4;
        int ram = int.TryParse(RamBox.SelectedItem as string, out var r) ? r : 4096;
        int storage = int.TryParse(StorageBox.SelectedItem as string, out var s) ? s : 8192;
        int refresh = int.TryParse(RefreshBox.SelectedItem as string, out var rfh) ? rfh : 60;

        var identityIndex = Math.Clamp(IdentityBox.SelectedIndex, 0, AndroidCatalog.DeviceIdentityPresets.Length - 1);

        var instance = _editing ?? new Instance();
        instance.Name = string.IsNullOrWhiteSpace(NameBox.Text) ? "PICXY Device" : NameBox.Text.Trim();
        instance.DeviceIdentityId = AndroidCatalog.DeviceIdentityPresets[identityIndex].Id;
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
            // There is a single Android release (the bundled Android 14 image), so the only thing
            // that can be wrong is the configuration itself. A missing image is repaired when Start
            // is pressed, never here.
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
            UpdateVersionHint();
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
