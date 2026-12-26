using System.Collections.Concurrent;
using System.Text.Json;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol;
using OctaGrid.Protocol.AgentLink;
using OctaGrid.Protocol.AgentLink.Requests;
using OctaGrid.Protocol.Agents;

namespace OctaGrid.Application.Agents;

/// <summary>
/// The connectors each agent last described, so that agents are not asked for them again and again. An agent reports them
/// when it connects and when they change; it is asked only while nothing is known. Kept in memory: a restart of the
/// backend forgets them until the agents connect again.
/// </summary>
public sealed class AgentConnectors
{
    private readonly ConcurrentDictionary<Guid, Description> _byAgent = new();
    private readonly IAgentLink _link;

    public AgentConnectors(IAgentLink link)
    {
        _link = link;
    }

    /// <summary>
    /// The connectors of an agent that is connected. For decisions that must not rest on what an agent described before
    /// it went offline, because its extensions can change meanwhile. This relies on the link: a reconnected agent counts
    /// as online only once the connectors it reported on that connection are kept. Checks no permission.
    /// </summary>
    /// <exception cref="AgentUnavailableException">The agent is not connected.</exception>
    /// <exception cref="AgentTimeoutException">Nothing is known yet and the agent did not answer in time.</exception>
    public async Task<IReadOnlyList<ConnectorDescriptor>> GetAsync(Guid agentId, CancellationToken cancellationToken)
    {
        var state = _link.GetConnectionState(agentId);
        if (state != AgentConnectionState.Online)
        {
            throw AgentHandshake.Unavailable(agentId, state);
        }

        if (_byAgent.TryGetValue(agentId, out var known))
        {
            return known.Connectors;
        }

        var reply = await _link.SendAsync(agentId, new GetConnectorsRequest(), cancellationToken);

        // A report that arrived meanwhile can be newer than this answer, so it wins.
        return _byAgent.GetOrAdd(agentId, new Description(reply.Connectors, Reported: false)).Connectors;
    }

    /// <summary>
    /// The connectors the agent described last, also when it is offline now, or null when they are not known and it
    /// cannot be asked. Checks no permission.
    /// </summary>
    public async Task<IReadOnlyList<ConnectorDescriptor>?> FindAsync(Guid agentId, CancellationToken cancellationToken)
    {
        if (_byAgent.TryGetValue(agentId, out var known))
        {
            return known.Connectors;
        }

        try
        {
            return await GetAsync(agentId, cancellationToken);
        }
        catch (AppException)
        {
            return null;
        }
    }

    /// <summary>Keeps what an agent reported. Reports of one agent are passed on in order, one at a time.</summary>
    /// <returns>
    /// Whether clients have to read them again. False when the agent reported the same before, as it does whenever it
    /// connects again.
    /// </returns>
    public bool Report(Guid agentId, IReadOnlyList<ConnectorDescriptor> connectors)
    {
        ArgumentNullException.ThrowIfNull(connectors);

        // An answer does not count as reported: a client that asked before it has not heard of these connectors.
        var unchanged = _byAgent.TryGetValue(agentId, out var known) && known.Reported && Same(known.Connectors, connectors);
        _byAgent[agentId] = new Description(connectors, Reported: true);
        return !unchanged;
    }

    // As JSON, because the lists inside a descriptor have no equality by value.
    private static bool Same(IReadOnlyList<ConnectorDescriptor> left, IReadOnlyList<ConnectorDescriptor> right) =>
        JsonSerializer.SerializeToUtf8Bytes(left, ProtocolJson.Options).AsSpan()
            .SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(right, ProtocolJson.Options));

    private sealed record Description(IReadOnlyList<ConnectorDescriptor> Connectors, bool Reported);
}
