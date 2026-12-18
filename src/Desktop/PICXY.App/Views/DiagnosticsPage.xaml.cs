using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PICXY.App.Services;
using PICXY.Core.Models;
using PICXY.EmulatorManager;
using Windows.ApplicationModel.DataTransfer;

namespace PICXY.App.Views;

/// <summary>Diagnostics: engine installer, hardware + virtualization report, log viewer, error report, troubleshooting.</summary>
public sealed partial class DiagnosticsPage : UserControl
{
    private AppServices? _services;
    private bool _busy;

    public DiagnosticsPage()
    {
        InitializeComponent();
        Loaded += (_, _) => _ = RefreshAsync();
    }

    public void Attach(AppServices services)
    {
        _services = services;
        _ = RefreshAsync();
    }

    public async Task RefreshAsync()
    {
        if (_services is null) return;
        UpdateEngineStatus();
        BuildImages();
        RefreshLog();
        await DetectHardwareAsync();
    }

    private void UpdateEngineStatus()
    {
        if (_services is null) return;
        var engine = _services.Engine;
        EmulatorStatusText.Text = engine.IsEmulatorInstalled
            ? "Emulator: installed at " + engine.EmulatorExecutable
            : "Emulator: not installed";
        AdbStatusText.Text = engine.IsAdbInstalled
            ? "ADB: installed at " + engine.AdbExecutable
            : "ADB: not installed";
        EngineLogText.Text = "Engine directory: " + _services.Paths.EngineRoot;
    }

    private void BuildImages()
    {
        ImagesPanel.Children.Clear();
        if (_services is null) return;
        foreach (var version in AndroidCatalog.Supported)
        {
            var installed = _services.Engine.IsSystemImageInstalled(version.SystemImagePackage);
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var stack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(new TextBlock { Text = version.DisplayName, Style = (Style)Application.Current.Resources["PicxyBodyText"], Foreground = (Brush)Application.Current.Resources["PicxyWhitePrimaryBrush"] });
            stack.Children.Add(new TextBlock { Text = version.SystemImagePackage, Style = (Style)Application.Current.Resources["PicxyCaptionText"] });
            row.Children.Add(stack);

            var button = new Button
            {
                Content = installed ? "Installed" : "Install (~1.6 GB)",
                Style = (Style)Application.Current.Resources[installed ? "PicxyGhostButtonStyle" : "PicxySecondaryButtonStyle"],
                IsEnabled = !installed && !_busy,
                Tag = version
            };
            button.Click += async (_, _) => await InstallImageAsync(version);
            Grid.SetColumn(button, 1);
            row.Children.Add(button);
            ImagesPanel.Children.Add(row);
        }
    }

    private void ShowProgress(string stage, double percent)
    {
        ProgressBox.Visibility = Visibility.Visible;
        ProgressStageText.Text = stage;
        DownloadBar.Value = double.IsNaN(percent) ? 0 : percent;
    }

    private async Task InstallImageAsync(AndroidVersion version)
    {
        if (_services is null || _busy) return;
        _busy = true;
        BuildImages();
        ShowProgress($"Resolving {version.DisplayName}…", 0);
        try
        {
            var progress = new Progress<DownloadProgress>(p => ShowProgress($"{version.DisplayName}: {p.Display}", p.Percent));
            var ok = await _services.Engine.InstallSystemImageAsync(version.SystemImagePackage, progress);
            ShowProgress(ok ? $"{version.DisplayName} installed." : $"{version.DisplayName} installation failed — see log.", ok ? 100 : 0);
            _services.Logger.Info("Diagnostics", $"System image install {version.SystemImagePackage}: {(ok ? "success" : "failed")}");
        }
        catch (Exception ex)
        {
            _services.Logger.Error("Diagnostics", "System image install failed", ex);
            ShowProgress("Installation failed: " + ex.Message, 0);
        }
        finally
        {
            _busy = false;
            BuildImages();
            RefreshLog();
        }
    }

    private async void OnInstallEngineClick(object sender, RoutedEventArgs e)
    {
        if (_services is null || _busy) return;
        _busy = true;
        InstallEngineButton.IsEnabled = false;
        ShowProgress("Resolving the emulator archive from Google's manifest…", 0);
        try
        {
            var progress = new Progress<DownloadProgress>(p => ShowProgress("Emulator: " + p.Display, p.Percent));
            var ok = await _services.Engine.InstallEmulatorAsync(progress);
            ShowProgress(ok ? "Android Emulator installed." : "Emulator installation failed — see log.", ok ? 100 : 0);
        }
        catch (Exception ex)
        {
            _services.Logger.Error("Diagnostics", "Emulator install failed", ex);
            ShowProgress("Installation failed: " + ex.Message, 0);
        }
        finally
        {
            _busy = false;
            InstallEngineButton.IsEnabled = true;
            UpdateEngineStatus();
            RefreshLog();
        }
    }


    /// <summary>Installs Google's Android Emulator Hypervisor Driver (AEHD) from the bundled copy.</summary>
    private async void OnInstallAehdClick(object sender, RoutedEventArgs e)
    {
        if (_services is null || _busy) return;
        // The installed copy under tools\aehd is used when present; otherwise the bundled copy
        // (app\engine\tools\aehd) is installed on the fly, so the button also works on a machine
        // whose engine was provisioned by an earlier release (where tools\aehd does not exist yet).
        var aehdDir = Path.Combine(_services.Paths.ToolsRoot, "aehd");
        var bundledAehd = _services.Bundle.BundleRoot is { } root ? Path.Combine(root, "tools", "aehd") : null;
        if (!File.Exists(Path.Combine(aehdDir, "silent_install.bat")))
        {
            if (bundledAehd is null || !File.Exists(Path.Combine(bundledAehd, "silent_install.bat")))
            {
                EngineLogText.Text = "The AEHD package is not present in this build. Re-extract the product (or the update zip) over the PICXY folder to restore app\\engine\\tools\\aehd.";
                return;
            }
            EngineLogText.Text = "Copying the AEHD driver package from the bundled engine…";
            try
            {
                Directory.CreateDirectory(aehdDir);
                foreach (var file in Directory.GetFiles(bundledAehd))
                    File.Copy(file, Path.Combine(aehdDir, Path.GetFileName(file)), overwrite: true);
            }
            catch (Exception ex)
            {
                EngineLogText.Text = "Could not copy the AEHD package: " + ex.Message;
                return;
            }
        }
        var installer = Path.Combine(aehdDir, "silent_install.bat");
        if (!File.Exists(installer))
        {
            EngineLogText.Text = "The AEHD installer script is missing from the package.";
            return;
        }

        _busy = true;
        try
        {
            // The driver installs a kernel service: it always needs elevation. Start an elevated
            // console in the AEHD folder and wait for it, so the result can be reported here.
            EngineLogText.Text = "Installing the Android Emulator Hypervisor Driver (administrator prompt)…";
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"{installer}\"",
                WorkingDirectory = aehdDir,
                Verb = "runas",
                UseShellExecute = true,
                WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden
            };
            using var proc = System.Diagnostics.Process.Start(psi);
            if (proc is not null) await proc.WaitForExitAsync();

            var state = await Task.Run(() => QueryAehdState());
            EngineLogText.Text = state is null
                ? "The installer finished but the 'aehd' service was not found. Check that Intel VT-x / AMD-V is enabled in firmware and Hyper-V is off."
                : $"AEHD service: {state}. Hardware acceleration is now available — restart the instance.";
            await RefreshAsync();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            EngineLogText.Text = "The installation was cancelled (administrator rights are required to install the AEHD driver).";
        }
        catch (Exception ex)
        {
            _services.Logger.Warn("AEHD", $"Installation failed: {ex.Message}");
            EngineLogText.Text = "The AEHD installation failed: " + ex.Message;
        }
        finally { _busy = false; }
    }

    /// <summary>STATE reported by `sc query aehd` (e.g. "4  RUNNING"), or null when the service does not exist.</summary>
    private static string? QueryAehdState()
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("sc.exe", "query aehd")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = System.Diagnostics.Process.Start(psi);
            if (p is null) return null;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);
            if (p.ExitCode != 0) return null;
            var line = output.Split('\n').FirstOrDefault(l => l.Contains("STATE", StringComparison.OrdinalIgnoreCase));
            return line?.Trim();
        }
        catch { return null; }
    }

    private async void OnInstallAdbClick(object sender, RoutedEventArgs e)
    {
        if (_services is null || _busy) return;
        _busy = true;
        InstallAdbButton.IsEnabled = false;
        ShowProgress("Downloading platform-tools…", 0);
        try
        {
            var progress = new Progress<DownloadProgress>(p => ShowProgress("ADB: " + p.Display, p.Percent));
            var ok = await _services.Engine.InstallPlatformToolsAsync(progress);
            ShowProgress(ok ? "ADB platform-tools installed." : "ADB installation failed — see log.", ok ? 100 : 0);
        }
        catch (Exception ex)
        {
            _services.Logger.Error("Diagnostics", "ADB install failed", ex);
            ShowProgress("Installation failed: " + ex.Message, 0);
        }
        finally
        {
            _busy = false;
            InstallAdbButton.IsEnabled = true;
            UpdateEngineStatus();
            RefreshLog();
        }
    }

    private async Task DetectHardwareAsync()
    {
        if (_services is null) return;
        HardwarePanel.Children.Clear();
        HardwarePanel.Children.Add(new TextBlock { Text = "Detecting hardware…", Style = (Style)Application.Current.Resources["PicxyBodyText"] });

        Core.Hardware.HardwareSnapshot hardware;
        try { hardware = await _services.DetectHardwareAsync(); }
        catch (Exception ex)
        {
            HardwarePanel.Children.Clear();
            HardwarePanel.Children.Add(new TextBlock { Text = "Hardware detection failed: " + ex.Message, Style = (Style)Application.Current.Resources["PicxyBodyText"] });
            return;
        }

        HardwarePanel.Children.Clear();
        void Line(string label, string value, string? hint = null)
        {
            var stack = new StackPanel { Spacing = 0 };
            stack.Children.Add(new TextBlock { Text = label, Style = (Style)Application.Current.Resources["PicxyCaptionText"] });
            stack.Children.Add(new TextBlock { Text = value, Style = (Style)Application.Current.Resources["PicxyBodyText"], Foreground = (Brush)Application.Current.Resources["PicxyWhitePrimaryBrush"] });
            if (!string.IsNullOrEmpty(hint))
                stack.Children.Add(new TextBlock { Text = hint!, Style = (Style)Application.Current.Resources["PicxyCaptionText"] });
            HardwarePanel.Children.Add(stack);
        }

        Line("Operating system", $"{hardware.OperatingSystem} (build {hardware.WindowsBuild})", hardware.IsWindows11 ? "Windows 11" : "Windows 10 — supported (22H2 or newer required)");
        Line("CPU", $"{hardware.Cpu.Model} · {hardware.Cpu.PhysicalCores} cores / {hardware.Cpu.LogicalCores} threads · {hardware.Cpu.Architecture}");
        Line("Memory", $"{hardware.TotalRamMegabytes} MB installed", $"Recommended guest RAM: {(_services.Hardware.ApplyRecommendations(new Instance(), hardware).RamMegabytes)} MB");
        foreach (var gpu in hardware.Gpus)
            Line("GPU", gpu.Name, gpu.DedicatedMemoryBytes > 0 ? $"{gpu.DedicatedMemoryBytes / 1048576} MB reported video memory · driver {gpu.DriverVersion}" : $"driver {gpu.DriverVersion}");
        Line("Storage", $"{hardware.StorageGigabytes} GB free on the system drive");
        Line("CPU accelerator (WHPX)", hardware.WhpxAvailable ? "Available" : "Not available",
            hardware.WhpxAvailable
                ? "Hardware acceleration will be used by the emulator."
                : "WHPX is the Windows Hypervisor Platform API. It needs the optional feature 'Windows Hypervisor Platform' and an active hypervisor (Hyper-V/VBS).");
        Line("CPU accelerator (AEHD)", hardware.AehdAvailable ? "Installed and usable" : "Not installed",
            hardware.AehdAvailable
                ? "Google's Android Emulator Hypervisor Driver will accelerate the emulator without Hyper-V."
                : "Install it with 'Install acceleration driver (AEHD)' above - it works with VT-x/AMD-V and does not require Hyper-V. Requires administrator rights and a reboot.");
        Line("Hypervisor present", hardware.HypervisorPresent ? "Yes (Hyper-V / VBS active)" : "No");
        Line("VT-x / AMD-V in firmware", hardware.VirtualizationFirmwareEnabled ? "Enabled" : "Disabled",
            hardware.VirtualizationFirmwareEnabled
                ? "Virtualization is switched on in the BIOS/UEFI."
                : "Enable 'Intel Virtualization Technology' (VT-x) or 'SVM Mode' in your BIOS/UEFI setup. No accelerator can work without it.");
        Line("Acceleration that will be used", hardware.AccelerationKind,
            hardware.AccelerationAvailable ? "The emulator will start with hardware acceleration." : "No accelerator: the emulator cannot boot until WHPX or AEHD is available.");

        var recommendations = _services.Hardware.ApplyRecommendations(new Instance(), hardware);
        Line("Recommended device preset", $"{recommendations.CpuCores} cores · {recommendations.RamMegabytes} MB RAM · GPU {recommendations.GpuMode}",
            "Use 'Apply hardware recommendations' on the Create Device page.");

        BuildTroubleshooting(hardware);
    }

    private void BuildTroubleshooting(Core.Hardware.HardwareSnapshot hardware)
    {
        TroubleshootPanel.Children.Clear();
        void Item(string title, string body)
        {
            var stack = new StackPanel { Spacing = 2 };
            stack.Children.Add(new TextBlock { Text = title, Style = (Style)Application.Current.Resources["PicxyBodyText"], Foreground = (Brush)Application.Current.Resources["PicxyWhitePrimaryBrush"] });
            stack.Children.Add(new TextBlock { Text = body, Style = (Style)Application.Current.Resources["PicxyCaptionText"] });
            TroubleshootPanel.Children.Add(stack);
        }

        if (!_services!.Engine.IsEmulatorInstalled)
            Item("1 · Engine missing", "Click 'Install emulator engine' above. It downloads the official Android Emulator from dl.google.com and verifies its SHA-1.");
        if (!hardware.AccelerationAvailable)
            Item("2 · No CPU accelerator", "The Android emulator cannot boot an x86_64 image without a hardware accelerator. Step 1: enable Intel VT-x / AMD-V in firmware (BIOS) if the line above says Disabled. Step 2: click 'Install acceleration driver (AEHD)' above (administrator rights, then reboot) - or enable 'Windows Hypervisor Platform' in 'Turn Windows features on or off' and reboot.");
        if (hardware.TotalRamMegabytes < 8192)
            Item("3 · Low system memory", "8 GB or more is recommended. Use 1536–2048 MB per instance and run one device at a time.");
        if (hardware.Gpus.Count == 1 && hardware.Gpus[0].Name.Contains("Basic", StringComparison.OrdinalIgnoreCase))
            Item("4 · No accelerated GPU", "Windows reports only the Microsoft Basic Render Driver. Install the vendor graphics driver for hardware-accelerated rendering.");
        Item("5 · Instance will not boot", "Open 'Console' on the device card in My Devices to read the emulator output, and check System Requirements in docs/TROUBLESHOOTING.md.");
        Item("6 · ADB says 'device offline'", "Wait ~30 seconds after the emulator window appears, or click Refresh in App Manager. Check that 'Install ADB platform-tools' above shows 'installed'.");
    }

    private void RefreshLog()
    {
        if (_services is null) return;
        try
        {
            var file = _services.Logger.LogDirectory;
            var latest = Directory.Exists(file)
                ? Directory.GetFiles(file, "picxy*.log").OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
                : null;
            if (latest is null)
            {
                LogBox.Text = "(no log file yet)";
                LogPathText.Text = file;
                return;
            }
            using var stream = new FileStream(latest, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            var content = reader.ReadToEnd();
            var lines = content.Split('\n');
            LogBox.Text = string.Join(Environment.NewLine, lines.TakeLast(200));
            LogPathText.Text = latest;
        }
        catch (Exception ex)
        {
            LogBox.Text = "Could not read log: " + ex.Message;
        }
    }

    private void OnRefreshLogClick(object sender, RoutedEventArgs e) => RefreshLog();

    private void OnOpenLogFolderClick(object sender, RoutedEventArgs e)
    {
        if (_services is not null) MainWindow.OpenInExplorer(_services.Logger.LogDirectory);
    }

    private async void OnRedetectClick(object sender, RoutedEventArgs e) => await DetectHardwareAsync();

    private void OnCopyReportClick(object sender, RoutedEventArgs e)
    {
        if (_services is null) return;
        var report = new StringBuilder();
        report.AppendLine("PICXY Android Emulator — error report");
        report.AppendLine("Generated: " + DateTimeOffset.Now.ToString("u"));
        report.AppendLine("Version: 0.1.0-alpha");
        report.AppendLine("OS: " + Environment.OSVersion.VersionString);
        report.AppendLine("Emulator installed: " + _services.Engine.IsEmulatorInstalled);
        report.AppendLine("ADB installed: " + _services.Engine.IsAdbInstalled);
        report.AppendLine("Instances: " + _services.Instances.Instances.Count + " (" + _services.Instances.RunningCount + " running)");
        report.AppendLine();
        report.AppendLine("── Last 100 log lines ──");
        var lines = (LogBox.Text ?? string.Empty).Split('\n');
        report.AppendLine(string.Join(Environment.NewLine, lines.TakeLast(100)));

        var package = new DataPackage();
        package.SetText(report.ToString());
        Clipboard.SetContent(package);
        LogPathText.Text = "Error report copied to the clipboard.";
    }
}
