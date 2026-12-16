using System.Text.Json;
using System.Text.Json.Serialization;

namespace OctaGrid.Data.Configurations;

/// <summary>How a value kept as JSON text in a column is written.</summary>
internal static class StoredJson
{
    /// <summary>
    /// Enums by name, as the enum columns store them, so a stored value keeps its meaning if a member's number changes
    /// and can be read in the database. Numbers are still read.
    /// </summary>
    public static readonly JsonSerializerOptions Options = new() { Converters = { new JsonStringEnumConverter() } };
}
