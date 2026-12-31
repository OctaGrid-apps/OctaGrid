namespace OctaGrid.Data.Models;

/// <summary>
/// The position a printer stands in. Never changed, only replaced: the database allows a printer and a position once
/// each, and two printers can swap in one save only when both old rows are deleted before the new ones are added.
/// </summary>
public sealed class PlacedPrinter : Entity
{
    // For EF.
    private PlacedPrinter()
    {
    }

    public Guid PlaceId { get; private set; }

    public Guid RowId { get; private set; }

    /// <summary>The position in the row, from 1.</summary>
    public int Position { get; private set; }

    public Guid PrinterId { get; private set; }

    internal static PlacedPrinter Create(Guid placeId, Guid rowId, int position, Guid printerId) =>
        new() { Id = Guid.CreateVersion7(), PlaceId = placeId, RowId = rowId, Position = position, PrinterId = printerId };
}
