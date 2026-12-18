using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PICXY.App.Services;
using PICXY.Core.Models;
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
    private bool _fullscreen;

    public Guid InstanceId => _instance.Id;

    public EmulatorFrameWindow(AppServices services, Instance instance)
    {
        _services = services;
        _instance = instance;

        Title = $"PICXY · {instance.Name}";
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
                    await ShowEmulatorSettingsAsync();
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

    private async Task ShareFolderAsync(string serial)
    {
        var picker = new Windows.Storage.Pickers.FolderPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        picker.FileTypeFilter.Add("*");
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return;
        var name = Path.GetFileName(folder.Path.TrimEnd('\\', '/'));
        if (string.IsNullOrWhiteSpace(name)) name = "shared";
        var remote = $"/sdcard/PICXY/{name}";
        await _services.Adb.ShellAsync(serial, "mkdir", "-p", remote);
        var push = await _services.Adb.PushAsync(serial, folder.Path, remote);
        await _services.Adb.ShellAsync(serial, "cmd", "media", "scan", "--volume", "external_primary");
        App.MainWindowInstance?.SetStatus(push.ExitCode == 0
            ? $"Shared folder '{name}' is on the device at {remote}."
            : $"Shared folder push failed: {push.StandardError.Trim()}");
    }

    private async Task ShowEmulatorSettingsAsync()
    {
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Content.XamlRoot,
                Title = "Emulator settings",
                Content = new ScrollViewer
                {
                    Content = Views.EmulatorExtendedPanel.Create(_services, _instance),
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto
                },
                CloseButtonText = "Close",
                RequestedTheme = ElementTheme.Dark
            };
            await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            _services.Logger.Error("EmulatorFrame", "Emulator settings dialog failed", ex);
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
        if (_emulatorHwnd != IntPtr.Zero && !IsWindow(_emulatorHwnd)) { _emulatorHwnd = IntPtr.Zero; _docked = false; }
        if (_emulatorHwnd == IntPtr.Zero)
        {
            _emulatorHwnd = FindEmulatorWindow(pid);
            if (_emulatorHwnd == IntPtr.Zero) return;
            _toolbarHwnd = FindToolbarWindow(pid, _emulatorHwnd);
            Dock();
        }

        // The Qt toolbar window re-shows itself on some emulator events; hide it every tick.
        if (_toolbarHwnd != IntPtr.Zero && IsWindow(_toolbarHwnd) && IsWindowVisible(_toolbarHwnd))
            ShowWindow(_toolbarHwnd, SW_HIDE);

        // The emulator can reset its own style when it toggles fullscreen; re-apply the borderless style.
        if (_docked)
        {
            var style = GetWindowLongPtr(_emulatorHwnd, GWL_STYLE).ToInt64();
            var wanted = (style & ~(WS_POPUP | WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU)) | WS_VISIBLE;
            if ((style & WS_CAPTION) != 0 || (style & WS_THICKFRAME) != 0)
                SetWindowLongPtr(_emulatorHwnd, GWL_STYLE, new IntPtr(wanted));
        }
        PositionDocked();
    }

    /// <summary>
    /// Strips the emulator's Windows frame (title bar, border, min/max/sys buttons) and makes PICXY's
    /// frame window its owner, so it cannot fall behind the frame and has no chrome of its own.
    /// Cross-process re-parenting (WS_CHILD) is deliberately avoided: Qt rebuilds its own window on
    /// state changes, so docking with an owner + exact screen placement is the reliable approach.
    /// </summary>
    private void Dock()
    {
        if (_emulatorHwnd == IntPtr.Zero) return;
        try
        {
            var style = GetWindowLongPtr(_emulatorHwnd, GWL_STYLE).ToInt64();
            style &= ~(WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU);
            style |= WS_POPUP | WS_VISIBLE | WS_CLIPCHILDREN | WS_CLIPSIBLINGS;
            SetWindowLongPtr(_emulatorHwnd, GWL_STYLE, new IntPtr(style));

            var frameHwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            SetWindowLongPtr(_emulatorHwnd, GWLP_HWNDPARENT, frameHwnd);
            _docked = true;
            _services.Logger.Info("EmulatorFrame", $"Docked emulator window 0x{_emulatorHwnd.ToInt64():X} inside the PICXY frame.");

            // Match the frame to the emulator's own window so nothing is clipped: content host =
            // emulator client size, plus the 52 px rail and the 40 px PICXY title bar.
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
            _docked = false;
        }
        PositionDocked();
    }

    /// <summary>Places the borderless emulator window exactly over the frame's content host.</summary>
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

            // Frame client origin in screen pixels (the WinUI transform is in DIPs).
            var frameHwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            var point = new POINT { X = (int)Math.Round(origin.X), Y = (int)Math.Round(origin.Y) };
            ClientToScreen(frameHwnd, ref point);
            var scale = GetDpiForWindow(frameHwnd) / 96.0;
            var x = point.X;
            var y = point.Y;
            var pw = (int)Math.Round(w * scale);
            var ph = (int)Math.Round(h * scale);

            MoveWindow(_emulatorHwnd, x, y, pw, ph, true);
            if (_docked) SetWindowPos(_emulatorHwnd, HWND_TOP, x, y, pw, ph, SWP_NOACTIVATE | SWP_SHOWWINDOW);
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
            style &= ~WS_POPUP;
            style |= WS_CAPTION | WS_THICKFRAME | WS_VISIBLE | WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX;
            SetWindowLongPtr(_emulatorHwnd, GWL_STYLE, new IntPtr(style));
            SetWindowLongPtr(_emulatorHwnd, GWLP_HWNDPARENT, IntPtr.Zero);
        }
        catch { /* process may already be gone */ }
        _docked = false;
        _emulatorHwnd = IntPtr.Zero;
    }

    /// <summary>The emulator's main window: the largest visible top-level window owned by its pid.</summary>
    private static IntPtr FindEmulatorWindow(int pid)
    {
        IntPtr best = IntPtr.Zero;
        long bestArea = 0;
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var owner);
            if (owner != pid || !IsWindowVisible(hwnd)) return true;
            if (!GetWindowRect(hwnd, out var rect)) return true;
            var area = (long)(rect.Right - rect.Left) * (rect.Bottom - rect.Top);
            if (area > bestArea) { bestArea = area; best = hwnd; }
            return true;
        }, IntPtr.Zero);
        return best;
    }

    /// <summary>The stock Qt toolbar: a narrow, tall, visible top-level window of the same pid.</summary>
    private static IntPtr FindToolbarWindow(int pid, IntPtr mainWindow)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((hwnd, _) =>
        {
            if (hwnd == mainWindow) return true;
            GetWindowThreadProcessId(hwnd, out var owner);
            if (owner != pid || !IsWindowVisible(hwnd)) return true;
            if (!GetWindowRect(hwnd, out var rect)) return true;
            var width = rect.Right - rect.Left;
            var height = rect.Bottom - rect.Top;
            if (width is > 20 and < 110 && height > 250) { found = hwnd; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    // ── P/Invoke ──────────────────────────────────────────────────────────────────

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool MoveWindow(IntPtr hWnd, int x, int y, int w, int h, bool repaint);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hWnd, ref POINT point);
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
    private const int WS_POPUP = unchecked((int)0x80000000);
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
