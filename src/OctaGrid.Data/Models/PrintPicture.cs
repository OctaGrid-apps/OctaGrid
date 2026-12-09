using OctaGrid.Data.Events;

namespace OctaGrid.Data.Models;

/// <summary>
/// A picture of what a print job printed, kept for the history at a small size. An aggregate of its own: jobs refer to
/// it by id, and jobs whose source picture had the same bytes share it. Its image is not in the database.
/// </summary>
public sealed class PrintPicture : Entity
{
    /// <summary>The length of <see cref="SourceSha256"/>: SHA-256 as lowercase hex.</summary>
    public const int Sha256Length = 64;

    // For EF.
    private PrintPicture()
    {
    }

    public Guid WorkspaceId { get; private set; }

    /// <summary>
    /// The hash of the picture as the printer gave it, before it was scaled down: re-encoding the same source may give
    /// other bytes after an encoder update, so the stored image cannot be the key.
    /// </summary>
    public string SourceSha256 { get; private set; } = string.Empty;

    public string ContentType { get; private set; } = string.Empty;

    public int Width { get; private set; }

    public int Height { get; private set; }

    public long SizeBytes { get; private set; }

    /// <summary>
    /// When a print job last took the picture. Retention removes only pictures not taken since its cutoff, and taking
    /// one rotates its <see cref="Entity.Version"/>, so a removal that read it before it was taken conflicts.
    /// </summary>
    public DateTimeOffset LastTakenAt { get; private set; }

    /// <summary>Records that a print job takes the picture; saved before the job shows it.</summary>
    public void Take(DateTimeOffset at) => LastTakenAt = at;

    /// <summary>Records that the picture is removed, so its image is deleted once the removal is saved.</summary>
    public void MarkRemoved() => Raise(new PrintPictureDeleted(Id, WorkspaceId));

    /// <param name="id">Chosen by the caller, because the image is stored under it before the row is saved.</param>
    /// <param name="takenAt">When the print job it is made for takes it.</param>
    public static PrintPicture Create(
        Guid id, Guid workspaceId, string sourceSha256, string contentType, int width, int height, long sizeBytes, DateTimeOffset takenAt)
    {
        if (sourceSha256.Length != Sha256Length)
        {
            throw new ArgumentException("A SHA-256 in hex is 64 characters long.", nameof(sourceSha256));
        }

        return new PrintPicture
        {
            Id = id,
            WorkspaceId = workspaceId,
            SourceSha256 = sourceSha256,
            ContentType = contentType,
            Width = width,
            Height = height,
            SizeBytes = sizeBytes,
            LastTakenAt = takenAt,
        };
    }
}
