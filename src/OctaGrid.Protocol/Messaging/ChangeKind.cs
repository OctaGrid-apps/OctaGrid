namespace OctaGrid.Protocol.Messaging;

/// <summary>What happened to the entity an <see cref="EntityChanged"/> is about.</summary>
public enum ChangeKind
{
    /// <summary>It was added or changed; read it again to get its current state.</summary>
    Upserted,

    /// <summary>It was removed.</summary>
    Deleted
}
