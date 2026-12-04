using OctaGrid.Agent.Core.Extensions;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Agent.Core.Tests;

internal sealed class FakeTelemetry : ITelemetrySink
{
    private readonly object _gate = new();
    private readonly List<PrinterTelemetry> _sent = [];

    /// <summary>What was sent so far. A copy, because sessions send from their own threads.</summary>
    public List<PrinterTelemetry> Sent
    {
        get
        {
            lock (_gate)
            {
                return _sent.ToList();
            }
        }
    }

    public void Send(PrinterTelemetry telemetry)
    {
        lock (_gate)
        {
            _sent.Add(telemetry);
        }
    }
}

/// <summary>A minimal SDK session with every capability, recording what the host asks of it.</summary>
internal sealed class FakeSession : IPrinterSession, IPrintControl, IFileStorage, IThumbnails
{
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public List<string> Calls { get; } = [];

    public ITelemetrySink? Telemetry { get; private set; }

    public bool Disposed { get; private set; }

    public Task Started => _started.Task;

    public async Task RunAsync(ITelemetrySink telemetry, CancellationToken cancellationToken)
    {
        Telemetry = telemetry;
        _started.TrySetResult();
        await Task.Delay(Timeout.Infinite, cancellationToken);
    }

    public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken cancellationToken) =>
        Task.FromResult(ConnectionTestResult.Ok());


    public Task StartPrintAsync(string fileName, CancellationToken cancellationToken) => Record($"start:{fileName}");

    public Task PausePrintAsync(CancellationToken cancellationToken) => Record("pause");

    public Task ResumePrintAsync(CancellationToken cancellationToken) => Record("resume");

    public Task StopPrintAsync(CancellationToken cancellationToken) => Record("stop");

    public Task<IReadOnlyList<PrintMetadata>> ListFilesAsync(CancellationToken cancellationToken)
    {
        Calls.Add("list");
        return Task.FromResult<IReadOnlyList<PrintMetadata>>([new PrintMetadata("a.gcode", 10, null, null, null)]);
    }

    public Task UploadFileAsync(Stream content, string fileName, CancellationToken cancellationToken) =>
        Record($"upload:{fileName}");

    public Task DeleteFileAsync(string fileName, CancellationToken cancellationToken) => Record($"delete:{fileName}");

    public Task<PrintThumbnail?> GetThumbnailAsync(string fileName, CancellationToken cancellationToken)
    {
        Calls.Add($"thumb:{fileName}");
        return Task.FromResult<PrintThumbnail?>(new PrintThumbnail("image/png", [9]));
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }

    private Task Record(string call)
    {
        Calls.Add(call);
        return Task.CompletedTask;
    }
}

/// <summary>A session that supports no optional capability.</summary>
internal sealed class MinimalSession : IPrinterSession
{
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Started => _started.Task;

    public async Task RunAsync(ITelemetrySink telemetry, CancellationToken cancellationToken)
    {
        _started.TrySetResult();
        await Task.Delay(Timeout.Infinite, cancellationToken);
    }

    public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken cancellationToken) =>
        Task.FromResult(ConnectionTestResult.Ok());


    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class FakeConnector(string id, Func<PrinterProfile, IPrinterSession> create) : IConnector
{
    public List<PrinterProfile> Created { get; } = [];

    public List<IConnectorContext> Contexts { get; } = [];

    public ConnectorDescriptor Descriptor { get; } = new(
        id, "Fake", "1.0.0", "Tests", ConnectorCapabilities.None, [], []);

    public IPrinterSession CreateSession(PrinterProfile profile, IConnectorContext context)
    {
        Created.Add(profile);
        Contexts.Add(context);
        return create(profile);
    }
}

internal sealed class InMemoryStateStore : IExtensionStateStore
{
    private HashSet<string> _disabled = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> _trusted = new(StringComparer.OrdinalIgnoreCase);

    public int Saves { get; private set; }

    public IReadOnlySet<string> LoadDisabled() => new HashSet<string>(_disabled, StringComparer.OrdinalIgnoreCase);

    public void SaveDisabled(IReadOnlyCollection<string> disabledIds)
    {
        Saves++;
        _disabled = new HashSet<string>(disabledIds, StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyDictionary<string, string> LoadTrusted() => new Dictionary<string, string>(_trusted, StringComparer.OrdinalIgnoreCase);

    public void SaveTrusted(IReadOnlyDictionary<string, string> trusted) =>
        _trusted = new Dictionary<string, string>(trusted, StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// An agent worker together with the printers the test's "backend" assigns to it. <see cref="PushProfilesAsync"/>
/// does what the backend does when the agent starts or a printer changes: it sends the current set. Every snapshot the
/// worker reports is handed to <c>telemetry</c>, so tests can watch what the printers send.
/// </summary>
internal sealed class FakeDeveloperModePolicy : IDeveloperModePolicy
{
    public bool IsDeveloperModeAllowed { get; set; } = true;
}

internal sealed class TestWorker : AgentWorker
{
    private readonly Func<IReadOnlyList<PrinterProfile>> _printers;

    public TestWorker(
        ITelemetrySink telemetry,
        Func<IReadOnlyList<PrinterProfile>> printers,
        ExtensionManager extensions,
        string? connectorDataRoot = null)
        : base(extensions, connectorDataRoot: connectorDataRoot)
    {
        _printers = printers;
        TelemetryReported += reported => telemetry.Send(reported.Telemetry);
    }

    public Task PushProfilesAsync(CancellationToken cancellationToken) => ApplyProfilesAsync(_printers(), cancellationToken);
}

/// <summary>
/// A clock that moves only when a test advances it. Its timers fire, on the test's thread, as the clock passes their
/// due time, so code that waits for a quiet period can be tested without sleeping.
/// </summary>
internal sealed class ManualTimeProvider : TimeProvider
{
    private readonly object _gate = new();
    private readonly List<ManualTimer> _timers = [];
    private DateTimeOffset _now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
        {
            return _now;
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, callback, state);
        lock (_gate)
        {
            _timers.Add(timer);
        }

        timer.Change(dueTime, period);
        return timer;
    }

    /// <summary>Moves the clock forward, firing each timer that falls due on the way, in order.</summary>
    public void Advance(TimeSpan by)
    {
        DateTimeOffset end;
        lock (_gate)
        {
            end = _now + by;
        }

        while (true)
        {
            ManualTimer? next;
            lock (_gate)
            {
                next = _timers.Where(t => t.Due is { } due && due <= end).MinBy(t => t.Due);
                if (next is null)
                {
                    _now = end;
                    return;
                }

                _now = next.Due!.Value;
                next.Due = next.Period > TimeSpan.Zero ? _now + next.Period : null;
            }

            next.Fire();
        }
    }

    private void Remove(ManualTimer timer)
    {
        lock (_gate)
        {
            _timers.Remove(timer);
        }
    }

    private sealed class ManualTimer : ITimer
    {
        private readonly TimerCallback _callback;
        private readonly ManualTimeProvider _owner;
        private readonly object? _state;

        public ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state)
        {
            _owner = owner;
            _callback = callback;
            _state = state;
        }

        public DateTimeOffset? Due { get; set; }

        public TimeSpan Period { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (_owner._gate)
            {
                Due = dueTime == Timeout.InfiniteTimeSpan ? null : _owner._now + dueTime;
                Period = period == Timeout.InfiniteTimeSpan ? TimeSpan.Zero : period;
            }

            return true;
        }

        public void Fire() => _callback(_state);

        public void Dispose() => _owner.Remove(this);

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
