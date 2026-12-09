namespace OctaGrid.Protocol.PrintHistory;

/// <summary>What the ended print jobs of one material add up to.</summary>
/// <param name="MaterialType">
/// The filament types the jobs were sliced for, as one value such as "PLA" or "PLA, PETG"; null for jobs whose material
/// is not known. The values <see cref="GetPrintHistoryQuery.MaterialTypes"/> takes.
/// </param>
/// <param name="Totals">Its totals.</param>
public sealed record MaterialPrintStatistics(string? MaterialType, PrintTotals Totals);
