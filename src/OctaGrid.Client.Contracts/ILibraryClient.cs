using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Library;

namespace OctaGrid.Client.Contracts;

/// <summary>The file library of a workspace.</summary>
public interface ILibraryClient
{
    /// <summary>False when whoever hosts the backend turned the library off.</summary>
    Task<bool> IsAvailableAsync(CancellationToken cancellationToken);

    /// <summary>Every folder and file.</summary>
    Task<LibraryResponse> GetLibraryAsync(Guid workspaceId, CancellationToken cancellationToken);

    /// <summary>Adds a file from a stream the caller opened. A name already in use in the folder gets a number.</summary>
    Task<LibraryFileResponse> AddFileAsync(Guid folderId, Stream content, string fileName, CancellationToken cancellationToken);

    Task<LibraryFileResponse> RenameFileAsync(Guid fileId, string name, long version, CancellationToken cancellationToken);

    Task<LibraryFileResponse> MoveFileAsync(Guid fileId, Guid folderId, long version, CancellationToken cancellationToken);

    Task DeleteFileAsync(Guid fileId, CancellationToken cancellationToken);

    /// <summary>The file's content. The caller disposes the stream.</summary>
    Task<Stream> OpenFileAsync(Guid fileId, CancellationToken cancellationToken);

    /// <returns>Null when the file has no thumbnail.</returns>
    Task<PrintThumbnail?> GetThumbnailAsync(Guid fileId, CancellationToken cancellationToken);

    /// <summary>
    /// Stores a file on a printer. It does not start a print. The printer has to belong to the file's workspace and
    /// its connector has to take the file's format.
    /// </summary>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.ValidationException">The printer cannot receive the file.</exception>
    /// <exception cref="OctaGrid.Extensions.Models.Exceptions.FileExistsException">
    /// The printer has a file of this name and <paramref name="overwrite"/> is false. The printer's file is unchanged.
    /// </exception>
    Task SendToPrinterAsync(Guid fileId, Guid printerId, bool overwrite, CancellationToken cancellationToken);

    Task<LibraryFolderResponse> CreateFolderAsync(Guid parentFolderId, string name, CancellationToken cancellationToken);

    Task RenameFolderAsync(Guid folderId, string name, CancellationToken cancellationToken);

    Task MoveFolderAsync(Guid folderId, Guid parentFolderId, CancellationToken cancellationToken);

    /// <summary>Deletes the folder with everything in it.</summary>
    Task DeleteFolderAsync(Guid folderId, CancellationToken cancellationToken);
}
