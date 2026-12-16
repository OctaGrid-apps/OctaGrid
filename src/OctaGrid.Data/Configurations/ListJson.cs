using System.Text.Json;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace OctaGrid.Data.Configurations;

/// <summary>Stores a list as JSON text in one column, which every provider can hold.</summary>
internal static class ListJson<T>
{
    public static readonly ValueConverter<List<T>, string> Converter = new(
        value => JsonSerializer.Serialize(value, StoredJson.Options),
        json => string.IsNullOrWhiteSpace(json) ? new List<T>() : JsonSerializer.Deserialize<List<T>>(json, StoredJson.Options) ?? new List<T>());

    // Compared by their JSON, so that a list of records counts as changed when any value in it changed.
    public static readonly ValueComparer<List<T>> Comparer = new(
        (a, b) => JsonSerializer.Serialize(a, StoredJson.Options) == JsonSerializer.Serialize(b, StoredJson.Options),
        value => JsonSerializer.Serialize(value, StoredJson.Options).GetHashCode(StringComparison.Ordinal),
        value => JsonSerializer.Deserialize<List<T>>(JsonSerializer.Serialize(value, StoredJson.Options), StoredJson.Options)!);
}
