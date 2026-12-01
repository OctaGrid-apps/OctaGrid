namespace OctaGrid.Extensions.Models;

public record PrintStatus
{
    public string? FileName { get; set; }
    public int? LayersCount { get; set; }
    public int? CurrentLayer { get; set; }
    public double? Progress { get; set; }

    // The slicer's predicted total duration for this file (server.files.metadata's
    // "estimated_time"), fetched on demand — not pushed by notify_status_update. Distinct from
    // TotalDuration, which is the actual elapsed duration reported by print_stats.
    public TimeOnly? EstimatedPrintTime { get; set; }

    /// <summary>
    /// The printer's own estimate of the time left in the current job, or null when it gives none (no job, or a
    /// connector that only reports elapsed time).
    /// </summary>
    /// <remarks>
    /// A <see cref="TimeSpan"/>, not a <see cref="TimeOnly"/> like <see cref="EstimatedPrintTime"/>, because a job can
    /// run longer than a day.
    /// </remarks>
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
}
