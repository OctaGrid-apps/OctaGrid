using System.Text.Json;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace OctaGrid.Data.Configurations;

/// <summary>Start options stored as one JSON object.</summary>
internal static class StartOptionsConversion
{
    public static readonly ValueConverter<IReadOnlyDictionary<string, string>, string> Converter = new(
        options => JsonSerializer.Serialize(options, StoredJson.Options),
        json => JsonSerializer.Deserialize<Dictionary<string, string>>(json, StoredJson.Options) ?? new Dictionary<string, string>());

    // Options are replaced as a whole, never changed in place.
    public static readonly ValueComparer<IReadOnlyDictionary<string, string>> Comparer = new(
        (a, b) => ReferenceEquals(a, b),
        options => options.Count,
        options => options);
}
