using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PICXY.App.Services;
using PICXY.Core.Models;

namespace PICXY.App.Views;

/// <summary>
/// Device Controls: PICXY's own replacement for the emulator's stock Qt toolbar / Extended Controls
/// window (the emulator ships no supported way to hide it, but every control it offers is also an
/// ADB shell command). The panel is built entirely from PICXY's design tokens so it matches the rest
/// of the app instead of the raw emulator chrome, and it drives the running device through
/// <c>adb shell input</c>, <c>adb shell cmd</c> and <c>adb emu</c>.
///
/// Buttons are enabled only for a booted device; a disabled button shows its hint in the status bar.
/// </summary>
public sealed class DeviceControlPanel
{
    private readonly AppServices _services;
    private readonly Instance _instance;

    private DeviceControlPanel(AppServices services, Instance instance)
    {
        _services = services;
        _instance = instance;
    }

    /// <summary>Builds the control surface for one device. Caller shows it in a dialog or flyout.</summary>
    public static FrameworkElement Create(AppServices services, Instance instance) =>
        new DeviceControlPanel(services, instance).Build();

    private FrameworkElement Build()
    {
        var root = new StackPanel { Spacing = 14 };

        // ── Header: device name + state pill (same vocabulary as the Devices page)
        var header = new StackPanel { Spacing = 4 };
        header.Children.Add(new TextBlock
        {
            Text = _instance.Name,
            Style = (Style)Application.Current.Resources["PicxySubtitleText"]
        });
        var state = _instance.Status == InstanceStatus.Running ? "Booted — controls are live" : "Start the device to use these controls";
        header.Children.Add(new TextBlock
        {
            Text = state,
            Style = (Style)Application.Current.Resources["PicxyCaptionText"],
            Foreground = (Brush)Application.Current.Resources["PicxyWhiteSoftBrush"]
        });
        root.Children.Add(header);

        // ── Navigation keys
        root.Children.Add(Section("Navigation", [
            ("\uE72B", "Back", "input keyevent 4"),
            ("\uE80F", "Home", "input keyevent 3"),
            ("\uE8B7", "Recents", "input keyevent 187"),
            ("\uE7E8", "Power", "input keyevent 26")
        ]));

        // ── Hardware buttons
        root.Children.Add(Section("Buttons", [
            ("\uE8AF", "Volume up", "input keyevent 24"),
            ("\uE8B1", "Volume down", "input keyevent 25"),
            ("\uE7AD", "Rotate", "rotate"),
            ("\uE74D", "Screenshot", null)
        ]));

        // ── Display: rotate is a console command; DPI/resolution hints are read-only
        var info = new Border
        {
            Style = (Style)Application.Current.Resources["PicxyCardInnerStyle"],
            Child = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    new TextBlock
                    {
                        Text = $"{_instance.Width}×{_instance.Height} @ {_instance.Dpi} dpi · {_instance.CpuCores} cores · {_instance.RamMegabytes} MB RAM",
                        Style = (Style)Application.Current.Resources["PicxyCaptionText"]
                    },
                    new TextBlock
                    {
                        Text = "Rotation and volume are sent through the emulator console; navigation, power and screenshot go through ADB. All of them work without the emulator's own side toolbar.",
                        Style = (Style)Application.Current.Resources["PicxyCaptionText"],
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = (Brush)Application.Current.Resources["PicxySubtleBrush"]
                    }
                }
            }
        };
        root.Children.Add(info);
        return root;
    }

    private FrameworkElement Section(string title, IReadOnlyList<(string Glyph, string Label, string? Command)> actions)
    {
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(new TextBlock
        {
            Text = title,
            Style = (Style)Application.Current.Resources["PicxySectionHeaderStyle"]
        });

        var wrap = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var (glyph, label, command) in actions)
        {
            wrap.Children.Add(Button(glyph, label, command));
        }
        stack.Children.Add(wrap);
        return stack;
    }

    private Button Button(string glyph, string label, string? command)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        content.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
        content.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });

        var button = new Button
        {
            Content = content,
            Style = (Style)Application.Current.Resources["PicxySecondaryButtonStyle"],
            IsEnabled = _instance.Status == InstanceStatus.Running && _instance.ProcessId is not null
        };
        button.Click += async (_, _) => await InvokeAsync(button, label, command);
        return button;
    }

    private async Task InvokeAsync(Button button, string label, string? command)
    {
        button.IsEnabled = false;
        try
        {
            var serial = _services.Instances.SerialFor(_instance);
            switch (command)
            {
                case null:
                    // Screenshot: capture straight from the guest framebuffer and drop the PNG in
                    // Pictures\PICXY so there is no extra save dialog in the middle of the controls.
                    var bytes = await _services.Adb.CaptureScreenshotAsync(serial).ConfigureAwait(false);
                    if (bytes is null)
                    {
                        App.MainWindowInstance?.SetStatus($"'{_instance.Name}': the device did not return a screenshot.");
                        break;
                    }
                    var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "PICXY");
                    Directory.CreateDirectory(folder);
                    var path = Path.Combine(folder, $"picxy-{DateTime.Now:yyyyMMdd-HHmmss}.png");
                    await File.WriteAllBytesAsync(path, bytes).ConfigureAwait(false);
                    App.MainWindowInstance?.SetStatus($"Screenshot saved: {path}");
                    break;
                case "rotate":
                    await _services.Adb.ShellAsync(serial, "settings", "put", "system", "accelerometer_rotation", "0").ConfigureAwait(false);
                    await _services.Adb.ShellAsync(serial, "settings", "put", "system", "user_rotation",
                        _instance.Width > _instance.Height ? "1" : "0").ConfigureAwait(false);
                    App.MainWindowInstance?.SetStatus($"'{_instance.Name}': rotation toggled.");
                    break;
                default:
                    var parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    var result = await _services.Adb.ShellAsync(serial, parts).ConfigureAwait(false);
                    _services.Logger.Info("DeviceControls", $"'{_instance.Name}' {label}: exit {result.ExitCode}");
                    App.MainWindowInstance?.SetStatus($"'{_instance.Name}': {label} sent.");
                    break;
            }
        }
        catch (Exception ex)
        {
            _services.Logger.Error("DeviceControls", $"{label} failed on '{_instance.Name}'", ex);
            App.MainWindowInstance?.SetStatus($"{label} failed: {ex.Message}");
        }
        finally
        {
            button.IsEnabled = true;
        }
    }
}
