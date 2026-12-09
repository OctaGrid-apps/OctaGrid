using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace OctaGrid.Application.PrintHistory;

/// <summary>
/// Print jobs whose picture is to be captured, taken one at a time while the backend runs. Apart from the outbox,
/// because a capture reads from the printer (a Bambu 3MF over FTPS) and every event saved after it would wait for it.
/// A capture that fails, or takes longer than <see cref="PrintPictures.AgentTimeout"/>, goes to
/// <see cref="PrintPictureRetries"/>. A restart forgets what is waiting, like the retries.
/// </summary>
public sealed class PrintPictureCaptures
{
    private readonly ILogger<PrintPictureCaptures> _logger;
    private readonly Channel<Guid> _queue = Channel.CreateUnbounded<Guid>(new UnboundedChannelOptions { SingleReader = true });
    private readonly PrintPictureRetries _retries;
    private readonly IServiceScopeFactory _scopes;

    public PrintPictureCaptures(IServiceScopeFactory scopes, PrintPictureRetries retries, ILogger<PrintPictureCaptures>? logger = null)
    {
        _scopes = scopes;
        _retries = retries;
        _logger = logger ?? NullLogger<PrintPictureCaptures>.Instance;
    }

    /// <summary>Queues a job's capture and returns at once.</summary>
    public void Enqueue(Guid printJobId) => _queue.Writer.TryWrite(printJobId);

    /// <summary>Captures what is queued, in order, until cancelled.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var printJobId in _queue.Reader.ReadAllAsync(cancellationToken))
            {
                await CaptureAsync(printJobId, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>Captures what is queued now, and returns. For tests, which do not run the loop.</summary>
    public async Task CapturePendingAsync(CancellationToken cancellationToken)
    {
        while (_queue.Reader.TryRead(out var printJobId))
        {
            await CaptureAsync(printJobId, cancellationToken);
        }
    }

    private async Task CaptureAsync(Guid printJobId, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<PrintPictures>().CaptureAsync(printJobId, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Could not capture the picture of print job {PrintJobId}; it is tried again later", printJobId);
            _retries.Schedule(printJobId);
        }
    }
}
