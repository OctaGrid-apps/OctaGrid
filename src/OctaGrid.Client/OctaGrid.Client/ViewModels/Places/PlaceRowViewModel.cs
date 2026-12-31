namespace OctaGrid.Client.ViewModels;

/// <summary>A row of a place, such as a rack's shelf.</summary>
/// <param name="Label">Its name in the place; null when the place has one row.</param>
/// <param name="Positions">Its positions from left to right.</param>
public sealed record PlaceRowViewModel(Guid Id, string? Label, IReadOnlyList<PlacePositionViewModel> Positions);
