using OctaGrid.Protocol.AgentLink.Replies;

namespace OctaGrid.Protocol.AgentLink.Requests;

/// <summary>Homes all axes of the printer.</summary>
/// <param name="PrinterId">The printer.</param>
public sealed record HomePrinterRequest(Guid PrinterId) : AgentRequest<AgentAck>;
