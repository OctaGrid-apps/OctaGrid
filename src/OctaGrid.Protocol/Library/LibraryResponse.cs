namespace OctaGrid.Protocol.Library;

/// <summary>A workspace's whole library.</summary>
/// <param name="RootFolderId">The top folder, which cannot be renamed, moved or deleted.</param>
/// <param name="Folders">Every folder, the top one included.</param>
/// <param name="Files">Every file.</param>
/// <param name="TotalBytes">The size of all files together.</param>
public sealed record LibraryResponse(
    Guid RootFolderId,
    IReadOnlyList<LibraryFolderResponse> Folders,
    IReadOnlyList<LibraryFileResponse> Files,
    long TotalBytes);
