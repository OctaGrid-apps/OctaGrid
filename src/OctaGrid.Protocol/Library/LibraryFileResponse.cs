using OctaGrid.Extensions.Models;

namespace OctaGrid.Protocol.Library;

/// <summary>A file in a workspace's library.</summary>
/// <param name="Id">The file.</param>
/// <param name="FolderId">The folder that holds it.</param>
/// <param name="Name">Its name, unique in the folder whatever the letter case.</param>
/// <param name="Format">What it holds.</param>
/// <param name="SizeBytes">Its size in bytes.</param>
/// <param name="AddedAt">When it was added.</param>
/// <param name="Version">Send it back with a change, so a change made to outdated data is refused.</param>
public sealed record LibraryFileResponse(
    Guid Id,
    Guid FolderId,
    string Name,
    LibraryFileFormat Format,
    long SizeBytes,
    DateTimeOffset AddedAt,
    long Version)
{
    /// <summary>The filament types the file was sliced for; null when the file does not say.</summary>
    public string? MaterialType { get; init; }

    /// <summary>The nozzle diameter in millimetres the file was sliced for; null when the file does not say.</summary>
    public double? NozzleDiameter { get; init; }

    /// <summary>The slicer's estimate of the print time, in seconds; null when the file does not say.</summary>
    public double? EstimatedTimeSeconds { get; init; }

    /// <summary>The slicer's estimate of the filament used, in grams; null when the file does not say.</summary>
    public double? FilamentWeightGrams { get; init; }

    /// <summary>The sliced plates; empty when the file lists none. Their thumbnails and problems are not set.</summary>
    public IReadOnlyList<PrintPlate> Plates { get; init; } = [];

    /// <summary>Whether the file has a thumbnail to ask for.</summary>
    public bool HasThumbnail { get; init; }
}
