using System.Text.Json.Serialization;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Protocol.Library;

/// <summary>What a library file holds. Sent as its name. New values go at the end.</summary>
[JsonConverter(typeof(WireEnumConverter<LibraryFileFormat>))]
public enum LibraryFileFormat
{
    /// <summary>Plain G-code.</summary>
    Gcode,

    /// <summary>A sliced 3MF, which holds G-code and can be printed.</summary>
    SlicedThreeMf,

    /// <summary>A 3MF project without G-code. It cannot be printed until it is sliced.</summary>
    [WireFallback]
    ProjectThreeMf,
}
