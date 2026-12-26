using OctaGrid.Client.Contracts;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Library;

namespace OctaGrid.Client.DesignTime;

/// <summary>A sample library for the designer and for tests. It does not keep what is changed.</summary>
internal sealed class DesignLibraryClient : ILibraryClient
{
    private static readonly Guid RootId = Guid.NewGuid();
    private static readonly Guid PartsId = Guid.NewGuid();

    private static readonly LibraryResponse Library = new(
        RootId,
        [new LibraryFolderResponse(RootId, null, string.Empty), new LibraryFolderResponse(PartsId, RootId, "Voron parts")],
        [
            new LibraryFileResponse(Guid.NewGuid(), RootId, "benchy.gcode.3mf", LibraryFileFormat.SlicedThreeMf, 4_400_000, DateTimeOffset.UtcNow, 1)
            {
                MaterialType = "PLA",
                NozzleDiameter = 0.4,
                EstimatedTimeSeconds = 5400,
                FilamentWeightGrams = 12.5,
            },
            new LibraryFileResponse(Guid.NewGuid(), RootId, "bracket.3mf", LibraryFileFormat.ProjectThreeMf, 820_000, DateTimeOffset.UtcNow, 1),
        ],
        5_220_000);

    public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(true);

    public Task<LibraryResponse> GetLibraryAsync(Guid workspaceId, CancellationToken cancellationToken) => Task.FromResult(Library);

    public Task<LibraryFileResponse> AddFileAsync(Guid folderId, Stream content, string fileName, CancellationToken cancellationToken) =>
        Task.FromResult(new LibraryFileResponse(Guid.NewGuid(), folderId, fileName, LibraryFileFormat.Gcode, 0, DateTimeOffset.UtcNow, 1));

    public Task<LibraryFileResponse> RenameFileAsync(Guid fileId, string name, long version, CancellationToken cancellationToken) =>
        Task.FromResult(Library.Files[0] with { Id = fileId, Name = name });

    public Task<LibraryFileResponse> MoveFileAsync(Guid fileId, Guid folderId, long version, CancellationToken cancellationToken) =>
        Task.FromResult(Library.Files[0] with { Id = fileId, FolderId = folderId });

    public Task DeleteFileAsync(Guid fileId, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<Stream> OpenFileAsync(Guid fileId, CancellationToken cancellationToken) => Task.FromResult<Stream>(new MemoryStream());

    public Task<PrintThumbnail?> GetThumbnailAsync(Guid fileId, CancellationToken cancellationToken) => Task.FromResult<PrintThumbnail?>(null);

    public Task SendToPrinterAsync(Guid fileId, Guid printerId, bool overwrite, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<LibraryFolderResponse> CreateFolderAsync(Guid parentFolderId, string name, CancellationToken cancellationToken) =>
        Task.FromResult(new LibraryFolderResponse(Guid.NewGuid(), parentFolderId, name));

    public Task RenameFolderAsync(Guid folderId, string name, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task MoveFolderAsync(Guid folderId, Guid parentFolderId, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task DeleteFolderAsync(Guid folderId, CancellationToken cancellationToken) => Task.CompletedTask;
}
