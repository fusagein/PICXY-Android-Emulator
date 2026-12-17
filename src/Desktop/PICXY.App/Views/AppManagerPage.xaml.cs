using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PICXY.ADB;
using PICXY.App.Services;
using PICXY.Core.Models;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace PICXY.App.Views;

/// <summary>App Manager: list, install (including drag-and-drop), launch and uninstall Android packages.</summary>
public sealed partial class AppManagerPage : UserControl
{
    private AppServices? _services;
    private bool _loading;
    private List<Instance> _devices = [];

    public AppManagerPage()
    {
        InitializeComponent();
    }

    public void Attach(AppServices services)
    {
        _services = services;
        services.Instances.InstancesChanged += () => DispatcherQueue.TryEnqueue(async () => await RefreshAsync());
        services.Instances.InstanceStateChanged += instance => DispatcherQueue.TryEnqueue(async () => await RefreshAsync());
        _ = RefreshAsync();
    }

    public async Task RefreshAsync()
    {
        if (_services is null) return;
        _loading = true;
        try
        {
            var previousId = (DeviceBox.SelectedItem as DeviceItem)?.Instance.Id;
            _devices = _services.Instances.Instances.Where(i => i.Status == InstanceStatus.Running).ToList();
            DeviceBox.ItemsSource = _devices.Select(i => new DeviceItem(i)).ToList();
            DeviceBox.DisplayMemberPath = "Label";

            var target = DevicePreselection.Selected;
            DevicePreselection.Selected = null;
            var desired = _devices.FirstOrDefault(i => i.Id == (target?.Id ?? previousId)) ?? _devices.FirstOrDefault();
            if (desired is not null)
            {
                DeviceBox.SelectedIndex = _devices.IndexOf(desired);
            }
            else
            {
                DeviceBox.SelectedIndex = -1;
                PackageList.Children.Clear();
                StatusText.Text = "No running device. Start a device from My Devices, then return here to manage its apps.";
                SubStatusText.Text = string.Empty;
            }
        }
        finally { _loading = false; }

        await LoadPackagesAsync();
    }

    private sealed class DeviceItem(Instance instance)
    {
        public Instance Instance { get; } = instance;
        public string Label => $"{Instance.Name} ({Instance.Status})";
    }

    private Instance? SelectedDevice => (DeviceBox.SelectedItem as DeviceItem)?.Instance;

    private async void OnDeviceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        await LoadPackagesAsync();
    }

    private async Task LoadPackagesAsync()
    {
        if (_services is null) return;
        var device = SelectedDevice;
        if (device is null) return;

        StatusText.Text = "Reading installed applications…";
        SubStatusText.Text = string.Empty;
        PackageList.Children.Clear();

        var serial = _services.Instances.SerialFor(device);
        IReadOnlyList<InstalledPackage> packages;
        try
        {
            packages = await _services.Adb.ListPackagesAsync(serial, includeSystem: false);
            if (packages.Count == 0)
                packages = await _services.Adb.ListPackagesAsync(serial, includeSystem: true);
        }
        catch (Exception ex)
        {
            _services.Logger.Error("AppManager", "Package listing failed", ex);
            StatusText.Text = "Could not read packages: " + ex.Message;
            return;
        }

        StatusText.Text = packages.Count == 0
            ? "No applications found on this device."
            : $"{packages.Count} applications on {device.Name}.";
        SubStatusText.Text = $"ADB serial {serial} · ADB {( _services.Adb.IsAvailable ? "available" : "not installed")}";

        foreach (var package in packages) PackageList.Children.Add(BuildRow(package, serial));
    }

    private Border BuildRow(InstalledPackage package, string serial)
    {
        var row = new Border
        {
            Background = (Brush)Application.Current.Resources["PicxyCardBrush"],
            BorderBrush = (Brush)Application.Current.Resources["PicxyHairlineBrush"],
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 10, 14, 10)
        };
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var stack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(new TextBlock
        {
            Text = package.PackageName,
            Style = (Style)Application.Current.Resources["PicxyBodyText"],
            Foreground = (Brush)Application.Current.Resources["PicxyWhitePrimaryBrush"],
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        stack.Children.Add(new TextBlock
        {
            Text = $"{(string.IsNullOrEmpty(package.VersionName) ? "version unknown" : "v" + package.VersionName)} · {(package.IsSystem ? "system app" : "user app")}",
            Style = (Style)Application.Current.Resources["PicxyCaptionText"]
        });
        grid.Children.Add(stack);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var launch = new Button { Content = "Launch", Style = (Style)Application.Current.Resources["PicxySecondaryButtonStyle"] };
        launch.Click += async (_, _) =>
        {
            launch.IsEnabled = false;
            var ok = await _services!.Adb.LaunchAppAsync(serial, package.PackageName);
            SubStatusText.Text = ok ? $"Launched {package.PackageName}" : $"No launchable activity found in {package.PackageName}";
            await Task.Delay(400);
            launch.IsEnabled = true;
        };
        actions.Children.Add(launch);

        if (!package.IsSystem)
        {
            var uninstall = new Button { Content = "Uninstall", Style = (Style)Application.Current.Resources["PicxyDangerButtonStyle"] };
            uninstall.Click += async (_, _) =>
            {
                uninstall.IsEnabled = false;
                var result = await _services!.Adb.UninstallAsync(serial, package.PackageName);
                SubStatusText.Text = result.Success ? $"Uninstalled {package.PackageName}" : $"Uninstall failed: {result.Combined.Trim()}";
                await LoadPackagesAsync();
            };
            actions.Children.Add(uninstall);
        }

        Grid.SetColumn(actions, 1);
        grid.Children.Add(actions);
        row.Child = grid;
        return row;
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async void OnInstallClick(object sender, RoutedEventArgs e)
    {
        if (_services is null) return;
        var device = SelectedDevice;
        if (device is null)
        {
            SubStatusText.Text = "Start a device first — APKs are installed into a running Android instance.";
            return;
        }

        var picker = new FileOpenPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindowInstance));
        picker.FileTypeFilter.Add(".apk");
        var files = await picker.PickMultipleFilesAsync();
        if (files is null || files.Count == 0) return;
        await InstallAsync(device, files.Select(f => f.Path).ToList());
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "Install APK";
            e.DragUIOverride.IsCaptionVisible = true;
        }
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var device = SelectedDevice;
        if (device is null)
        {
            SubStatusText.Text = "Start a device first — then drop APK files here.";
            return;
        }
        var items = await e.DataView.GetStorageItemsAsync();
        var apks = items.OfType<StorageFile>()
            .Where(f => f.FileType.Equals(".apk", StringComparison.OrdinalIgnoreCase))
            .Select(f => f.Path)
            .ToList();
        if (apks.Count == 0)
        {
            SubStatusText.Text = "Only .apk files can be installed by drag-and-drop.";
            return;
        }
        await InstallAsync(device, apks);
    }

    private async Task InstallAsync(Instance device, List<string> apkPaths)
    {
        if (_services is null) return;
        var serial = _services.Instances.SerialFor(device);
        StatusText.Text = $"Installing {apkPaths.Count} package(s) into {device.Name}…";
        var failures = 0;
        foreach (var path in apkPaths)
        {
            SubStatusText.Text = $"Installing {Path.GetFileName(path)}…";
            var result = await _services.Adb.InstallApkAsync(serial, path);
            var ok = result.Success && !result.Combined.Contains("Failure", StringComparison.OrdinalIgnoreCase);
            if (!ok)
            {
                failures++;
                SubStatusText.Text = $"Failed: {Path.GetFileName(path)} — {result.Combined.Trim()}";
            }
        }
        StatusText.Text = failures == 0
            ? $"Installed {apkPaths.Count} package(s) successfully."
            : $"{apkPaths.Count - failures} installed, {failures} failed.";
        await LoadPackagesAsync();
    }
}
