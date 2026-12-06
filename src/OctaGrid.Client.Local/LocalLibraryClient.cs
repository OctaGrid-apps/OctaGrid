using OctaGrid.Application.Services;
using OctaGrid.Client.Contracts;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Library;

namespace OctaGrid.Client.Local;

/// <summary>What the UI asks of the file library, handed to <see cref="LibraryService"/> as the local user.</summary>
internal sealed class LocalLibraryClient : ILibraryClient
{
    private readonly LocalCalls _calls;

    public LocalLibraryClient(LocalCalls calls)
    {
        _calls = calls;
    }

    public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(true);

    public Task<LibraryResponse> GetLibraryAsync(Guid workspaceId, CancellationToken cancellationToken) =>
        _calls.Run<LibraryService, LibraryResponse>((library, userId) => library.GetLibrary(userId, workspaceId, cancellationToken), cancellationToken);

    // Off the caller's thread: copying, hashing and reading a large file would otherwise stall the UI.
    public Task<LibraryFileResponse> AddFileAsync(Guid folderId, Stream content, string fileName, CancellationToken cancellationToken) =>
        Task.Run(
            () => _calls.Run<LibraryService, LibraryFileResponse>(
                (library, userId) => library.AddFile(userId, folderId, content, fileName, cancellationToken), cancellationToken),
            cancellationToken);

    public Task<LibraryFileResponse> RenameFileAsync(Guid fileId, string name, long version, CancellationToken cancellationToken) =>
        _calls.Run<LibraryService, LibraryFileResponse>((library, userId) => library.RenameFile(userId, fileId, name, version, cancellationToken), cancellationToken);

    public Task<LibraryFileResponse> MoveFileAsync(Guid fileId, Guid folderId, long version, CancellationToken cancellationToken) =>
        _calls.Run<LibraryService, LibraryFileResponse>((library, userId) => library.MoveFile(userId, fileId, folderId, version, cancellationToken), cancellationToken);

    public Task DeleteFileAsync(Guid fileId, CancellationToken cancellationToken) =>
        _calls.Run<LibraryService>((library, userId) => library.DeleteFile(userId, fileId, cancellationToken), cancellationToken);

    public Task<Stream> OpenFileAsync(Guid fileId, CancellationToken cancellationToken) =>
        _calls.Run<LibraryService, Stream>((library, userId) => library.OpenFile(userId, fileId, cancellationToken), cancellationToken);

    public Task<PrintThumbnail?> GetThumbnailAsync(Guid fileId, CancellationToken cancellationToken) =>
        _calls.Run<LibraryService, PrintThumbnail?>((library, userId) => library.GetThumbnail(userId, fileId, cancellationToken), cancellationToken);

    public Task SendToPrinterAsync(Guid fileId, Guid printerId, CancellationToken cancellationToken) =>
        _calls.Run<LibraryService, string>((library, userId) => library.Send(userId, fileId, printerId, cancellationToken), cancellationToken);

    public Task<LibraryFolderResponse> CreateFolderAsync(Guid parentFolderId, string name, CancellationToken cancellationToken) =>
        _calls.Run<LibraryService, LibraryFolderResponse>((library, userId) => library.CreateFolder(userId, parentFolderId, name, cancellationToken), cancellationToken);

    public Task RenameFolderAsync(Guid folderId, string name, CancellationToken cancellationToken) =>
        _calls.Run<LibraryService>((library, userId) => library.RenameFolder(userId, folderId, name, cancellationToken), cancellationToken);

    public Task MoveFolderAsync(Guid folderId, Guid parentFolderId, CancellationToken cancellationToken) =>
        _calls.Run<LibraryService>((library, userId) => library.MoveFolder(userId, folderId, parentFolderId, cancellationToken), cancellationToken);

    public Task DeleteFolderAsync(Guid folderId, CancellationToken cancellationToken) =>
        _calls.Run<LibraryService>((library, userId) => library.DeleteFolder(userId, folderId, cancellationToken), cancellationToken);
}
