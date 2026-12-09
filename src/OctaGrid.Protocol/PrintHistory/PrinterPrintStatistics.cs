namespace OctaGrid.Protocol.PrintHistory;

/// <summary>What one printer's ended print jobs add up to.</summary>
/// <param name="PrinterId">The printer; null for a deleted one.</param>
/// <param name="PrinterName">
/// The printer's name now; for a deleted printer, the name it had when its jobs started. A deleted printer's jobs are
/// counted by that name, so deleted printers that had the same name are counted together, and one renamed between its
/// jobs is counted once per name.
/// </param>
/// <param name="Totals">Its totals.</param>
public sealed record PrinterPrintStatistics(Guid? PrinterId, string PrinterName, PrintTotals Totals);
