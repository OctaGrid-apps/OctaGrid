using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace OctaGrid.Protocol.AgentLink;

/// <summary>
/// Reads the message inside an envelope. A wire name this version does not know becomes a stand-in instead of an error,
/// because an error would lose the envelope too, and with it the id needed to answer. Everything else is read and written
/// by the generated metadata.
/// </summary>
internal abstract class AgentMessageConverter<TMessage> : JsonConverter<TMessage>
    where TMessage : class
{
    private const int MaxWireNameLength = 100;

    public override TMessage? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var typeInfo = (JsonTypeInfo<TMessage>)options.GetTypeInfo(typeof(TMessage));
        var polymorphism = typeInfo.PolymorphismOptions!;
        if (WireName(reader, polymorphism.TypeDiscriminatorPropertyName) is { } name
            && !polymorphism.DerivedTypes.Any(t => name.Equals(t.TypeDiscriminator as string, StringComparison.Ordinal)))
        {
            // The serializer hands a converter the whole value, so there is always enough to skip.
            _ = reader.TrySkip();
            return Unknown(name.Length > MaxWireNameLength ? name[..MaxWireNameLength] : name);
        }

        return JsonSerializer.Deserialize(ref reader, typeInfo);
    }

    public override void Write(Utf8JsonWriter writer, TMessage value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, value, (JsonTypeInfo<TMessage>)options.GetTypeInfo(typeof(TMessage)));

    protected abstract TMessage Unknown(string wireName);

    // Takes a copy of the reader, so looking ahead does not move the caller's. The serializer also expects the name first.
    private static string? WireName(Utf8JsonReader reader, string propertyName) =>
        reader.TokenType == JsonTokenType.StartObject
        && reader.Read() && reader.TokenType == JsonTokenType.PropertyName && reader.ValueTextEquals(propertyName)
        && reader.Read() && reader.TokenType == JsonTokenType.String
            ? reader.GetString()
            : null;
}

internal sealed class AgentRequestConverter : AgentMessageConverter<AgentRequest>
{
    protected override AgentRequest Unknown(string wireName) => new UnknownAgentRequest(wireName);
}

internal sealed class AgentNotificationConverter : AgentMessageConverter<AgentNotification>
{
    protected override AgentNotification Unknown(string wireName) => new UnknownAgentNotification(wireName);
}
