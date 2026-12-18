using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PICXY.App.Services;
using PICXY.Core.Models;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace PICXY.App;

/// <summary>
/// The PICXY emulator rail — the app's own vertical control strip shown next to a running device.
///
/// The Android Emulator's stock Qt toolbar cannot be hidden (emulator 37.4.4 accepts no
/// "-no-toolbar" flag), so PICXY replaces it with this rail: every button is a PICXY-styled
/// surface (PicxyCardInnerStyle + FontIcon + caption) and every action is an ADB/console command.
/// It covers what the stock strip does — power, volume, rotate, screenshot, back/home/recents — plus
/// the two things the stock strip does not: install an APK straight from a file picker and expose a
/// shared Windows folder to the device.
/// </summary>
public sealed partial class MainWindow
{
    private static readonly (string Key, string Glyph, string Tip)[] RailButtons =
    [
        ("power",     "\uE7E8", "Power (screen on/off)"),
        ("volup",     "\uE8AF", "Volume up"),
        ("voldown",   "\uE8B1", "Volume down"),
        ("focus",     "\uE71E", "Bring the emulator window to the front"),
        ("maximize",  "\uE740", "Maximise the emulator window"),
        ("minimize",  "\uE921", "Minimise the emulator window"),
        ("fullscreen","\uE740", "Full screen (F11) — press again to leave"),
        ("shot",      "\uE722", "Screenshot"),
        ("rotate",    "\uE7AD", "Rotate left"),
        ("rotate_r",  "\uE7AD", "Rotate right"),
        ("apk",       "\uE71D", "Install APK…"),
        ("shared",    "\uE8B7", "Shared folder…"),
        ("back",      "\uE72B", "Back"),
        ("home",      "\uE80F", "Home"),
        ("recents",   "\uE8B7", "Recents"),
        ("controls",  "\uE713", "Device controls (PICXY)"),
        ("extended",  "\uE9D5", "Emulator settings (PICXY)")
    ];

    /// <summary>The device the rail currently targets (the most recently started instance).</summary>
    private Instance? RailTarget =>
        _services.Instances.Instances
            .Where(i => i.Status == InstanceStatus.Running && i.ProcessId is not null)
            .OrderByDescending(i => i.StartedUtc)
            .FirstOrDefault();

    private void BuildEmulatorRail()
    {
        EmulatorRail.Children.Clear();

        EmulatorRail.Children.Add(new TextBlock
        {
            Text = "EMULATOR",
            Style = (Style)Application.Current.Resources["PicxyCaptionText"],
            CharacterSpacing = 80,
            Margin = new Thickness(0, 2, 0, 4)
        });

        EmulatorRailTarget.Text = "No device running";
        EmulatorRail.Children.Add(EmulatorRailTarget);
        EmulatorRail.Children.Add(new Border { Height = 1, Background = (Brush)Application.Current.Resources["PicxyHairlineBrush"], Margin = new Thickness(0, 6, 0, 6) });

        foreach (var (key, glyph, tip) in RailButtons)
        {
            var button = new Button
            {
                Style = (Style)Application.Current.Resources["PicxyRailButtonStyle"],
                Tag = key,
                Content = new FontIcon { Glyph = glyph, FontSize = 15 },
                IsEnabled = false
            };
            ToolTipService.SetToolTip(button, tip);
            button.Click += async (_, _) => await OnRailClickAsync(key);
            EmulatorRail.Children.Add(button);
        }
    }

    private async Task OnRailClickAsync(string key)
    {
        var target = RailTarget;
        if (target is null)
        {
            SetStatus("Start a device first — the emulator controls activate as soon as Android is running.");
            return;
        }

        var serial = _services.Instances.SerialFor(target);
        try
        {
            switch (key)
            {
                case "power":   await AdbAsync(serial, "input", "keyevent", "26"); break;
                case "volup":   await AdbAsync(serial, "input", "keyevent", "24"); break;
                case "voldown": await AdbAsync(serial, "input", "keyevent", "25"); break;
                case "back":    await AdbAsync(serial, "input", "keyevent", "4"); break;
                case "home":    await AdbAsync(serial, "input", "keyevent", "3"); break;
                case "recents": await AdbAsync(serial, "input", "keyevent", "187"); break;
                case "rotate":
                    await AdbAsync(serial, "settings", "put", "system", "accelerometer_rotation", "0");
                    await AdbAsync(serial, "settings", "put", "system", "user_rotation", "1");
                    break;
                case "rotate_r":
                    await AdbAsync(serial, "settings", "put", "system", "accelerometer_rotation", "0");
                    await AdbAsync(serial, "settings", "put", "system", "user_rotation", "3");
                    break;
                case "shot":
                    await RailScreenshotAsync(target, serial);
                    break;
                case "focus":
                    FocusEmulatorWindow(target);
                    break;
                case "maximize":
                    SendWindowCommand(target, SW_MAXIMIZE);
                    break;
                case "minimize":
                    SendWindowCommand(target, SW_MINIMIZE);
                    break;
                case "fullscreen":
                    ToggleEmulatorFullscreen(target);
                    break;
                case "apk":
                    await RailInstallApkAsync(target, serial);
                    break;
                case "shared":
                    await RailSharedFolderAsync(target, serial);
                    break;
                case "controls":
                    ShowDeviceControls(target);
                    break;
                case "extended":
                    ShowEmulatorSettings(target);
                    break;
            }
        }
        catch (Exception ex)
        {
            _services.Logger.Error("EmulatorRail", $"{key} failed on '{target.Name}'", ex);
            SetStatus($"{key} failed: {ex.Message}");
        }
    }

    private async Task AdbAsync(string serial, params string[] args)
    {
        var result = await _services.Adb.ShellAsync(serial, args).ConfigureAwait(false);
        if (result.ExitCode != 0 && !string.IsNullOrWhiteSpace(result.StandardError))
            _services.Logger.Debug("EmulatorRail", $"shell {string.Join(' ', args)} → {result.ExitCode}: {result.StandardError.Trim()}");
    }

    private async Task RailScreenshotAsync(Instance instance, string serial)
    {
        var bytes = await _services.Adb.CaptureScreenshotAsync(serial).ConfigureAwait(false);
        if (bytes is null)
        {
            SetStatus($"'{instance.Name}': the device did not return a screenshot.");
            return;
        }
        var folder = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "PICXY");
        Directory.CreateDirectory(folder);
        var path = System.IO.Path.Combine(folder, $"picxy-{DateTime.Now:yyyyMMdd-HHmmss}.png");
        await File.WriteAllBytesAsync(path, bytes).ConfigureAwait(false);
        SetStatus("Screenshot saved: " + path);
    }

    private async Task RailInstallApkAsync(Instance instance, string serial)
    {
        var picker = new FileOpenPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        picker.FileTypeFilter.Add(".apk");
        var files = await picker.PickMultipleFilesAsync();
        if (files is null || files.Count == 0) return;

        foreach (var file in files)
        {
            SetStatus($"Installing {file.Name} on '{instance.Name}'…");
            var result = await _services.Adb.InstallApkAsync(serial, file.Path).ConfigureAwait(false);
            var ok = result.ExitCode == 0 && result.StandardOutput.Contains("Success", StringComparison.OrdinalIgnoreCase);
            _services.Logger.Info("EmulatorRail", $"APK {file.Name} → '{instance.Name}': {(ok ? "Success" : result.StandardError.Trim())}");
            SetStatus(ok ? $"Installed {file.Name}." : $"Install failed for {file.Name}: {Trim(result.StandardError)}");
        }
    }

    private async Task RailSharedFolderAsync(Instance instance, string serial)
    {
        var picker = new FolderPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        picker.FileTypeFilter.Add("*");
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return;

        // A shared folder on Android is a directory on the device's external storage that PICXY
        // keeps in sync with the Windows folder. It lives under /sdcard/PICXY/<name> so any app
        // (Files, Photos, a game) can read it, and the sync is a plain adb push.
        var name = System.IO.Path.GetFileName(folder.Path.TrimEnd('\\', '/'));
        if (string.IsNullOrWhiteSpace(name)) name = "shared";
        var remote = $"/sdcard/PICXY/{name}";

        SetStatus($"Pushing '{name}' to the device…");
        await AdbAsync(serial, "mkdir", "-p", remote);
        var push = await _services.Adb.PushAsync(serial, folder.Path, remote).ConfigureAwait(false);
        var ok = push.ExitCode == 0;
        _services.Logger.Info("EmulatorRail", $"Shared folder '{folder.Path}' → {remote}: {(ok ? "pushed" : push.StandardError.Trim())}");

        // Make the device's media indexer notice the new files so Gallery/Files show them at once.
        await AdbAsync(serial, "cmd", "media", "scan", "--volume", "external_primary");
        SetStatus(ok
            ? $"Shared folder '{name}' is on the device at {remote} (visible in Files → PICXY)."
            : $"Shared folder push failed: {Trim(push.StandardError)}");
    }

    private static string Trim(string text) => text.Length > 160 ? text[..160] : text.Trim();

    /// <summary>Brings the emulator window of an instance to the foreground.</summary>
    private static void FocusEmulatorWindow(Instance instance)
    {
        try
        {
            var process = System.Diagnostics.Process.GetProcessById(instance.ProcessId ?? 0);
            var handle = process.MainWindowHandle;
            if (handle == IntPtr.Zero) return;
            ShowWindow(handle, SW_RESTORE);
            SetForegroundWindow(handle);
        }
        catch { /* the window may not exist yet */ }
    }

    /// <summary>Minimise / maximise the emulator's own Qt window through the standard Win32 command.</summary>
    private static void SendWindowCommand(Instance instance, int command)
    {
        try
        {
            var process = System.Diagnostics.Process.GetProcessById(instance.ProcessId ?? 0);
            var handle = process.MainWindowHandle;
            if (handle == IntPtr.Zero) return;
            ShowWindow(handle, command);
            if (command == SW_MAXIMIZE) SetForegroundWindow(handle);
        }
        catch { /* the window may not exist yet */ }
    }

    /// <summary>
    /// Full screen for the emulator: the Qt window toggles its own fullscreen on F11
    /// (KEY_F11 is the shortcut the emulator binds in ToolWindow), so a posted key press is the
    /// supported way — there is no emulator command-line flag for starting fullscreen.
    /// </summary>
    private static void ToggleEmulatorFullscreen(Instance instance)
    {
        try
        {
            var process = System.Diagnostics.Process.GetProcessById(instance.ProcessId ?? 0);
            var handle = process.MainWindowHandle;
            if (handle == IntPtr.Zero) return;
            SetForegroundWindow(handle);
            PostMessage(handle, WM_KEYDOWN, VK_F11, IntPtr.Zero);
            PostMessage(handle, WM_KEYUP, VK_F11, IntPtr.Zero);
        }
        catch { /* the window may not exist yet */ }
    }

    private const int SW_MAXIMIZE = 3;
    private const int SW_MINIMIZE = 6;
    private const int SW_RESTORE = 9;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;
    private const int VK_F11 = 0x7A;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, int msg, int wParam, IntPtr lParam);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    /// <summary>Opens PICXY's own emulator-settings surface (the client-design replacement for
    /// the emulator's stock Extended Controls window).</summary>
    private async void ShowEmulatorSettings(Instance instance)
    {
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot,
                Title = "Emulator settings",
                Content = new ScrollViewer
                {
                    Content = Views.EmulatorExtendedPanel.Create(_services, instance),
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto
                },
                CloseButtonText = "Close",
                RequestedTheme = ElementTheme.Dark
            };
            await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            _services.Logger.Error("EmulatorRail", "Emulator settings dialog failed", ex);
        }
    }

    /// <summary>Opens PICXY's device-control surface for the rail's target device.</summary>
    private async void ShowDeviceControls(Instance instance)
    {
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot,
                Title = "Device controls",
                Content = new ScrollViewer
                {
                    Content = Views.DeviceControlPanel.Create(_services, instance),
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto
                },
                CloseButtonText = "Close",
                RequestedTheme = ElementTheme.Dark
            };
            await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            _services.Logger.Error("EmulatorRail", "Device controls dialog failed", ex);
        }
    }

    private void RefreshEmulatorRail()
    {
        var target = RailTarget;
        EmulatorRailTarget.Text = target is null ? "No device running" : target.Name;
        foreach (var child in EmulatorRail.Children.OfType<Button>())
            child.IsEnabled = target is not null;
    }
}
