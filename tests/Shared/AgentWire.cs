using System.Text.Json;
using OctaGrid.Protocol;
using OctaGrid.Protocol.AgentLink;

namespace OctaGrid.Testing;

/// <summary>
/// Sends agent messages through JSON and back, as a network link will. Local mode passes them in memory, so without
/// this a message that does not survive the wire would only fail once Remote mode exists, in front of a user.
/// </summary>
internal static class AgentWire
{
    /// <summary>The JSON agent messages are written in.</summary>
    public static JsonSerializerOptions Json => ProtocolJson.Options;

    /// <summary>A request as the agent receives it.</summary>
    public static AgentRequestEnvelope Cross(AgentRequestEnvelope envelope) => RoundTrip(envelope);

    /// <summary>A reply or an error as the backend receives it.</summary>
    public static AgentReplyEnvelope Cross(AgentReplyEnvelope envelope) => RoundTrip(envelope);

    /// <summary>A notification as the backend receives it.</summary>
    public static AgentNotificationEnvelope Cross(AgentNotificationEnvelope envelope) => RoundTrip(envelope);

    private static T RoundTrip<T>(T envelope)
        where T : class
    {
        var json = JsonSerializer.Serialize(envelope, Json);
        var back = JsonSerializer.Deserialize<T>(json, Json)
            ?? throw new JsonException($"{typeof(T).Name} came back from JSON as null: {json}");

        // Records with collections do not compare by content, so writing the copy again is what shows a lost value.
        Assert.Equal(json, JsonSerializer.Serialize(back, Json));
        return back;
    }
}
