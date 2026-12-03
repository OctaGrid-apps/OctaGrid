using OctaGrid.Protocol.Agents;

namespace OctaGrid.Client.Contracts;

public interface IAgentsClient
{
    /// <summary>Makes an agent the one that connects to a printer, replacing the printer's previous agent.</summary>
    Task AssignPrinterAsync(Guid agentId, Guid printerId, CancellationToken cancellationToken);

    Task<AgentResponse> CreateAgentAsync(Guid workspaceId, string name, CancellationToken cancellationToken);

    Task<IReadOnlyList<AgentResponse>> GetAgentListAsync(Guid workspaceId, CancellationToken cancellationToken);

    Task<AgentResponse> UpdateAgentAsync(Guid agentId, string name, CancellationToken cancellationToken);
}
