namespace OctaGrid.Protocol.Places;

/// <summary>A row of a place, such as a rack's shelf.</summary>
/// <param name="Id">The row's id, which it keeps when rows are added or removed around it.</param>
/// <param name="Positions">How many positions it has, side by side, numbered from 1.</param>
public sealed record PlaceRowResponse(Guid Id, int Positions);
