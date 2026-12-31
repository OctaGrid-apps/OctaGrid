namespace OctaGrid.Data.Events;

/// <summary>A place was added, its name or rows changed, or a printer was put in it or taken out.</summary>
public sealed record PlaceChanged(Guid PlaceId, Guid WorkspaceId) : DomainEvent;

/// <summary>A place was removed.</summary>
public sealed record PlaceRemoved(Guid PlaceId, Guid WorkspaceId) : DomainEvent;
