using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Application.Library;

/// <summary>Which stored item of a library file is meant.</summary>
public enum LibraryItem
{
    Content,
    Thumbnail,
}

/// <summary>Where an item is stored. Made of ids only, so a user's file name never becomes part of a path.</summary>
public readonly record struct LibraryFileKey(Guid WorkspaceId, Guid FileId, LibraryItem Item = LibraryItem.Content);

/// <summary>
/// Keeps the content of library files outside the database. The host chooses the implementation. Failures to reach or
/// write the storage are <see cref="StorageUnavailableException"/>.
/// </summary>
public interface ILibraryFileStore
{
    /// <summary>
    /// Receives content into a temporary place, measuring and hashing it. Nothing is stored until
    /// <see cref="CommitAsync"/>; disposing the result without it removes the content.
    /// </summary>
    /// <exception cref="ValidationException">The content is larger than <paramref name="maxBytes"/>, or cannot be read.</exception>
    /// <exception cref="StorageUnavailableException">The storage could not receive the content.</exception>
    Task<StagedFile> StageAsync(Stream content, long maxBytes, CancellationToken cancellationToken);

    /// <summary>Keeps staged content under <paramref name="key"/>.</summary>
    Task CommitAsync(StagedFile staged, LibraryFileKey key, CancellationToken cancellationToken);

    /// <exception cref="NotFoundException">Nothing is stored under the key.</exception>
    Task<Stream> OpenReadAsync(LibraryFileKey key, CancellationToken cancellationToken);

    /// <summary>Removes what is stored under the key. Nothing there is not a failure.</summary>
    Task DeleteAsync(LibraryFileKey key, CancellationToken cancellationToken);
}
