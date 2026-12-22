using System.Collections.Concurrent;

namespace OctaGrid.Application.Agents;

/// <summary>
/// Lets one send of an agent's printers run at a time, from reading them to the agent's answer. Sends come from the
/// outbox, from retries and when the agent connects; if two overlapped, the one that read an older set could reach the
/// agent last, and nothing would correct it until the next change.
/// </summary>
public sealed class AgentPushGate
{
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _gates = new();

    /// <summary>Waits for the agent's turn.</summary>
    /// <returns>Dispose it to end the turn.</returns>
    public async Task<IDisposable> EnterAsync(Guid agentId, CancellationToken cancellationToken)
    {
        var gate = _gates.GetOrAdd(agentId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        return new Turn(gate);
    }

    private sealed class Turn : IDisposable
    {
        private readonly SemaphoreSlim _gate;

        public Turn(SemaphoreSlim gate) => _gate = gate;

        public void Dispose() => _gate.Release();
    }
}
