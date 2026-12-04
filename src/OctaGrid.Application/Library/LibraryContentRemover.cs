using OctaGrid.Application.Events;
using OctaGrid.Data.Events;

namespace OctaGrid.Application.Library;

/// <summary>
/// Deletes the content of a removed library file, after the removal was saved. Delivery is repeated until it succeeds,
/// and deleting what is already gone is not a failure.
/// </summary>
public sealed class LibraryContentRemover : IDomainEventHandler
{
    private readonly ILibraryFileStore _store;

    public LibraryContentRemover(ILibraryFileStore store)
    {
        _store = store;
    }

    public async Task HandleAsync(DomainEvent domainEvent, CancellationToken cancellationToken)
    {
        if (domainEvent is not LibraryFileDeleted deleted)
        {
            return;
        }

        await _store.DeleteAsync(new LibraryFileKey(deleted.WorkspaceId, deleted.FileId), cancellationToken);
        await _store.DeleteAsync(new LibraryFileKey(deleted.WorkspaceId, deleted.FileId, LibraryItem.Thumbnail), cancellationToken);
    }
}
