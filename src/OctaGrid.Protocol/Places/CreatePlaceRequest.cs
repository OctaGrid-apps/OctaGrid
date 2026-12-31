namespace OctaGrid.Protocol.Places;

/// <summary>Adds an empty place to a workspace.</summary>
/// <param name="Name">Its name, which no other place of the workspace has.</param>
/// <param name="RowPositions">How many positions each row has, in the order the rows are shown from top to bottom.</param>
public sealed record CreatePlaceRequest(string Name, IReadOnlyList<int> RowPositions);
