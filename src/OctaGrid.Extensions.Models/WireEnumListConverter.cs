using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OctaGrid.Extensions.Models;

/// <summary>
/// Writes a list of enum values as their names and leaves out the ones this version does not know when it reads them. Use
/// it instead of <see cref="WireEnumConverter{TEnum}"/> for a list that allows something, such as the printer states in
/// which an action may run: there a fallback would allow what nobody chose.
/// </summary>
/// <typeparam name="TEnum">The enum. It must be stored as an <see cref="int"/>, which is the default.</typeparam>
public sealed class WireEnumListConverter<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields)] TEnum>
    : JsonConverter<IReadOnlyList<TEnum>>
    where TEnum : struct, Enum
{
    /// <summary>Creates the converter.</summary>
    /// <exception cref="NotSupportedException"><typeparamref name="TEnum"/> is not stored as an <see cref="int"/>.</exception>
    public WireEnumListConverter()
    {
        WireEnum.RequireInt32<TEnum>();
    }

    /// <inheritdoc/>
    /// <exception cref="JsonException">The JSON is not a list of strings and numbers.</exception>
    public override IReadOnlyList<TEnum> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            throw new JsonException($"Expected a list of {typeof(TEnum).Name}.");
        }

        var values = new List<TEnum>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (WireEnum<TEnum>.TryRead(ref reader, out var value))
            {
                values.Add(value);
            }
        }

        return values;
    }

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, IReadOnlyList<TEnum> value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);

        writer.WriteStartArray();
        foreach (var item in value)
        {
            writer.WriteStringValue(WireEnum<TEnum>.NameOf(item));
        }

        writer.WriteEndArray();
    }
}
