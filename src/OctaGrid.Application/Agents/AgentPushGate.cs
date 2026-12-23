using System.Collections.Concurrent;

namespace OctaGrid.Application.Agents;

/// <summary>
/// Lets one send of an agent's printers run at a time, from reading them to the agent's answer. Sends follow saved
/// changes, retries and the agent connecting; if two overlapped, the one that read an older set could reach the
/// agent last, and nothing would correct it until the next change. It also remembers which set each agent took last, so
/// that an unchanged one, with its secrets, is not sent again.
/// </summary>
public sealed class AgentPushGate
{
    private readonly ConcurrentDictionary<Guid, AgentEntry> _agents = new();

    /// <summary>Waits for the agent's turn.</summary>
    /// <returns>Dispose it to end the turn.</returns>
    public async Task<Turn> EnterAsync(Guid agentId, CancellationToken cancellationToken)
    {
        var agent = _agents.GetOrAdd(agentId, _ => new AgentEntry());
        await agent.Gate.WaitAsync(cancellationToken);
        return new Turn(agent);
    }

    /// <summary>One agent's turn. Only its holder reads or changes what the agent took last.</summary>
    public sealed class Turn : IDisposable
    {
        private readonly AgentEntry _agent;

        internal Turn(AgentEntry agent) => _agent = agent;

        /// <summary>
        /// The fingerprint of the set the agent confirmed last. Null when it is not known what the agent has: nothing was
        /// sent yet, or the last send failed.
        /// </summary>
        public string? LastTaken
        {
            get => _agent.LastTaken;
            set => _agent.LastTaken = value;
        }

        public void Dispose() => _agent.Gate.Release();
    }

    internal sealed class AgentEntry
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);

        public string? LastTaken { get; set; }
    }
}
