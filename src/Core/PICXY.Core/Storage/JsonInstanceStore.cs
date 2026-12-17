using System.Text.Json;
using PICXY.Core.Abstractions;
using PICXY.Core.Models;

namespace PICXY.Core.Storage;

/// <summary>JSON-backed instance registry. Each instance lives in its own directory: instances/{id}/device.json.</summary>
public sealed class JsonInstanceStore : IInstanceStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly PicxyPaths _paths;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public JsonInstanceStore(PicxyPaths paths)
    {
        _paths = paths;
        _paths.EnsureCreated();
    }

    public async Task<IReadOnlyList<Instance>> LoadAllAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var result = new List<Instance>();
            if (!Directory.Exists(_paths.InstancesRoot)) return result;

            foreach (var dir in Directory.EnumerateDirectories(_paths.InstancesRoot))
            {
                var file = Path.Combine(dir, "device.json");
                if (!File.Exists(file)) continue;
                try
                {
                    await using var stream = File.OpenRead(file);
                    var instance = await JsonSerializer.DeserializeAsync<Instance>(stream, Options, ct).ConfigureAwait(false);
                    if (instance is not null) result.Add(instance);
                }
                catch (JsonException)
                {
                    // A corrupt record must not prevent the rest of the registry from loading.
                    var quarantine = Path.Combine(dir, $"device.corrupt.{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}.json");
                    try { File.Move(file, quarantine); } catch { /* best-effort */ }
                }
            }
            return result.OrderByDescending(i => i.LastLaunchedUtc ?? i.CreatedUtc).ToList();
        }
        finally { _gate.Release(); }
    }

    public async Task SaveAsync(Instance instance, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var dir = _paths.InstanceDirectory(instance.Id);
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, "device.json");
            var temp = file + ".tmp";
            await using (var stream = File.Create(temp))
                await JsonSerializer.SerializeAsync(stream, instance, Options, ct).ConfigureAwait(false);
            File.Move(temp, file, overwrite: true);
        }
        finally { _gate.Release(); }
    }

    public async Task<Instance?> FindAsync(Guid id, CancellationToken ct = default)
    {
        var all = await LoadAllAsync(ct).ConfigureAwait(false);
        return all.FirstOrDefault(i => i.Id == id);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var file = Path.Combine(_paths.InstanceDirectory(id), "device.json");
            if (File.Exists(file)) File.Delete(file);
        }
        finally { _gate.Release(); }
    }
}

/// <summary>JSON-backed settings store with validation on save.</summary>
public sealed class JsonSettingsStore : ISettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly PicxyPaths _paths;
    private readonly IAppLogger? _logger;

    public JsonSettingsStore(PicxyPaths paths, IAppLogger? logger = null)
    {
        _paths = paths;
        _logger = logger;
        _paths.EnsureCreated();
    }

    public async Task<AppSettings> LoadAsync(CancellationToken ct = default)
    {
        try
        {
            if (!File.Exists(_paths.SettingsFile)) return new AppSettings();
            await using var stream = File.OpenRead(_paths.SettingsFile);
            var settings = await JsonSerializer.DeserializeAsync<AppSettings>(stream, Options, ct).ConfigureAwait(false);
            return settings ?? new AppSettings();
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            _logger?.Warn("Settings", $"Settings file could not be read ({ex.GetType().Name}); defaults applied.");
            return new AppSettings();
        }
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var errors = settings.Validate().ToList();
        if (errors.Count > 0)
            throw new InvalidDataException("Invalid settings: " + string.Join("; ", errors));

        Directory.CreateDirectory(_paths.Root);
        var temp = _paths.SettingsFile + ".tmp";
        await using (var stream = File.Create(temp))
            await JsonSerializer.SerializeAsync(stream, settings, Options, ct).ConfigureAwait(false);
        File.Move(temp, _paths.SettingsFile, overwrite: true);
    }
}
