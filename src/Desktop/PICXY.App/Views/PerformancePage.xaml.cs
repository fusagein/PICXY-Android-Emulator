using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PICXY.App.Services;
using PICXY.Core.Models;
using PICXY.Monitoring;

namespace PICXY.App.Views;

/// <summary>Performance Monitor: live CPU/RAM/FPS/frame-time/storage telemetry, all measured from real sources.</summary>
public sealed partial class PerformancePage : UserControl
{
    private AppServices? _services;
    private DispatcherTimer? _timer;

    public PerformancePage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            _timer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += OnTick;
            _timer.Start();
            Update();
        };
        Unloaded += (_, _) => _timer?.Stop();
    }

    public void Attach(AppServices services)
    {
        _services = services;
        Update();
    }

    public Task RefreshAsync()
    {
        Update();
        return Task.CompletedTask;
    }

    private void OnTick(object? sender, object e) => Update();

    private void Update()
    {
        if (_services is null) return;

        var system = _services.Monitor.SampleSystem();
        if (system.TotalRamBytes > 0)
        {
            var usedPercent = (double)system.UsedRamBytes / system.TotalRamBytes * 100.0;
            HostRamText.Text = $"{system.UsedRamBytes / 1073741824.0:F1} / {system.TotalRamBytes / 1073741824.0:F1} GB";
            HostRamBar.Value = usedPercent;
            HostRamHint.Text = $"{usedPercent:F0}% in use · {system.FreeRamBytes / 1073741824.0:F1} GB free";
        }
        else
        {
            HostRamText.Text = "Unavailable";
            HostRamHint.Text = "GlobalMemoryStatusEx failed.";
        }

        var instances = _services.Instances.Instances.Where(i => i.ProcessId is not null).ToList();
        double cpuSum = 0;
        RowsPanel.Children.Clear();

        foreach (var instance in instances)
        {
            var telemetry = _services.Instances.TelemetryFor(instance.Id);
            cpuSum += telemetry.CpuPercent;
            RowsPanel.Children.Add(BuildRow(instance, telemetry));
        }

        EmuCpuText.Text = instances.Count == 0 ? "0%" : $"{cpuSum:F1}%";
        EmuCpuBar.Value = Math.Clamp(cpuSum, 0, 100);

        if (instances.Count == 0)
        {
            RowsPanel.Children.Add(new TextBlock { Text = "No emulator is running. Start a device to see live metrics.", Style = (Style)Application.Current.Resources["PicxyBodyText"] });
        }
        LastUpdatedText.Text = "updated " + DateTime.Now.ToString("HH:mm:ss");
    }

    private Grid BuildRow(Instance instance, InstanceTelemetry telemetry)
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        for (var i = 0; i < 6; i++) row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        void Cell(int column, string text)
        {
            var block = new TextBlock
            {
                Text = text,
                Style = (Style)Application.Current.Resources["PicxyBodyText"],
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(block, column);
            row.Children.Add(block);
        }

        Cell(0, instance.Name);
        Cell(1, instance.Status.ToString());
        Cell(2, $"{telemetry.CpuPercent:F1}%");
        Cell(3, $"{telemetry.RamBytes / 1048576.0:F0} MB");
        Cell(4, telemetry.Fps is null ? "—" : telemetry.Fps.Value.ToString());
        Cell(5, telemetry.FrameTimeMs is null ? "—" : $"{telemetry.FrameTimeMs.Value:F1} ms");
        Cell(6, telemetry.StorageBytes > 0 ? $"{telemetry.StorageBytes / 1048576.0:F0} MB" : "—");
        return row;
    }
}
