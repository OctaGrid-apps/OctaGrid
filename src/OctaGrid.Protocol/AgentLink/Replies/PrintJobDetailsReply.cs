namespace OctaGrid.Protocol.AgentLink.Replies;

/// <summary>The answer to <see cref="Requests.GetPrintJobDetailsRequest"/>.</summary>
/// <param name="Details">What the file says; null when the printer has no such file.</param>
public sealed record PrintJobDetailsReply(PrintJobDetails? Details) : AgentReply;

/// <summary>
/// What a print job's file says about the print, as its slicer recorded it, and the file as it is on the printer. Every
/// value is null when the file does not record it. The values come from a file that may be anyone's, so the receiver
/// checks them before keeping them.
/// </summary>
/// <param name="FileName">The file's name on the printer.</param>
/// <param name="FileSize">The file's size in bytes.</param>
/// <param name="ModifiedAt">When the file was last written.</param>
public sealed record PrintJobDetails(string FileName, long FileSize, DateTimeOffset? ModifiedAt)
{
    /// <summary>How long the slicer expects the print to take, in seconds.</summary>
    public double? EstimatedTimeSeconds { get; init; }

    /// <summary>How much filament the slicer expects the print to use, in grams.</summary>
    public double? FilamentWeightGrams { get; init; }

    /// <summary>How much filament the slicer expects the print to use, in millimetres of filament.</summary>
    public double? FilamentLengthMm { get; init; }

    /// <summary>The filament types, for example "PLA, PETG".</summary>
    public string? MaterialType { get; init; }

    /// <summary>The colours of the filaments, each as six hex digits (RRGGBB); empty when not known.</summary>
    public IReadOnlyList<string> Colors { get; init; } = [];
}
