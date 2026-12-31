namespace OctaGrid.Protocol.Places;

/// <summary>A place of a workspace where printers stand: a table, a stretch of floor or a rack.</summary>
/// <param name="Id">The place's id.</param>
/// <param name="Name">Its name, which no other place of the workspace has.</param>
/// <param name="Kind">What it is.</param>
/// <param name="Rows">Its rows, from the top or the back.</param>
/// <param name="Printers">The printers in it, disabled ones included. A position that is not listed is empty.</param>
/// <param name="Version">
/// The version of the place as read; it changes with every saved change, also when a printer is moved. Send it back in
/// <see cref="UpdatePlaceRequest"/>.
/// </param>
public sealed record PlaceResponse(
    Guid Id,
    string Name,
    PlaceKind Kind,
    IReadOnlyList<PlaceRowResponse> Rows,
    IReadOnlyList<PlacedPrinterResponse> Printers,
    long Version);
