using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PICXY.App.Services;
using PICXY.EmulatorManager;
using PICXY.Core.Models;
using Windows.Graphics;

namespace PICXY.App;

/// <summary>
/// PICXY's own window around a running Android Emulator.
///
/// What it replaces: the emulator's stock Windows window (system caption bar + border), its separate
/// unstyled Qt toolbar strip, and the modal Extended Controls window.
///
/// How the guest picture is hosted — and why NOT as a Win32 child window:
///   * alpha.49 re-parented the emulator with WS_CHILD into this frame. That produced a black
///     rectangle: the emulator renders through gfxstream/OpenGL into its own swap chain and Qt
///     resets its window styles, and a cross-process child of a WinUI 3 (DirectComposition) window
///     is not a supported host. So the emulator keeps its OWN top-level window — it is only stripped
///     of its Win32 frame, made owned by this frame, and placed exactly over the content area. It
///     stays invisible as a separate window (the frame owns and covers its rectangle) while its GL
///     surface renders normally.
///
/// Boot sequence shown to the user:
///   1. the frame opens at "Starting" with a PICXY loading screen (no raw emulator window flashes);
///   2. the emulator window is hidden the moment it is found, and stays hidden;
///   3. a real progress model (engine → ADB online → Android booting → ready) eases 0 → 100 and
///      only reaches 100 when Android reports sys.boot_completed (instance status Running);
///   4. then the loader fades out, the emulator window is shown borderless inside the frame.
///
/// Performance: no LayoutUpdated handler (it runs on every layout pass and made the start laggy),
/// the emulator window is located once (title "Android Emulator - &lt;avd&gt;:5555" across the process
/// tree, because the window belongs to the QEMU child process, not emulator.exe), the process tree is
/// cached for 5 s, and after docking the timer only re-applies the borderless style.
/// </summary>
public sealed class EmulatorFrameWindow : Window
{
    private readonly AppServices _services;
    private readonly Instance _instance;
    private readonly string _avdName;

    private readonly Grid _host = new();
    private readonly Grid _loader = new();
    private readonly TextBlock _title = new();
    private readonly TextBlock _loaderStep = new();
    private readonly TextBlock _loaderPercent = new();
    private readonly ProgressBar _loaderBar = new();
    private readonly StackPanel _rail = new();
    private readonly DispatcherQueueTimer _timer;

    private IntPtr _emulatorHwnd;
    private bool _docked;
    private bool _booted;
    private DateTimeOffset _lastDiag = DateTimeOffset.MinValue;
    private bool _fullscreen;

    // Progress model: 0..100 eased toward the last real milestone.
    private double _shownProgress;
    private double _targetProgress = 4;
    private EmulatorSettingsWindow? _settingsWindow;

    public Guid InstanceId => _instance.Id;

    public EmulatorFrameWindow(AppServices services, Instance instance)
    {
        _services = services;
        _instance = instance;
        _avdName = AvdConfigWriter.AvdName(instance);

        Title = CleanName(instance.Name);
        ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonForegroundColor = Colors.White;
        AppWindow.TitleBar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(40, 255, 255, 255);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Collapsed;
        try
        {
            var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "picxy.ico");
            if (File.Exists(icon)) AppWindow.SetIcon(icon);
        }
        catch { /* cosmetic */ }
        AppWindow.Resize(new SizeInt32(470, 900));
        AppWindow.Closing += (_, _) =>
        {
            Detach();
            _services.Instances.BootProgress -= OnBootProgress;
            _services.Logger.Info("EmulatorFrame", $"Frame closed for '{_instance.Name}'.");
        };

        Content = BuildContent();

        _services.Instances.BootProgress += OnBootProgress;

        _host.Loaded += (_, _) => PositionDocked();

        // The emulator window is a separate top-level window placed over the content host, so every
        // frame move / resize / restore must carry it along or it would be left behind on screen.
        AppWindow.Changed += (_, args) =>
        {
            if (args.DidPositionChange || args.DidSizeChange || args.DidPresenterChange)
                DispatcherQueue.TryEnqueue(PositionDocked);
        };
        Activated += (_, args) =>
        {
            if (args.WindowActivationState != WindowActivationState.Deactivated) PositionDocked();
        };

        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(120);
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        Follow();   // claim the emulator window before the first frame is even composited
    }

    // ── Content ────────────────────────────────────────────────────────────────────

    private UIElement BuildContent()
    {
        var root = new Grid { Background = (Brush)Application.Current.Resources["PicxyBackgroundBrush"] };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(40) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // ── PICXY title bar: brand glyph + device name (no "PICXY" word, the user asked for the
        //    device name only), then PICXY chrome buttons.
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

        bar.Children.Add(new FontIcon
        {
            Glyph = "\uE7F8",
            FontSize = 13,
            Foreground = (Brush)Application.Current.Resources["PicxyWhiteSoftBrush"],
            VerticalAlignment = VerticalAlignment.Center
        });

        _title.Text = CleanName(_instance.Name);
        _title.Style = (Style)Application.Current.Resources["PicxyBodyText"];
        _title.VerticalAlignment = VerticalAlignment.Center;
        _title.TextTrimming = TextTrimming.CharacterEllipsis;
        Grid.SetColumn(_title, 1);
        bar.Children.Add(_title);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        buttons.Children.Add(ChromeButton("\uE921", "Minimise", Minimise));
        buttons.Children.Add(ChromeButton("\uE740", "Maximise", Maximise));
        buttons.Children.Add(ChromeButton("\uE7C4", "Full screen", ToggleFullScreen));
        buttons.Children.Add(ChromeButton("\uE8BB", "Close device", () => _ = CloseDeviceAsync()));
        Grid.SetColumn(buttons, 2);
        bar.Children.Add(buttons);
        root.Children.Add(bar);
        SetTitleBar(bar);

        // ── Body: content host (left) + PICXY rail (right)
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _host.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 6, 6, 8));
        _host.Clip = new RectangleGeometry();
        body.Children.Add(_host);
        body.Children.Add(BuildLoaderOverlay());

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

        // Size-only repositioning: LayoutUpdated fires on every layout pass and made startup laggy.
        _host.SizeChanged += (_, _) => PositionDocked();
        return root;
    }

    /// <summary>
    /// The PICXY loading screen: brand mark, device name, an eased progress bar with a real
    /// percentage, the current step and a small step list that ticks itself as milestones are met.
    /// It replaces the raw emulator window during boot and only disappears at 100 %.
    /// </summary>
    private UIElement BuildLoaderOverlay()
    {
        _loader.Background = (Brush)Application.Current.Resources["PicxyBackgroundBrush"];

        var stack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 14,
            MaxWidth = 300
        };

        // Brand mark: the PICXY glyph in a card, like the sidebar.
        var mark = new Border
        {
            Width = 64,
            Height = 64,
            CornerRadius = new CornerRadius(16),
            Background = (Brush)Application.Current.Resources["PicxyCardBrush"],
            BorderBrush = (Brush)Application.Current.Resources["PicxyHairlineBrush"],
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new FontIcon
            {
                Glyph = "\uE7F8",
                FontSize = 26,
                Foreground = (Brush)Application.Current.Resources["PicxyWhitePrimaryBrush"]
            }
        };
        // A slow, soft pulse on the mark: the "prompt-like" breathing that every modern loader has.
        var pulse = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = 1.0,
            To = 0.82,
            Duration = new Duration(TimeSpan.FromMilliseconds(1100)),
            AutoReverse = true,
            RepeatBehavior = Microsoft.UI.Xaml.Media.Animation.RepeatBehavior.Forever
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(pulse, mark);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(pulse, "Opacity");
        var pulseStory = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        pulseStory.Children.Add(pulse);
        pulseStory.Begin();
        stack.Children.Add(mark);

        stack.Children.Add(new TextBlock
        {
            Text = CleanName(_instance.Name),
            Style = (Style)Application.Current.Resources["PicxySubtitleText"],
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        _loaderBar.Minimum = 0;
        _loaderBar.Maximum = 100;
        _loaderBar.Value = 0;
        _loaderBar.Width = 260;
        _loaderBar.Height = 4;
        _loaderBar.HorizontalAlignment = HorizontalAlignment.Center;
        _loaderBar.Foreground = (Brush)Application.Current.Resources["PicxyWhitePrimaryBrush"];
        _loaderBar.Background = (Brush)Application.Current.Resources["PicxyInnerBrush"];
        stack.Children.Add(_loaderBar);

        // No percentages: three dots that ride with the bar, like a prompt waiting for input.
        _loaderPercent.Text = "·  ·  ·";
        _loaderPercent.Style = (Style)Application.Current.Resources["PicxyCaptionText"];
        _loaderPercent.HorizontalAlignment = HorizontalAlignment.Center;
        _loaderPercent.CharacterSpacing = 200;
        stack.Children.Add(_loaderPercent);

        _loaderStep.Text = "Starting the emulator engine…";
        _loaderStep.Style = (Style)Application.Current.Resources["PicxyBodyText"];
        _loaderStep.HorizontalAlignment = HorizontalAlignment.Center;
        _loaderStep.TextAlignment = TextAlignment.Center;
        stack.Children.Add(_loaderStep);

        stack.Children.Add(new TextBlock
        {
            Text = "Android 14 · first boot can take a minute while the system image settles",
            Style = (Style)Application.Current.Resources["PicxyCaptionText"],
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["PicxySubtleBrush"]
        });

        _loader.Children.Add(stack);
        return _loader;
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
            var icon = new FontIcon { Glyph = glyph, FontSize = 14 };
            if (key == "rotate") icon.RenderTransform = new RotateTransform { Angle = 90 };
            var button = new Button
            {
                Style = (Style)Application.Current.Resources["PicxyRailButtonStyle"],
                Width = 36,
                Height = 36,
                Content = icon,
                IsEnabled = false,   // enabled once Android is up
                Tag = "rail"
            };
            ToolTipService.SetToolTip(button, tip);
            var captured = key;
            button.Click += async (_, _) => await RailActionAsync(captured);
            _rail.Children.Add(button);
        }
    }

    private void SetRailEnabled(bool enabled)
    {
        foreach (var button in _rail.Children.OfType<Button>()) button.IsEnabled = enabled;
    }

    // ── Boot progress ──────────────────────────────────────────────────────────────

    private void OnBootProgress(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        if (!message.Contains(_instance.Name, StringComparison.OrdinalIgnoreCase) &&
            !message.Contains("emulator-", StringComparison.OrdinalIgnoreCase)) return;
        DispatcherQueue.TryEnqueue(() => ApplyBootMessage(message));
    }

    private void ApplyBootMessage(string message)
    {
        if (message.Contains("waiting for ADB", StringComparison.OrdinalIgnoreCase))
        {
            SetMilestone(24, "Waiting for the device to answer…");
        }
        else if (message.Contains("is online", StringComparison.OrdinalIgnoreCase))
        {
            SetMilestone(52, "Android is booting…");
        }
        else if (message.Contains("Android is ready", StringComparison.OrdinalIgnoreCase))
        {
            SetMilestone(100, "Ready");
        }
        else if (message.Contains("is booting", StringComparison.OrdinalIgnoreCase))
        {
            SetMilestone(40, "Starting the Android system…");
        }
    }

    private void SetMilestone(double percent, string step)
    {
        if (_booted) return;
        if (percent > _targetProgress)
        {
            _targetProgress = percent;
            _loaderStep.Text = step;
        }
    }

    private void Tick()
    {
        try { TickCore(); }
        catch (Exception ex) { _services.Logger.Debug("EmulatorFrame", $"Tick: {ex.Message}"); }
    }

    private void TickCore()
    {
        if (!_booted)
        {
            // Ease the shown percentage toward the milestone so the bar always moves, never jumps.
            _shownProgress += (_targetProgress - _shownProgress) * 0.14;
            if (_targetProgress - _shownProgress < 0.4) _shownProgress = _targetProgress;
            _loaderBar.Value = Math.Clamp(_shownProgress, 0, 100);
            // Text is an animated ellipsis rather than a number; the bar carries the progress.
            var dots = (int)(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 350) % 3 + 1;
            _loaderPercent.Text = string.Join("  ", Enumerable.Repeat("·", dots));

            // Real readiness check: the instance service flips the status to Running at
            // sys.boot_completed, not on a timer.
            if (_instance.Status == InstanceStatus.Running)
            {
                _targetProgress = 100;
                _loaderStep.Text = "Ready";
                CompleteBoot();
                return;
            }
        }

        Follow();
    }

    private async void CompleteBoot()
    {
        if (_booted) return;
        _booted = true;
        SetRailEnabled(true);

        // Let the bar visibly reach 100 % before the loader fades out.
        _loaderBar.Value = 100;
        _loaderPercent.Text = "·  ·  ·";
        await Task.Delay(420);

        _loader.Visibility = Visibility.Collapsed;
        _services.Logger.Info("EmulatorFrame", $"'{_instance.Name}' reached the home screen; revealing the device inside the frame.");
        Diag($"boot complete: revealing 0x{_emulatorHwnd.ToInt64():X} (valid={IsWindow(_emulatorHwnd)}, docked={_docked})");
        Reveal();
        Diag($"revealed: visible={IsWindowVisible(_emulatorHwnd)}");
    }

    // ── Window discovery / docking ─────────────────────────────────────────────────

    /// <summary>
    /// Brings the frame in line with the emulator's windows. Everything the emulator shows — the
    /// device window AND its own Qt toolbar strip (which is a separate window of the emulator
    /// process, the "Android Emulator" panel with power/volume/rotate icons) — is identified by the
    /// image path of the process that owns it, never by window title and never by a cached pid:
    /// the title key "picxy_&lt;id&gt;" is not guaranteed to be in the window text (the user's
    /// screenshot shows "…:5554" for an AVD that lives on :5555), and the emulator's windows are
    /// owned by qemu-system-* child processes whose parent chain is not always visible from the
    /// launcher pid we started.
    ///
    /// Whatever is not the chosen device window is hidden every tick until Android is up; the
    /// device window itself is hidden too and only revealed (borderless, owned) at 100 %.
    /// </summary>
    private void Follow()
    {
        var pids = EmulatorPids();
        if (pids.Count == 0)
        {
            if (_emulatorHwnd == IntPtr.Zero) return;
            if (!IsWindow(_emulatorHwnd))
            {
                _emulatorHwnd = IntPtr.Zero;
                _docked = false;
            }
            return;
        }

        // The device window must still be alive; if it is gone (restart / renderer retry), re-pick.
        if (_emulatorHwnd != IntPtr.Zero && !IsWindow(_emulatorHwnd))
        {
            _services.Logger.Info("EmulatorFrame", "Emulator window disappeared; re-scanning for the new one.");
            _emulatorHwnd = IntPtr.Zero;
            _docked = false;
        }

        var candidates = CollectEmulatorWindows(pids);

        if (_emulatorHwnd == IntPtr.Zero && DateTimeOffset.UtcNow - _lastDiag > TimeSpan.FromSeconds(2))
        {
            _lastDiag = DateTimeOffset.UtcNow;
            var titles = string.Join(" | ", candidates.Select(c => $"0x{c.Hwnd.ToInt64():X} '{Truncate(c.Title, 48)}' {c.W}x{c.H} vis={IsWindowVisible(c.Hwnd)}"));
            Diag($"scan pids=[{string.Join(",", pids)}] windows={(candidates.Count == 0 ? "none" : titles)}");
        }

        if (_emulatorHwnd == IntPtr.Zero)
        {
            // The device window is the one whose title carries the AVD name (when the emulator
            // fills it in) or else the largest window of the emulator. Never pick the PICXY frame.
            var best = PickDeviceWindow(candidates);
            if (best == IntPtr.Zero) return;
            _emulatorHwnd = best;

            ShowWindow(_emulatorHwnd, SW_HIDE);
            if (GetWindowRect(_emulatorHwnd, out var rect))
            {
                var w = Math.Clamp(rect.Right - rect.Left, 320, 2000);
                var h = Math.Clamp(rect.Bottom - rect.Top, 320, 1200);
                AppWindow.Resize(new SizeInt32(w + 52, h + 40));
            }
            _services.Logger.Info("EmulatorFrame", $"Device window 0x{_emulatorHwnd.ToInt64():X} claimed (of {candidates.Count} emulator windows).");
            var titles = string.Join(" | ", candidates.Select(c => $"0x{c.Hwnd.ToInt64():X} '{Truncate(c.Title, 48)}' {c.W}x{c.H} vis={IsWindowVisible(c.Hwnd)}"));
            Diag($"claimed 0x{_emulatorHwnd.ToInt64():X} of {candidates.Count}: {titles}");
        }

        // Every other emulator window (the Qt toolbar strip, the "starting from scratch" overlay, …)
        // is hidden — including ones that are currently invisible, so they cannot pop back up.
        foreach (var candidate in candidates)
        {
            var hwnd = candidate.Hwnd;
            if (hwnd == _emulatorHwnd) continue;
            if (hwnd == _frameHwnd) continue;
            if (IsWindowVisible(hwnd)) ShowWindow(hwnd, SW_HIDE);
        }

        if (!_docked) Dock();

        // Until Android is up the device window stays hidden — re-hiding every tick beats Qt's own
        // schedule for showing it again.
        if (!_booted && IsWindowVisible(_emulatorHwnd))
        {
            ShowWindow(_emulatorHwnd, SW_HIDE);
            SetWindowPos(_emulatorHwnd, IntPtr.Zero, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_HIDEWINDOW);
        }

        // Qt occasionally restores its own frame (theme change, DPI change, restore-from-minimise).
        if (_docked)
        {
            var style = GetWindowLongPtr(_emulatorHwnd, GWL_STYLE).ToInt64();
            if ((style & WS_CAPTION) != 0 || (style & WS_THICKFRAME) != 0)
            {
                style &= ~(WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU);
                style |= WS_POPUP | WS_CLIPCHILDREN | WS_CLIPSIBLINGS;
                if (_booted) style |= WS_VISIBLE;
                SetWindowLongPtr(_emulatorHwnd, GWL_STYLE, new IntPtr(style));
                SetWindowPos(_emulatorHwnd, HWND_TOP, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_FRAMECHANGED | (_booted ? 0 : SWP_HIDEWINDOW));
            }
        }
    }

    private IntPtr _frameHwnd
    {
        get
        {
            try { return WinRT.Interop.WindowNative.GetWindowHandle(this); }
            catch { return IntPtr.Zero; }
        }
    }

    /// <summary>
    /// Pids of every process that belongs to the emulator: qemu-system-*, emulator*, and anything
    /// whose executable lives under the engine's emulator directory. Recomputed on demand — the set
    /// changes when the renderer ladder restarts the emulator or the QEMU child is respawned, and a
    /// stale set was why the raw window could survive a whole boot.
    /// </summary>
    private HashSet<int> EmulatorPids()
    {
        var pids = new HashSet<int>();
        var self = Environment.ProcessId;
        if (_instance.ProcessId is { } rootPid) pids.Add(rootPid);

        // Anything whose image lives under PICXY's own emulator directory belongs to the emulator
        // (emulator.exe, qemu-system-x86_64.exe, crashpad handlers). Name matching alone would also
        // catch an unrelated Android Studio emulator running on the same machine.
        var engineDir = string.Empty;
        try { engineDir = Path.GetDirectoryName(_services.Engine.EmulatorExecutable) ?? string.Empty; } catch { }
        var appDir = AppContext.BaseDirectory;

        try
        {
            foreach (var process in System.Diagnostics.Process.GetProcesses())
            {
                try
                {
                    if (process.Id == self) continue;
                    string? path = null;
                    try { path = process.MainModule?.FileName; } catch { /* protected process */ }

                    if (!string.IsNullOrEmpty(path))
                    {
                        if (appDir.Length > 0 && path.StartsWith(appDir, StringComparison.OrdinalIgnoreCase)) continue;   // PICXY itself
                        if (engineDir.Length > 0 && path.StartsWith(engineDir, StringComparison.OrdinalIgnoreCase)) { pids.Add(process.Id); continue; }
                    }

                    var name = process.ProcessName;
                    if (name.Contains("qemu-system", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("emulator", StringComparison.OrdinalIgnoreCase))
                        pids.Add(process.Id);
                }
                catch { /* exited */ }
            }
        }
        catch { /* best effort */ }
        return pids;
    }

    /// <summary>
    /// All top-level windows owned by the emulator processes, visible or not, with their titles and
    /// rectangle. Children of the process's windows are included because some Qt widgets are owned
    /// popups rather than top-level windows.
    /// </summary>
    private List<(IntPtr Hwnd, string Title, int W, int H)> CollectEmulatorWindows(HashSet<int> pids)
    {
        var list = new List<(IntPtr, string, int, int)>();
        var seen = new HashSet<IntPtr>();
        var frame = _frameHwnd;

        void Add(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || hwnd == frame || !seen.Add(hwnd)) return;
            var title = new StringBuilder(512);
            _ = GetWindowText(hwnd, title, title.Capacity);
            var w = 0; var h = 0;
            if (GetWindowRect(hwnd, out var rect)) { w = rect.Right - rect.Left; h = rect.Bottom - rect.Top; }
            list.Add((hwnd, title.ToString(), w, h));
        }

        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var owner);
            if (!pids.Contains(owner)) return true;
            Add(hwnd);
            EnumChildWindows(hwnd, (child, _) => { Add(child); return true; }, IntPtr.Zero);
            return true;
        }, IntPtr.Zero);

        return list;
    }

    /// <summary>
    /// Picks the window that shows the device: the one whose title contains the AVD id, otherwise
    /// the largest window that is not a toolbar-shaped strip.
    /// </summary>
    private IntPtr PickDeviceWindow(List<(IntPtr Hwnd, string Title, int W, int H)> windows)
    {
        foreach (var (hwnd, title, _, _) in windows)
            if (title.Contains(_avdName, StringComparison.OrdinalIgnoreCase)) return hwnd;

        // The emulator's device title: "Android Emulator - <avd>:5555" / "Android Emulator - <avd>".
        foreach (var (hwnd, title, _, _) in windows)
            if (title.StartsWith("Android Emulator", StringComparison.OrdinalIgnoreCase) && title.Contains(':')) return hwnd;

        var best = IntPtr.Zero;
        long bestArea = 0;
        foreach (var (hwnd, title, w, h) in windows)
        {
            if (w <= 0 || h <= 0) continue;
            if (title.Trim().Equals("Android Emulator", StringComparison.OrdinalIgnoreCase)) continue;   // toolbar strip
            var area = (long)w * h;
            if (area > bestArea) { bestArea = area; best = hwnd; }
        }
        return bestArea > 20_000 ? best : IntPtr.Zero;
    }

    /// <summary>
    /// Takes the emulator window's Windows frame away and makes the PICXY frame its owner.
    /// WS_CHILD re-parenting is deliberately NOT used: the emulator presents through OpenGL /
    /// gfxstream into its own swap chain and a cross-process child of a WinUI 3 window renders
    /// black. As an owned top-level window without caption/border it renders normally and is still
    /// visually nothing but the content area of the PICXY frame.
    /// </summary>
    private void Dock()
    {
        if (_emulatorHwnd == IntPtr.Zero) return;
        try
        {
            var style = GetWindowLongPtr(_emulatorHwnd, GWL_STYLE).ToInt64();
            style &= ~(WS_CHILD | WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU);
            // NOT WS_VISIBLE: the emulator window stays hidden until Android is up, and a WS_VISIBLE
            // style bit is re-applied by Windows on the next SetWindowPos — that is how the raw
            // window kept coming back beside the loader.
            style |= WS_POPUP | WS_CLIPCHILDREN | WS_CLIPSIBLINGS;
            if (_booted) style |= WS_VISIBLE;
            SetWindowLongPtr(_emulatorHwnd, GWL_STYLE, new IntPtr(style));

            var frameHwnd = _frameHwnd;
            SetWindowLongPtr(_emulatorHwnd, GWLP_HWNDPARENT, frameHwnd);
            _docked = true;
            _services.Logger.Info("EmulatorFrame", "Emulator window is now borderless and owned by the PICXY frame.");
        }
        catch (Exception ex)
        {
            _services.Logger.Debug("EmulatorFrame", $"Dock failed: {ex.Message}");
            _docked = false;
        }
    }

    /// <summary>Android is up: place the emulator over the content host and make it visible.</summary>
    private void Reveal()
    {
        if (_emulatorHwnd == IntPtr.Zero || !IsWindow(_emulatorHwnd))
        {
            _services.Logger.Warn("EmulatorFrame", "Android booted but the emulator window is not available to reveal; the device keeps its own window.");
            return;
        }
        if (!_docked) Dock();
        var style = GetWindowLongPtr(_emulatorHwnd, GWL_STYLE).ToInt64();
        SetWindowLongPtr(_emulatorHwnd, GWL_STYLE, new IntPtr(style | WS_VISIBLE));
        ShowWindow(_emulatorHwnd, SW_SHOW);
        PositionDocked();
        SetWindowPos(_emulatorHwnd, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        PositionDocked();
    }

    private void PositionDocked()
    {
        if (_emulatorHwnd == IntPtr.Zero || !IsWindow(_emulatorHwnd) || !_docked) return;
        if (AppWindow.Presenter is OverlappedPresenter op && op.State == OverlappedPresenterState.Minimized) return;
        try
        {
            var origin = _host.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0));
            var w = Math.Max(1, (int)Math.Round(_host.ActualWidth));
            var h = Math.Max(1, (int)Math.Round(_host.ActualHeight));
            if (w <= 1 || h <= 1) return;

            var frameHwnd = _frameHwnd;
            var scale = GetDpiForWindow(frameHwnd) / 96.0;
            var point = new POINT { X = (int)Math.Round(origin.X), Y = (int)Math.Round(origin.Y) };
            ClientToScreen(frameHwnd, ref point);

            var pw = (int)Math.Round(w * scale);
            var ph = (int)Math.Round(h * scale);
            // Placement only — SWP_SHOWWINDOW here is what made the emulator window pop up again
            // whenever the frame was moved or resized during boot. Visibility is controlled in one
            // place only: hidden until Android is up, then ShowWindow in Reveal().
            MoveWindow(_emulatorHwnd, point.X, point.Y, pw, ph, _booted);
            SetWindowPos(_emulatorHwnd, HWND_TOP, point.X, point.Y, pw, ph,
                SWP_NOACTIVATE | SWP_FRAMECHANGED | (_booted ? SWP_SHOWWINDOW : 0));
        }
        catch { /* layout not ready */ }
    }

    /// <summary>Restores the emulator's own frame so a closed PICXY frame never strands it.</summary>
    public void Detach()
    {
        _timer.Stop();
        Diag("frame closing: detaching the emulator window");
        if (_emulatorHwnd == IntPtr.Zero || !IsWindow(_emulatorHwnd)) return;
        try
        {
            var style = GetWindowLongPtr(_emulatorHwnd, GWL_STYLE).ToInt64();
            style &= ~WS_POPUP;
            style |= WS_CAPTION | WS_THICKFRAME | WS_VISIBLE | WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX;
            SetWindowLongPtr(_emulatorHwnd, GWL_STYLE, new IntPtr(style));
            SetWindowLongPtr(_emulatorHwnd, GWLP_HWNDPARENT, IntPtr.Zero);
            SetWindowPos(_emulatorHwnd, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_FRAMECHANGED | SWP_SHOWWINDOW);
        }
        catch { /* process may already be gone */ }
        _docked = false;
        _emulatorHwnd = IntPtr.Zero;
    }

    /// <summary>
    /// Writes one line per notable window-finding event to logs/frame-diagnostics.log. This bug has
    /// only ever been observable on a real Windows desktop (no console, no debugger), so the frame
    /// leaves a breadcrumb trail: which emulator processes exist, which windows they own, which one
    /// was picked, whether hiding worked and when the reveal happened.
    /// </summary>
    private void Diag(string line)
    {
        try
        {
            var dir = _services.Paths.LogsRoot;
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, "frame-diagnostics.log");
            if (File.Exists(file) && new FileInfo(file).Length > 512 * 1024)
                File.Move(file, Path.Combine(dir, "frame-diagnostics.1.log"), overwrite: true);
            File.AppendAllText(file, $"{DateTimeOffset.Now:HH:mm:ss.fff} [{_instance.Name}] {line}{Environment.NewLine}");
        }
        catch { /* diagnostics must never break the frame */ }
    }

    /// <summary>Strips a legacy "PICXY · " prefix if an older build stored it on the instance.</summary>
    private static string Truncate(string text, int max)
        => string.IsNullOrEmpty(text) ? text : text.Length <= max ? text : text[..max] + "…";

    private static string CleanName(string name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        return trimmed.StartsWith("PICXY · ", StringComparison.Ordinal) ? trimmed["PICXY · ".Length..] : trimmed;
    }

    // ── Rail actions ───────────────────────────────────────────────────────────────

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
                    ShowEmulatorSettings();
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
    /// * "This PC" opens Explorer on the shared root, then pushes the folder picked to the device.
    /// * "Android" creates /sdcard/PICXY, pulls it to a local mirror and opens the mirror in Explorer.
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
                Text = "Where do you want to open the shared folder?\n\n• This PC — pick a Windows folder and send its contents to the device.\n• Android — open the device's /sdcard/PICXY folder.",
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
            OpenInExplorer(sharedRoot);
            var picker = new Windows.Storage.Pickers.FolderPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            picker.FileTypeFilter.Add("*");
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null) return;

            var name = Path.GetFileName(folder.Path.TrimEnd('\\', '/'));
            if (string.IsNullOrWhiteSpace(name)) name = "shared";
            var remote = $"{deviceRoot}/{name}";
            App.MainWindowInstance?.SetStatus($"Sending '{name}' to the device…");
            await _services.Adb.ShellAsync(serial, "mkdir", "-p", remote);
            var push = await _services.Adb.PushAsync(serial, folder.Path, remote);
            await _services.Adb.ShellAsync(serial, "cmd", "media", "scan", "--volume", "external_primary");
            App.MainWindowInstance?.SetStatus(push.ExitCode == 0
                ? $"'{name}' is on the device at {remote} (Files → PICXY)."
                : $"Shared folder push failed: {push.StandardError.Trim()}");
            return;
        }

        await _services.Adb.ShellAsync(serial, "mkdir", "-p", deviceRoot);
        var mirror = Path.Combine(Path.GetTempPath(), "PICXY-Android-sdcard");
        Directory.CreateDirectory(mirror);
        var pull = await _services.Adb.PullAsync(serial, deviceRoot, mirror);
        OpenInExplorer(Path.Combine(mirror, "sdcard", "PICXY"));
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

    private void ShowEmulatorSettings()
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

    // ── Window chrome actions ──────────────────────────────────────────────────────

    private void Minimise()
    {
        if (AppWindow.Presenter is OverlappedPresenter op) op.Minimize();
    }

    private void Maximise()
    {
        if (AppWindow.Presenter is OverlappedPresenter op)
        {
            if (op.State == OverlappedPresenterState.Maximized) op.Restore();
            else op.Maximize();
        }
    }

    private void ToggleFullScreen()
    {
        _fullscreen = !_fullscreen;
        AppWindow.SetPresenter(_fullscreen ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Default);
    }

    public async Task CloseDeviceAsync()
    {
        try
        {
            await _services.Adb.EmuKillAsync(_services.Instances.SerialFor(_instance));
        }
        catch (Exception ex)
        {
            _services.Logger.Debug("EmulatorFrame", $"emu kill failed: {ex.Message}");
        }
    }

    // ── P/Invoke ──────────────────────────────────────────────────────────────────

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc proc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool MoveWindow(IntPtr hWnd, int x, int y, int w, int h, bool repaint);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int cmd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hWnd, ref POINT point);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hWnd);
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
    private const int WS_CHILD = 0x40000000;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const uint SWP_HIDEWINDOW = 0x0080;
    private const int SW_HIDE = 0;
    private const int SW_SHOW = 5;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private static readonly IntPtr HWND_TOP = IntPtr.Zero;
}
