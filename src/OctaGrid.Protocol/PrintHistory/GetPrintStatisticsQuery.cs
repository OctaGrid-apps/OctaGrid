namespace OctaGrid.Protocol.PrintHistory;

/// <summary>Which print jobs of a workspace to sum up. Running jobs are never counted.</summary>
public sealed record GetPrintStatisticsQuery
{
    /// <summary>Only jobs of these printers; null or empty for every printer, deleted ones included.</summary>
    public IReadOnlyList<Guid>? PrinterIds { get; init; }

    /// <summary>Only jobs that started at or after this time.</summary>
    public DateTimeOffset? From { get; init; }

    /// <summary>Only jobs that started before this time.</summary>
    public DateTimeOffset? To { get; init; }
}
