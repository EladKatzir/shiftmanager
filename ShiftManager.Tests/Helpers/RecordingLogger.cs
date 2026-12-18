using Microsoft.Extensions.Logging;

namespace ShiftManager.Tests.Helpers;

/// <summary>A logger that keeps what it was asked to write, for tests that assert "an Error was logged" and "it names no value".</summary>
internal sealed class RecordingLogger<T> : ILogger<T>
{
    private readonly object _gate = new();
    private readonly List<(LogLevel Level, string Message, Exception? Exception)> _entries = new();

    public IReadOnlyList<(LogLevel Level, string Message, Exception? Exception)> Entries
    {
        get { lock (_gate) return _entries.ToList(); }
    }

    public IReadOnlyList<string> Messages(LogLevel level)
    {
        lock (_gate) return _entries.Where(e => e.Level == level).Select(e => e.Message).ToList();
    }

    public int Count(LogLevel level)
    {
        lock (_gate) return _entries.Count(e => e.Level == level);
    }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        lock (_gate)
            _entries.Add((logLevel, formatter(state, exception), exception));
    }
}
