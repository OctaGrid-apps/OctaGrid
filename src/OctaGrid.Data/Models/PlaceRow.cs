namespace OctaGrid.Data.Models;

/// <summary>A row of positions in a <see cref="Place"/> (a rack's shelf), changed only through it.</summary>
public sealed class PlaceRow : Entity
{
    // For EF.
    private PlaceRow()
    {
    }

    public Guid PlaceId { get; private set; }

    /// <summary>Where the row comes in its place, from 0 at the top or the back.</summary>
    public int Order { get; internal set; }

    /// <summary>How many positions the row has, side by side.</summary>
    public int Positions { get; internal set; }

    internal static PlaceRow Create(Guid placeId, int order, int positions) =>
        new() { Id = Guid.CreateVersion7(), PlaceId = placeId, Order = order, Positions = positions };
}
