using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OctaGrid.Extensions.Models;

/// <summary>
/// Writes an enum as its name. The sides of a connection are updated separately, so a name this version does not know is
/// read as the value marked with <see cref="WireFallbackAttribute"/>; without such a value it is refused with a
/// <see cref="JsonException"/>. In a <see cref="FlagsAttribute"/> enum the unknown flags are dropped instead. Names are read
/// in any letter case, and a number is read as the value it stands for.
/// </summary>
/// <typeparam name="TEnum">The enum. It must be stored as an <see cref="int"/>, which is the default.</typeparam>
public sealed class WireEnumConverter<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields)] TEnum> : JsonConverter<TEnum>
    where TEnum : struct, Enum
{
    /// <summary>Creates the converter.</summary>
    /// <exception cref="NotSupportedException"><typeparamref name="TEnum"/> is not stored as an <see cref="int"/>.</exception>
    public WireEnumConverter()
    {
        WireEnum.RequireInt32<TEnum>();
    }

    /// <inheritdoc/>
    /// <exception cref="JsonException">
    /// The JSON is neither a string nor a number, or the value is unknown and the enum has no fallback.
    /// </exception>
    public override TEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        WireEnum<TEnum>.TryRead(ref reader, out var value)
            ? value
            : WireEnum<TEnum>.Fallback ?? throw new JsonException($"The value is not a known {typeof(TEnum).Name}.");

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStringValue(WireEnum<TEnum>.NameOf(value));
    }
}
