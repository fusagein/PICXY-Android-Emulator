using PICXY.Core.Models;
using PICXY.EmulatorManager;

namespace PICXY.App.Services;

/// <summary>
/// First-run auto-provisioning: on the very first launch (or when the engine is missing) PICXY
/// fetches the official Android Emulator, ADB platform-tools and the default Android 14 system
/// image automatically, so the product is usable out of the box like a commercial emulator.
///
/// The user can cancel at any time; nothing is downloaded twice and every archive is verified
/// (SHA-1 against Google's manifest) before extraction. A marker file prevents repeated attempts.
/// </summary>
public sealed class FirstRunProvisioner
{
    private readonly AppServices _services;
    private readonly string _markerFile;

    public FirstRunProvisioner(AppServices services)
    {
        _services = services;
        _markerFile = Path.Combine(services.Paths.Root, "engine-provisioned.version");
    }

    /// <summary>Default Android system image installed on first run (Google APIs, Android 14, x86_64).</summary>
    public static readonly AndroidVersion[] DefaultImages =
    [
        AndroidCatalog.Supported.First(v => v.Id == "android-14")
    ];

    public bool NeedsProvisioning =>
        !_services.Engine.IsEmulatorInstalled
        || !_services.Engine.IsAdbInstalled
        || DefaultImages.Any(v => !_services.Engine.IsSystemImageInstalled(v.SystemImagePackage));

    /// <summary>
    /// Runs the full provisioning sequence and reports progress lines + 0-100 percentage.
    /// Returns true when the engine, ADB and the default system image are all present afterwards.
    /// </summary>
    public async Task<bool> ProvisionAsync(IProgress<(string Message, double Percent)>? progress = null, CancellationToken ct = default)
    {
        void Report(string message, double percent) => progress?.Report((message, percent));

        try
        {
            if (!_services.Engine.IsEmulatorInstalled)
            {
                Report("Downloading the Android Emulator (~450 MB)…", 2);
                var emulatorProgress = new Progress<DownloadProgress>(p => Report("Android Emulator — " + p.Display, 2 + p.Percent * 0.38));
                if (!await _services.Engine.InstallEmulatorAsync(emulatorProgress, ct).ConfigureAwait(false))
                {
                    Report("The Android Emulator could not be installed (see the log). You can retry from Diagnostics.", 0);
                    return false;
                }
            }
            else Report("Android Emulator already installed.", 40);

            if (!_services.Engine.IsAdbInstalled)
            {
                Report("Downloading ADB platform-tools (~10 MB)…", 41);
                var adbProgress = new Progress<DownloadProgress>(p => Report("Platform-tools — " + p.Display, 41 + p.Percent * 0.04));
                await _services.Engine.InstallPlatformToolsAsync(adbProgress, ct).ConfigureAwait(false);
            }
            Report("ADB platform-tools ready.", 45);

            var index = 0;
            foreach (var image in DefaultImages)
            {
                if (_services.Engine.IsSystemImageInstalled(image.SystemImagePackage)) { index++; continue; }
                var basePercent = 45 + index * 55.0 / DefaultImages.Length;
                var span = 55.0 / DefaultImages.Length;
                Report($"Downloading {image.DisplayName} system image (~1.6 GB)…", basePercent);
                var imageProgress = new Progress<DownloadProgress>(p => Report($"{image.DisplayName} — {p.Display}", basePercent + p.Percent * span));
                var ok = await _services.Engine.InstallSystemImageAsync(image.SystemImagePackage, imageProgress, ct).ConfigureAwait(false);
                if (!ok)
                {
                    Report($"{image.DisplayName} could not be installed. You can retry from Diagnostics.", basePercent);
                    return false;
                }
                index++;
            }

            try { File.WriteAllText(_markerFile, "1"); } catch { /* marker is best-effort */ }
            Report("Engine ready.", 100);
            _services.Logger.Info("Provisioning", "First-run provisioning completed: emulator, ADB and default Android 14 image are installed.");
            return true;
        }
        catch (OperationCanceledException)
        {
            Report("Setup cancelled. You can resume it any time from Diagnostics.", 0);
            return false;
        }
        catch (Exception ex)
        {
            _services.Logger.Error("Provisioning", "First-run provisioning failed", ex);
            Report("Setup failed: " + ex.Message, 0);
            return false;
        }
    }
}
