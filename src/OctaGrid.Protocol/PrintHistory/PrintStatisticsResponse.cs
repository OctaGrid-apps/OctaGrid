namespace OctaGrid.Protocol.PrintHistory;

/// <summary>What a workspace's ended print jobs add up to, over the asked range.</summary>
/// <param name="Totals">The totals of every job counted.</param>
/// <param name="Printers">
/// The same per printer, in a fixed order that does not depend on the host: by name compared ordinally ignoring case,
/// then by id, deleted printers last among those with the same name. Not a display order; clients sort for display.
/// </param>
public sealed record PrintStatisticsResponse(PrintTotals Totals, IReadOnlyList<PrinterPrintStatistics> Printers);
