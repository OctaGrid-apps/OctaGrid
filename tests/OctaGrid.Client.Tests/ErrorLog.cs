using Microsoft.Extensions.Logging;

namespace OctaGrid.Client.Tests;

/// <summary>Keeps what is logged as an error, with its exception.</summary>
internal sealed class ErrorLog : ILoggerFactory, ILogger
{
    public List<string> Messages { get; } = [];

    public void AddProvider(ILoggerProvider provider)
    {
    }

    public ILogger CreateLogger(string categoryName) => this;

    public void Dispose()
    {
    }

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (IsEnabled(logLevel))
        {
            Messages.Add($"{formatter(state, exception)} {exception}");
        }
    }
}
