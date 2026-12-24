using System.Text.Json.Serialization;

namespace OctaGrid.Protocol.AgentLink;

/// <summary>A notification on its way from an agent.</summary>
/// <param name="AgentId">The agent that sent it.</param>
/// <param name="Notification">What it reports; an <see cref="UnknownAgentNotification"/> when this version does not know the notification that was received.</param>
public sealed record AgentNotificationEnvelope(
    Guid AgentId,
    [property: JsonConverter(typeof(AgentNotificationConverter))]
    AgentNotification Notification);
