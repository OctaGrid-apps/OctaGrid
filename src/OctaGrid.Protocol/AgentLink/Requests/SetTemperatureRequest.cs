using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.AgentLink.Replies;

namespace OctaGrid.Protocol.AgentLink.Requests;

/// <summary>Sets the target temperature of one heater within <see cref="TemperatureRules"/>.</summary>
/// <param name="PrinterId">The printer.</param>
/// <param name="SensorId">The heater's <see cref="TemperatureSensor.Id"/>.</param>
/// <param name="Celsius">The target in °C; 0 turns the heater off.</param>
public sealed record SetTemperatureRequest(Guid PrinterId, string SensorId, int Celsius) : AgentRequest<AgentAck>;
