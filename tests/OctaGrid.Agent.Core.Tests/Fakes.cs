using OctaGrid.Agent.Core.Extensions;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Agent.Core.Tests;

internal sealed class FakeTelemetry : ITelemetrySink
{
    private readonly Lock _gate = new();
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
internal sealed class FakeSession : IPrinterSession, IPrintControl, IFileStorage, IThumbnails, IMotionControl, ITemperatureControl, IExtrusionControl, IFilamentEditor
{
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public List<string> Calls { get; } = [];

    public ITelemetrySink? Telemetry { get; private set; }

    public byte[] Thumbnail { get; set; } = [9];

    public Exception? UploadFailure { get; set; }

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

    /// <summary>What a home waits for, so that a test can ask for more meanwhile.</summary>
    public Task HomeGate { get; set; } = Task.CompletedTask;

    public async Task HomeAsync(CancellationToken cancellationToken)
    {
        await Record("home");
        await HomeGate;
    }

    public Task MoveAsync(MotionAxis axis, double distanceMm, CancellationToken cancellationToken) => Record($"move:{axis}:{distanceMm}");

    /// <summary>What setting a temperature waits for.</summary>
    public Task TemperatureGate { get; set; } = Task.CompletedTask;

    public async Task SetTemperatureAsync(string sensorId, int celsius, CancellationToken cancellationToken)
    {
        await Record($"temperature:{sensorId}:{celsius}");
        await TemperatureGate;
    }

    public Task ExtrudeAsync(string sensorId, int distanceMm, CancellationToken cancellationToken) => Record($"extrude:{sensorId}:{distanceMm}");

    public Task EditFilamentAsync(FilamentEdit edit, CancellationToken cancellationToken)
    {
        Calls.Add($"filament:{edit.SlotId}:{edit.Type}:{edit.Color}");
        return FilamentAnswer;
    }

    /// <summary>What setting filament waits for.</summary>
    public Task FilamentAnswer { get; set; } = Task.CompletedTask;

    public Task PausePrintAsync(CancellationToken cancellationToken) => Record("pause");

    public Task ResumePrintAsync(CancellationToken cancellationToken) => Record("resume");

    public Task StopPrintAsync(CancellationToken cancellationToken) => Record("stop");

    public Task<IReadOnlyList<PrintMetadata>> ListFilesAsync(CancellationToken cancellationToken)
    {
        Calls.Add("list");
        return Task.FromResult<IReadOnlyList<PrintMetadata>>([new PrintMetadata("a.gcode", 10, null, null, null)]);
    }

    public Task UploadFileAsync(Stream content, string fileName, CancellationToken cancellationToken) =>
        UploadFailure is { } failure ? Task.FromException(failure) : Record($"upload:{fileName}");

    public Task DeleteFileAsync(string fileName, CancellationToken cancellationToken) => Record($"delete:{fileName}");

    public Task<PrintThumbnail?> GetThumbnailAsync(string fileName, CancellationToken cancellationToken)
    {
        Calls.Add($"thumb:{fileName}");
        return Task.FromResult<PrintThumbnail?>(new PrintThumbnail("image/png", Thumbnail));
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

internal sealed class FakeConnector(string id, Func<PrinterProfile, IPrinterSession> create, IReadOnlyList<SettingField>? settings = null) : IConnector
{
    public List<PrinterProfile> Created { get; } = [];

    public List<IConnectorContext> Contexts { get; } = [];

    public ConnectorDescriptor Descriptor { get; } = new(
        id, "Fake", "1.0.0", "Tests", ConnectorCapabilities.None, settings ?? [])
    {
        FilamentTypes = ["PLA", "PETG"],
    };

    public IPrinterSession CreateSession(PrinterProfile profile, IConnectorContext context)
    {
        Created.Add(profile);
        Contexts.Add(context);
        return create(profile);
    }
}

internal sealed class InMemoryStateStore : IExtensionStateStore
{
    private HashSet<string> _disabled = [with(StringComparer.OrdinalIgnoreCase)];
    private Dictionary<string, string> _trusted = [with(StringComparer.OrdinalIgnoreCase)];

    public int Saves { get; private set; }

    /// <summary>Whether saving fails, as on a full disk.</summary>
    public bool SaveFails { get; set; }

    public IReadOnlySet<string> LoadDisabled() => new HashSet<string>(_disabled, StringComparer.OrdinalIgnoreCase);

    public void SaveDisabled(IReadOnlyCollection<string> disabledIds)
    {
        if (SaveFails)
        {
            throw new IOException("The disk is full.");
        }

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
        string? connectorDataRoot = null,
        TimeProvider? timeProvider = null)
        : base(extensions, timeProvider: timeProvider, connectorDataRoot: connectorDataRoot)
    {
        _printers = printers;
        TelemetryReported += reported => telemetry.Send(reported.Telemetry);
    }

    public Task PushProfilesAsync(CancellationToken cancellationToken) => ApplyProfilesAsync(_printers(), cancellationToken);
}
