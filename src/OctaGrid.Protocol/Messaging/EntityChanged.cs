namespace OctaGrid.Protocol.Messaging;

/// <summary>
/// Tells clients that an entity of a workspace was saved, so they can read it again. It carries no data of the entity
/// itself, only what changed and with which version.
/// </summary>
/// <param name="EntityType">What kind of entity changed: one of <see cref="EntityTypes"/>.</param>
/// <param name="EntityId">The entity that changed.</param>
/// <param name="Version">
/// The version the change was saved with. A client that already holds this version or a newer one can ignore the
/// message.
/// </param>
/// <param name="Kind">Whether the entity was added or changed, or removed.</param>
/// <param name="WorkspaceId">The workspace the entity belongs to.</param>
public sealed record EntityChanged(
    string EntityType,
    Guid EntityId,
    long Version,
    ChangeKind Kind,
    Guid WorkspaceId);
