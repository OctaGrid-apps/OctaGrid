using OctaGrid.Protocol.Places;

namespace OctaGrid.Client.Contracts;

/// <summary>The places of a workspace where its printers stand, and which printer is where.</summary>
public interface IPlacesClient
{
    Task<PlaceResponse> CreatePlaceAsync(Guid workspaceId, CreatePlaceRequest request, CancellationToken cancellationToken);

    /// <summary>Deletes a place. Its printers stay in the workspace, in no place.</summary>
    Task DeletePlaceAsync(Guid placeId, CancellationToken cancellationToken);

    /// <summary>The places by name, numbers in a name compared as numbers.</summary>
    Task<IReadOnlyList<PlaceResponse>> GetPlaceListAsync(Guid workspaceId, CancellationToken cancellationToken);

    /// <summary>Puts a printer in a position, swapping it with the printer that is there.</summary>
    Task PlacePrinterAsync(Guid printerId, PlacePrinterRequest request, CancellationToken cancellationToken);

    /// <summary>Takes a printer out of its place. Does nothing when it is in none.</summary>
    Task UnplacePrinterAsync(Guid printerId, CancellationToken cancellationToken);

    Task<PlaceResponse> UpdatePlaceAsync(Guid placeId, UpdatePlaceRequest request, CancellationToken cancellationToken);
}
