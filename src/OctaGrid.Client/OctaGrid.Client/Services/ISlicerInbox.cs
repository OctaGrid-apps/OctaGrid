using OctaGrid.Protocol.Library;

namespace OctaGrid.Client.Services;

/// <summary>
/// The files slicers uploaded that wait for the user to decide where they go. They are kept on this computer, also
/// across restarts, until the user adds, sends or discards them.
/// </summary>
public interface ISlicerInbox
{
    /// <summary>Raised on any thread when <see cref="Files"/> changed.</summary>
    event EventHandler? Changed;

    /// <summary>Raised on any thread when a slicer uploaded a file, after <see cref="Changed"/>.</summary>
    event EventHandler<SlicerFile>? Received;

    /// <summary>The waiting files, oldest first.</summary>
    IReadOnlyList<SlicerFile> Files { get; }

    /// <summary>The file's content, seekable. The caller disposes the stream.</summary>
    Stream OpenRead(Guid id);

    /// <summary>Remembers the library file made from a waiting file, so trying again does not add it twice.</summary>
    Task SetLibraryFileAsync(Guid id, Guid libraryFileId, CancellationToken cancellationToken);

    /// <summary>Deletes a waiting file. Does nothing when it is gone already.</summary>
    Task RemoveAsync(Guid id, CancellationToken cancellationToken);
}

/// <summary>A file a slicer uploaded.</summary>
public sealed record SlicerFile(Guid Id, string Name, long SizeBytes, DateTimeOffset ReceivedAt, LibraryFileFormat Format)
{
    /// <summary>The user chose "upload and print" in the slicer. Only a hint: nothing prints without a confirmation here.</summary>
    public bool PrintRequested { get; init; }

    /// <summary>The library file already made from it; null when there is none.</summary>
    public Guid? LibraryFileId { get; init; }

    public string? MaterialType { get; init; }

    public double? NozzleDiameter { get; init; }

    public double? EstimatedTimeSeconds { get; init; }

    public double? FilamentWeightGrams { get; init; }

    public byte[]? Thumbnail { get; init; }
}
