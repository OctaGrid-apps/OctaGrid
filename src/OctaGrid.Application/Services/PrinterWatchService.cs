using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Application.Agents;
using OctaGrid.Application.Telemetry;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink.Requests;
using OctaGrid.Protocol.Messaging;
using OctaGrid.Protocol.Permissions;

namespace OctaGrid.Application.Services;

/// <summary>
/// Which printers a client shows. A client sets the whole list whenever it changes; it gets the state and recent
/// history of the printers it starts showing, and the agents stream live telemetry only for printers some client shows,
/// and console lines only for printers whose console some client has open.
/// </summary>
public sealed class PrinterWatchService
{
    /// <summary>How long an agent may take to confirm its set when the client that changed it does not wait for it.</summary>
    public static readonly TimeSpan BackgroundSendTimeout = TimeSpan.FromSeconds(30);

    private readonly IAgentLink _link;
    private readonly ILogger<PrinterWatchService> _logger;
    private readonly PrinterRouting _routing;
    private readonly PrinterWatchRegistry _registry;
    private readonly TimeProvider _time;

    public PrinterWatchService(
        PrinterRouting routing,
        IAgentLink link,
        PrinterWatchRegistry registry,
        TimeProvider? time = null,
        ILogger<PrinterWatchService>? logger = null)
    {
        _routing = routing;
        _link = link;
        _registry = registry;
        _time = time ?? TimeProvider.System;
        _logger = logger ?? NullLogger<PrinterWatchService>.Instance;
    }

    /// <summary>
    /// Replaces the printers a client connection shows, and returns the state and history of those it did not show
    /// before. A printer the user may not view, without an agent, or whose agent cannot be reached comes back offline
    /// with no history and is not streamed; such a printer does not fail the call for the others.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="watcherId">The client connection. Each connection has its own list.</param>
    /// <param name="printerIds">Every printer the connection shows; empty to show none.</param>
    /// <param name="consoleIds">Those of <paramref name="printerIds"/> whose console the connection has open; others are ignored.</param>
    /// <param name="resume">
    /// Printers the connection wants the state of again although it may already show them, each with the time of the last
    /// history sample it has: they are returned with only the history after it.
    /// </param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<IReadOnlyList<PrinterBackfill>> Watch(
        Guid userId,
        Guid watcherId,
        IReadOnlyCollection<Guid> printerIds,
        IReadOnlyCollection<Guid> consoleIds,
        IReadOnlyDictionary<Guid, DateTimeOffset>? resume,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(printerIds);
        ArgumentNullException.ThrowIfNull(consoleIds);

        var wanted = printerIds.Distinct().ToList();
        var agents = await _routing.AllowedAgentsOf(userId, wanted, Permission.View, cancellationToken);

        var (previous, unconfirmedAgents) = _registry.Replace(watcherId, agents, consoleIds);

        var needed = wanted.Where(id => !previous.Contains(id) || resume?.ContainsKey(id) == true).ToList();
        var queries = needed
            .Where(agents.ContainsKey)
            .ToLookup(id => agents[id], id => new PrinterBackfillQuery(id, resume?.GetValueOrDefault(id)));

        var shownAgents = agents.Values.ToHashSet();
        foreach (var agentId in unconfirmedAgents.Where(id => !shownAgents.Contains(id)))
        {
            _ = SendInBackground(agentId);
        }

        // Side by side, so the slowest agent sets the time and not the number of agents.
        var answers = await Task.WhenAll(unconfirmedAgents
            .Where(shownAgents.Contains)
            .Union(queries.Select(q => q.Key))
            .Select(agentId => StreamAndRead(agentId, unconfirmedAgents.Contains(agentId), [.. queries[agentId]], cancellationToken)));

        var backfills = needed.ToDictionary(id => id, Offline);
        foreach (var backfill in answers.SelectMany(a => a).Where(b => backfills.ContainsKey(b.PrinterId)))
        {
            backfills[backfill.PrinterId] = backfill;
        }

        return needed.Select(id => backfills[id]).ToList();
    }

    private static PrinterBackfill Offline(Guid printerId) => new(printerId, new PrinterTelemetry(printerId), []);

    // Streaming starts before the history is read, so nothing falls between the two; the client drops what it gets twice
    // by the sample time. An agent that is not connected must not stop the client from showing the printers of the
    // others: its printers show as offline. Sending the watched list to an agent when it connects belongs to the
    // Remote-mode agent hub.
    private async Task<IReadOnlyList<PrinterBackfill>> StreamAndRead(
        Guid agentId, bool unconfirmed, IReadOnlyList<PrinterBackfillQuery> queries, CancellationToken cancellationToken)
    {
        try
        {
            if (unconfirmed)
            {
                await SendWatched(agentId, cancellationToken);
            }

            return queries.Count == 0
                ? []
                : (await _link.SendAsync(agentId, new GetPrinterBackfillRequest(queries), cancellationToken)).Printers;
        }
        catch (AgentUnavailableException)
        {
            _logger.LogInformation("Agent {AgentId} is not connected; its printers are shown as offline", agentId);
            return [];
        }
    }

    // For an agent whose printers the client does not show, or no longer: nothing it shows depends on the answer, so a
    // silent agent must not hold up its call. After a failure the next call of any client sends the set again. Uses
    // nothing of the call's scope, which may end first.
    private async Task SendInBackground(Guid agentId)
    {
        try
        {
            // The request's own deadline starts only once it is sent. This also limits the wait for the agent's turn.
            using var timeout = new CancellationTokenSource(BackgroundSendTimeout, _time);
            await SendWatched(agentId, timeout.Token);
        }
        catch (AgentUnavailableException)
        {
            _logger.LogDebug("Agent {AgentId} is not connected; it streams nothing", agentId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not tell agent {AgentId} which printers are still shown", agentId);
        }
    }

    private Task SendWatched(Guid agentId, CancellationToken cancellationToken) =>
        _registry.SendCurrentAsync(
            agentId, request => _link.SendAsync(agentId, request, cancellationToken), cancellationToken);
}
