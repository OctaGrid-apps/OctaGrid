namespace OctaGrid.Data.Models;

/// <summary>
/// What a print job's file says about the print, as its agent read it. The values come from a file that may be
/// anyone's: <see cref="PrintJob.RecordFileDetails"/> keeps only those within bounds.
/// </summary>
/// <param name="FileName">The file's name on the printer.</param>
/// <param name="FileSize">The file's size in bytes.</param>
/// <param name="ModifiedAt">When the file was last written.</param>
/// <param name="PlannedDuration">How long the slicer expects the print to take.</param>
/// <param name="PlannedFilamentGrams">How much filament the slicer expects the print to use, in grams.</param>
/// <param name="PlannedFilamentMm">The same in millimetres of filament.</param>
/// <param name="MaterialType">The filament types, for example "PLA, PETG".</param>
/// <param name="Colors">The filaments' colours as six hex digits (RRGGBB).</param>
public sealed record PrintFileDetails(
    string FileName,
    long FileSize,
    DateTimeOffset? ModifiedAt,
    TimeSpan? PlannedDuration,
    double? PlannedFilamentGrams,
    double? PlannedFilamentMm,
    string? MaterialType,
    IReadOnlyList<string> Colors);
