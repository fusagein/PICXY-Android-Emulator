using PICXY.Core.Models;
using PICXY.Core.Hardware;

namespace PICXY.Core.Abstractions;

/// <summary>Persists the collection of virtual devices to disk.</summary>
public interface IInstanceStore
{
    Task<IReadOnlyList<Instance>> LoadAllAsync(CancellationToken ct = default);
    Task SaveAsync(Instance instance, CancellationToken ct = default);
    Task DeleteAsync(Guid id, CancellationToken ct = default);
    Task<Instance?> FindAsync(Guid id, CancellationToken ct = default);
}

/// <summary>Persists application settings.</summary>
public interface ISettingsStore
{
    Task<AppSettings> LoadAsync(CancellationToken ct = default);
    Task SaveAsync(AppSettings settings, CancellationToken ct = default);
}

/// <summary>Evaluates a device configuration and suggests hardware-appropriate values.</summary>
public interface IHardwareAdvisor
{
    Task<HardwareSnapshot> DetectAsync(CancellationToken ct = default);
    Instance ApplyRecommendations(Instance instance, HardwareSnapshot hardware);
}

/// <summary>Structured application logger.</summary>
public interface IAppLogger
{
    void Write(LogLevel level, string category, string message, Exception? exception = null);
    void Info(string category, string message);
    void Warn(string category, string message);
    void Error(string category, string message, Exception? ex = null);
    void Debug(string category, string message);
    string LogDirectory { get; }
}

public enum LogLevel { Debug, Info, Warning, Error }
