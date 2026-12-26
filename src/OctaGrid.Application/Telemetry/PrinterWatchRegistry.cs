using OctaGrid.Protocol.AgentLink.Requests;

namespace OctaGrid.Application.Telemetry;

/// <summary>
/// Which printers each client connection (watcher) shows, and of which it has the console open, and through that what each
/// agent has to stream.
/// One per backend process, shared by every <see cref="Services.PrinterWatchService"/>. Thread-safe: the sets change
/// without waiting for an agent, and each agent is sent its set on its own, so one that does not answer holds up only
/// the watchers that need it.
/// </summary>
public sealed class PrinterWatchRegistry
{
    private readonly Dictionary<Guid, AgentEntry> _agents = [];
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, Watcher> _watchers = [];

    /// <summary>
    /// Replaces what a watcher shows.
    /// </summary>
    /// <param name="watcherId">The client connection.</param>
    /// <param name="printerAgents">Each printer the watcher shows, with the agent it is assigned to.</param>
    /// <param name="openConsoles">The printers whose console the watcher has open. Those it does not show are ignored.</param>
    /// <returns>
    /// The printers the watcher showed before, and every agent that has not confirmed its current set yet, also when
    /// another watcher changed it: that watcher may be gone. The caller sends them their set with
    /// <see cref="SendCurrentAsync"/>.
    /// </returns>
    public (IReadOnlySet<Guid> Previous, IReadOnlySet<Guid> UnconfirmedAgents) Replace(
        Guid watcherId, IReadOnlyDictionary<Guid, Guid> printerAgents, IReadOnlyCollection<Guid> openConsoles)
    {
        lock (_gate)
        {
            var before = WatchedByAgent();
            var previous = _watchers.TryGetValue(watcherId, out var old) ? old.PrinterAgents.Keys.ToHashSet() : [];

            if (printerAgents.Count == 0)
            {
                _watchers.Remove(watcherId);
            }
            else
            {
                _watchers[watcherId] = new Watcher(printerAgents, openConsoles.Where(printerAgents.ContainsKey).ToList());
            }

            var after = WatchedByAgent();
            foreach (var agentId in before.Keys.Union(after.Keys))
            {
                var was = before.GetValueOrDefault(agentId) ?? [];
                var now = after.GetValueOrDefault(agentId) ?? [];
                if (!was.SetEquals(now))
                {
                    Entry(agentId).Version++;
                }
            }

            return (previous, _agents.Where(a => !a.Value.IsConfirmed).Select(a => a.Key).ToHashSet());
        }
    }

    /// <summary>
    /// Makes sure the agent has its current set: waits for a send that is under way, and then sends the set as it is by
    /// then, unless that send already carried it. Sends to one agent never overlap, so an older set never arrives last.
    /// When <paramref name="send"/> throws, the set stays unconfirmed: whoever waits for it sends it next, and
    /// <see cref="Replace"/> returns the agent again.
    /// </summary>
    /// <param name="agentId">The agent.</param>
    /// <param name="send">Sends the agent the request with its complete set, empty when nobody shows any of its printers any more.</param>
    /// <param name="cancellationToken">Ends the wait for the agent's turn.</param>
    public async Task SendCurrentAsync(Guid agentId, Func<SetWatchedPrintersRequest, Task> send, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(send);

        AgentEntry agent;
        lock (_gate)
        {
            agent = Entry(agentId);
        }

        await agent.Turn.WaitAsync(cancellationToken);
        try
        {
            long version;
            SetWatchedPrintersRequest request;
            lock (_gate)
            {
                if (agent.IsConfirmed)
                {
                    return;
                }

                version = agent.Version;
                var streams = WatchedByAgent().GetValueOrDefault(agentId) ?? [];
                request = new SetWatchedPrintersRequest([.. streams.Where(s => !s.IsConsole).Select(s => s.PrinterId)])
                {
                    ConsolePrinterIds = [.. streams.Where(s => s.IsConsole).Select(s => s.PrinterId)],
                };
            }

            await send(request);

            lock (_gate)
            {
                agent.ConfirmedVersion = version;
            }
        }
        finally
        {
            agent.Turn.Release();
        }
    }

    private AgentEntry Entry(Guid agentId)
    {
        if (!_agents.TryGetValue(agentId, out var agent))
        {
            agent = new AgentEntry();
            _agents[agentId] = agent;
        }

        return agent;
    }

    // What each agent streams: the telemetry of a printer, and apart from it the console.
    private Dictionary<Guid, HashSet<(Guid PrinterId, bool IsConsole)>> WatchedByAgent()
    {
        var result = new Dictionary<Guid, HashSet<(Guid PrinterId, bool IsConsole)>>();
        foreach (var watcher in _watchers.Values)
        {
            foreach (var (printerId, agentId) in watcher.PrinterAgents)
            {
                if (!result.TryGetValue(agentId, out var streams))
                {
                    streams = [];
                    result[agentId] = streams;
                }

                streams.Add((printerId, IsConsole: false));
            }

            foreach (var printerId in watcher.OpenConsoles)
            {
                result[watcher.PrinterAgents[printerId]].Add((printerId, IsConsole: true));
            }
        }

        return result;
    }

    private sealed record Watcher(IReadOnlyDictionary<Guid, Guid> PrinterAgents, IReadOnlyList<Guid> OpenConsoles);

    private sealed class AgentEntry
    {
        /// <summary>The version of the set the agent confirmed last.</summary>
        public long ConfirmedVersion { get; set; }

        public bool IsConfirmed => ConfirmedVersion == Version;

        /// <summary>Held from reading the set until the agent confirmed it.</summary>
        public SemaphoreSlim Turn { get; } = new(1, 1);

        /// <summary>Goes up with every change of the set. A new agent has the empty set, which is version 0.</summary>
        public long Version { get; set; }
    }
}
