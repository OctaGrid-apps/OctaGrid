using OctaGrid.Protocol.AgentLink.Replies;

namespace OctaGrid.Protocol.AgentLink.Requests;

/// <summary>
/// Asks the agent which printers its enabled connectors find on its network. The agent scans for a few seconds and
/// answers with what it found.
/// </summary>
public sealed record DiscoverPrintersRequest : AgentRequest<DiscoveredPrintersReply>;
