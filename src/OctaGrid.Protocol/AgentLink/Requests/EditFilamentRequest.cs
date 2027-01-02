using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.AgentLink.Replies;

namespace OctaGrid.Protocol.AgentLink.Requests;

/// <summary>Sets the type and colour of the filament in one slot, only while the printer is ready and the slot is unchanged.</summary>
/// <param name="PrinterId">The printer.</param>
/// <param name="Edit">What to set, and what the user saw in the slot.</param>
public sealed record EditFilamentRequest(Guid PrinterId, FilamentEdit Edit) : AgentRequest<AgentAck>;
