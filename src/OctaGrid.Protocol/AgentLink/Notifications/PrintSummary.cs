namespace OctaGrid.Protocol.AgentLink.Notifications;

/// <summary>
/// What a printer reported about its current or last print at the moment its state changed, sent with
/// <see cref="PrinterStateChanged"/> so the backend can keep it with the print job. Every value is null when the
/// printer does not report it.
/// </summary>
public sealed record PrintSummary
{
    /// <summary>The longest <see cref="FailureMessage"/> sent; a longer reason is cut to this length.</summary>
    public const int MaxFailureMessageLength = 500;

    /// <summary>How long the print has been printing, without its pauses.</summary>
    public TimeSpan? PrintDuration { get; init; }

    /// <summary>How long the print has run in all, pauses included.</summary>
    public TimeSpan? TotalDuration { get; init; }

    /// <summary>How far the print is, from 0 (not started) to 1 (done).</summary>
    public double? Progress { get; init; }

    /// <summary>The layer the printer is on.</summary>
    public int? CurrentLayer { get; init; }

    /// <summary>How many layers the print has in all.</summary>
    public int? LayersCount { get; init; }

    /// <summary>How much filament the print has used so far, in millimetres of filament.</summary>
    public double? FilamentUsedMm { get; init; }

    /// <summary>
    /// Why the print failed, as the printer explained it, at most <see cref="MaxFailureMessageLength"/> characters;
    /// null unless the printer is in a failed or error state and gave a reason.
    /// </summary>
    public string? FailureMessage { get; init; }
}
