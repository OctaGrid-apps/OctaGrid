using Microsoft.Extensions.Logging;

namespace OctaGrid.Connectors.Tests;

/// <summary>Keeps every log line, with its exception, whatever its level.</summary>
internal sealed class RecordingLoggers : ILoggerFactory, ILogger
{
    private readonly Lock _gate = new();
    private readonly List<string> _lines = [];
    private readonly List<(string Text, TaskCompletionSource Logged)> _waiting = [];

    public IReadOnlyList<string> Lines
    {
        get
        {
            lock (_gate)
            {
                return [.. _lines];
            }
        }
    }

    /// <summary>Completes when a line that contains <paramref name="text"/> was logged.</summary>
    public Task WaitForAsync(string text, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_lines.Any(line => line.Contains(text, StringComparison.Ordinal)))
            {
                return Task.CompletedTask;
            }

            var logged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiting.Add((text, logged));
            return logged.Task.WaitAsync(cancellationToken);
        }
    }

    public void AddProvider(ILoggerProvider provider)
    {
    }

    public ILogger CreateLogger(string categoryName) => this;

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        var line = $"{formatter(state, exception)} {exception}";
        lock (_gate)
        {
            _lines.Add(line);
            foreach (var (_, logged) in _waiting.Where(w => line.Contains(w.Text, StringComparison.Ordinal)))
            {
                logged.TrySetResult();
            }
        }
    }

    public void Dispose()
    {
    }
}
