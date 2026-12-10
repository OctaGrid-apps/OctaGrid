using OctaGrid.Protocol.PrintHistory;

namespace OctaGrid.Client.ViewModels;

/// <summary>A time range the history and statistics cover, back from now; <see cref="Span"/> null for all time.</summary>
public sealed record PrintHistoryRange(string Label, TimeSpan? Span)
{
    public static IReadOnlyList<PrintHistoryRange> All { get; } =
    [
        new("Last 7 days", TimeSpan.FromDays(7)),
        new("Last 30 days", TimeSpan.FromDays(30)),
        new("Last 12 months", TimeSpan.FromDays(365)),
        new("All time", null),
    ];

    public override string ToString() => Label;
}

/// <summary>A printer to show the prints of; <see cref="PrinterId"/> null for every printer.</summary>
public sealed record PrinterHistoryFilter(string Label, Guid? PrinterId)
{
    public static PrinterHistoryFilter Any { get; } = new("All printers", null);

    public override string ToString() => Label;
}

/// <summary>An outcome to show; <see cref="Outcome"/> null for every print.</summary>
public sealed record OutcomeHistoryFilter(string Label, PrintOutcome? Outcome)
{
    public static IReadOnlyList<OutcomeHistoryFilter> All { get; } =
    [
        new("All outcomes", null),
        new("Completed", PrintOutcome.Completed),
        new("Failed", PrintOutcome.Failed),
        new("Cancelled", PrintOutcome.Cancelled),
        new("Ended, outcome unknown", PrintOutcome.Unknown),
    ];

    public override string ToString() => Label;
}

/// <summary>A material to show the prints of; <see cref="Material"/> null for every print.</summary>
public sealed record MaterialHistoryFilter(string Label, string? Material)
{
    public static MaterialHistoryFilter Any { get; } = new("All materials", null);

    public override string ToString() => Label;
}
