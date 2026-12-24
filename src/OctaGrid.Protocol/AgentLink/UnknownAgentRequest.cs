namespace OctaGrid.Protocol.AgentLink;

/// <summary>
/// A request whose wire name this version does not know, sent by a newer backend. Only reading an
/// <see cref="AgentRequestEnvelope"/> creates it, so the agent can still answer that request with an error. It has no
/// wire name of its own: writing it throws <see cref="NotSupportedException"/>.
/// </summary>
/// <param name="WireName">The unknown name, cut to its first 100 characters. The request's content is not kept.</param>
public sealed record UnknownAgentRequest(string WireName) : AgentRequest;
