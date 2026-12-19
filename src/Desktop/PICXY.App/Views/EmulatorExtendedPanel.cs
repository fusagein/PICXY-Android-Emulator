using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PICXY.App.Services;
using PICXY.Core.Models;

namespace PICXY.App.Views;

/// <summary>
/// PICXY's own "Emulator settings" surface — the client-design replacement for the emulator's stock
/// Extended Controls window (Displays / Cellular / Battery / Location / Fingerprint / Virtual
/// sensors / Snapshots / Phone / Bug report / Help), which cannot be restyled (it is Qt and the
/// binary has no hook). Every control here is a PICXY card with the app's tokens and drives the
/// device through the emulator console (<c>adb emu …</c>) or <c>adb shell</c>.
///
/// Sections that the console cannot implement are shown read-only with an honest note instead of
/// as dead buttons.
/// </summary>
public sealed class EmulatorExtendedPanel
{
    private readonly AppServices _services;
    private readonly Instance _instance;
    private readonly string _serial;
    private readonly StackPanel _output = new() { Spacing = 4 };
    private readonly TextBlock _status = new();

    private EmulatorExtendedPanel(AppServices services, Instance instance)
    {
        _services = services;
        _instance = instance;
        _serial = services.Instances.SerialFor(instance);
    }

    public static FrameworkElement Create(AppServices services, Instance instance) =>
        new EmulatorExtendedPanel(services, instance).Build();

    private FrameworkElement Build()
    {
        var root = new StackPanel { Spacing = 14, MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left };

        root.Children.Add(new TextBlock
        {
            Text = $"{_instance.Name} · Android 14 · {_instance.Width}×{_instance.Height} @ {_instance.Dpi} dpi",
            Style = (Style)Application.Current.Resources["PicxyBodyText"],
            Foreground = (Brush)Application.Current.Resources["PicxyWhiteSoftBrush"]
        });

        // ── Displays
        root.Children.Add(Card("Displays", "Change the Android display size and density (applied instantly, no reboot).", [
            Row("Resolution", "e.g. 1080x2400", ResolutionBox(), "Apply size", async box =>
                await ShellAsync("wm", "size", box.Text?.Trim() ?? "")),
            Row("Density (dpi)", "e.g. 420", DensityBox(), "Apply density", async box =>
                await ShellAsync("wm", "density", box.Text?.Trim() ?? "")),
            Row("Reset", "Back to the device profile", null, "Reset display", async _ =>
                await ShellAsync("wm", "size", "reset"))
        ]));

        // ── Battery
        root.Children.Add(Card("Battery", "Set the emulated battery level and charging state.", [
            Row("Level (%)", "0–100", TextBox("50"), "Set", async box =>
                await EmuAsync("power", "capacity", box.Text?.Trim() ?? "50")),
            Row("Power", "AC adapter", null, "Toggle AC", async _ =>
                await EmuAsync("power", "ac", "on"))
        ]));

        // ── Location
        root.Children.Add(Card("Location", "Send GPS coordinates to the emulated device.", [
            Row("Longitude, Latitude", "e.g. 51.5074, -0.1278", TextBox("2.3522, 48.8566"), "Send", async box =>
                await EmuAsync("geo", "fix", box.Text?.Trim() ?? "")),
            Row("GPX track", "not supported by the console on this build", null, "Not available", null)
        ]));

        // ── Fingerprint
        root.Children.Add(Card("Fingerprint", "Touch or remove finger 1 on the emulator sensor. Enroll a fingerprint first (PICXY does it on boot; Settings → Security → Fingerprint).", [
            Row("Finger 1", "simulate a sensor touch", null, "Touch", async _ =>
                await EmuAsync("finger", "touch", "1")),
            Row("Finger 1", "lift the finger off the sensor", null, "Remove", async _ =>
                await EmuAsync("finger", "remove")),
            Row("Check", "enrolled fingerprint count", null, "dumpsys fingerprint", async _ =>
                await ShellAsync("dumpsys", "fingerprint"))
        ]));

        // ── Virtual sensors
        root.Children.Add(Card("Virtual sensors", "Accelerometer and orientation values.", [
            Row("Accelerometer", "x:y:z", TextBox("0:9.8:0"), "Set", async box =>
                await EmuAsync("sensor", "set", "acceleration", box.Text?.Trim() ?? "")),
            Row("Orientation", "0 = portrait, 1 = landscape left, 3 = landscape right", TextBox("0"), "Set", async box =>
                await ShellAsync("settings", "put", "system", "user_rotation", box.Text?.Trim() ?? "0"))
        ]));

        // ── Snapshots
        root.Children.Add(Card("Snapshots", "Quick-boot snapshot of the device.", [
            Row("default_boot", "list / save / load", null, "List", async _ =>
                await EmuAsync("avd", "snapshot", "list")),
            Row("default_boot", "save the current state", null, "Save", async _ =>
                await EmuAsync("avd", "snapshot", "save", "default_boot")),
            Row("default_boot", "load the saved state", null, "Load", async _ =>
                await EmuAsync("avd", "snapshot", "load", "default_boot"))
        ]));

        // ── Phone
        root.Children.Add(Card("Phone", "Place an incoming call from a number.", [
            Row("Call", "phone number", TextBox("5551234"), "Call", async box =>
                await EmuAsync("gsm", "call", box.Text?.Trim() ?? "5551234")),
            Row("Call", "hang up", null, "Cancel", async _ =>
                await EmuAsync("gsm", "cancel"))
        ]));

        // ── Bug report / Help (read-only, honest)
        root.Children.Add(Card("Bug report & help", "Diagnostics that the console supports on this build.", [
            Row("Logcat", "last 200 lines", null, "Dump logcat", async _ =>
                await ShellAsync("logcat", "-d", "-t", "200")),
            Row("Emulator version", "console command", null, "Version", async _ =>
                await EmuAsync("avd", "name")),
            Row("Camera", "virtual scene — the console has no camera control on this build", null, "Not available", null)
        ]));

        // ── Output
        _status.Style = (Style)Application.Current.Resources["PicxyCaptionText"];
        _status.TextWrapping = TextWrapping.Wrap;
        root.Children.Add(_status);
        root.Children.Add(new ScrollViewer
        {
            MaxHeight = 220,
            Content = _output
        });
        return root;
    }

    // ── UI builders ────────────────────────────────────────────────────────────────

    private FrameworkElement Card(string title, string subtitle, IReadOnlyList<FrameworkElement> rows)
    {
        var stack = new StackPanel { Spacing = 10 };
        stack.Children.Add(new TextBlock { Text = title, Style = (Style)Application.Current.Resources["PicxySectionHeaderStyle"] });
        stack.Children.Add(new TextBlock
        {
            Text = subtitle,
            Style = (Style)Application.Current.Resources["PicxyCaptionText"],
            TextWrapping = TextWrapping.Wrap
        });
        foreach (var row in rows) stack.Children.Add(row);
        return new Border
        {
            Style = (Style)Application.Current.Resources["PicxyCardInnerStyle"],
            Child = stack
        };
    }

    /// <summary>
    /// One control row, laid out in TWO lines so nothing is ever squeezed: title + hint on the first
    /// line, input + action button below. The old single-line grid (150 px label + input + button in
    /// a 520 px dialog) clipped the buttons, which is what the user saw as a broken settings menu.
    /// </summary>
    private FrameworkElement Row(string title, string hint, FrameworkElement? input, string buttonText, Func<TextBox, Task>? action)
    {
        var stack = new StackPanel { Spacing = 6 };

        var label = new StackPanel { Spacing = 1 };
        label.Children.Add(new TextBlock { Text = title, Style = (Style)Application.Current.Resources["PicxyBodyText"], Foreground = (Brush)Application.Current.Resources["PicxyWhitePrimaryBrush"] });
        label.Children.Add(new TextBlock { Text = hint, Style = (Style)Application.Current.Resources["PicxyCaptionText"], TextWrapping = TextWrapping.Wrap });
        stack.Children.Add(label);

        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (input is not null)
        {
            input.Width = 220;
            input.VerticalAlignment = VerticalAlignment.Center;
            controls.Children.Add(input);
        }

        var button = new Button
        {
            Content = buttonText,
            Style = (Style)Application.Current.Resources[action is null ? "PicxyGhostButtonStyle" : "PicxySecondaryButtonStyle"],
            IsEnabled = action is not null && _instance.Status == InstanceStatus.Running
        };
        if (action is not null)
        {
            button.Click += async (_, _) =>
            {
                button.IsEnabled = false;
                try
                {
                    await action(input as TextBox ?? new TextBox());
                }
                catch (Exception ex)
                {
                    _status.Text = ex.Message;
                }
                finally
                {
                    button.IsEnabled = _instance.Status == InstanceStatus.Running;
                }
            };
        }
        controls.Children.Add(button);
        stack.Children.Add(controls);
        return stack;
    }

    private TextBox TextBox(string value) => new()
    {
        Text = value,
        Style = (Style)Application.Current.Resources["PicxyTextBoxStyle"],
        HorizontalAlignment = HorizontalAlignment.Stretch
    };

    private NumberBox NumberBox(double value, double min, double max) => new()
    {
        Value = value,
        Minimum = min,
        Maximum = max,
        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
        Background = (Brush)Application.Current.Resources["PicxyInnerBrush"],
        Foreground = (Brush)Application.Current.Resources["PicxyWhitePrimaryBrush"],
        BorderBrush = (Brush)Application.Current.Resources["PicxyHairlineBrush"],
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(6),
        HorizontalAlignment = HorizontalAlignment.Stretch
    };

    private FrameworkElement ResolutionBox() => TextBox($"{_instance.Width}x{_instance.Height}");
    private FrameworkElement DensityBox() => TextBox(_instance.Dpi.ToString());

    // ── ADB helpers ────────────────────────────────────────────────────────────────

    private async Task EmuAsync(params string[] consoleArgs)
    {
        var result = await _services.Adb.RunAsync(["-s", _serial, "emu", .. consoleArgs]).ConfigureAwait(false);
        Report("emu " + string.Join(' ', consoleArgs), result.StandardOutput, result.StandardError, result.ExitCode);
    }

    private async Task ShellAsync(params string[] shellArgs)
    {
        var result = await _services.Adb.ShellAsync(_serial, shellArgs).ConfigureAwait(false);
        Report(string.Join(' ', shellArgs), result.StandardOutput, result.StandardError, result.ExitCode);
    }

    private void Report(string command, string stdout, string stderr, int exit)
    {
        var text = $"> {command}\n{(string.IsNullOrWhiteSpace(stdout) ? stderr : stdout).Trim()}";
        _services.Logger.Info("EmulatorSettings", $"'{_instance.Name}' {command} → exit {exit}");
        var block = new TextBlock
        {
            Text = text.Length > 1600 ? text[..1600] + "…" : text,
            Style = (Style)Application.Current.Resources["PicxyMonoText"],
            TextWrapping = TextWrapping.Wrap,
            FontSize = 11.5
        };
        _output.Children.Insert(0, block);
        while (_output.Children.Count > 12) _output.Children.RemoveAt(_output.Children.Count - 1);
    }
}
