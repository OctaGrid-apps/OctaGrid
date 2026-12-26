using OctaGrid.Extensions.Models;

namespace OctaGrid.Protocol.Agents;

/// <summary>The connectors one agent of a workspace offers.</summary>
/// <param name="AgentId">The agent.</param>
/// <param name="Connectors">
/// The connectors as the agent described them last, which can be before it went offline. Null when the backend does not
/// know them: the agent has not been connected since the backend started, or did not answer.
/// </param>
public sealed record AgentConnectorsResponse(Guid AgentId, IReadOnlyList<ConnectorDescriptor>? Connectors);
