namespace OctaGrid.Extensions.Models;

/// <summary>
/// The current or last print job of a printer, as part of a <see cref="PrinterTelemetry"/> snapshot. Every value is
/// null when the printer does not report it.
/// </summary>
public record PrintStatus
{
    /// <summary>The name of the file being printed, or last printed.</summary>
    public string? FileName { get; set; }

    /// <summary>How many layers the job has in all.</summary>
    public int? LayersCount { get; set; }

    /// <summary>The layer the printer is on now.</summary>
    public int? CurrentLayer { get; set; }

    /// <summary>How far the job is, from 0 (not started) to 1 (done).</summary>
    public double? Progress { get; set; }

    /// <summary>
    /// The printer's own estimate of the time left in the current job, or null when it gives none (no job, or a
    /// connector that only reports elapsed time).
    /// </summary>
    public TimeSpan? RemainingTime { get; set; }

    /// <summary>
    /// How long the current or last job has been printing, without its pauses; null when the printer does not report
    /// it (some report only the time left, see <see cref="RemainingTime"/>).
    /// </summary>
    public TimeSpan? PrintDuration { get; set; }

    /// <summary>
    /// How long the current or last job has run in all, pauses included; null when the printer does not report it.
    /// </summary>
    public TimeSpan? TotalDuration { get; set; }

    /// <summary>
    /// How much filament the current or last job has pushed through the extruder so far, in millimetres of filament;
    /// null when the printer does not report it.
    /// </summary>
    public double? FilamentUsedMm { get; set; }
}
