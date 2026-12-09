namespace OctaGrid.Protocol.PrintHistory;

/// <summary>One print job of a workspace's history.</summary>
/// <param name="Id">The job.</param>
/// <param name="PrinterId">The printer that printed it; null when that printer has been deleted.</param>
/// <param name="PrinterName">The printer's name now; for a deleted printer, the name it had when the job started.</param>
/// <param name="FileName">The file printed, if the printer reported it.</param>
/// <param name="StartedAt">When it started; see <see cref="StartObserved"/>.</param>
/// <param name="EndedAt">When it ended; null while it runs. See <see cref="EndObserved"/>.</param>
/// <param name="Outcome">How it ended; null while it runs.</param>
public sealed record PrintJobResponse(
    Guid Id,
    Guid? PrinterId,
    string PrinterName,
    string? FileName,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    PrintOutcome? Outcome)
{
    /// <summary>
    /// True when the print was seen to start. False when it was first seen already running: <see cref="StartedAt"/> is
    /// then estimated (see <see cref="StartedAtFromElapsed"/>).
    /// </summary>
    public bool StartObserved { get; init; }

    /// <summary>
    /// With <see cref="StartObserved"/> false: true when <see cref="StartedAt"/> was worked out from the printer's elapsed
    /// time, false when it is only when the print was first seen.
    /// </summary>
    public bool StartedAtFromElapsed { get; init; }

    /// <summary>
    /// True when the end was seen; null while the job runs. False when <see cref="EndedAt"/> was worked out from the
    /// printer's figures or is when the printer was next seen.
    /// </summary>
    public bool? EndObserved { get; init; }

    /// <summary>How long it printed, without its pauses; null when that is not known.</summary>
    public TimeSpan? PrintDuration { get; init; }

    /// <summary>How long it was paused, as far as its pauses were seen.</summary>
    public TimeSpan PausedFor { get; init; }

    /// <summary>How far it got, from 0 to 1, as last reported.</summary>
    public double? Progress { get; init; }

    /// <summary>The layer it got to, as last reported.</summary>
    public int? CurrentLayer { get; init; }

    /// <summary>How many layers it had in all.</summary>
    public int? LayersCount { get; init; }

    /// <summary>The filament it used, in millimetres of filament; null when the printer did not measure it.</summary>
    public double? FilamentUsedMm { get; init; }

    /// <summary>Why it failed, as the printer explained it; null when it did not fail or the printer gave no reason.</summary>
    public string? FailureMessage { get; init; }

    /// <summary>
    /// The picture of what it printed, to load by this id when it is shown. Null until it is captured, which happens
    /// shortly after the start, and when the printer had none or it could not be captured while the job ran. Jobs that
    /// printed the same picture share one id.
    /// </summary>
    public Guid? PictureId { get; init; }

    /// <summary>
    /// The printed file's name on the printer, once its details were read; it can differ from <see cref="FileName"/>,
    /// which is what the printer reported, such as a Bambu project name without its extension.
    /// </summary>
    public string? PrinterFileName { get; init; }

    /// <summary>The filament types the file was sliced for, for example "PLA, PETG"; null until its details are read.</summary>
    public string? MaterialType { get; init; }

    /// <summary>The filaments' colours as six upper-case hex digits (RRGGBB); empty when not known.</summary>
    public IReadOnlyList<string> Colors { get; init; } = [];

    /// <summary>How long the slicer expected it to print.</summary>
    public TimeSpan? PlannedDuration { get; init; }

    /// <summary>How much filament the slicer expected it to use, in grams.</summary>
    public double? PlannedFilamentGrams { get; init; }

    /// <summary>
    /// The filament it used, in grams; null while it runs, or when nothing to work it out from is known. See
    /// <see cref="FilamentUsedEstimated"/>.
    /// </summary>
    public double? FilamentUsedGrams { get; init; }

    /// <summary>
    /// Null when <see cref="FilamentUsedGrams"/> is. False when it comes from the length the printer measured; true when
    /// it is estimated as the planned weight times how far the print got, so show it as an estimate.
    /// </summary>
    public bool? FilamentUsedEstimated { get; init; }

    /// <summary>Whether OctaGrid started the print; when false, the start values below are not known.</summary>
    public bool StartedByOctaGrid { get; init; }

    /// <summary>The plate OctaGrid started, when the start named one.</summary>
    public int? StartedPlate { get; init; }

    /// <summary>The start options chosen when OctaGrid started the print, by key; empty otherwise.</summary>
    public IReadOnlyDictionary<string, string> StartOptions { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// The library file the printed file was sent from; null when it was not, when the printer's file was found to be
    /// another since, or when the library file was deleted.
    /// </summary>
    public Guid? LibraryFileId { get; init; }

    /// <summary>The library file's SHA-256 (lower-case hex) as it was sent; kept after the library file is deleted.</summary>
    public string? LibraryFileSha256 { get; init; }
}
