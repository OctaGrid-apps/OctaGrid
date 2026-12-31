namespace OctaGrid.Protocol.Places;

/// <summary>
/// Renames a place and changes its rows. Refused while a printer is in a position that would go away.
/// </summary>
/// <param name="Name">The name, which no other place of the workspace has.</param>
/// <param name="Rows">Every row the place should have, from the top or the back. Rows left out are removed.</param>
/// <param name="Version">The <see cref="PlaceResponse.Version"/> the change was made from. Refused when it is not the current one.</param>
public sealed record UpdatePlaceRequest(string Name, IReadOnlyList<PlaceRowRequest> Rows, long Version);
