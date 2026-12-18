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
///   engine/platform-tools/**             the same ADB folder, where the emulator 37.x launcher
///                                        insists on finding it under ANDROID_SDK_ROOT (without it
///                                        the launcher segfaults with no message at all)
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
            Report("ADB platform-tools ready.", 28);
            await Task.Run(() => EnsureSdkRootPlatformTools(), ct).ConfigureAwait(false);
            Report("ADB platform-tools ready.", 30);

            // 2b. Android Emulator Hypervisor Driver (AEHD) ---------------------------------
            // Google's CPU-acceleration driver. Copied next to the rest of the tools so the user can
            // install it with one click from Diagnostics (installation itself needs administrator
            // rights, which PICXY asks for explicitly at that moment).
            var bundledAehd = Path.Combine(BundleRoot, "tools", "aehd");
            var targetAehd = Path.Combine(_paths.ToolsRoot, "aehd");
            if (File.Exists(Path.Combine(bundledAehd, "silent_install.bat")) && !File.Exists(Path.Combine(targetAehd, "silent_install.bat")))
            {
                Report("Installing the Android Emulator Hypervisor Driver files from the bundled copy…", 30);
                await Task.Run(() => CopyDirectory(bundledAehd, targetAehd), ct).ConfigureAwait(false);
            }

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
    /// Runtime files emulator.exe and qemu-system-x86_64.exe need at start-up. They live under
    /// emulator\lib, which is NOT a development folder: pc-bios holds the BIOS/VGA ROMs QEMU loads
    /// (referenced as "/lib/pc-bios"), advancedFeatures.ini carries the feature flags and
    /// ca-bundle.pem the TLS roots. If they are missing the process dies immediately with 0xC0000005.
    /// </summary>
    public static readonly string[] RequiredEmulatorRuntime =
    [
        "lib\\pc-bios\\bios-256k.bin",
        "lib\\pc-bios\\bios.bin",
        "lib\\pc-bios\\vgabios-stdvga.bin",
        "lib\\pc-bios\\vgabios-virtio.bin",
        "lib\\advancedFeatures.ini",
        "lib\\ca-bundle.pem",
        "lib\\hardware-properties.ini"
    ];

    /// <summary>Returns the runtime files that are missing from the installed engine (empty when healthy).</summary>
    public IReadOnlyList<string> MissingEmulatorRuntime()
    {
        var emulatorTarget = Path.Combine(_paths.EngineRoot, "emulator");
        if (!File.Exists(Path.Combine(emulatorTarget, "emulator.exe"))) return [];
        var missing = RequiredEmulatorRuntime.Where(relative => !File.Exists(Path.Combine(emulatorTarget, relative))).ToList();

        // The emulator 37.x launcher validates ANDROID_SDK_ROOT by looking for <sdk>/platform-tools.
        // When that folder is absent it does not print an error - it crashes with an access violation
        // (0xC0000005 on Windows, SIGSEGV on Linux) right after "Use user provided system path".
        // PICXY keeps ADB in tools\platform-tools, so this is a separate, explicit contract check.
        if (!Directory.Exists(Path.Combine(_paths.EngineRoot, "platform-tools")) &&
            !Directory.Exists(Path.Combine(_paths.ToolsRoot, "platform-tools")))
        {
            missing.Add("platform-tools");
        }
        return missing;
    }

    /// <summary>
    /// Makes <c>engine\platform-tools</c> resolvable for the emulator launcher.
    /// A directory junction is used instead of copying ~15 MB: it costs no disk, needs no
    /// administrator rights and keeps a single source of truth for ADB.
    /// </summary>
    public bool EnsureSdkRootPlatformTools()
    {
        try
        {
            var atSdkRoot = Path.Combine(_paths.EngineRoot, "platform-tools");
            if (Directory.Exists(atSdkRoot)) return true;

            var source = new[]
            {
                Path.Combine(_paths.ToolsRoot, "platform-tools"),
                BundleRoot is null ? string.Empty : Path.Combine(BundleRoot, "tools", "platform-tools")
            }.FirstOrDefault(d => !string.IsNullOrEmpty(d) && File.Exists(Path.Combine(d, "adb.exe")));
            if (source is null) return false;

            Directory.CreateDirectory(_paths.EngineRoot);
            if (!CreateJunction(atSdkRoot, source))
            {
                // Junctions unavailable (unusual file system): fall back to a real copy.
                CopyDirectory(source, atSdkRoot);
            }
            var ok = File.Exists(Path.Combine(atSdkRoot, "adb.exe"));
            if (ok) _logger.Info("Bundle", $"Linked engine/platform-tools -> {source} (the emulator launcher requires it under the SDK root).");
            return ok;
        }
        catch (Exception ex)
        {
            _logger.Warn("Bundle", $"Could not provide engine/platform-tools: {ex.Message}");
            return false;
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateSymbolicLinkW(string lpSymlinkFileName, string lpSymlinkTargetFileName, uint dwFlags);

    /// <summary>Creates a directory junction (no elevation required) with a symbolic link as fallback.</summary>
    private static bool CreateJunction(string linkPath, string targetPath)
    {
        // Directory junction == symbolic link with the "directory" + "allow unprivileged create" flag.
        const uint SYMBOLIC_LINK_FLAG_DIRECTORY = 0x1;
        const uint SYMBOLIC_LINK_FLAG_ALLOW_UNPRIVILEGED_CREATE = 0x2;
        try
        {
            if (Directory.Exists(linkPath)) return true;
            if (CreateSymbolicLinkW(linkPath, targetPath, SYMBOLIC_LINK_FLAG_DIRECTORY | SYMBOLIC_LINK_FLAG_ALLOW_UNPRIVILEGED_CREATE)) return true;

            // Fall back to cmd's mklink /J (junction) which works on every NTFS volume without privileges.
            var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{linkPath}\" \"{targetPath}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var process = System.Diagnostics.Process.Start(psi);
            process?.WaitForExit(4000);
            return Directory.Exists(linkPath);
        }
        catch { return false; }
    }

    /// <summary>
    /// Restores missing emulator runtime files from the bundled copy (hard link preferred, so it
    /// costs no disk). This is the repair path for installations created by an older release whose
    /// trimming removed emulator\lib. Returns the number of files restored; 0 when nothing was
    /// missing or the bundle cannot supply them.
    /// </summary>
    public async Task<int> RepairEmulatorRuntimeAsync(CancellationToken ct = default)
    {
        var missing = MissingEmulatorRuntime();
        if (missing.Count == 0 || BundleRoot is null) return 0;

        var bundledEmulator = Path.Combine(BundleRoot, "emulator");
        var targetEmulator = Path.Combine(_paths.EngineRoot, "emulator");
        var restored = 0;

        await Task.Run(() =>
        {
            var bundledLib = Path.Combine(bundledEmulator, "lib");
            if (Directory.Exists(bundledLib))
            {
                // Restore the whole runtime lib tree (pc-bios + the .ini/.pem files, ~2.4 MB).
                // Nothing already in place is overwritten: this only fills the gaps.
                CopyDirectory(bundledLib, Path.Combine(targetEmulator, "lib"), overwrite: false);
                var missingAfter = RequiredEmulatorRuntime.Count(r => !File.Exists(Path.Combine(targetEmulator, r)));
                if (missingAfter == 0)
                    restored = Directory.EnumerateFiles(bundledLib, "*", SearchOption.AllDirectories).Count();
            }

            if (restored == 0)
            {
                // Bundle without lib: restore individual files if they are present anywhere.
                foreach (var relative in RequiredEmulatorRuntime)
                {
                    ct.ThrowIfCancellationRequested();
                    var target = Path.Combine(targetEmulator, relative);
                    if (File.Exists(target)) continue;
                    var source = Path.Combine(bundledEmulator, relative);
                    if (!File.Exists(source)) continue;
                    var directory = Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                    if (!TryCreateLink(source, target)) TryCopy(source, target);
                    if (File.Exists(target)) restored++;
                }
            }
        }, ct).ConfigureAwait(false);

        // The launcher's SDK-root contract (engine\platform-tools) is repaired here too: it is
        // what stops the silent access violation at emulator start-up.
        if (!Directory.Exists(Path.Combine(_paths.EngineRoot, "platform-tools")) && EnsureSdkRootPlatformTools())
            restored++;

        if (restored > 0)
            _logger.Info("Bundle", $"Restored {restored} missing emulator runtime item(s) from {bundledEmulator}");
        else
            _logger.Warn("Bundle", "Emulator runtime files are missing and the bundled copy does not contain them either; a full download of the portable zip is required once.");

        return restored;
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
