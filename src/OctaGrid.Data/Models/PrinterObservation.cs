using OctaGrid.Extensions.Models;

namespace OctaGrid.Data.Models;

/// <summary>
/// What an agent saw of a printer when its state changed, as <see cref="PrintJob.Follow"/> uses it. Every value about
/// the print is null when the printer did not report it.
/// </summary>
/// <param name="State">The state the printer is in now.</param>
/// <param name="At">When the agent saw it.</param>
public sealed record PrinterObservation(UniversalPrinterState State, DateTimeOffset At)
{
    /// <summary>
    /// The state the agent saw before, or null when changes before this one may be missing: the agent just started, just
    /// got the printer, or connected again.
    /// </summary>
    public UniversalPrinterState? Previous { get; init; }

    /// <summary>
    /// Whether a newer state of the printer is known, as when an agent that connects again sends what it saw earlier. It
    /// can still tell of a print's start or end that was missed, but not how a running print stands now.
    /// </summary>
    public bool IsOutdated { get; init; }

    /// <summary>The file the printer reported as its current or last print.</summary>
    public string? FileName { get; init; }

    /// <summary>How long the print has been printing, without its pauses.</summary>
    public TimeSpan? PrintDuration { get; init; }

    /// <summary>How long the print has run in all, pauses included.</summary>
    public TimeSpan? TotalDuration { get; init; }

    /// <summary>How far the print is, from 0 to 1.</summary>
    public double? Progress { get; init; }

    /// <summary>The layer the printer is on.</summary>
    public int? CurrentLayer { get; init; }

    /// <summary>How many layers the print has in all.</summary>
    public int? LayersCount { get; init; }

    /// <summary>How much filament the print has used so far, in millimetres of filament.</summary>
    public double? FilamentUsedMm { get; init; }

    /// <summary>Why the print failed, as the printer explained it.</summary>
    public string? FailureMessage { get; init; }

    /// <summary>
    /// True when changes just before this may be missing: there is no <see cref="Previous"/> state, or it was offline or
    /// still connecting. A print may have started or ended in that time without the backend knowing.
    /// </summary>
    public bool FollowsGap => Previous is null or UniversalPrinterState.Offline or UniversalPrinterState.Connecting;
}
