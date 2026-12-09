namespace OctaGrid.Protocol.PrintHistory;

/// <summary>Which print jobs of a workspace to sum up. Running jobs are never counted.</summary>
public sealed record GetPrintStatisticsQuery
{
    /// <summary>Only jobs of these printers; null or empty for every printer, deleted ones included.</summary>
    public IReadOnlyList<Guid>? PrinterIds { get; init; }

    /// <summary>
    /// Only jobs sliced for one of these materials, each as <see cref="MaterialPrintStatistics.MaterialType"/> gives it,
    /// matched exactly; null or empty for every job, those whose material is not known included.
    /// </summary>
    public IReadOnlyList<string>? MaterialTypes { get; init; }

    /// <summary>Only jobs that started at or after this time.</summary>
    public DateTimeOffset? From { get; init; }

    /// <summary>Only jobs that started before this time.</summary>
    public DateTimeOffset? To { get; init; }
}
