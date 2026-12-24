using System.Text.Json.Serialization;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Protocol.Messaging;

/// <summary>What happened to the entity an <see cref="EntityChanged"/> is about.</summary>
[JsonConverter(typeof(WireEnumConverter<ChangeKind>))]
public enum ChangeKind
{
    /// <summary>It was added or changed; read it again to get its current state.</summary>
    [WireFallback]
    Upserted,

    /// <summary>It was removed.</summary>
    Deleted
}
