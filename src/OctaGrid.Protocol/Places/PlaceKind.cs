using System.Text.Json.Serialization;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Protocol.Places;

/// <summary>What a place is, which decides what its rows are called. New kinds are added at the end.</summary>
[JsonConverter(typeof(WireEnumConverter<PlaceKind>))]
public enum PlaceKind
{
    /// <summary>A table, with one or more rows from back to front.</summary>
    [WireFallback]
    Table,

    /// <summary>A stretch of floor, with one or more rows from back to front.</summary>
    Floor,

    /// <summary>A rack, with a row for each shelf from top to bottom.</summary>
    Rack,
}
