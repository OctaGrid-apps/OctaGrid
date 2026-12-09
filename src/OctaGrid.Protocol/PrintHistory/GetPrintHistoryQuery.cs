namespace OctaGrid.Protocol.PrintHistory;

/// <summary>Which print jobs of a workspace to list, newest first, one page at a time.</summary>
public sealed record GetPrintHistoryQuery
{
    /// <summary>The page size used when <see cref="Limit"/> is not set.</summary>
    public const int DefaultLimit = 50;

    /// <summary>The largest page size accepted.</summary>
    public const int MaxLimit = 200;

    /// <summary>The most printers <see cref="PrinterIds"/> may name.</summary>
    public const int MaxPrinters = 500;

    /// <summary>Only jobs of these printers; null or empty for every printer, deleted ones included.</summary>
    public IReadOnlyList<Guid>? PrinterIds { get; init; }

    /// <summary>
    /// Only jobs that ended in one of these ways; null or empty for every job, running ones included. Running jobs have
    /// no outcome, so any outcome filter leaves them out.
    /// </summary>
    public IReadOnlyList<PrintOutcome>? Outcomes { get; init; }

    /// <summary>Only jobs that started at or after this time.</summary>
    public DateTimeOffset? From { get; init; }

    /// <summary>Only jobs that started before this time.</summary>
    public DateTimeOffset? To { get; init; }

    /// <summary>
    /// Where the page starts: the <see cref="PrintHistoryPage.NextCursor"/> of the page before, or null for the first
    /// page. Opaque; use it only with the same filters.
    /// </summary>
    public string? Cursor { get; init; }

    /// <summary>How many jobs the page holds at most, from 1 to <see cref="MaxLimit"/>.</summary>
    public int Limit { get; init; } = DefaultLimit;
}
