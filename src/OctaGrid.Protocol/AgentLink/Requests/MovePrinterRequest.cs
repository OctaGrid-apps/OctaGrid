using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.AgentLink.Replies;

namespace OctaGrid.Protocol.AgentLink.Requests;

/// <summary>Moves one axis of the printer by a distance within <see cref="MotionRules"/>.</summary>
/// <param name="PrinterId">The printer.</param>
/// <param name="Axis">The axis.</param>
/// <param name="DistanceMm">The signed distance in millimetres.</param>
public sealed record MovePrinterRequest(Guid PrinterId, MotionAxis Axis, double DistanceMm) : AgentRequest<AgentAck>;
