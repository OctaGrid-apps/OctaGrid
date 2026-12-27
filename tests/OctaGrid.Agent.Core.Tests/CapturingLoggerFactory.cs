using Microsoft.Extensions.Logging;

namespace OctaGrid.Agent.Core.Tests;

/// <summary>Keeps everything that is logged, with its arguments, so a test can look for what must not be in it.</summary>
internal sealed class CapturingLoggerFactory : ILoggerFactory
{
    public List<string> Messages { get; } = [];

    public void AddProvider(ILoggerProvider provider)
    {
    }

    public ILogger CreateLogger(string categoryName) => new CapturingLogger(Messages);

    public void Dispose()
    {
    }

    private sealed class CapturingLogger : ILogger
    {
        private readonly List<string> _messages;

        public CapturingLogger(List<string> messages)
        {
            _messages = messages;
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _messages.Add(exception is null ? formatter(state, exception) : $"{formatter(state, exception)} {exception}");
    }
}
