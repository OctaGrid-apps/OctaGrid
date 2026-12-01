using System.Text.Json.Serialization;

namespace OctaGrid.Extensions.Models;

public record PrintStatus
{
    public string? FileName { get; set; }

    /// <summary>
    /// The time of day <see cref="PrintDuration"/> would show on a clock: the elapsed print time, wrapped past a day,
    /// and midnight when the printer reports none.
    /// </summary>
    /// <remarks>
    /// Setting it sets <see cref="PrintDuration"/>, so a connector built against it keeps reporting its elapsed time.
    /// Not sent on the wire: <see cref="PrintDuration"/> carries the value.
    /// </remarks>
    [Obsolete("A TimeOnly cannot hold a day or more. Use PrintDuration.")]
    [JsonIgnore]
    public TimeOnly PrintTime
    {
        get => ToTimeOfDay(PrintDuration);
        set => PrintDuration = value.ToTimeSpan();
    }

    /// <summary>
    /// The time of day <see cref="TotalDuration"/> would show on a clock: the elapsed total time, wrapped past a day,
    /// and midnight when the printer reports none.
    /// </summary>
    /// <remarks>
    /// Setting it sets <see cref="TotalDuration"/>, so a connector built against it keeps reporting its elapsed time.
    /// Not sent on the wire: <see cref="TotalDuration"/> carries the value.
    /// </remarks>
    [Obsolete("A TimeOnly cannot hold a day or more. Use TotalDuration.")]
    [JsonIgnore]
    public TimeOnly PrintTimeTotal
    {
        get => ToTimeOfDay(TotalDuration);
        set => TotalDuration = value.ToTimeSpan();
    }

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
    /// <remarks>Replaces <see cref="PrintTime"/>, which cannot hold a day or more.</remarks>
    public TimeSpan? PrintDuration { get; set; }

    /// <summary>
    /// How long the current or last job has run in all, pauses included; null when the printer does not report it.
    /// </summary>
    /// <remarks>Replaces <see cref="PrintTimeTotal"/>, which cannot hold a day or more.</remarks>
    public TimeSpan? TotalDuration { get; set; }

    private static TimeOnly ToTimeOfDay(TimeSpan? duration)
    {
        if (duration is not { } value)
        {
            return default;
        }

        var ticks = value.Ticks % TimeSpan.TicksPerDay;
        return new TimeOnly(ticks < 0 ? ticks + TimeSpan.TicksPerDay : ticks);
    }
}
