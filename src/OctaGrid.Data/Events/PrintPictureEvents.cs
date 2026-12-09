namespace OctaGrid.Data.Events;

/// <summary>A print picture was removed; its image is to be deleted from the store.</summary>
/// <param name="PictureId">The picture.</param>
/// <param name="WorkspaceId">The workspace it belonged to.</param>
public sealed record PrintPictureDeleted(Guid PictureId, Guid WorkspaceId) : DomainEvent;
