namespace OctaGrid.Protocol.Places;

/// <summary>Adds an empty place to a workspace.</summary>
/// <param name="Name">Its name, which no other place of the workspace has.</param>
/// <param name="Kind">What it is. It cannot be changed later.</param>
/// <param name="RowPositions">How many positions each row has, from the top or the back.</param>
public sealed record CreatePlaceRequest(string Name, PlaceKind Kind, IReadOnlyList<int> RowPositions);
