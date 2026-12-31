namespace OctaGrid.Protocol.Places;

/// <summary>
/// Puts a printer in a position. A printer already there takes the position the moved one leaves, or is left without a
/// place when the moved one had none.
/// </summary>
/// <param name="PlaceId">The place.</param>
/// <param name="RowId">The row of that place.</param>
/// <param name="Position">The position in the row, from 1.</param>
/// <param name="OccupantId">
/// The printer the user saw in that position; null when it was empty. The move is refused when that has changed, so nobody
/// moves a printer they did not see.
/// </param>
public sealed record PlacePrinterRequest(Guid PlaceId, Guid RowId, int Position, Guid? OccupantId);
