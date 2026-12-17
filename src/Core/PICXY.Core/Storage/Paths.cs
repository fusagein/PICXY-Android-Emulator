namespace PICXY.Core.Storage;

/// <summary>Central resolver for every PICXY path on disk. All storage lives under one root so uninstall/cleanup is deterministic.</summary>
public sealed class PicxyPaths
{
    public string Root { get; }
    public string InstancesRoot => Path.Combine(Root, "instances");
    public string SettingsFile => Path.Combine(Root, "settings.json");
    public string LogsRoot => Path.Combine(Root, "logs");
    public string EngineRoot => Path.Combine(Root, "engine");
    public string SystemImagesRoot => Path.Combine(EngineRoot, "system-images");
    public string AvdRoot => Path.Combine(InstancesRoot, "avd");
    public string SharedRoot => Path.Combine(Root, "shared");
    public string CacheRoot => Path.Combine(Root, "cache");
    public string ToolsRoot => Path.Combine(Root, "tools");

    private PicxyPaths(string root) => Root = root;

    public static PicxyPaths Default(string? customRoot = null)
    {
        var root = customRoot
            ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PICXY",
                customRoot is null ? "Emulator" : string.Empty);
        return new PicxyPaths(root);
    }

    public void EnsureCreated()
    {
        foreach (var dir in new[] { Root, InstancesRoot, LogsRoot, EngineRoot, SystemImagesRoot, AvdRoot, SharedRoot, CacheRoot, ToolsRoot })
            Directory.CreateDirectory(dir);
    }

    public string InstanceDirectory(Guid id) => Path.Combine(InstancesRoot, id.ToString("N"));

    /// <summary>Returns the path for a new log file, rotating the previous one when it exceeds the configured size.</summary>
    public string NextLogFile(string prefix, int maxMegabytes, int maxFiles)
    {
        Directory.CreateDirectory(LogsRoot);
        var current = Path.Combine(LogsRoot, $"{prefix}.log");
        try
        {
            if (File.Exists(current) && new FileInfo(current).Length > maxMegabytes * 1024L * 1024L)
            {
                for (var i = maxFiles - 1; i >= 1; i--)
                {
                    var older = Path.Combine(LogsRoot, $"{prefix}.{i}.log");
                    var next = Path.Combine(LogsRoot, $"{prefix}.{i + 1}.log");
                    if (File.Exists(older)) File.Move(older, next, overwrite: true);
                }
                File.Move(current, Path.Combine(LogsRoot, $"{prefix}.1.log"), overwrite: true);
            }
        }
        catch { /* rotation failure must never break logging */ }
        return current;
    }
}
