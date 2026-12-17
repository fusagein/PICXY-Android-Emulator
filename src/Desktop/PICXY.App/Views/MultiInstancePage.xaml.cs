using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PICXY.App.Services;
using PICXY.Core.Models;

namespace PICXY.App.Views;

/// <summary>Multi-Instance Manager: batch start/stop, resource overview and snapshot management.</summary>
public sealed partial class MultiInstancePage : UserControl
{
    private AppServices? _services;
    private Action<string>? _navigate;
    private readonly HashSet<Guid> _selected = [];
    private bool _loadingSnapshots;

    public MultiInstancePage()
    {
        InitializeComponent();
        Loaded += (_, _) => _ = RefreshAsync();
    }

    public void Attach(AppServices services, Action<string> navigate)
    {
        _services = services;
        _navigate = navigate;
        services.Instances.InstancesChanged += () => DispatcherQueue.TryEnqueue(() => _ = RefreshAsync());
        services.Instances.InstanceStateChanged += instance => DispatcherQueue.TryEnqueue(() => _ = RefreshAsync());
        _ = RefreshAsync();
    }

    public Task RefreshAsync()
    {
        if (_services is null) return Task.CompletedTask;
        var instances = _services.Instances.Instances;
        InstancePanel.Children.Clear();

        if (instances.Count == 0)
        {
            InstancePanel.Children.Add(new Border
            {
                Style = (Style)Application.Current.Resources["PicxyCardStyle"],
                Child = new TextBlock { Text = "No instances. Create one from 'Create Device'.", Style = (Style)Application.Current.Resources["PicxyBodyText"] }
            });
        }

        foreach (var instance in instances) InstancePanel.Children.Add(BuildCard(instance));

        _loadingSnapshots = true;
        try
        {
            var previous = (SnapshotDeviceBox.SelectedItem as DeviceItem)?.Instance.Id;
            SnapshotDeviceBox.ItemsSource = instances.Select(i => new DeviceItem(i)).ToList();
            SnapshotDeviceBox.DisplayMemberPath = "Label";
            var index = instances.ToList().FindIndex(i => i.Id == previous);
            SnapshotDeviceBox.SelectedIndex = index >= 0 ? index : (instances.Count > 0 ? 0 : -1);
        }
        finally { _loadingSnapshots = false; }
        LoadSnapshots();
        return Task.CompletedTask;
    }

    private sealed class DeviceItem(Instance instance)
    {
        public Instance Instance { get; } = instance;
        public string Label => Instance.Name;
    }

    private Instance? SnapshotDevice => (SnapshotDeviceBox.SelectedItem as DeviceItem)?.Instance;

    private Border BuildCard(Instance instance)
    {
        var card = new Border { Style = (Style)Application.Current.Resources["PicxyCardStyle"] };
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var check = new CheckBox { IsChecked = _selected.Contains(instance.Id), VerticalAlignment = VerticalAlignment.Center };
        check.Checked += (_, _) => _selected.Add(instance.Id);
        check.Unchecked += (_, _) => _selected.Remove(instance.Id);
        grid.Children.Add(check);

        var stack = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(new TextBlock { Text = instance.Name, Style = (Style)Application.Current.Resources["PicxySubtitleText"] });
        var telemetry = _services!.Instances.TelemetryFor(instance.Id);
        stack.Children.Add(new TextBlock
        {
            Text = $"{instance.Status} · ADB port {instance.AdbPort} · {instance.CpuCores} cores · {instance.RamMegabytes} MB RAM · snapshot count {instance.SnapshotCount}",
            Style = (Style)Application.Current.Resources["PicxyCaptionText"]
        });
        if (instance.ProcessId is not null)
        {
            stack.Children.Add(new TextBlock
            {
                Text = $"PID {instance.ProcessId} · CPU {telemetry.CpuPercent:F1}% · RAM {telemetry.RamBytes / 1048576.0:F0} MB",
                Style = (Style)Application.Current.Resources["PicxyCaptionText"]
            });
        }
        Grid.SetColumn(stack, 1);
        grid.Children.Add(stack);

        var pill = new Border
        {
            Style = (Style)Application.Current.Resources["PicxyPillStyle"],
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = instance.Status.ToString(),
                Style = (Style)Application.Current.Resources["PicxyCaptionText"],
                Foreground = (Brush)Application.Current.Resources[instance.Status == InstanceStatus.Running ? "PicxyWhitePrimaryBrush" : "PicxySubtleBrush"]
            }
        };
        Grid.SetColumn(pill, 2);
        grid.Children.Add(pill);

        card.Child = grid;
        return card;
    }

    private async Task RunBatchAsync(IEnumerable<Instance> targets, bool start, string label)
    {
        if (_services is null) return;
        var list = targets.Where(i => start
            ? i.Status is InstanceStatus.Stopped or InstanceStatus.Crashed
            : i.Status is InstanceStatus.Running or InstanceStatus.Starting).ToList();
        if (list.Count == 0)
        {
            BatchStatusText.Text = $"Nothing to {(start ? "start" : "stop")}.";
            return;
        }
        BatchStatusText.Text = $"{label}: {list.Count} instance(s)…";
        var failures = new List<string>();
        foreach (var instance in list)
        {
            try
            {
                if (start) await _services.Instances.StartAsync(instance);
                else await _services.Instances.StopAsync(instance);
            }
            catch (Exception ex)
            {
                failures.Add($"{instance.Name}: {ex.Message}");
            }
        }
        BatchStatusText.Text = failures.Count == 0
            ? $"{label} complete ({list.Count} instance(s))."
            : $"{label} finished with {failures.Count} failure(s): {string.Join(" | ", failures)}";
    }

    private async void OnStartSelectedClick(object sender, RoutedEventArgs e) =>
        await RunBatchAsync(_services!.Instances.Instances.Where(i => _selected.Contains(i.Id)), true, "Start selected");

    private async void OnStopSelectedClick(object sender, RoutedEventArgs e) =>
        await RunBatchAsync(_services!.Instances.Instances.Where(i => _selected.Contains(i.Id)), false, "Stop selected");

    private async void OnStartAllClick(object sender, RoutedEventArgs e) =>
        await RunBatchAsync(_services!.Instances.Instances, true, "Start all");

    private async void OnStopAllClick(object sender, RoutedEventArgs e) =>
        await RunBatchAsync(_services!.Instances.Instances, false, "Stop all");

    private void OnSnapshotDeviceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingSnapshots) return;
        LoadSnapshots();
    }

    private void LoadSnapshots()
    {
        SnapshotPanel.Children.Clear();
        if (_services is null) return;
        var device = SnapshotDevice;
        if (device is null)
        {
            SnapshotPanel.Children.Add(new TextBlock { Text = "No device selected.", Style = (Style)Application.Current.Resources["PicxyBodyText"] });
            return;
        }

        var directory = Path.Combine(_services.Avd.AvdDirectory(device), "snapshots");
        var snapshots = _services.Avd.ListSnapshots(device);
        var defaultBoot = Directory.Exists(Path.Combine(directory, "default_boot"));

        if (snapshots.Count == 0 && !defaultBoot)
        {
            SnapshotPanel.Children.Add(new TextBlock
            {
                Text = "No snapshots on disk yet. Start the device with quick boot on, shut it down cleanly, and a 'default_boot' snapshot will be created.",
                Style = (Style)Application.Current.Resources["PicxyBodyText"]
            });
            return;
        }

        if (defaultBoot)
            SnapshotPanel.Children.Add(SnapshotRow("default_boot", "Quick-boot snapshot (written on clean shutdown)", Path.Combine(directory, "default_boot")));
        foreach (var snapshot in snapshots)
            SnapshotPanel.Children.Add(SnapshotRow(snapshot, "Named snapshot", Path.Combine(directory, snapshot)));
    }

    private StackPanel SnapshotRow(string name, string description, string path)
    {
        var size = _services?.Monitor.DirectorySize(path) ?? 0;
        var stack = new StackPanel { Spacing = 1 };
        stack.Children.Add(new TextBlock
        {
            Text = name,
            Style = (Style)Application.Current.Resources["PicxyBodyText"],
            Foreground = (Brush)Application.Current.Resources["PicxyWhitePrimaryBrush"]
        });
        stack.Children.Add(new TextBlock
        {
            Text = $"{description} · {size / 1048576.0:F0} MB",
            Style = (Style)Application.Current.Resources["PicxyCaptionText"]
        });
        return stack;
    }

    private void OnOpenSnapshotFolderClick(object sender, RoutedEventArgs e)
    {
        var device = SnapshotDevice;
        if (device is null || _services is null) return;
        var directory = Path.Combine(_services.Avd.AvdDirectory(device), "snapshots");
        if (!Directory.Exists(directory)) Directory.CreateDirectory(directory);
        MainWindow.OpenInExplorer(directory);
    }

    private async void OnDeleteSnapshotsClick(object sender, RoutedEventArgs e)
    {
        if (_services is null) return;
        var device = SnapshotDevice;
        if (device is null) return;
        if (device.Status is InstanceStatus.Running or InstanceStatus.Starting)
        {
            BatchStatusText.Text = "Stop the device before deleting its snapshots.";
            return;
        }
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = $"Delete snapshots of '{device.Name}'?",
            Content = "All snapshot folders for this device will be removed. The next start will be a cold boot.",
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = ElementTheme.Dark
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        var directory = Path.Combine(_services.Avd.AvdDirectory(device), "snapshots");
        try
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            device.SnapshotCount = 0;
            await _services.Instances.UpdateAsync(device);
            BatchStatusText.Text = $"Snapshots deleted for '{device.Name}'.";
        }
        catch (Exception ex)
        {
            _services.Logger.Error("MultiInstance", "Snapshot deletion failed", ex);
            BatchStatusText.Text = "Snapshot deletion failed: " + ex.Message;
        }
        LoadSnapshots();
    }
}
