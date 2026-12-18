using OctaGrid.Extensions.Models;

namespace OctaGrid.Protocol.AgentLink.Replies;

/// <summary>The printers an agent found on its network.</summary>
/// <param name="Printers">The printers found, each with the connector that can talk to it; empty when none were found.</param>
public sealed record DiscoveredPrintersReply(IReadOnlyList<DiscoveredPrinter> Printers) : AgentReply;
