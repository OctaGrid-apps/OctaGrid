namespace OctaGrid.Extensions.Models;

public record PrintStatus
{
    public string? FileName { get; set; }
    public int? LayersCount { get; set; }
    public int? CurrentLayer { get; set; }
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
}
