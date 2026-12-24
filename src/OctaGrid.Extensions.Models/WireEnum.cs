using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.Json;

namespace OctaGrid.Extensions.Models;

internal static class WireEnum
{
    // Apart from WireEnum<TEnum>, whose static fields already need an enum of this size.
    public static void RequireInt32<TEnum>()
        where TEnum : struct, Enum
    {
        if (Enum.GetUnderlyingType(typeof(TEnum)) != typeof(int))
        {
            throw new NotSupportedException($"{typeof(TEnum).Name} cannot be sent: only an enum stored as an int can.");
        }
    }
}

internal static class WireEnum<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields)] TEnum>
    where TEnum : struct, Enum
{
    private static readonly Dictionary<string, TEnum> ByName =
        Enum.GetNames<TEnum>().ToDictionary(name => name, Enum.Parse<TEnum>, StringComparer.OrdinalIgnoreCase);

    private static readonly bool IsFlags = typeof(TEnum).IsDefined(typeof(FlagsAttribute), inherit: false);

    private static readonly long KnownFlags =
        IsFlags ? ByName.Values.Aggregate(0L, (flags, value) => flags | ToNumber(value)) : 0;

    public static TEnum? Fallback { get; } = typeof(TEnum).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(field => field.IsDefined(typeof(WireFallbackAttribute), inherit: false))
        .Select(field => (TEnum?)Enum.Parse<TEnum>(field.Name))
        .SingleOrDefault();

    // With a flag that has no name, ToString gives a number for the whole value and the names of the other flags are lost.
    public static string NameOf(TEnum value) =>
        (IsFlags ? FromNumber(ToNumber(value) & KnownFlags) : value).ToString();

    /// <returns>False when the value is one this version does not know; a flags enum keeps the flags it does.</returns>
    public static bool TryRead(ref Utf8JsonReader reader, out TEnum value)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.String when IsFlags:
                value = FromNumber(reader.GetString()!.Split(',', StringSplitOptions.TrimEntries)
                    .Aggregate(0L, (flags, name) => ByName.TryGetValue(name, out var flag) ? flags | ToNumber(flag) : flags));
                return true;
            case JsonTokenType.String:
                return ByName.TryGetValue(reader.GetString()!, out value);
            case JsonTokenType.Number when IsFlags:
                value = FromNumber(reader.TryGetInt64(out var bits) ? bits & KnownFlags : 0);
                return true;
            case JsonTokenType.Number:
                // Only a 32-bit number: a larger one could wrap around to a value that exists.
                value = default;
                if (!reader.TryGetInt32(out var number))
                {
                    return false;
                }

                value = FromNumber(number);
                return Enum.IsDefined(value);
            default:
                throw new JsonException($"Expected the name of a {typeof(TEnum).Name}.");
        }
    }

    private static long ToNumber(TEnum value) => Convert.ToInt64(value, provider: null);

    private static TEnum FromNumber(long number) => (TEnum)Enum.ToObject(typeof(TEnum), number);
}
