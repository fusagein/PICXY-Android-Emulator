using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Ellipse = Microsoft.UI.Xaml.Shapes.Ellipse;
using Microsoft.UI.Xaml.Media;
using PICXY.App.Services;
using PICXY.Core.Models;
using PICXY.Core.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace PICXY.App.Views;

/// <summary>My Devices: full lifecycle management for every virtual device.</summary>
public sealed partial class DevicesPage : UserControl
{
    private AppServices? _services;
    private Action<string>? _navigate;
    private Action? _createDevice;
    private readonly Dictionary<Guid, DispatcherTimer> _statusTimers = new();

    public DevicesPage()
    {
        InitializeComponent();
        Loaded += (_, _) => _ = RefreshAsync();
    }

    public void Attach(AppServices services, Action<string> navigate, Action createDevice)
    {
        _services = services;
        _navigate = navigate;
        _createDevice = createDevice;
        _services.Instances.InstanceStateChanged += instance => DispatcherQueue.TryEnqueue(() => _ = RefreshAsync());
        _services.Instances.InstancesChanged += () => DispatcherQueue.TryEnqueue(() => _ = RefreshAsync());
        _ = RefreshAsync();
    }

    public async Task RefreshAsync()
    {
        if (_services is null) return;
        var query = SearchBox.Text?.Trim() ?? string.Empty;
        var all = _services.Instances.Instances;
        var filtered = query.Length == 0
            ? all
            : all.Where(i => i.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                             || i.AndroidVersionId.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

        EmptyState.Visibility = all.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ListScroll.Visibility = all.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        DeviceList.Children.Clear();
        foreach (var instance in filtered) DeviceList.Children.Add(BuildCard(instance));
        await Task.CompletedTask;
    }

    private Border BuildCard(Instance instance)
    {
        var card = new Border { Style = (Style)Application.Current.Resources["PicxyCardStyle"] };
        var root = new Grid { RowSpacing = 14 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // ── Header row: name, status pill, primary actions
        var header = new Grid { ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new FontIcon { Glyph = "\uE7F8", FontSize = 20, Foreground = (Brush)Application.Current.Resources["PicxyWhiteSoftBrush"], VerticalAlignment = VerticalAlignment.Center };
        header.Children.Add(icon);

        var titleStack = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        var version = AndroidCatalog.Find(instance.AndroidVersionId);
        titleStack.Children.Add(new TextBlock
        {
            Text = instance.Name,
            Style = (Style)Application.Current.Resources["PicxySubtitleText"]
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = $"{(version?.DisplayName ?? instance.AndroidVersionId)} · {instance.CpuCores} cores · {instance.RamMegabytes} MB RAM · {instance.Width}×{instance.Height} @{instance.Dpi} dpi · ADB {_services!.Instances.SerialFor(instance)}",
            Style = (Style)Application.Current.Resources["PicxyCaptionText"]
        });
        Grid.SetColumn(titleStack, 1);
        header.Children.Add(titleStack);

        header.Children.Add(BuildStatusPill(instance, 2));
        Grid.SetRow(root.Children.Count == 0 ? header : header, 0);
        root.Children.Add(header);

        // ── Secondary row: error + action buttons
        var lower = new StackPanel { Spacing = 10 };
        if (!string.IsNullOrWhiteSpace(instance.LastError))
        {
            lower.Children.Add(new Border
            {
                Background = (Brush)Application.Current.Resources["PicxyInnerBrush"],
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8, 10, 8),
                Child = new TextBlock
                {
                    Text = instance.LastError,
                    Style = (Style)Application.Current.Resources["PicxyCaptionText"],
                    Foreground = (Brush)Application.Current.Resources["PicxyWhiteSoftBrush"]
                }
            });
        }

        var buttons = new List<Button>();

        var isActive = instance.Status is InstanceStatus.Running or InstanceStatus.Starting or InstanceStatus.Stopping;
        buttons.Add(ActionButton(isActive ? "Stop" : "Start", isActive ? "PicxySecondaryButtonStyle" : "PicxyPrimaryButtonStyle", async () => await ToggleAsync(instance), !isActive || instance.Status == InstanceStatus.Running || instance.Status == InstanceStatus.Starting));
        buttons.Add(ActionButton("Restart", "PicxySecondaryButtonStyle", async () => await RestartAsync(instance), instance.Status is InstanceStatus.Running or InstanceStatus.Crashed));
        buttons.Add(ActionButton("Configure", "PicxySecondaryButtonStyle", async () => await ConfigureAsync(instance), true));
        buttons.Add(ActionButton("Clone", "PicxySecondaryButtonStyle", async () => await CloneAsync(instance), !isActive));
        buttons.Add(ActionButton("Rename", "PicxySecondaryButtonStyle", async () => await RenameAsync(instance), true));
        buttons.Add(ActionButton("Export", "PicxySecondaryButtonStyle", async () => await ExportAsync(instance), true));
        buttons.Add(ActionButton("Apps", "PicxyGhostButtonStyle", () => { DevicePreselection.Selected = instance; _navigate?.Invoke("apps"); return Task.CompletedTask; }, true));
        buttons.Add(ActionButton("Controls", "PicxyGhostButtonStyle", async () => await ShowControlsAsync(instance), instance.Status == InstanceStatus.Running && instance.ProcessId is not null));
        buttons.Add(ActionButton("Console", "PicxyGhostButtonStyle", async () => await ShowConsoleAsync(instance), instance.ProcessId is not null));
        buttons.Add(ActionButton("Screenshot", "PicxyGhostButtonStyle", async () => await ScreenshotAsync(instance), instance.Status == InstanceStatus.Running));
        buttons.Add(ActionButton("Delete", "PicxyDangerButtonStyle", async () => await DeleteAsync(instance), true));

        var actionPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var button in buttons) actionPanel.Children.Add(button);
        lower.Children.Add(actionPanel);

        Grid.SetRow(lower, 1);
        root.Children.Add(lower);
        card.Child = root;
        return card;
    }

    private Button ActionButton(string text, string styleKey, Func<Task> action, bool enabled)
    {
        var button = new Button
        {
            Content = text,
            Style = (Style)Application.Current.Resources[styleKey],
            IsEnabled = enabled
        };
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try { await action(); }
            catch (Exception ex) { _services?.Logger.Error("Devices", $"{text} failed", ex); await ShowMessageAsync("Action failed", ex.Message); }
            finally { button.IsEnabled = enabled; await RefreshAsync(); }
        };
        return button;
    }

    private Border BuildStatusPill(Instance instance, int column)
    {
        var (text, foreground, background) = instance.Status switch
        {
            InstanceStatus.Running => ("Running", "PicxyWhitePrimaryBrush", "PicxyInnerBrush"),
            InstanceStatus.Starting => ("Starting…", "PicxyWhiteSecondaryBrush", "PicxyInnerBrush"),
            InstanceStatus.Stopping => ("Stopping…", "PicxyWhiteSecondaryBrush", "PicxyInnerBrush"),
            InstanceStatus.Crashed => ("Crashed", "PicxyWhiteSoftBrush", "PicxyInnerBrush"),
            _ => ("Stopped", "PicxySubtleBrush", "PicxyCardBrush")
        };

        var pill = new Border
        {
            Style = (Style)Application.Current.Resources["PicxyPillStyle"],
            Background = (Brush)Application.Current.Resources[background],
            VerticalAlignment = VerticalAlignment.Center
        };
        var stack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        stack.Children.Add(new Ellipse
        {
            Width = 7,
            Height = 7,
            Fill = (Brush)Application.Current.Resources[foreground],
            VerticalAlignment = VerticalAlignment.Center
        });
        stack.Children.Add(new TextBlock
        {
            Text = text,
            Style = (Style)Application.Current.Resources["PicxyCaptionText"],
            Foreground = (Brush)Application.Current.Resources[foreground]
        });
        pill.Child = stack;
        Grid.SetColumn(pill, column);
        return pill;
    }

    private async Task ToggleAsync(Instance instance)
    {
        if (_services is null) return;
        if (instance.Status is InstanceStatus.Running or InstanceStatus.Starting)
        {
            MainWindowInstance?.SetStatus($"Stopping '{instance.Name}'…");
            await _services.Instances.StopAsync(instance);
            MainWindowInstance?.SetStatus($"'{instance.Name}' stopped.");
        }
        else
        {
            MainWindowInstance?.SetStatus($"Starting '{instance.Name}'…");
            await _services.Instances.StartAsync(instance);
            MainWindowInstance?.SetStatus($"'{instance.Name}' is starting. Android will boot in the emulator window.");
        }
    }

    private async Task RestartAsync(Instance instance)
    {
        if (_services is null) return;
        MainWindowInstance?.SetStatus($"Restarting '{instance.Name}'…");
        await _services.Instances.RestartAsync(instance);
        MainWindowInstance?.SetStatus($"'{instance.Name}' restarted.");
    }

    private async Task CloneAsync(Instance instance)
    {
        if (_services is null) return;
        var clone = await _services.Instances.CloneAsync(instance);
        MainWindowInstance?.SetStatus($"Cloned to '{clone.Name}'.");
    }

    private async Task RenameAsync(Instance instance)
    {
        if (_services is null) return;
        var input = new TextBox { Text = instance.Name, SelectionStart = instance.Name.Length, MaxLength = 64 };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Rename device",
            Content = input,
            PrimaryButtonText = "Rename",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = ElementTheme.Dark
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        if (string.IsNullOrWhiteSpace(input.Text)) return;
        await _services.Instances.RenameAsync(instance, input.Text);
        MainWindowInstance?.SetStatus($"Renamed to '{instance.Name}'.");
    }

    private async Task ConfigureAsync(Instance instance)
    {
        if (_services is null) return;
        DevicePreselection.Editing = instance;
        _navigate?.Invoke("create");
        await Task.CompletedTask;
    }

    private async Task DeleteAsync(Instance instance)
    {
        if (_services is null) return;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = $"Delete '{instance.Name}'?",
            Content = "This permanently deletes the virtual device, its storage, snapshots and installed apps. This cannot be undone.",
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = ElementTheme.Dark
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        MainWindowInstance?.SetStatus($"Deleting '{instance.Name}'…");
        await _services.Instances.DeleteAsync(instance);
        MainWindowInstance?.SetStatus($"'{instance.Name}' deleted.");
    }

    private async Task ExportAsync(Instance instance)
    {
        if (_services is null) return;
        var picker = new FileSavePicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindowInstance));
        picker.SuggestedFileName = Sanitize(instance.Name);
        picker.FileTypeChoices.Add("PICXY device", new List<string> { ".picxydevice" });
        var file = await picker.PickSaveFileAsync();
        if (file is null) return;
        await InstanceExporter.ExportAsync(instance, file.Path);
        MainWindowInstance?.SetStatus($"Exported '{instance.Name}' to {file.Path}");
    }

    /// <summary>
    /// PICXY's own device-control surface (navigation keys, power, volume, rotate, screenshot) built
    /// with the app's design tokens, replacing the emulator's stock Qt toolbar for day-to-day use.
    /// </summary>
    private async Task ShowControlsAsync(Instance instance)
    {
        if (_services is null) return;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Device controls",
            Content = new ScrollViewer
            {
                Content = DeviceControlPanel.Create(_services, instance),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            },
            CloseButtonText = "Close",
            RequestedTheme = ElementTheme.Dark
        };
        await dialog.ShowAsync();
    }

    private async Task ShowConsoleAsync(Instance instance)
    {
        if (_services is null || instance.ProcessId is null) return;
        var output = _services.Emulators.GetOutputTail(instance.Id);
        var text = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = (FontFamily)Application.Current.Resources["PicxyFontFamilyMono"],
            FontSize = 11.5,
            Text = output.Count == 0 ? "(no output captured yet)" : string.Join(Environment.NewLine, output),
            Height = 380
        };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = $"Emulator console — {instance.Name}",
            Content = new ScrollViewer { Content = text, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto },
            CloseButtonText = "Close",
            RequestedTheme = ElementTheme.Dark
        };
        await dialog.ShowAsync();
    }

    private async Task ScreenshotAsync(Instance instance)
    {
        if (_services is null) return;
        MainWindowInstance?.SetStatus($"Capturing screenshot of '{instance.Name}'…");
        var bytes = await _services.Adb.CaptureScreenshotAsync(_services.Instances.SerialFor(instance));
        if (bytes is null)
        {
            await ShowMessageAsync("Screenshot failed", "The device did not return an image. Make sure Android is fully booted.");
            return;
        }
        var picker = new FileSavePicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindowInstance));
        picker.SuggestedFileName = Sanitize(instance.Name) + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
        picker.FileTypeChoices.Add("PNG image", new List<string> { ".png" });
        var file = await picker.PickSaveFileAsync();
        if (file is null) return;
        await File.WriteAllBytesAsync(file.Path, bytes);
        MainWindowInstance?.SetStatus($"Screenshot saved to {file.Path}");
    }

    private async Task ShowMessageAsync(string title, string message)
    {
        // When the message is about the missing CPU accelerator, offer to fix it on the spot instead
        // of only saying "OK": the AEHD driver ships inside the product, so the dialog gets a real
        // "Install acceleration driver" button that installs it and reports the result.
        var needsAccelerator = message.Contains("CPU accelerator", StringComparison.OrdinalIgnoreCase)
            || message.Contains("AEHD", StringComparison.OrdinalIgnoreCase)
            || message.Contains("VT-x", StringComparison.OrdinalIgnoreCase);

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            CloseButtonText = "Close",
            RequestedTheme = ElementTheme.Dark
        };
        if (needsAccelerator && _services is not null)
        {
            dialog.PrimaryButtonText = "Install AEHD driver now";
            dialog.DefaultButton = ContentDialogButton.Primary;
        }

        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary || _services is null || !needsAccelerator) return;

        try
        {
            MainWindowInstance?.SetStatus("Installing the AEHD acceleration driver…");
            var install = await _services.Accelerator.InstallAsync();
            await _services.RefreshHardwareAsync();
            _services.Logger.Info("AEHD", install.Message);
            await ShowMessageAsync(install.Success ? "Acceleration driver installed" : "Acceleration driver", install.Message);
        }
        catch (Exception ex)
        {
            _services.Logger.Error("AEHD", "Installation failed", ex);
            await ShowMessageAsync("Acceleration driver", ex.Message);
        }
    }

    private static string Sanitize(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return string.IsNullOrWhiteSpace(name) ? "picxy-device" : name;
    }

    private void OnCreateClick(object sender, RoutedEventArgs e) => _createDevice?.Invoke();

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => _ = RefreshAsync();

    private async void OnImportClick(object sender, RoutedEventArgs e)
    {
        if (_services is null) return;
        try
        {
            var picker = new FileOpenPicker();
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindowInstance));
            picker.FileTypeFilter.Add(".picxydevice");
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;
            var instance = await InstanceExporter.ImportAsync(file.Path);
            await _services.Instances.CreateAsync(instance);
            MainWindowInstance?.SetStatus($"Imported '{instance.Name}'.");
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            _services.Logger.Error("Devices", "Import failed", ex);
            await ShowMessageAsync("Import failed", ex.Message);
        }
    }

    private static MainWindow? MainWindowInstance => App.MainWindowInstance;
}

/// <summary>Small cross-page state holder used when the user clicks 'Apps' or 'Configure' on a specific device.</summary>
public static class DevicePreselection
{
    public static Instance? Selected { get; set; }
    public static Instance? Editing { get; set; }
}
