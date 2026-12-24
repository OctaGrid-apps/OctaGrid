using OctaGrid.Protocol.AgentLink.Replies;

namespace OctaGrid.Protocol.AgentLink.Requests;

/// <summary>
/// Tells the agent that nobody waits for the reply to an earlier request any more, so it can stop working on it. A
/// network link sends it; what the agent already did is not undone, and a printer command that was sent stays sent. A
/// request the agent does not know, or has already answered, is ignored.
/// </summary>
/// <param name="CorrelationId">The <see cref="AgentRequestEnvelope.CorrelationId"/> of the request to stop.</param>
public sealed record CancelRequest(Guid CorrelationId) : AgentRequest<AgentAck>;
