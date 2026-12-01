namespace OctaGrid.Extensions.Models;

public record PrintStatus
{
    public string? FileName { get; set; }
    public TimeOnly PrintTime { get; set; }
    public TimeOnly PrintTimeTotal { get; set; }
    public int? LayersCount { get; set; }
    public int? CurrentLayer { get; set; }
    public double? Progress { get; set; }

    // The slicer's predicted total duration for this file (server.files.metadata's
    // "estimated_time"), fetched on demand — not pushed by notify_status_update. Distinct from
    // PrintTimeTotal, which is the actual elapsed duration reported by print_stats.
    public TimeOnly? EstimatedPrintTime { get; set; }

    /// <summary>
    /// The printer's own estimate of the time left in the current job, or null when it gives none (no job, or a
    /// connector that only reports elapsed time).
    /// </summary>
    /// <remarks>
    /// A <see cref="TimeSpan"/>, not a <see cref="TimeOnly"/> like the times above, because a job can run longer than a day.
    /// </remarks>
    public TimeSpan? RemainingTime { get; set; }
}
