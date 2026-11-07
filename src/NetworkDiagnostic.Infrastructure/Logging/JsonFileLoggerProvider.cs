using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace NetworkDiagnostic.Infrastructure.Logging;

/// <summary>Minimal structured JSON-lines file logger (one object per line).</summary>
public sealed class JsonFileLoggerProvider : ILoggerProvider
{
    private readonly StreamWriter? _writer;
    private readonly object _sync = new();

    public JsonFileLoggerProvider(string directory, string fileName = "application.log")
    {
        try
        {
            Directory.CreateDirectory(directory);
            var stream = new FileStream(Path.Combine(directory, fileName), FileMode.Append, FileAccess.Write, FileShare.Read);
            _writer = new StreamWriter(stream, Encoding.UTF8) { AutoFlush = true };
        }
        catch (IOException)
        {
            _writer = null; // Logging must never crash the application.
        }
    }

    public ILogger CreateLogger(string categoryName) => new JsonFileLogger(categoryName, _writer, _sync);

    public void Dispose()
    {
        lock (_sync) _writer?.Dispose();
    }

    private sealed class JsonFileLogger(string category, StreamWriter? writer, object sync) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => writer is not null && logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            try
            {
                var entry = JsonSerializer.Serialize(new
                {
                    timestamp = DateTimeOffset.Now,
                    level = logLevel.ToString(),
                    category,
                    message = formatter(state, exception),
                    exception = exception?.ToString()
                });
                lock (sync) writer!.WriteLine(entry);
            }
            catch (IOException) { }
        }
    }
}
