using System.IO.Compression;
using System.Text.Json;
using PICXY.Core.Models;

namespace PICXY.Core.Storage;

/// <summary>Exports and imports device definitions as portable <c>.picxydevice</c> archives (zip containing device.json + manifest.json).</summary>
public static class InstanceExporter
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public sealed record ExportManifest(string Format, int FormatVersion, string Product, DateTimeOffset ExportedUtc, string InstanceName);

    public static async Task ExportAsync(Instance instance, string destinationFile, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var directory = Path.GetDirectoryName(destinationFile);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        if (File.Exists(destinationFile)) File.Delete(destinationFile);
        using var archive = ZipFile.Open(destinationFile, ZipArchiveMode.Create);

        var deviceEntry = archive.CreateEntry("device.json", CompressionLevel.Optimal);
        await using (var stream = deviceEntry.Open())
            await JsonSerializer.SerializeAsync(stream, instance, Options, ct).ConfigureAwait(false);

        var manifest = new ExportManifest("picxy-device", 1, "PICXY Android Emulator", DateTimeOffset.UtcNow, instance.Name);
        var manifestEntry = archive.CreateEntry("manifest.json", CompressionLevel.Optimal);
        await using (var stream = manifestEntry.Open())
            await JsonSerializer.SerializeAsync(stream, manifest, Options, ct).ConfigureAwait(false);
    }

    public static async Task<Instance> ImportAsync(string sourceFile, CancellationToken ct = default)
    {
        if (!File.Exists(sourceFile)) throw new FileNotFoundException("Device archive not found.", sourceFile);

        using var archive = ZipFile.OpenRead(sourceFile);
        var entry = archive.GetEntry("device.json")
            ?? throw new InvalidDataException("Archive does not contain device.json.");

        await using var stream = entry.Open();
        var instance = await JsonSerializer.DeserializeAsync<Instance>(stream, Options, ct).ConfigureAwait(false)
            ?? throw new InvalidDataException("device.json is empty or invalid.");

        // Imported devices get a new identity and must pass the same validation as user-created ones.
        instance.Id = Guid.NewGuid();
        instance.Status = InstanceStatus.Stopped;
        instance.ProcessId = null;
        instance.CreatedUtc = DateTimeOffset.UtcNow;
        instance.LastLaunchedUtc = null;

        var errors = instance.Validate();
        if (errors.Count > 0)
            throw new InvalidDataException("Imported device is invalid: " + string.Join("; ", errors));

        return instance;
    }
}
