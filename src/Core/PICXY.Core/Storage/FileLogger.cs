using System.Text;
using PICXY.Core.Abstractions;

namespace PICXY.Core.Storage;

/// <summary>Thread-safe, rotating, structured text logger. Never throws into callers.</summary>
public sealed class FileLogger : IAppLogger, IDisposable
{
    private readonly object _sync = new();
    private readonly string _logFile;
    private readonly int _maxMegabytes;
    private readonly int _maxFiles;
    private StreamWriter? _writer;
    private readonly PicxyPaths _paths;

    public string LogDirectory => _paths.LogsRoot;

    public FileLogger(PicxyPaths paths, int maxMegabytes = 16, int maxFiles = 5)
    {
        _paths = paths;
        _maxMegabytes = maxMegabytes;
        _maxFiles = maxFiles;
        _logFile = paths.NextLogFile("picxy", maxMegabytes, maxFiles);
    }

    public event Action<string>? LineWritten;

    public void Write(LogLevel level, string category, string message, Exception? exception = null)
    {
        var line = new StringBuilder()
            .Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"))
            .Append(" [").Append(level.ToString().ToUpperInvariant().PadRight(7)).Append("] ")
            .Append('[').Append(category).Append("] ")
            .Append(message);
        if (exception is not null) line.Append(" | ").Append(exception.GetType().Name).Append(": ").Append(exception.Message);
        var text = line.ToString();

        lock (_sync)
        {
            try
            {
                if (_writer is null)
                {
                    Directory.CreateDirectory(_paths.LogsRoot);
                    _writer = new StreamWriter(new FileStream(_logFile, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), Encoding.UTF8) { AutoFlush = true };
                }
                _writer.WriteLine(text);
            }
            catch { /* logging must never crash the app */ }
        }
        LineWritten?.Invoke(text);
    }

    public void Info(string category, string message) => Write(LogLevel.Info, category, message);
    public void Warn(string category, string message) => Write(LogLevel.Warning, category, message);
    public void Error(string category, string message, Exception? ex = null) => Write(LogLevel.Error, category, message, ex);
    public void Debug(string category, string message) => Write(LogLevel.Debug, category, message);

    public void Dispose()
    {
        lock (_sync)
        {
            _writer?.Dispose();
            _writer = null;
        }
    }
}
