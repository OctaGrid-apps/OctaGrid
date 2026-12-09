using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Application.Events;
using OctaGrid.Data.Events;

namespace OctaGrid.Application.PrintHistory;

/// <summary>
/// Deletes the image of a removed print picture, after the removal was saved. An image that cannot be deleted now is
/// handed to <see cref="PrintPictureRemovalRetries"/> instead of failing the event: a failing delivery would hold up
/// every event saved after it.
/// </summary>
public sealed class PrintPictureRemover : IDomainEventHandler
{
    private readonly ILogger<PrintPictureRemover> _logger;
    private readonly PrintPictureRemovalRetries _retries;
    private readonly IPrintPictureStore _store;

    public PrintPictureRemover(IPrintPictureStore store, PrintPictureRemovalRetries retries, ILogger<PrintPictureRemover>? logger = null)
    {
        _store = store;
        _retries = retries;
        _logger = logger ?? NullLogger<PrintPictureRemover>.Instance;
    }

    public async Task HandleAsync(DomainEvent domainEvent, CancellationToken cancellationToken)
    {
        if (domainEvent is not PrintPictureDeleted deleted)
        {
            return;
        }

        try
        {
            await _store.DeleteAsync(deleted.WorkspaceId, deleted.PictureId, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Could not delete the image of print picture {PictureId}; it is tried again later", deleted.PictureId);
            _retries.Schedule(new PrintPictureKey(deleted.WorkspaceId, deleted.PictureId));
        }
    }
}
