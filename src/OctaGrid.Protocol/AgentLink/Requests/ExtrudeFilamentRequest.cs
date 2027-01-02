using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.AgentLink.Replies;

namespace OctaGrid.Protocol.AgentLink.Requests;

/// <summary>Extrudes or retracts filament through the active nozzle within <see cref="ExtrusionRules"/>.</summary>
/// <param name="PrinterId">The printer.</param>
/// <param name="SensorId">The <see cref="TemperatureSensor.Id"/> of the nozzle shown to the user as active. The agent refuses the request when another nozzle is active.</param>
/// <param name="DistanceMm">The length in millimetres; negative to retract.</param>
public sealed record ExtrudeFilamentRequest(Guid PrinterId, string SensorId, int DistanceMm) : AgentRequest<AgentAck>;
