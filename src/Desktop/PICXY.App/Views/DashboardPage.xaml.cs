using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PICXY.App.Services;
using PICXY.Core.Models;

namespace PICXY.App.Views;

/// <summary>Dashboard: instance counts, live resource usage, quick launch and recent activity.</summary>
public sealed partial class DashboardPage : UserControl
{
    private AppServices? _services;
    private Action<string>? _navigate;
    private Action? _createDevice;
    private DispatcherTimer? _timer;

    public DashboardPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (_timer is null)
            {
                _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                _timer.Tick += (_, _) => UpdateMetrics();
            }
            _timer.Start();
            _ = RefreshAsync();
        };
        Unloaded += (_, _) => _timer?.Stop();
    }

    public void Attach(AppServices services, Action<string> navigate, Action createDevice)
    {
        _services = services;
        _navigate = navigate;
        _createDevice = createDevice;
        _services.Logger.LineWritten += OnLogLine;
        // Loaded already fired (and returned early) before the services were wired, so refresh now.
        _ = RefreshAsync();
    }

    private readonly Queue<string> _activity = new();
    private readonly object _activitySync = new();

    private void OnLogLine(string line)
    {
        lock (_activitySync)
        {
            _activity.Enqueue(line);
            while (_activity.Count > 8) _activity.Dequeue();
        }
    }

    public async Task RefreshAsync()
    {
        if (_services is null) return;
        UpdateMetrics();
        await BuildQuickLaunchAsync();
        BuildVersions();
        BuildActivity();
        await EnsureProvisionedAsync();
    }

    // ── First-run engine provisioning ─────────────────────────────────────────────
    private bool _provisioning;

    private async Task EnsureProvisionedAsync()
    {
        if (_services is null || _provisioning) return;
        if (!_services.Provisioner.NeedsProvisioning)
        {
            SetupBanner.Visibility = Visibility.Collapsed;
            return;
        }
        await RunProvisioningAsync();
    }

    private async Task RunProvisioningAsync()
    {
        if (_services is null || _provisioning) return;
        _provisioning = true;
        SetupBanner.Visibility = Visibility.Visible;
        SetupTitle.Text = "Setting up PICXY Android Emulator";
        SetupMessage.Text = _services.Provisioner.HasOfflineBundle
            ? "PICXY is installing the bundled Android Emulator, ADB and the Android 14 system image from inside the app folder. No internet connection is needed — the 4 GB system image is unpacked once (this takes about a minute)."
            : "PICXY is downloading the official Android Emulator, ADB and the Android 14 system image from Google. One-time setup (~2 GB) — you can keep using the app while it runs.";
        SetupRetryButton.Visibility = Visibility.Collapsed;

        try
        {
            var progress = new Progress<(string Message, double Percent)>(p =>
            {
                SetupBar.Value = p.Percent;
                SetupDetail.Text = p.Message;
            });
            var ok = await _services.Provisioner.ProvisionAsync(progress);
            if (ok)
            {
                SetupBanner.Visibility = Visibility.Collapsed;
                App.MainWindowInstance?.SetStatus("Engine ready. Create a device and press Start.");
            }
            else
            {
                SetupTitle.Text = "Setup needs your attention";
                SetupRetryButton.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            _provisioning = false;
            UpdateMetrics();
            BuildVersions();
        }
    }

    private async void OnSetupRetryClick(object sender, RoutedEventArgs e) => await RunProvisioningAsync();

    private void UpdateMetrics()
    {
        if (_services is null) return;
        var instances = _services.Instances.Instances;

        TotalInstancesText.Text = instances.Count.ToString(CultureInfo.InvariantCulture);
        RunningInstancesText.Text = _services.Instances.RunningCount.ToString(CultureInfo.InvariantCulture);
        TotalInstancesHint.Text = instances.Count == 1 ? "created device" : "created devices";
        RunningHint.Text = _services.Instances.RunningCount == 1 ? "active emulator" : "active emulators";

        double cpu = 0;
        long ram = 0;
        foreach (var instance in instances.Where(i => i.ProcessId is not null))
        {
            var telemetry = _services.Instances.TelemetryFor(instance.Id);
            cpu += telemetry.CpuPercent;
            ram += telemetry.RamBytes;
        }
        CpuText.Text = $"{cpu:F1}%";
        CpuHint.Text = _services.Instances.RunningCount == 0 ? "no emulator running" : "emulator processes";
        RamText.Text = $"{ram / 1048576.0:F0} MB";
        RamHint.Text = _services.Instances.RunningCount == 0 ? "no emulator running" : "emulator working set";

        var gpu = _services.HostHardware?.PrimaryGpu;
        GpuText.Text = gpu is null ? "—" : ShortenGpuName(gpu.Name);
        GpuHint.Text = gpu is null ? "not detected" : (gpu.DedicatedMemoryBytes > 0 ? $"{gpu.DedicatedMemoryBytes / 1048576} MB · driver {gpu.DriverVersion}" : $"driver {gpu.DriverVersion}");
    }

    private static string ShortenGpuName(string name)
    {
        var cleaned = name.Replace("Intel(R) ", "").Replace("NVIDIA ", "").Replace("AMD ", "").Replace("(R)", "").Replace("(TM)", "").Trim();
        return cleaned.Length <= 22 ? cleaned : cleaned[..21] + "…";
    }

    private async Task BuildQuickLaunchAsync()
    {
        if (_services is null) return;
        QuickLaunchPanel.Children.Clear();
        var instances = _services.Instances.Instances.Take(4).ToList();
        QuickLaunchEmpty.Visibility = instances.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var instance in instances)
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var icon = new FontIcon
            {
                Glyph = "\uE7F8",
                FontSize = 16,
                Foreground = (Brush)Application.Current.Resources["PicxyWhiteSoftBrush"],
                VerticalAlignment = VerticalAlignment.Center
            };
            row.Children.Add(icon);

            var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock
            {
                Text = instance.Name,
                Style = (Style)Application.Current.Resources["PicxyBodyText"],
                Foreground = (Brush)Application.Current.Resources["PicxyWhitePrimaryBrush"]
            });
            var version = AndroidCatalog.Find(instance.AndroidVersionId);
            text.Children.Add(new TextBlock
            {
                Text = $"{(version?.DisplayName ?? instance.AndroidVersionId)} · {instance.CpuCores} cores · {instance.RamMegabytes} MB",
                Style = (Style)Application.Current.Resources["PicxyCaptionText"]
            });
            Grid.SetColumn(text, 1);
            row.Children.Add(text);

            var isRunning = instance.Status is InstanceStatus.Running or InstanceStatus.Starting;
            var button = new Button
            {
                Content = isRunning ? "Stop" : "Start",
                Style = (Style)Application.Current.Resources[isRunning ? "PicxySecondaryButtonStyle" : "PicxyPrimaryButtonStyle"]
            };
            button.Click += async (_, _) => await ToggleInstanceAsync(instance, button);
            Grid.SetColumn(button, 2);
            row.Children.Add(button);

            QuickLaunchPanel.Children.Add(row);
        }
    }

    private async Task ToggleInstanceAsync(Instance instance, Button button)
    {
        if (_services is null) return;
        button.IsEnabled = false;
        try
        {
            if (instance.Status is InstanceStatus.Running or InstanceStatus.Starting)
                await _services.Instances.StopAsync(instance);
            else
                await _services.Instances.StartAsync(instance);
        }
        catch (Exception ex)
        {
            _services.Logger.Error("Dashboard", $"Toggle failed for '{instance.Name}'", ex);
        }
        finally
        {
            button.IsEnabled = true;
            await RefreshAsync();
        }
    }

    private void BuildVersions()
    {
        VersionsPanel.Children.Clear();
        if (_services is null) return;
        foreach (var version in AndroidCatalog.Supported)
        {
            var installed = _services.Engine.IsSystemImageInstalled(version.SystemImagePackage);
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var stack = new StackPanel { Spacing = 1 };
            stack.Children.Add(new TextBlock
            {
                Text = version.DisplayName,
                Style = (Style)Application.Current.Resources["PicxyBodyText"],
                Foreground = (Brush)Application.Current.Resources["PicxyWhitePrimaryBrush"]
            });
            stack.Children.Add(new TextBlock
            {
                Text = $"API {version.ApiLevel} · {version.Abi}" + (installed ? " · image installed" : " · image not installed"),
                Style = (Style)Application.Current.Resources["PicxyCaptionText"]
            });
            row.Children.Add(stack);

            var pill = new Border
            {
                Style = (Style)Application.Current.Resources["PicxyPillStyle"],
                Child = new TextBlock
                {
                    Text = installed ? "Ready" : "Missing",
                    Style = (Style)Application.Current.Resources["PicxyCaptionText"],
                    Foreground = (Brush)Application.Current.Resources[installed ? "PicxyWhitePrimaryBrush" : "PicxySubtleBrush"]
                }
            };
            Grid.SetColumn(pill, 1);
            row.Children.Add(pill);
            VersionsPanel.Children.Add(row);
        }
    }

    private void BuildActivity()
    {
        ActivityPanel.Children.Clear();
        List<string> lines;
        lock (_activitySync) lines = _activity.Reverse().ToList();
        if (lines.Count == 0)
        {
            ActivityPanel.Children.Add(new TextBlock { Text = "No activity recorded yet.", Style = (Style)Application.Current.Resources["PicxyBodyText"] });
            return;
        }
        foreach (var line in lines)
        {
            ActivityPanel.Children.Add(new TextBlock
            {
                Text = line,
                Style = (Style)Application.Current.Resources["PicxyMonoText"],
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                FontSize = 11.5
            });
        }
    }

    private void OnCreateDeviceClick(object sender, RoutedEventArgs e) => _createDevice?.Invoke();

    private void OnOpenLogsClick(object sender, RoutedEventArgs e)
    {
        if (_services is not null) MainWindow.OpenInExplorer(_services.Logger.LogDirectory);
    }
}
