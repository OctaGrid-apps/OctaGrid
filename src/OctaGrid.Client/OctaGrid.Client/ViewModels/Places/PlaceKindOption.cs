using OctaGrid.Protocol.Places;

namespace OctaGrid.Client.ViewModels;

/// <summary>A kind of place to add, with the rows it starts with.</summary>
/// <param name="Kind">The kind.</param>
/// <param name="Label">Its name.</param>
/// <param name="RowPositions">The positions of each row it starts with.</param>
/// <param name="Hint">Which row is the first.</param>
public sealed record PlaceKindOption(PlaceKind Kind, string Label, IReadOnlyList<int> RowPositions, string Hint)
{
    public static IReadOnlyList<PlaceKindOption> All { get; } =
    [
        new(PlaceKind.Rack, "Rack", [4, 4, 4, 4], "Shelf 1 is at the top."),
        new(PlaceKind.Table, "Table", [4], "Row 1 is at the back."),
        new(PlaceKind.Floor, "Floor", [4], "Row 1 is at the back."),
    ];

    public override string ToString() => Label;
}
