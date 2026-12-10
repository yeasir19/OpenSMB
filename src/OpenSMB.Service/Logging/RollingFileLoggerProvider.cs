using System.Collections.Concurrent;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using OpenSMB.Core.Security;

namespace OpenSMB.Service.Logging;

public sealed class InMemoryLogBuffer
{
    private const int MaxLines = 5000;
    private readonly ConcurrentQueue<string> _lines = new();

    public void Add(string line)
    {
        _lines.Enqueue(line);
        while (_lines.Count > MaxLines && _lines.TryDequeue(out _)) { }
    }

    public List<string> GetRecentLines() => _lines.ToList();
}

[SupportedOSPlatform("windows")]
public sealed class RollingFileLoggerProvider : ILoggerProvider
{
    private readonly string _logsDirectory;
    private readonly InMemoryLogBuffer _buffer;
    private readonly object _fileLock = new();
    private DateTime _lastPruneDateUtc = DateTime.MinValue;

    public RollingFileLoggerProvider(ConfigStore configStore, InMemoryLogBuffer buffer)
    {
        _logsDirectory = configStore.LogsDirectory;
        _buffer = buffer;
        ConfigStore.EnsureSecureDirectory(_logsDirectory);
        PruneOldLogs();
        LoadExistingLogs();
    }

    public ILogger CreateLogger(string categoryName) => new RollingFileLogger(categoryName, this);

    internal void WriteEntry(LogLevel level, string categoryName, string message, Exception? exception)
    {
        var now = DateTime.Now;
        var shortCategory = categoryName.Contains('.')
            ? categoryName[(categoryName.LastIndexOf('.') + 1)..]
            : categoryName;

        var line = $"[{now:yyyy-MM-dd HH:mm:ss}] [{level}] [{shortCategory}] {message}";
        if (exception is not null)
        {
            line += $" | {exception.GetType().Name}: {exception.Message}";
        }

        _buffer.Add(line);

        lock (_fileLock)
        {
            try
            {
                Directory.CreateDirectory(_logsDirectory);
                var logFile = Path.Combine(_logsDirectory, $"opensmb-{now:yyyy-MM-dd}.log");
                File.AppendAllText(logFile, line + Environment.NewLine);

                if (now.Date > _lastPruneDateUtc)
                {
                    PruneOldLogs();
                }
            }
            catch
            {
                // Logging should never crash the service
            }
        }
    }

    private void LoadExistingLogs()
    {
        try
        {
            const int maxHistory = 5000;
            var recent = new Queue<string>(maxHistory + 1);
            var files = Directory.EnumerateFiles(_logsDirectory, "opensmb-*.log")
                .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase);

            foreach (var file in files)
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream);
                while (reader.ReadLine() is { } line)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    recent.Enqueue(line);
                    if (recent.Count > maxHistory)
                    {
                        recent.Dequeue();
                    }
                }
            }

            foreach (var line in recent)
            {
                _buffer.Add(line);
            }
        }
        catch
        {
            // Ignore log pre-load failures on startup
        }
    }

    private void PruneOldLogs()
    {
        try
        {
            _lastPruneDateUtc = DateTime.UtcNow.Date;
            var cutoff = DateTime.UtcNow.AddDays(-14);
            foreach (var file in Directory.EnumerateFiles(_logsDirectory, "opensmb-*.log"))
            {
                if (File.GetCreationTimeUtc(file) < cutoff)
                {
                    File.Delete(file);
                }
            }
        }
        catch
        {
            // Ignore cleanup failures
        }
    }

    public void Dispose() { }

    private sealed class RollingFileLogger(string categoryName, RollingFileLoggerProvider provider) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var msg = formatter(state, exception);
            if (!string.IsNullOrWhiteSpace(msg) || exception is not null)
            {
                provider.WriteEntry(logLevel, categoryName, msg, exception);
            }
        }
    }
}
