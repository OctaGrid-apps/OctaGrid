namespace OctaGrid.Protocol.Agents;

/// <summary>Renames an agent.</summary>
/// <param name="Name">The new name shown for the agent.</param>
public record UpdateAgentRequest(string Name);
