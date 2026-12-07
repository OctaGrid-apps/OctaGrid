using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Client.Contracts;

namespace OctaGrid.Client.Services;

/// <summary>
/// Runs the mode's <see cref="IClientRuntime"/>s for the app's lifetime and stops them before the app goes away, so
/// printer sessions and background work end while what they use still exists.
/// </summary>
public sealed class ClientRuntimeHost
{
    /// <summary>How long closing the app waits for the runtimes; a runtime that takes longer is left behind.</summary>
    public static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(10);

    private readonly IReadOnlyList<IClientRuntime> _runtimes;
    private readonly ILogger<ClientRuntimeHost> _logger;
    // Not disposed: a runtime left behind after the timeout may still hold its token.
    private readonly CancellationTokenSource _stopping = new();
    private Task _running = Task.CompletedTask;
    private int _started;

    public ClientRuntimeHost(IEnumerable<IClientRuntime> runtimes, ILogger<ClientRuntimeHost>? logger = null)
    {
        _runtimes = [.. runtimes];
        _logger = logger ?? NullLogger<ClientRuntimeHost>.Instance;
    }

    /// <summary>Starts every runtime once; later calls do nothing.</summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1)
        {
            return;
        }

        _running = Task.WhenAll(_runtimes.Select(RunAsync));
    }

    /// <summary>
    /// Cancels the runtimes and waits until they have all finished, or until <paramref name="timeout"/> has passed.
    /// A runtime's failure was already logged when it happened, so this never throws for one.
    /// </summary>
    public async Task StopAsync(TimeSpan timeout)
    {
        await _stopping.CancelAsync();
        try
        {
            await _running.WaitAsync(timeout);
        }
        catch (TimeoutException)
        {
            _logger.LogWarning("Client runtimes did not stop within {Timeout}; closing without them", timeout);
        }
    }

    private async Task RunAsync(IClientRuntime runtime)
    {
        var runtimeName = runtime.GetType().Name;
        var cancellationToken = _stopping.Token;
        try
        {
            _logger.LogInformation("Client runtime {Runtime} starting", runtimeName);
            await runtime.StartAsync(cancellationToken);
            _logger.LogInformation("Client runtime {Runtime} finished", runtimeName);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogInformation("Client runtime {Runtime} stopped due to cancellation", runtimeName);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Client runtime {Runtime} stopped unexpectedly", runtimeName);
        }
    }
}
