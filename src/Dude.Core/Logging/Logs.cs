using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Dude.Core.Logging;

/// <summary>One log line kept in memory for the live log viewer.</summary>
public sealed record LogEntry(DateTimeOffset Timestamp, LogLevel Level, string Category, string Message, string? Exception)
{
    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture,
            $"{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level}] {Category}: {Message}{(Exception is null ? string.Empty : Environment.NewLine + Exception)}");
}

/// <summary>
/// Logger provider that writes to a daily file (keeping <c>retainDays</c> files) and to an in-memory ring
/// buffer that the log viewer subscribes to. The minimum level can change at run time.
/// </summary>
public sealed class DudeLoggerProvider : ILoggerProvider
{
    private readonly string _directory;
    private readonly int _capacity;
    private readonly TimeProvider _clock;
    private readonly Queue<LogEntry> _buffer = new();
    private readonly Lock _gate = new();

    public DudeLoggerProvider(string directory, LogLevel minimumLevel, int capacity = 5000, int retainDays = 14, TimeProvider? clock = null)
    {
        _directory = directory;
        _capacity = capacity;
        _clock = clock ?? TimeProvider.System;
        MinimumLevel = minimumLevel;
        Directory.CreateDirectory(directory);
        foreach (var old in Directory.GetFiles(directory, "dude-*.log").Order().SkipLast(retainDays))
        {
            File.Delete(old);
        }
    }

    public LogLevel MinimumLevel { get; set; }

    /// <summary>Raised for every entry written (the log viewer appends it).</summary>
    public event EventHandler<LogEntry>? EntryWritten;

    public IReadOnlyList<LogEntry> Recent
    {
        get
        {
            lock (_gate)
            {
                return [.. _buffer];
            }
        }
    }

    public string CurrentFile => Path.Combine(_directory, $"dude-{_clock.GetLocalNow():yyyyMMdd}.log");

    public ILogger CreateLogger(string categoryName) => new DudeLogger(this, categoryName);

    public void Dispose()
    {
    }

    internal void Write(LogEntry entry)
    {
        lock (_gate)
        {
            _buffer.Enqueue(entry);
            while (_buffer.Count > _capacity)
            {
                _buffer.Dequeue();
            }

            File.AppendAllText(CurrentFile, entry.ToString() + Environment.NewLine, Encoding.UTF8);
        }

        EntryWritten?.Invoke(this, entry);
    }

    private sealed class DudeLogger(DudeLoggerProvider owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None && logLevel >= owner.MinimumLevel;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            owner.Write(new LogEntry(owner._clock.GetLocalNow(), logLevel, category, formatter(state, exception), exception?.ToString()));
        }
    }
}
