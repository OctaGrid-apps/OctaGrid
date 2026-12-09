namespace OctaGrid.Data.Models;

/// <summary>
/// A library file sent to a printer, under the name it has there, so a print later started from that name is known to
/// come from the library. An aggregate of its own; the next send of a file with the same name to the same printer
/// replaces it. Whether the printer's file is still this copy is checked on the job, by its size.
/// </summary>
public sealed class LibraryFileCopy : Entity
{
    // For EF.
    private LibraryFileCopy()
    {
    }

    public Guid WorkspaceId { get; private set; }

    public Guid PrinterId { get; private set; }

    /// <summary>The file's name on the printer.</summary>
    public string FileName { get; private set; } = string.Empty;

    public Guid LibraryFileId { get; private set; }

    public string Sha256 { get; private set; } = string.Empty;

    /// <summary>
    /// The size of the printer's file just after the send, as the printer listed it; the library file's size when the
    /// listing did not show it. A printer may rewrite a file it receives, so the two can differ.
    /// </summary>
    public long SizeBytes { get; private set; }

    public DateTimeOffset SentAt { get; private set; }

    /// <summary>Records that <paramref name="file"/> was sent to a printer as <paramref name="fileName"/>.</summary>
    /// <param name="storedSize">The size the printer lists for the file after the send, when known.</param>
    public static LibraryFileCopy Record(LibraryFile file, Guid printerId, string fileName, long? storedSize, DateTimeOffset sentAt)
    {
        var copy = new LibraryFileCopy
        {
            Id = Guid.NewGuid(),
            WorkspaceId = file.WorkspaceId,
            PrinterId = printerId,
            FileName = fileName,
        };
        copy.Replace(file, storedSize, sentAt);
        return copy;
    }

    /// <summary>Records that <paramref name="file"/> was sent again under the same name, replacing what was there.</summary>
    /// <param name="storedSize">The size the printer lists for the file after the send, when known.</param>
    public void Replace(LibraryFile file, long? storedSize, DateTimeOffset sentAt)
    {
        LibraryFileId = file.Id;
        Sha256 = file.Sha256;
        SizeBytes = storedSize is >= 0 ? storedSize.Value : file.SizeBytes;
        SentAt = sentAt;
    }
}
