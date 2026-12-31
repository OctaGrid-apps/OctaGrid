namespace OctaGrid.Data.Models;

/// <summary>A row as a changed <see cref="Place"/> should have it.</summary>
/// <param name="Id">The row it was, which keeps its printers; null for a new row.</param>
/// <param name="Positions">How many positions it has.</param>
public readonly record struct PlaceRowShape(Guid? Id, int Positions);
