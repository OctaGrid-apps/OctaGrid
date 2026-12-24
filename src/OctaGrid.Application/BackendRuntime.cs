using OctaGrid.Application.Events;

namespace OctaGrid.Application;

/// <summary>
/// The backend's own background work: it records what agents report and runs every <see cref="IBackendLoop"/>. Every
/// host that runs the backend calls <see cref="Listen"/> before it lets agents in, then <see cref="RunAsync"/>.
/// </summary>
public sealed class BackendRuntime
{
    private readonly IReadOnlyList<IBackendLoop> _loops;
    private readonly PrinterStateRecorder _printerStates;
    private bool _listening;

    public BackendRuntime(IEnumerable<IBackendLoop> loops, PrinterStateRecorder printerStates)
    {
        _loops = [.. loops];
        _printerStates = printerStates;
    }

    /// <summary>
    /// Starts listening to the agents. What they report from now on waits until <see cref="RunAsync"/> records it, so
    /// nothing is missed when this is called before an agent gets its printers.
    /// </summary>
    /// <returns>Dispose it to stop listening, after <see cref="RunAsync"/> has returned.</returns>
    public IDisposable Listen()
    {
        var listening = _printerStates.Start();
        _listening = true;
        return listening;
    }

    /// <summary>Runs all of it until cancelled, and returns once every part has stopped.</summary>
    /// <exception cref="InvalidOperationException"><see cref="Listen"/> was not called.</exception>
    public Task RunAsync(CancellationToken cancellationToken)
    {
        if (!_listening)
        {
            throw new InvalidOperationException("Call Listen before RunAsync.");
        }

        return Task.WhenAll([.. _loops.Select(l => l.RunAsync(cancellationToken)), _printerStates.RunAsync(cancellationToken)]);
    }
}
