namespace OctaGrid.Protocol.Places;

/// <summary>Where a printer stands in a place.</summary>
/// <param name="PrinterId">The printer.</param>
/// <param name="RowId">The row it is in.</param>
/// <param name="Position">Its position in the row, from 1.</param>
public sealed record PlacedPrinterResponse(Guid PrinterId, Guid RowId, int Position);
