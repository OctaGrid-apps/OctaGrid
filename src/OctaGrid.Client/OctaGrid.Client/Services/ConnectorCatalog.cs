using System.Collections.Immutable;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Client.Contracts;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Agents;

namespace OctaGrid.Client.Services;

/// <summary>Sent after the connectors the client knows changed, on the thread that changed them.</summary>
public sealed class ConnectorCatalogChanged
{
    public static readonly ConnectorCatalogChanged Instance = new();

    private ConnectorCatalogChanged()
    {
    }
}

/// <summary>
/// The connectors of every agent the user can see, kept so views can name a printer's connector and check its
/// capabilities without waiting. Each agent has its own set (extensions are installed per agent), so they are kept
/// per agent, and one agent is read again when the backend says that its set changed.
/// <para>
/// Use it from the UI thread. Its refreshes start there (at startup, and from the message the client's message
/// handler posts there), so they finish there and <see cref="ConnectorCatalogChanged"/> reaches view models on it.
/// </para>
/// </summary>
public sealed class ConnectorCatalog
{
    /// <summary>How long <see cref="LoadAsync"/> waits before its first retry.</summary>
    public static readonly TimeSpan FirstRetryDelay = TimeSpan.FromSeconds(2);

    /// <summary>The longest <see cref="LoadAsync"/> waits between retries.</summary>
    public static readonly TimeSpan MaxRetryDelay = TimeSpan.FromMinutes(1);

    private readonly IPrinterCommandsClient _commands;
    private readonly Dictionary<Guid, long> _keptReads = [];
    private readonly ILogger<ConnectorCatalog> _logger;
    private readonly TimeProvider _time;
    private readonly IWorkspacesClient _workspaces;
    private volatile ImmutableDictionary<Guid, IReadOnlyList<ConnectorDescriptor>> _byAgent = [];
    private long _reads;

    public ConnectorCatalog(
        IPrinterCommandsClient commands,
        IWorkspacesClient workspaces,
        ILogger<ConnectorCatalog>? logger = null,
        TimeProvider? time = null)
    {
        _commands = commands;
        _workspaces = workspaces;
        _logger = logger ?? NullLogger<ConnectorCatalog>.Instance;
        _time = time ?? TimeProvider.System;
        WeakReferenceMessenger.Default.Register<AgentConnectorsChangedMessage>(this, (_, message) => _ = RefreshQuietlyAsync(message.AgentId));
    }

    /// <summary>
    /// Every known connector once, by id; the first agent that offers it describes it. Empty until the first
    /// <see cref="RefreshAsync(CancellationToken)"/> finished.
    /// <para>
    /// Only for lists that do not depend on an agent (filters, the connector picker). What a printer can do depends
    /// on its own agent's version of the connector, and so do its settings: use <see cref="Find"/> for that.
    /// </para>
    /// </summary>
    public IReadOnlyList<ConnectorDescriptor> Connectors =>
        _byAgent.OrderBy(pair => pair.Key)
            .SelectMany(pair => pair.Value)
            .DistinctBy(c => c.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// The connector with that id as the agent offers it, or null when the printer has no agent, the agent was not
    /// read yet or does not offer it.
    /// </summary>
    public ConnectorDescriptor? Find(Guid? agentId, string connectorId) =>
        agentId is { } id
            ? ForAgent(id).FirstOrDefault(c => string.Equals(c.Id, connectorId, StringComparison.OrdinalIgnoreCase))
            : null;

    /// <summary>The connectors one agent offers, or none when it was not read yet.</summary>
    public IReadOnlyList<ConnectorDescriptor> ForAgent(Guid agentId) => _byAgent.GetValueOrDefault(agentId, []);

    /// <summary>
    /// Reads the connectors of every agent the user can see, and reads again with a growing delay until those of
    /// every agent are known, or until cancelled.
    /// </summary>
    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        var delay = FirstRetryDelay;
        while (!await RefreshAsync(cancellationToken))
        {
            await Task.Delay(delay, _time, cancellationToken);
            delay = delay * 2 < MaxRetryDelay ? delay * 2 : MaxRetryDelay;
        }
    }

    /// <summary>
    /// Reads the connectors of every agent the user can see, one call per workspace. An agent the backend does not know
    /// the connectors of keeps what was read before, so one offline agent does not hide the connectors of the others.
    /// </summary>
    /// <returns>True when every workspace could be read and the connectors of every agent are known.</returns>
    public async Task<bool> RefreshAsync(CancellationToken cancellationToken)
    {
        var read = ++_reads;
        var known = new HashSet<Guid>();
        var complete = true;
        var allRead = true;
        try
        {
            foreach (var workspace in await _workspaces.GetWorkspaceListAsync(cancellationToken))
            {
                if (await ReadWorkspaceAsync(workspace.Id, cancellationToken) is not { } agents)
                {
                    allRead = false;
                    continue;
                }

                foreach (var agent in agents)
                {
                    known.Add(agent.AgentId);
                    if (agent.Connectors is { } connectors)
                    {
                        Keep(agent.AgentId, connectors, read);
                    }
                    else
                    {
                        complete = false;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Could not read the workspaces to load the connectors of their agents");
            return false;
        }

        if (allRead)
        {
            _byAgent = _byAgent.RemoveRange(_byAgent.Keys.Where(id => !known.Contains(id) && _keptReads.GetValueOrDefault(id) <= read));
        }

        Notify();
        return complete && allRead;
    }

    /// <summary>Reads the connectors of one agent again.</summary>
    public async Task RefreshAsync(Guid agentId, CancellationToken cancellationToken)
    {
        var read = ++_reads;
        Keep(agentId, await _commands.GetConnectorsAsync(agentId, cancellationToken), read);
        Notify();
    }

    /// <summary>Replaces what is known about one agent's connectors.</summary>
    public void Set(Guid agentId, IReadOnlyList<ConnectorDescriptor> connectors)
    {
        ArgumentNullException.ThrowIfNull(connectors);
        Keep(agentId, connectors, ++_reads);
        Notify();
    }

    private async Task<IReadOnlyList<AgentConnectorsResponse>?> ReadWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken)
    {
        try
        {
            return await _commands.GetWorkspaceConnectorsAsync(workspaceId, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Could not read the connectors of the agents in workspace {WorkspaceId}", workspaceId);
            return null;
        }
    }

    private async Task RefreshQuietlyAsync(Guid agentId)
    {
        try
        {
            await RefreshAsync(agentId, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read the connectors of agent {AgentId}", agentId);

            // The agent can have gone offline since, and it is not announced again when it returns with the same
            // connectors. The list of its workspace still has them.
            await RefreshAsync(CancellationToken.None);
        }
    }

    // Reads overlap: one that began before an agent's change can end after the read that the change caused.
    private void Keep(Guid agentId, IReadOnlyList<ConnectorDescriptor> connectors, long read)
    {
        if (read >= _keptReads.GetValueOrDefault(agentId))
        {
            _keptReads[agentId] = read;
            _byAgent = _byAgent.SetItem(agentId, connectors);
        }
    }

    private static void Notify() => WeakReferenceMessenger.Default.Send(ConnectorCatalogChanged.Instance);
}
