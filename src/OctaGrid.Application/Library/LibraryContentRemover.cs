using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Application.Events;
using OctaGrid.Data.Events;

namespace OctaGrid.Application.Library;

/// <summary>
/// Deletes the content of a removed library file, after the removal was saved. Deleting what is already gone is not a
/// failure. Content that cannot be deleted now is handed to <see cref="LibraryContentRetries"/> instead of failing the
/// event: a failing delivery would hold up every event saved after it.
/// </summary>
public sealed class LibraryContentRemover : IDomainEventHandler
{
    private readonly ILogger<LibraryContentRemover> _logger;
    private readonly LibraryContentRetries _retries;
    private readonly ILibraryFileStore _store;

    public LibraryContentRemover(ILibraryFileStore store, LibraryContentRetries retries, ILogger<LibraryContentRemover>? logger = null)
    {
        _store = store;
        _retries = retries;
        _logger = logger ?? NullLogger<LibraryContentRemover>.Instance;
    }

    public async Task HandleAsync(DomainEvent domainEvent, CancellationToken cancellationToken)
    {
        if (domainEvent is not LibraryFileDeleted deleted)
        {
            return;
        }

        await DeleteAsync(new LibraryFileKey(deleted.WorkspaceId, deleted.FileId), cancellationToken);
        await DeleteAsync(new LibraryFileKey(deleted.WorkspaceId, deleted.FileId, LibraryItem.Thumbnail), cancellationToken);
    }

    private async Task DeleteAsync(LibraryFileKey key, CancellationToken cancellationToken)
    {
        try
        {
            await _store.DeleteAsync(key, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Could not delete the {Item} of library file {FileId}; it is tried again later", key.Item, key.FileId);
            _retries.Schedule(key);
        }
    }
}
