namespace OctaGrid.Protocol.AgentLink;

/// <summary>
/// A notification whose wire name this version does not know, sent by a newer agent. Only reading an
/// <see cref="AgentNotificationEnvelope"/> creates it, so the backend can skip it and go on with the next one. It has no
/// wire name of its own: writing it throws <see cref="NotSupportedException"/>.
/// </summary>
/// <param name="WireName">The unknown name, cut to its first 100 characters. The notification's content is not kept.</param>
public sealed record UnknownAgentNotification(string WireName) : AgentNotification;
