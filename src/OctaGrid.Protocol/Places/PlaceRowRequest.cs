namespace OctaGrid.Protocol.Places;

/// <summary>A row a changed place should have.</summary>
/// <param name="Id">The row it was, which keeps its printers; null for a new row.</param>
/// <param name="Positions">How many positions it has.</param>
public sealed record PlaceRowRequest(Guid? Id, int Positions);
