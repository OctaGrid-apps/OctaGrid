namespace OctaGrid.Protocol.Agents;

/// <summary>Adds an agent to a workspace.</summary>
/// <param name="Name">The name shown for the agent.</param>
public record CreateAgentRequest(string Name);
