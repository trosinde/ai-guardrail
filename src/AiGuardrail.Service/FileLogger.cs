using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;

namespace AiGuardrail.Service;

/// <summary>
/// Daily file log <c>ai-guardrail-yyyyMMdd.log</c> in the logs folder with retention. Messages are written
/// as given: callers never log prompt texts, tool arguments or tokens.
/// </summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    private readonly string _directory;
    private readonly int _retentionDays;
    private readonly TimeProvider _time;
    private readonly Lock _lock = new();
    private readonly ConcurrentDictionary<string, FileLogger> _loggers = new();
    private string? _currentDay;

    public FileLoggerProvider(string directory, int retentionDays = 30, TimeProvider? time = null)
    {
        _directory = directory;
        _retentionDays = retentionDays;
        _time = time ?? TimeProvider.System;
        Directory.CreateDirectory(directory);
    }

    public ILogger CreateLogger(string categoryName) => _loggers.GetOrAdd(categoryName, n => new FileLogger(this, n));

    internal void Write(string category, LogLevel level, string message, Exception? ex)
    {
        var now = _time.GetLocalNow();
        var day = now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var line = new StringBuilder()
            .Append(now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture)).Append(' ')
            .Append(level switch
            {
                LogLevel.Trace => "TRC", LogLevel.Debug => "DBG", LogLevel.Information => "INF",
                LogLevel.Warning => "WRN", LogLevel.Error => "ERR", _ => "CRT",
            }).Append(' ')
            .Append(category).Append(": ")
            .Append(message.ReplaceLineEndings(" "));
        if (ex is not null)
        {
            line.Append(" | ").Append(ex.GetType().Name).Append(": ").Append(ex.Message.ReplaceLineEndings(" "));
        }

        line.AppendLine();
        lock (_lock)
        {
            if (_currentDay != day)
            {
                _currentDay = day;
                Cleanup(now);
            }

            try
            {
                File.AppendAllText(Path.Combine(_directory, $"ai-guardrail-{day}.log"), line.ToString());
            }
            catch (IOException)
            {
                // Logging must never stop the service.
            }
        }
    }

    private void Cleanup(DateTimeOffset now)
    {
        var cutoff = now.AddDays(-_retentionDays).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        foreach (var file in Directory.EnumerateFiles(_directory, "ai-guardrail-*.log"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (name.Length == "ai-guardrail-yyyyMMdd".Length && string.CompareOrdinal(name["ai-guardrail-".Length..], cutoff) < 0)
            {
                try
                {
                    File.Delete(file);
                }
                catch (IOException)
                {
                }
            }
        }
    }

    public void Dispose()
    {
    }

    private sealed class FileLogger(FileLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                provider.Write(category, logLevel, formatter(state, exception), exception);
            }
        }
    }
}
