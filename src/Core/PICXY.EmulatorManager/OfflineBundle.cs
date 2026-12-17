using System.IO.Compression;
using System.Security.Cryptography;
using PICXY.Core.Abstractions;
using PICXY.Core.Storage;

namespace PICXY.EmulatorManager;

/// <summary>
/// Installs the PICXY Android engine from the offline bundle that ships inside the product
/// (<c>app\engine\</c>): the official Android Emulator, ADB platform-tools and the Android 14
/// system image. Nothing is downloaded — the product is usable the moment it is extracted.
///
/// Layout of the bundle (produced by build/scripts/build-all.ps1, trimmed from Google's zips):
///   engine/emulator/**                 ~950 MB  Android Emulator (x86_64)
///   engine/tools/platform-tools/**       ~15 MB ADB, fastboot, ...
///   engine/system-images/android-34/google_apis/x86_64/**   ~2.7 GB  source.properties, ramdisk.img, ...
///   engine/system-images/android-34/google_apis/x86_64/system.img.zst   ~1.1 GB compressed 4 GB image
///   engine/offline-bundle.json         versions + SHA-1 of every archive the engine came from
///
/// The 4 GB system image is stored compressed. It is inflated into
/// <c>%LOCALAPPDATA%\PICXY\Emulator\engine\system-images\...</c> on first use, which keeps the
/// portable folder small. When the bundle sits on the same NTFS volume and its readable
/// content already is the exact image (raw <c>system.img</c> shipped instead of the .zst), a
/// directory junction is created instead of copying 4 GB.
/// </summary>
public sealed class OfflineBundle
{
    private readonly PicxyPaths _paths;
    private readonly IAppLogger _logger;

    public OfflineBundle(PicxyPaths paths, IAppLogger logger)
    {
        _paths = paths;
        _logger = logger;
        BundleRoot = FindBundleRoot();
    }

    /// <summary>The shipped bundle folder, or null when this build has no offline engine.</summary>
    public string? BundleRoot { get; }

    public bool IsAvailable => BundleRoot is not null && File.Exists(Path.Combine(BundleRoot, "offline-bundle.json"));

    /// <summary>True when the bundle ships a compressed 4 GB system image that has to be inflated.</summary>
    public bool RequiresImageExpansion
    {
        get
        {
            if (BundleRoot is null) return false;
            var bundled = Path.Combine(BundleRoot, "system-images");
            if (!Directory.Exists(bundled)) return false;
            return Directory.EnumerateFiles(bundled, "*.zst", SearchOption.AllDirectories).Any();
        }
    }

    private static string? FindBundleRoot()
    {
        // app\engine\ (published app + portable + per-user install folder)
        var candidate = Path.Combine(AppContext.BaseDirectory, "engine");
        return Directory.Exists(candidate) ? candidate : null;
    }

    /// <summary>
    /// Installs everything the app needs from the bundle. Returns a 0..100 progress report with
    /// human-readable status lines. Safe to call repeatedly: already-installed parts are skipped.
    /// </summary>
    public async Task<bool> InstallAsync(IProgress<(string Message, double Percent)>? progress = null, CancellationToken ct = default)
    {
        void Report(string message, double percent) => progress?.Report((message, percent));

        if (BundleRoot is null)
        {
            Report("No offline engine bundle was found next to the application.", 0);
            return false;
        }

        try
        {
            // 1. Android Emulator ----------------------------------------------------------
            var bundledEmulator = Path.Combine(BundleRoot, "emulator");
            var targetEmulator = Path.Combine(_paths.EngineRoot, "emulator");
            if (File.Exists(Path.Combine(bundledEmulator, "emulator.exe")) && !File.Exists(Path.Combine(targetEmulator, "emulator.exe")))
            {
                Report("Installing the Android Emulator from the bundled copy…", 5);
                await Task.Run(() => CopyDirectory(bundledEmulator, targetEmulator), ct).ConfigureAwait(false);
            }
            Report("Android Emulator ready.", 25);

            // 2. ADB platform-tools --------------------------------------------------------
            var bundledTools = Path.Combine(BundleRoot, "tools", "platform-tools");
            var targetTools = Path.Combine(_paths.ToolsRoot, "platform-tools");
            if (File.Exists(Path.Combine(bundledTools, "adb.exe")) && !File.Exists(Path.Combine(targetTools, "adb.exe")))
            {
                Report("Installing ADB platform-tools from the bundled copy…", 28);
                await Task.Run(() => CopyDirectory(bundledTools, targetTools), ct).ConfigureAwait(false);
            }
            Report("ADB platform-tools ready.", 30);

            // 3. System images -------------------------------------------------------------
            var bundledImages = Path.Combine(BundleRoot, "system-images");
            if (Directory.Exists(bundledImages))
            {
                var imageDirectories = Directory.EnumerateDirectories(bundledImages, "*", SearchOption.AllDirectories)
                    .Where(d => d.Replace('\\', '/').EndsWith("/x86_64", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                var index = 0;
                foreach (var imageDirectory in imageDirectories)
                {
                    index++;
                    var relative = Path.GetRelativePath(bundledImages, imageDirectory);
                    var target = Path.Combine(_paths.SystemImagesRoot, relative);
                    var last = index == imageDirectories.Count;
                    var start = 30 + (index - 1) * (70.0 / Math.Max(1, imageDirectories.Count));
                    var span = 70.0 / Math.Max(1, imageDirectories.Count);

                    var marker = Path.Combine(target, "system.img");
                    var compressed = Path.Combine(imageDirectory, "system.img.zst");
                    var raw = Path.Combine(imageDirectory, "system.img");

                    if (File.Exists(marker))
                    {
                        Report($"{relative} already installed.", last ? 100 : start + span);
                        continue;
                    }

                    Directory.CreateDirectory(target);
                    // Copy everything except the big image first (small, fast).
                    foreach (var file in Directory.EnumerateFiles(imageDirectory))
                    {
                        var name = Path.GetFileName(file);
                        if (name.Equals("system.img", StringComparison.OrdinalIgnoreCase) ||
                            name.Equals("system.img.zst", StringComparison.OrdinalIgnoreCase)) continue;
                        File.Copy(file, Path.Combine(target, name), overwrite: true);
                    }
                    foreach (var dir in Directory.EnumerateDirectories(imageDirectory))
                    {
                        await Task.Run(() => CopyDirectory(dir, Path.Combine(target, Path.GetFileName(dir))), ct).ConfigureAwait(false);
                    }

                    if (File.Exists(raw))
                    {
                        // The bundle carries the raw image: link it instead of duplicating 4 GB.
                        var linked = TryCreateLink(raw, marker) || TryCopy(raw, marker);
                        if (!linked)
                        {
                            Report("The system image could not be linked or copied.", start);
                            return false;
                        }
                    }
                    else if (File.Exists(compressed))
                    {
                        Report($"Unpacking the Android system image (this happens once)…", start + span * 0.1);
                        var inflated = await Task.Run(() => InflateZstd(compressed, marker, (done, total) =>
                        {
                            var fraction = total > 0 ? (double)done / total : 0;
                            Report($"Unpacking the Android system image… {fraction * 100:F0}%", start + span * (0.1 + 0.9 * fraction));
                        }, ct), ct).ConfigureAwait(false);
                        if (!inflated)
                        {
                            Report("The Android system image could not be unpacked.", start);
                            return false;
                        }
                    }
                }
            }
            else
            {
                Report("The bundle does not contain system images.", 30);
                return false;
            }

            Report("Engine ready.", 100);
            _logger.Info("Bundle", $"Offline engine installed from {BundleRoot} into {_paths.Root}");
            return true;
        }
        catch (OperationCanceledException)
        {
            Report("Setup cancelled.", 0);
            return false;
        }
        catch (Exception ex)
        {
            _logger.Error("Bundle", "Offline engine installation failed", ex);
            Report("Setup failed: " + ex.Message, 0);
            return false;
        }
    }

    /// <summary>
    /// Copies a folder tree into the local engine directory. Each file is first tried as a hard
    /// link (instant, uses no extra disk when the bundle is on the same NTFS volume) and falls
    /// back to a plain copy. This is what keeps a 700 MB emulator install practically free.
    /// </summary>
    private static void CopyDirectory(string source, string destination, bool overwrite = true)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            var target = Path.Combine(destination, Path.GetFileName(file));
            if (overwrite && File.Exists(target)) File.Delete(target);
            if (!TryCreateLink(file, target))
            {
                File.Copy(file, target, overwrite);
            }
        }
        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)), overwrite);
        }
    }

    private static bool TryCopy(string source, string destination)
    {
        try
        {
            File.Copy(source, destination, overwrite: true);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// Links the bundled 4 GB image into the local engine folder instead of copying it.
    /// Uses a hard link (same NTFS volume, no elevation needed); returns false when that is
    /// not possible so the caller can fall back to a plain copy.
    /// </summary>
    private static bool TryCreateLink(string sourceFile, string destinationFile)
    {
        try
        {
            if (File.Exists(destinationFile)) File.Delete(destinationFile);
            return CreateHardLink(destinationFile, sourceFile, IntPtr.Zero);
        }
        catch
        {
            return false;
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

    /// <summary>Inflates a .zst file using the zstd CLI shipped in the bundle tools folder.</summary>
    private bool InflateZstd(string source, string destination, Action<long, long>? report, CancellationToken ct)
    {
        var zstd = FindZstd();
        if (zstd is null)
        {
            _logger.Error("Bundle", "zstd.exe was not found - cannot unpack the system image.");
            return false;
        }

        var total = new FileInfo(source).Length;
        var info = new System.Diagnostics.ProcessStartInfo
        {
            FileName = zstd,
            Arguments = $"-d -f -q -o \"{destination}\" \"{source}\"",
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        using var process = System.Diagnostics.Process.Start(info);
        if (process is null) return false;

        while (!process.HasExited)
        {
            ct.ThrowIfCancellationRequested();
            report?.Invoke(File.Exists(destination) ? new FileInfo(destination).Length : 0, total * 4);
            Thread.Sleep(500);
        }
        process.WaitForExit();
        return process.ExitCode == 0 && File.Exists(destination);
    }

    private string? FindZstd()
    {
        var candidates = new List<string>();
        if (BundleRoot is not null)
        {
            candidates.Add(Path.Combine(BundleRoot, "tools", "zstd.exe"));
        }
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "tools", "zstd.exe"));
        candidates.Add(Path.Combine(_paths.Root, "tools", "zstd.exe"));
        return candidates.FirstOrDefault(File.Exists);
    }
}
