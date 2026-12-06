using OctaGrid.Data.Events;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Data.Models;

/// <summary>
/// A file a workspace keeps. An aggregate of its own: it refers to its workspace, folder and the user who added it by
/// id. Its content is not in the database.
/// </summary>
public sealed class LibraryFile : Entity
{
    // For EF.
    private LibraryFile()
    {
    }

    public Guid WorkspaceId { get; private set; }
    public Guid FolderId { get; private set; }
    public Guid AddedByUserId { get; private set; }
    public string Name { get; private set; } = string.Empty;

    /// <summary>The name as compared: unique in a folder whatever the letter case, on every database provider.</summary>
    public string NormalizedName { get; private set; } = string.Empty;

    public LibraryFileKind Kind { get; private set; }
    public long SizeBytes { get; private set; }
    public string Sha256 { get; private set; } = string.Empty;
    public string? MaterialType { get; private set; }
    public double? NozzleDiameter { get; private set; }
    public double? EstimatedTimeSeconds { get; private set; }
    public double? FilamentWeightGrams { get; private set; }
    public IReadOnlyList<PrintPlate> Plates { get; private set; } = [];

    /// <summary>The content type of the stored thumbnail; null when the file has none.</summary>
    public string? ThumbnailContentType { get; private set; }

    public static string Normalize(string name) => name.ToUpperInvariant();

    /// <param name="id">Chosen by the caller, because the content is stored under it before the row is saved.</param>
    public static LibraryFile Create(
        Guid id,
        Guid workspaceId,
        Guid folderId,
        Guid addedByUserId,
        string name,
        LibraryFileKind kind,
        long sizeBytes,
        string sha256,
        LibraryDetails details,
        string? thumbnailContentType)
    {
        ArgumentNullException.ThrowIfNull(details);

        var file = new LibraryFile
        {
            Id = id,
            WorkspaceId = workspaceId,
            FolderId = folderId,
            AddedByUserId = addedByUserId,
            Name = name,
            NormalizedName = Normalize(name),
            Kind = kind,
            SizeBytes = sizeBytes,
            Sha256 = sha256,
            MaterialType = details.MaterialType,
            NozzleDiameter = details.NozzleDiameter,
            EstimatedTimeSeconds = details.EstimatedTimeSeconds,
            FilamentWeightGrams = details.FilamentWeightGrams,
            Plates = [.. details.Plates],
            ThumbnailContentType = thumbnailContentType,
        };
        file.Raise(new LibraryFileAdded(id, workspaceId));
        return file;
    }

    public void Rename(string name) => Place(FolderId, name);

    /// <summary>Moves the file, under the name it is to have there.</summary>
    public void Place(Guid folderId, string name)
    {
        if (folderId == FolderId && string.Equals(name, Name, StringComparison.Ordinal))
        {
            return;
        }

        FolderId = folderId;
        Name = name;
        NormalizedName = Normalize(name);
        Raise(new LibraryFileChanged(Id, WorkspaceId));
    }

    /// <summary>Records that the file is being removed, so its content is deleted after the save.</summary>
    public void MarkRemoved() => Raise(new LibraryFileDeleted(Id, WorkspaceId));
}
