using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Application.Agents;
using OctaGrid.Data;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.AgentLink.Replies;
using OctaGrid.Protocol.AgentLink.Requests;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Application.Events;

/// <summary>
/// Counts the days on which a printer is online while it leaves out actions users changed, and forgets those changes
/// once it has left one out on <see cref="Printer.DaysBeforeMissingActionIsForgotten"/> days
/// (<see cref="Printer.CountMissingActionsDay"/>). Checks the assigned agent's current inventory before counting. Every host runs
/// it next to the outbox; the agent gets the printer's settings again from the outbox when something is forgotten.
/// </summary>
public sealed class MissingPrinterActionsExpiry
{
    /// <summary>How long the loop waits between two passes; a day counts once however many passes see it.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    private static readonly TimeSpan InventoryReadTimeout = TimeSpan.FromSeconds(30);

    private readonly IAgentLink _link;
    private readonly ILogger<MissingPrinterActionsExpiry> _logger;
    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _time;

    public MissingPrinterActionsExpiry(IServiceScopeFactory scopes, IAgentLink link, TimeProvider? time = null,
        ILogger<MissingPrinterActionsExpiry>? logger = null)
    {
        _scopes = scopes;
        _link = link;
        _time = time ?? TimeProvider.System;
        _logger = logger ?? NullLogger<MissingPrinterActionsExpiry>.Instance;
    }

    /// <summary>Runs a pass at once and then every <see cref="Interval"/>, until cancelled.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await CountAsync(cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    _logger.LogWarning(ex, "Could not count the days printers left out changed actions; trying again later");
                }

                await Task.Delay(Interval, _time, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>Counts today for every online printer that leaves out changed actions, once.</summary>
    public async Task CountAsync(CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime);
        List<Guid> printerIds;
        await using (var scope = _scopes.CreateAsyncScope())
        {
            printerIds = await scope.ServiceProvider.GetRequiredService<OctaGridContext>().Printers.AsNoTracking()
                .Where(p => p.Status != null && p.Status.HasMissingActions)
                .Select(p => p.Id)
                .ToListAsync(cancellationToken);
        }

        // Each printer on its own: one whose save fails (a user changed it at the same moment) is counted next pass.
        foreach (var printerId in printerIds)
        {
            try
            {
                await using var scope = _scopes.CreateAsyncScope();
                var context = scope.ServiceProvider.GetRequiredService<OctaGridContext>();
                var candidate = await context.Printers.AsNoTracking().FirstOrDefaultAsync(p => p.Id == printerId, cancellationToken);
                if (candidate?.AgentId is not { } agentId || candidate.Status?.State is not { } state
                    || state is UniversalPrinterState.Offline or UniversalPrinterState.Connecting
                    || candidate.Status.MissingActions.All(a => a.CountedOn == today))
                {
                    continue;
                }

                PrinterActionsReply reply;
                using (var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    try
                    {
                        // WaitAsync ends the wait even when an extension ignores the token.
                        reply = await _link.SendAsync(agentId, new GetPrinterActionsRequest(printerId), readTimeout.Token)
                            .WaitAsync(InventoryReadTimeout, _time, cancellationToken);
                    }
                    catch (TimeoutException)
                    {
                        readTimeout.Cancel();
                        _logger.LogWarning("The agent did not return the actions of printer {PrinterId} in time; trying again later", printerId);
                        continue;
                    }
                }

                if (!reply.IsComplete || reply.Actions.Count > PrinterActionOverrideRules.MaxOrder
                    || !reply.Actions.All(a => PrinterActionOverrideRules.IsActionId(a.Id)))
                {
                    continue;
                }

                var printer = await context.Printers.FirstOrDefaultAsync(p => p.Id == printerId, cancellationToken);
                if (printer?.AgentId != agentId || printer.Version != candidate.Version
                    || printer.Status?.State is null or UniversalPrinterState.Offline or UniversalPrinterState.Connecting
                    || !printer.Status.MissingActions.SequenceEqual(candidate.Status.MissingActions))
                {
                    continue;
                }

                var offered = reply.Actions.Select(a => a.Id)
                    .Concat(printer.UserActions.Select(a => UserPrinterActionRules.ActionIdOf(a.Id))).ToHashSet(StringComparer.Ordinal);
                if (printer.CountMissingActionsDay(today, offered))
                {
                    await context.SaveChangesAsync(cancellationToken);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "Could not count the missing actions of printer {PrinterId}; trying again later", printerId);
            }
        }
    }
}
