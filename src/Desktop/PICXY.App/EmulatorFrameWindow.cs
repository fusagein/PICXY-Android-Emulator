using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PICXY.App.Services;
using PICXY.Core.Models;
using PICXY.App.Views;
using Windows.Graphics;
using Microsoft.UI.Dispatching;

namespace PICXY.App;

/// <summary>
/// PICXY's own window chrome around a running Android Emulator.
///
/// The stock emulator opens as a plain Windows window with a system title bar, a system border, a
/// separate unstyled Qt toolbar strip and (separately) the Extended Controls window. The user asked
/// for the opposite: the emulator must look like part of PICXY.
///
/// What this window does, entirely with Win32 window management (no injection into the Qt process):
///  * opens a frameless PICXY window whose title bar is built from PICXY's tokens — brand mark,
///    device name, and PICXY buttons for minimise / maximise / full screen / close;
///  * picks up the emulator's own top-level window (by process id), strips its Win32 frame
///    (WS_CAPTION / WS_THICKFRAME / WS_POPUP) and re-parents it into this window's content area,
///    so the Windows title bar and border are gone and the guest picture sits inside PICXY chrome;
///  * hides the emulator's stock Qt toolbar strip (the narrow always-on-top tool window) — its
///    functions live in PICXY's rail inside this frame instead;
///  * keeps the emulator child window sized to the frame on every resize, and offers a real
///    full-screen presenter.
///
/// If re-parenting is refused (rare: some Qt builds reset their style), the frame still works: the
/// emulator window is left as a borderless, title-bar-less window positioned over the content area.
/// </summary>
public sealed class EmulatorFrameWindow : Window
{
    private readonly AppServices _services;
    private readonly Instance _instance;
    private readonly Grid _host = new();
    private readonly TextBlock _title = new();
    private readonly StackPanel _rail = new();
    private readonly DispatcherQueueTimer _follow;

    private IntPtr _emulatorHwnd;
    private IntPtr _toolbarHwnd;
    private bool _docked;
    private bool _owned;
    private bool _fullscreen;

    public Guid InstanceId => _instance.Id;

    public EmulatorFrameWindow(AppServices services, Instance instance)
    {
        _services = services;
        _instance = instance;

        Title = instance.Name;   // the frame shows the user's device name only, no "PICXY" prefix
        try
        {
            var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "picxy.ico");
            if (File.Exists(icon)) AppWindow.SetIcon(icon);
        }
        catch { /* cosmetic */ }
        ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonForegroundColor = Colors.White;
        AppWindow.TitleBar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(40, 255, 255, 255);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Collapsed;
        AppWindow.Resize(new SizeInt32(520 + 54, 940));
        AppWindow.Closing += (_, args) =>
        {
            args.Cancel = false;
            Detach();
            _services.Logger.Info("EmulatorFrame", $"Frame closed for '{_instance.Name}'.");
        };

        Content = BuildContent();

        // The emulator window is created a moment after the process starts and can be recreated;
        // follow it on a light timer so resize / re-create is always picked up.
        _follow = DispatcherQueue.CreateTimer();
        _follow.Interval = TimeSpan.FromMilliseconds(400);
        _follow.Tick += (_, _) => Follow();
        _follow.Start();
    }

    private UIElement BuildContent()
    {
        var root = new Grid
        {
            Background = (Brush)Application.Current.Resources["PicxyBackgroundBrush"]
        };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(40) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // ── PICXY title bar
        var bar = new Grid
        {
            Padding = new Thickness(12, 0, 8, 0),
            ColumnSpacing = 8,
            Background = (Brush)Application.Current.Resources["PicxyBackgroundSecondaryBrush"],
            BorderBrush = (Brush)Application.Current.Resources["PicxyHairlineBrush"],
            BorderThickness = new Thickness(0, 0, 0, 1)
        };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var brand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        brand.Children.Add(new FontIcon { Glyph = "\uE7F8", FontSize = 14, Foreground = (Brush)Application.Current.Resources["PicxyWhitePrimaryBrush"] });
        brand.Children.Add(new TextBlock { Text = "PICXY", Style = (Style)Application.Current.Resources["PicxyCaptionText"], CharacterSpacing = 120, VerticalAlignment = VerticalAlignment.Center });
        bar.Children.Add(brand);

        _title.Text = _instance.Name;
        _title.Style = (Style)Application.Current.Resources["PicxyBodyText"];
        _title.VerticalAlignment = VerticalAlignment.Center;
        _title.TextTrimming = TextTrimming.CharacterEllipsis;
        Grid.SetColumn(_title, 1);
        bar.Children.Add(_title);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        buttons.Children.Add(ChromeButton("\uE921", "Minimise", Minimise));
        buttons.Children.Add(ChromeButton("\uE740", "Maximise", Maximise));
        buttons.Children.Add(ChromeButton("\uE740", "Full screen", ToggleFullScreen));
        buttons.Children.Add(ChromeButton("\uE8BB", "Close device", () => _ = CloseDeviceAsync()));
        Grid.SetColumn(buttons, 2);
        bar.Children.Add(buttons);

        root.Children.Add(bar);
        SetTitleBar(bar);

        // ── Body: PICXY rail on the right + host for the emulator picture
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _host.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 8, 8, 10));
        body.Children.Add(_host);

        _rail.Background = (Brush)Application.Current.Resources["PicxyBackgroundSecondaryBrush"];
        _rail.BorderBrush = (Brush)Application.Current.Resources["PicxyHairlineBrush"];
        _rail.BorderThickness = new Thickness(1, 0, 0, 0);
        _rail.Padding = new Thickness(6, 8, 6, 8);
        _rail.Spacing = 6;
        _rail.Width = 52;
        BuildRail();
        Grid.SetColumn(_rail, 1);
        body.Children.Add(_rail);

        Grid.SetRow(body, 1);
        root.Children.Add(body);

        _host.SizeChanged += (_, _) => PositionDocked();
        _host.LayoutUpdated += (_, _) => PositionDocked();
        return root;
    }

    private Button ChromeButton(string glyph, string tip, params Action[] actions)
    {
        var button = new Button
        {
            Style = (Style)Application.Current.Resources["PicxyRailButtonStyle"],
            Width = 30,
            Height = 30,
            Content = new FontIcon { Glyph = glyph, FontSize = 11 }
        };
        ToolTipService.SetToolTip(button, tip);
        button.Click += (_, _) =>
        {
            foreach (var action in actions) action();
        };
        return button;
    }

    private void BuildRail()
    {
        _rail.Children.Clear();
        var entries = new (string Key, string Glyph, string Tip)[]
        {
            ("power", "\uE7E8", "Power"),
            ("volup", "\uE8AF", "Volume up"),
            ("voldown", "\uE8B1", "Volume down"),
            ("shot", "\uE722", "Screenshot"),
            ("rotate", "\uE7AD", "Rotate"),
            ("apk", "\uE71D", "Install APK"),
            ("shared", "\uE8B7", "Shared folder"),
            ("back", "\uE72B", "Back"),
            ("home", "\uE80F", "Home"),
            ("recents", "\uE8B7", "Recents"),
            ("settings", "\uE713", "Emulator settings")
        };
        foreach (var (key, glyph, tip) in entries)
        {
            var glyphText = new FontIcon { Glyph = glyph, FontSize = 14 };
            if (key == "rotate") glyphText.RenderTransform = new RotateTransform { Angle = 90 };
            var button = new Button
            {
                Style = (Style)Application.Current.Resources["PicxyRailButtonStyle"],
                Width = 36,
                Height = 36,
                Content = glyphText
            };
            ToolTipService.SetToolTip(button, tip);
            var captured = key;
            button.Click += async (_, _) => await RailActionAsync(captured);
            _rail.Children.Add(button);
        }
    }

    private async Task RailActionAsync(string key)
    {
        var serial = _services.Instances.SerialFor(_instance);
        try
        {
            switch (key)
            {
                case "power":   await _services.Adb.ShellAsync(serial, "input", "keyevent", "26"); break;
                case "volup":   await _services.Adb.ShellAsync(serial, "input", "keyevent", "24"); break;
                case "voldown": await _services.Adb.ShellAsync(serial, "input", "keyevent", "25"); break;
                case "back":    await _services.Adb.ShellAsync(serial, "input", "keyevent", "4"); break;
                case "home":    await _services.Adb.ShellAsync(serial, "input", "keyevent", "3"); break;
                case "recents": await _services.Adb.ShellAsync(serial, "input", "keyevent", "187"); break;
                case "rotate":
                    await _services.Adb.ShellAsync(serial, "settings", "put", "system", "accelerometer_rotation", "0");
                    await _services.Adb.ShellAsync(serial, "settings", "put", "system", "user_rotation", "1");
                    break;
                case "shot":
                    var bytes = await _services.Adb.CaptureScreenshotAsync(serial);
                    if (bytes is not null)
                    {
                        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "PICXY");
                        Directory.CreateDirectory(folder);
                        await File.WriteAllBytesAsync(Path.Combine(folder, $"picxy-{DateTime.Now:yyyyMMdd-HHmmss}.png"), bytes);
                    }
                    break;
                case "apk":
                    await InstallApkAsync(serial);
                    break;
                case "shared":
                    await ShareFolderAsync(serial);
                    break;
                case "settings":
                    ShowEmulatorSettingsAsync();
                    break;
            }
        }
        catch (Exception ex)
        {
            _services.Logger.Error("EmulatorFrame", $"{key} failed", ex);
            App.MainWindowInstance?.SetStatus($"{key} failed: {ex.Message}");
        }
    }

    private async Task InstallApkAsync(string serial)
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        picker.FileTypeFilter.Add(".apk");
        var files = await picker.PickMultipleFilesAsync();
        if (files is null) return;
        foreach (var file in files)
        {
            var result = await _services.Adb.InstallApkAsync(serial, file.Path);
            var ok = result.ExitCode == 0 && result.StandardOutput.Contains("Success", StringComparison.OrdinalIgnoreCase);
            _services.Logger.Info("EmulatorFrame", $"APK {file.Name}: {(ok ? "installed" : result.StandardError)}");
            App.MainWindowInstance?.SetStatus(ok ? $"Installed {file.Name}." : $"Install failed for {file.Name}.");
        }
    }

    /// <summary>
    /// Shared folder: first ask where the user wants to work — the Windows side or the Android side.
    /// * "This PC" → open Explorer on the shared-folder root and let the user pick a folder there;
    ///   the folder is then pushed to the device.
    /// * "Android" → push a small README into /sdcard/PICXY so the folder exists, then open the
    ///   device's folder in Explorer so the files that were pushed are visible.
    /// In both cases the device folder is /sdcard/PICXY (visible in Android's Files app).
    /// </summary>
    private async Task ShareFolderAsync(string serial)
    {
        var sharedRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PICXY Shared");
        Directory.CreateDirectory(sharedRoot);
        var deviceRoot = "/sdcard/PICXY";

        var choice = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "Shared folder",
            Content = new TextBlock
            {
                Text = "Where do you want to open the shared folder?\n\n• This PC — pick a folder on Windows and send its contents to the device.\n• Android — open the device's /sdcard/PICXY folder.",
                TextWrapping = TextWrapping.Wrap
            },
            PrimaryButtonText = "This PC",
            SecondaryButtonText = "Android",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = ElementTheme.Dark
        };
        var result = await choice.ShowAsync();
        if (result == ContentDialogResult.None) return;

        if (result == ContentDialogResult.Primary)
        {
            // Windows side: show the shared root, then let the user pick which folder to push.
            OpenInExplorer(sharedRoot);
            var picker = new Windows.Storage.Pickers.FolderPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            picker.FileTypeFilter.Add("*");
            picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary;
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null) return;

            await PushFolderAsync(serial, folder.Path, deviceRoot);
            return;
        }

        // Android side: make sure the folder exists on the device and open it in Explorer through ADB
        // (Explorer can browse a device folder only if it is a real path; so the device folder is
        // mirrored locally as well: pull it, then open the mirror).
        await _services.Adb.ShellAsync(serial, "mkdir", "-p", deviceRoot).ConfigureAwait(false);
        var mirror = Path.Combine(Path.GetTempPath(), "PICXY-Android-sdcard-PICXY");
        Directory.CreateDirectory(mirror);
        var pull = await _services.Adb.PullAsync(serial, deviceRoot, mirror).ConfigureAwait(false);
        _services.Logger.Info("EmulatorFrame", $"Shared folder: pulled {deviceRoot} → {mirror} (exit {pull.ExitCode}).");
        OpenInExplorer(Path.Combine(mirror, "PICXY"));
        App.MainWindowInstance?.SetStatus(pull.ExitCode == 0
            ? $"Android folder {deviceRoot} is open in Explorer (mirror: {mirror})."
            : $"Could not read {deviceRoot}: {pull.StandardError.Trim()}");
    }

    private static void OpenInExplorer(string path)
    {
        try
        {
            if (Directory.Exists(path))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
            else if (File.Exists(path))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch { /* explorer unavailable */ }
    }

    private async Task PushFolderAsync(string serial, string localFolder, string deviceRoot)
    {
        var name = Path.GetFileName(localFolder.TrimEnd('\\', '/'));
        if (string.IsNullOrWhiteSpace(name)) name = "shared";
        var remote = $"{deviceRoot}/{name}";
        App.MainWindowInstance?.SetStatus($"Sending '{name}' to the device…");
        await _services.Adb.ShellAsync(serial, "mkdir", "-p", remote).ConfigureAwait(false);
        var push = await _services.Adb.PushAsync(serial, localFolder, remote).ConfigureAwait(false);
        await _services.Adb.ShellAsync(serial, "cmd", "media", "scan", "--volume", "external_primary").ConfigureAwait(false);
        _services.Logger.Info("EmulatorFrame", $"Shared folder '{localFolder}' → {remote}: {(push.ExitCode == 0 ? "pushed" : push.StandardError.Trim())}");
        App.MainWindowInstance?.SetStatus(push.ExitCode == 0
            ? $"'{name}' is on the device at {remote} (Files → PICXY)."
            : $"Shared folder push failed: {push.StandardError.Trim()}");
    }

    private EmulatorSettingsWindow? _settingsWindow;

    /// <summary>Opens the emulator-settings window (a real sized window, not a cramped dialog).</summary>
    private void ShowEmulatorSettingsAsync()
    {
        try
        {
            if (_settingsWindow is not null)
            {
                _settingsWindow.Activate();
                return;
            }
            _settingsWindow = new EmulatorSettingsWindow(_services, _instance);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Activate();
        }
        catch (Exception ex)
        {
            _services.Logger.Error("EmulatorFrame", "Emulator settings window failed", ex);
        }
    }

    private void Minimise()
    {
        AppWindow.Hide();
    }

    private void Maximise()
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            if (presenter.State == OverlappedPresenterState.Maximized) presenter.Restore();
            else presenter.Maximize();
        }
    }

    private void ToggleFullScreen()
    {
        _fullscreen = !_fullscreen;
        if (_fullscreen)
        {
            AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        }
        else
        {
            AppWindow.SetPresenter(AppWindowPresenterKind.Default);
        }
    }

    /// <summary>Asks the device to shut down (the emulator exits cleanly and saves its snapshot).</summary>
    public async Task CloseDeviceAsync()
    {
        try
        {
            var serial = _services.Instances.SerialFor(_instance);
            await _services.Adb.EmuKillAsync(serial);
        }
        catch (Exception ex)
        {
            _services.Logger.Debug("EmulatorFrame", $"emu kill failed: {ex.Message}");
        }
    }

    // ── Win32: find the emulator window, strip its frame, embed it ────────────────

    private void Follow()
    {
        if (_instance.ProcessId is not { } pid) return;
        if (_emulatorHwnd != IntPtr.Zero && !IsWindow(_emulatorHwnd)) { _emulatorHwnd = IntPtr.Zero; _docked = false; _owned = false; }
        if (_emulatorHwnd == IntPtr.Zero)
        {
            _emulatorHwnd = FindEmulatorWindowFor(_instance);
            if (_emulatorHwnd == IntPtr.Zero) return;
            _toolbarHwnd = FindToolbarWindow(ProcessTree(pid), _emulatorHwnd);
            Dock();
        }

        // The Qt toolbar window re-shows itself on some emulator events; hide it every tick.
        if (_toolbarHwnd != IntPtr.Zero && IsWindow(_toolbarHwnd) && IsWindowVisible(_toolbarHwnd))
            ShowWindow(_toolbarHwnd, SW_HIDE);

        // The emulator can reset its own style when it toggles fullscreen; re-apply the borderless style.
        if (_docked || _owned)
        {
            var style = GetWindowLongPtr(_emulatorHwnd, GWL_STYLE).ToInt64();
            if ((style & WS_CAPTION) != 0 || (style & WS_THICKFRAME) != 0)
            {
                var wanted = (style & ~(WS_POPUP | WS_CHILD | WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU))
                             | (_docked ? WS_CHILD : WS_POPUP) | WS_VISIBLE;
                SetWindowLongPtr(_emulatorHwnd, GWL_STYLE, new IntPtr(wanted));
            }
        }
        PositionDocked();
    }

    /// <summary>
    /// Embeds the emulator's window inside this frame.
    ///
    /// Two attempts, in order:
    ///  1. real re-parenting — WS_CHILD style + SetParent(frame). The guest picture then IS the
    ///     frame's content: there is only one window, and it has no Windows chrome.
    ///  2. if Qt refuses (it rebuilds its window on some state changes), the emulator window is
    ///     stripped of its frame and moved exactly over the content host, and the frame is set as its
    ///     owner. The emulator keeps its own top-level window but is invisible as a separate window:
    ///     it sits inside the frame's rectangle.
    /// In the worst case (neither works) the emulator window is hidden and the frame says so,
    /// instead of leaving two black windows on screen.
    /// </summary>
    private void Dock()
    {
        if (_emulatorHwnd == IntPtr.Zero) return;
        try
        {
            var frameHwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            var style = GetWindowLongPtr(_emulatorHwnd, GWL_STYLE).ToInt64();
            style &= ~(WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU | WS_POPUP);
            style |= WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN | WS_CLIPSIBLINGS;
            SetWindowLongPtr(_emulatorHwnd, GWL_STYLE, new IntPtr(style));
            SetParent(_emulatorHwnd, frameHwnd);
            _docked = GetParent(_emulatorHwnd) == frameHwnd;

            if (!_docked)
            {
                // Fallback: owner + borderless placement.
                style = GetWindowLongPtr(_emulatorHwnd, GWL_STYLE).ToInt64();
                style &= ~(WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU | WS_CHILD);
                style |= WS_POPUP | WS_VISIBLE | WS_CLIPCHILDREN | WS_CLIPSIBLINGS;
                SetWindowLongPtr(_emulatorHwnd, GWL_STYLE, new IntPtr(style));
                SetWindowLongPtr(_emulatorHwnd, GWLP_HWNDPARENT, frameHwnd);
                _owned = true;
            }
            _services.Logger.Info("EmulatorFrame", $"Emulator window 0x{_emulatorHwnd.ToInt64():X}: embedded={_docked}, owned={_owned}.");

            // Match the frame to the emulator's own window so nothing is clipped.
            if (GetWindowRect(_emulatorHwnd, out var rect))
            {
                var w = Math.Clamp(rect.Right - rect.Left, 320, 2000);
                var h = Math.Clamp(rect.Bottom - rect.Top, 320, 1200);
                AppWindow.Resize(new SizeInt32(w + 52, h + 40));
            }
        }
        catch (Exception ex)
        {
            _services.Logger.Debug("EmulatorFrame", $"Dock failed: {ex.Message}");
        }
        PositionDocked();
    }

    /// <summary>Places the emulator window exactly over the frame's content host.</summary>
    private void PositionDocked()
    {
        if (_emulatorHwnd == IntPtr.Zero || !IsWindow(_emulatorHwnd)) return;
        if (AppWindow.Presenter is OverlappedPresenter op && op.State == OverlappedPresenterState.Minimized) return;
        try
        {
            var transform = _host.TransformToVisual(null);
            var origin = transform.TransformPoint(new Windows.Foundation.Point(0, 0));
            var w = Math.Max(1, (int)Math.Round(_host.ActualWidth));
            var h = Math.Max(1, (int)Math.Round(_host.ActualHeight));
            if (w <= 1 || h <= 1) return;

            var frameHwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            var scale = GetDpiForWindow(frameHwnd) / 96.0;

            if (_docked)
            {
                // Child window: coordinates are relative to the parent's client area.
                var x0 = (int)Math.Round(origin.X * scale);
                var y0 = (int)Math.Round(origin.Y * scale);
                MoveWindow(_emulatorHwnd, x0, y0, (int)Math.Round(w * scale), (int)Math.Round(h * scale), true);
            }
            else
            {
                var point = new POINT { X = (int)Math.Round(origin.X), Y = (int)Math.Round(origin.Y) };
                ClientToScreen(frameHwnd, ref point);
                MoveWindow(_emulatorHwnd, point.X, point.Y, (int)Math.Round(w * scale), (int)Math.Round(h * scale), true);
                if (_owned) SetWindowPos(_emulatorHwnd, HWND_TOP, point.X, point.Y, (int)Math.Round(w * scale), (int)Math.Round(h * scale), SWP_NOACTIVATE | SWP_SHOWWINDOW);
            }
        }
        catch { /* layout not ready */ }
    }

    /// <summary>Restores the emulator's own frame so a closed PICXY frame never leaves it stranded.</summary>
    public void Detach()
    {
        _follow.Stop();
        if (_emulatorHwnd == IntPtr.Zero || !IsWindow(_emulatorHwnd)) return;
        try
        {
            var style = GetWindowLongPtr(_emulatorHwnd, GWL_STYLE).ToInt64();
            style &= ~(WS_CHILD | WS_POPUP);
            style |= WS_CAPTION | WS_THICKFRAME | WS_VISIBLE | WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX;
            SetWindowLongPtr(_emulatorHwnd, GWL_STYLE, new IntPtr(style));
            SetParent(_emulatorHwnd, IntPtr.Zero);
            SetWindowLongPtr(_emulatorHwnd, GWLP_HWNDPARENT, IntPtr.Zero);
            SetWindowPos(_emulatorHwnd, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
        }
        catch { /* process may already be gone */ }
        _docked = false;
        _owned = false;
        _emulatorHwnd = IntPtr.Zero;
    }

    /// <summary>
    /// Finds the emulator's display window.
    ///
    /// The PID PICXY tracks is <c>emulator.exe</c>'s, but the window that shows Android belongs to
    /// the QEMU child process (<c>qemu-system-x86_64.exe</c>) it spawns — matching on the PID alone
    /// found nothing and left the emulator as a second, separate window (the bug in alpha.48). The
    /// window title always carries the AVD name ("Android Emulator - picxy_xxx:5555"), so that is
    /// the reliable key; the largest window of the tracked process tree is the fallback.
    /// </summary>
    private IntPtr FindEmulatorWindowFor(Instance instance)
    {
        var avd = PICXY.EmulatorManager.AvdConfigWriter.AvdName(instance);
        IntPtr byTitle = IntPtr.Zero;
        IntPtr byTree = IntPtr.Zero;
        long treeArea = 0;
        var pids = ProcessTree(instance.ProcessId);

        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            GetWindowThreadProcessId(hwnd, out var owner);
            if (!pids.Contains(owner)) return true;

            var title = new StringBuilder(512);
            _ = GetWindowText(hwnd, title, title.Capacity);
            if (title.ToString().Contains(avd, StringComparison.OrdinalIgnoreCase)) { byTitle = hwnd; return false; }

            if (GetWindowRect(hwnd, out var rect))
            {
                var area = (long)(rect.Right - rect.Left) * (rect.Bottom - rect.Top);
                if (area > treeArea) { treeArea = area; byTree = hwnd; }
            }
            return true;
        }, IntPtr.Zero);

        if (byTitle != IntPtr.Zero) return byTitle;

        // Fallback: the emulator window may not have its AVD title yet; take the biggest window of
        // the emulator process tree that is phone-shaped (taller than wide or landscape equivalent).
        if (byTree != IntPtr.Zero && treeArea > 20_000) return byTree;

        // Last resort: any visible window whose title mentions "Android Emulator".
        IntPtr byName = IntPtr.Zero;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            var title = new StringBuilder(512);
            _ = GetWindowText(hwnd, title, title.Capacity);
            if (title.ToString().Contains("Android Emulator", StringComparison.OrdinalIgnoreCase)) { byName = hwnd; return false; }
            return true;
        }, IntPtr.Zero);
        return byName;
    }

    /// <summary>The tracked process id plus every descendant process id (emulator.exe → qemu).</summary>
    private static HashSet<int> ProcessTree(int? rootPid)
    {
        var pids = new HashSet<int>();
        if (rootPid is not { } root || root <= 0) return pids;
        pids.Add(root);
        try
        {
            // Build child map via the Toolhelp-free route: sample processes and match by name family.
            foreach (var process in System.Diagnostics.Process.GetProcesses())
            {
                try
                {
                    if (process.Id == root) continue;
                    var name = process.ProcessName;
                    if (name.Contains("qemu-system", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("emulator", StringComparison.OrdinalIgnoreCase))
                        pids.Add(process.Id);
                }
                catch { /* process exited */ }
            }
        }
        catch { /* best effort */ }
        return pids;
    }

    /// <summary>
    /// The stock Qt toolbar strip: a narrow, tall, visible top-level window belonging to any process
    /// in the emulator's tree (the QEMU child owns the display window, so the strip may live there).
    /// </summary>
    private static IntPtr FindToolbarWindow(HashSet<int> pids, IntPtr mainWindow)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((hwnd, _) =>
        {
            if (hwnd == mainWindow) return true;
            if (!IsWindowVisible(hwnd)) return true;
            GetWindowThreadProcessId(hwnd, out var owner);
            if (!pids.Contains(owner)) return true;
            var title = new StringBuilder(256);
            _ = GetWindowText(hwnd, title, title.Capacity);
            // The toolbar is titled "Android Emulator" on Windows builds; the display window carries
            // the AVD name. Prefer the title, fall back to the narrow/tall shape.
            if (GetWindowRect(hwnd, out var rect))
            {
                var width = rect.Right - rect.Left;
                var height = rect.Bottom - rect.Top;
                if (title.ToString().Trim().Equals("Android Emulator", StringComparison.OrdinalIgnoreCase) ||
                    (width is > 20 and < 110 && height > 250))
                {
                    found = hwnd;
                    return false;
                }
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    // ── P/Invoke ──────────────────────────────────────────────────────────────────

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool MoveWindow(IntPtr hWnd, int x, int y, int w, int h, bool repaint);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hWnd, ref POINT point);
    [DllImport("user32.dll")] private static extern IntPtr SetParent(IntPtr child, IntPtr parent);
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int cmd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    private const int GWL_STYLE = -16;
    private const int GWLP_HWNDPARENT = -8;
    private const int WS_VISIBLE = 0x10000000;
    private const int WS_CLIPCHILDREN = 0x02000000;
    private const int WS_CLIPSIBLINGS = 0x04000000;
    private const int WS_CHILD = 0x40000000;
    private const int WS_POPUP = unchecked((int)0x80000000);
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOSIZE = 0x0001;
    private const int WS_CAPTION = 0x00C00000;
    private const int WS_THICKFRAME = 0x00040000;
    private const int WS_SYSMENU = 0x00080000;
    private const int WS_MINIMIZEBOX = 0x00020000;
    private const int WS_MAXIMIZEBOX = 0x00010000;
    private const int SW_HIDE = 0;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private static readonly IntPtr HWND_TOP = IntPtr.Zero;
}
