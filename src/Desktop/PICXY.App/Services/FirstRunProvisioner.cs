using PICXY.Core.Models;
using PICXY.EmulatorManager;

namespace PICXY.App.Services;

/// <summary>
/// First-run provisioning. PICXY ships a complete offline engine bundle inside the product
/// (<c>app\engine\</c>: Android Emulator, ADB platform-tools, Android 14 system image), so the
/// normal path installs everything from the local copy — no internet connection is needed and
/// the product works the moment the folder is extracted.
///
/// Only if the bundle is absent (for example a slimmed-down build) does PICXY fall back to
/// downloading the official packages from dl.google.com, with SHA-1 verification.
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
        || _services.Bundle.MissingEmulatorRuntime().Count > 0
        || DefaultImages.Any(v => !_services.Engine.IsSystemImageInstalled(v.SystemImagePackage));

    /// <summary>True when the app can provision itself from the shipped bundle without any download.</summary>
    public bool HasOfflineBundle => _services.Bundle.IsAvailable;

    /// <summary>
    /// Runs the full provisioning sequence and reports progress lines + 0-100 percentage.
    /// Returns true when the engine, ADB and the default system image are all present afterwards.
    /// </summary>
    public async Task<bool> ProvisionAsync(IProgress<(string Message, double Percent)>? progress = null, CancellationToken ct = default)
    {
        void Report(string message, double percent) => progress?.Report((message, percent));

        try
        {
            // ── 0. Repair: an engine installed by an older release may be missing runtime files
            //        (emulator\lib\pc-bios etc.). Restore them from the bundled copy, no download.
            if (_services.Bundle.IsAvailable && _services.Bundle.MissingEmulatorRuntime().Count > 0)
            {
                Report("Restoring missing emulator runtime files from the bundled copy…", 2);
                var restored = await _services.Bundle.RepairEmulatorRuntimeAsync(ct).ConfigureAwait(false);
                if (restored > 0)
                {
                    _services.Logger.Info("Provisioning", $"Repaired the installed emulator engine ({restored} item(s) restored from the bundle).");
                    Report("Engine repaired — nothing was downloaded.", 100);
                    return !NeedsProvisioning;
                }
            }

            // A healthy install still has to satisfy the emulator launcher's SDK-root contract:
            // engine\platform-tools must resolve, otherwise the launcher dies with 0xC0000005
            // before Android starts. Cheap to check, silent when already satisfied.
            if (_services.Bundle.IsAvailable && !Directory.Exists(Path.Combine(_services.Paths.EngineRoot, "platform-tools")))
            {
                if (_services.Bundle.EnsureSdkRootPlatformTools())
                    _services.Logger.Info("Provisioning", "Linked engine/platform-tools for the emulator launcher (plain SDK layout).");
            }

            // ── 1. Local bundle first: everything is already on disk ────────────────
            if (_services.Bundle.IsAvailable && NeedsProvisioning)
            {
                Report("Installing the Android engine from the bundled copy…", 3);
                var ok = await _services.Bundle.InstallAsync(progress, ct).ConfigureAwait(false);
                if (ok && !NeedsProvisioning)
                {
                    try { File.WriteAllText(_markerFile, "offline-bundle"); } catch { /* best-effort */ }
                    Report("Engine ready (installed from the bundled copy — nothing was downloaded).", 100);
                    _services.Logger.Info("Provisioning", "Provisioned from the offline bundle: emulator, ADB and Android 14 image.");
                    return true;
                }
                _services.Logger.Warn("Provisioning", "The offline bundle did not complete; falling back to downloading.");
            }
            if (!NeedsProvisioning)
            {
                Report("Engine already installed.", 100);
                return true;
            }

            // ── 2. Fallback: download from Google (only when there is no bundle) ────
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

            try { File.WriteAllText(_markerFile, "downloaded"); } catch { /* marker is best-effort */ }
            Report("Engine ready.", 100);
            _services.Logger.Info("Provisioning", "Provisioning completed by downloading: emulator, ADB and the Android 14 image are installed.");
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
