using System.Text.Json.Serialization;

namespace OctaGrid.Protocol.AgentLink;

/// <summary>A request on its way to an agent.</summary>
/// <param name="AgentId">The agent that has to handle it.</param>
/// <param name="CorrelationId">Chosen by the sender; the reply carries the same value.</param>
/// <param name="Request">What is asked; an <see cref="UnknownAgentRequest"/> when this version does not know the request that was received.</param>
public sealed record AgentRequestEnvelope(
    Guid AgentId,
    Guid CorrelationId,
    [property: JsonConverter(typeof(AgentRequestConverter))]
    AgentRequest Request);
