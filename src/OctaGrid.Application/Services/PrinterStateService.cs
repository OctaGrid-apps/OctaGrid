using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Data;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.AgentLink.Notifications;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Application.Services;

/// <summary>
/// Applies the state changes an agent reports to the printer's <see cref="PrinterStatus"/> and
/// <see cref="PrintJob"/>s. Called on behalf of an agent, not a user, so it checks that the
/// reporting agent is the printer's agent instead of checking permissions.
/// </summary>
public sealed class PrinterStateService
{
    private readonly OctaGridContext _context;
    private readonly ILogger<PrinterStateService> _logger;

    public PrinterStateService(OctaGridContext context, ILogger<PrinterStateService>? logger = null)
    {
        _context = context;
        _logger = logger ?? NullLogger<PrinterStateService>.Instance;
    }

    /// <summary>
    /// Notes which of the actions users changed the printer still offers, as its agent listed them, so that changes to
    /// actions it keeps leaving out are forgotten later (<see cref="Printer.CountMissingActionsDay"/>). A report from an
    /// agent that does not run the printer, or one that is not a list of action ids, is ignored.
    /// </summary>
    public async Task RecordOfferedActions(Guid agentId, PrinterActionsOffered offered, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(offered);
        if (offered.ActionIds is null
            || offered.ActionIds.Count > PrinterActionOverrideRules.MaxOrder
            || !offered.ActionIds.All(PrinterActionOverrideRules.IsActionId))
        {
            _logger.LogWarning("Ignored a list of actions of printer {PrinterId} from agent {AgentId} that is not a list of action ids",
                offered.PrinterId, agentId);
            return;
        }

        var printer = await _context.Printers.FirstOrDefaultAsync(p => p.Id == offered.PrinterId, cancellationToken);
        if (printer is null || printer.AgentId != agentId)
        {
            _logger.LogDebug("Ignored the actions of printer {PrinterId} from agent {AgentId}, which does not run it",
                offered.PrinterId, agentId);
            return;
        }

        // The agent lists only its connector's actions; the ones users wrote are offered as long as they exist.
        var ids = offered.ActionIds.Concat(printer.UserActions.Select(a => UserPrinterActionRules.ActionIdOf(a.Id))).ToList();
        if (printer.ObserveOfferedActions(ids))
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
    }

    /// <summary>Applies a reported state change to the printer's status and print jobs.</summary>
    /// <param name="agentId">The agent that reported it.</param>
    /// <param name="change">What it reported.</param>
    /// <param name="startMatch">The same one for every try at recording this report.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    public async Task RecordStateChange(Guid agentId, PrinterStateChanged change, PrintStartMatch startMatch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(startMatch);

        var printer = await _context.Printers.FirstOrDefaultAsync(p => p.Id == change.PrinterId, cancellationToken);

        // The printer may have been deleted or moved to another agent since the report was sent.
        if (printer is null || printer.AgentId != agentId)
        {
            _logger.LogDebug("Ignored a state change of printer {PrinterId} from agent {AgentId}, which does not run it",
                change.PrinterId, agentId);
            return;
        }

        // Updates only the status row, so the printer's Version does not change.
        var isLatest = printer.ObserveState(change.Current, change.OccurredAt);

        // An agent that connects again sends its last changes, without a previous state. When the printer was moved to
        // another agent and back meanwhile, they can be from before a print that agent reported. A change with a previous
        // state is recorded also when it is older, as after the agent's clock was set back.
        var isOutdated = !isLatest && change.Previous is null;
        if (isOutdated && await IsNewerPrintKnownAsync(printer, change.OccurredAt, cancellationToken))
        {
            _logger.LogDebug("Ignored a change of printer {PrinterId} sent again by agent {AgentId}, which is older than what is known of its prints",
                change.PrinterId, agentId);
            return;
        }

        // A unique index keeps it to one.
        var current = await _context.PrintJobs
            .FirstOrDefaultAsync(j => j.PrinterId == change.PrinterId && j.Outcome == null, cancellationToken);
        var started = PrintJob.Follow(current, printer.WorkspaceId, change.PrinterId, printer.Name, ToObservation(change, isOutdated));

        // Found before the first save, so that a retry after either save keeps to the same start.
        var start = started is null ? null : await FindStartAsync(started, startMatch, cancellationToken);

        // EF does not know the unique index on running jobs is filtered, so it does not order ending the old job before
        // inserting the new one; ending it in a save of its own keeps that order. No transaction: the context signals
        // the outbox after each save, before a commit. If the second save fails, the next report starts the job.
        if (started is { IsRunning: true } && current is { IsRunning: false })
        {
            await _context.SaveChangesAsync(cancellationToken);
        }

        if (started is not null)
        {
            // A job OctaGrid started takes what the start chose. The start is removed in the job's own save, so a save
            // that fails keeps it for the next report; its Version makes that save fail with a ConflictException when a
            // newer start replaced it or another job took it since, so one start goes to one job.
            if (start is not null)
            {
                started.TakeStart(start);
                _context.PrintStarts.Remove(start);
            }

            _context.PrintJobs.Add(started);
        }

        if (!_context.ChangeTracker.HasChanges())
        {
            return;
        }

        await _context.SaveChangesAsync(cancellationToken);

        if (current is { IsRunning: false })
        {
            _logger.LogInformation("Print job {PrintJobId} on printer {PrinterId} ended: {Outcome}",
                current.Id, current.PrinterId, current.Outcome);
        }

        if (started is { IsRunning: true })
        {
            _logger.LogInformation("Print job {PrintJobId} started on printer {PrinterId}", started.Id, started.PrinterId);
        }
        else if (started is not null)
        {
            _logger.LogInformation("Print job {PrintJobId} on printer {PrinterId} was found already ended: {Outcome}",
                started.Id, started.PrinterId, started.Outcome);
        }
    }

    // Whether something is known of the printer's prints from after the time. The kept state alone does not tell when it is
    // one that says nothing about a print, such as offline.
    private async Task<bool> IsNewerPrintKnownAsync(Printer printer, DateTimeOffset at, CancellationToken cancellationToken) =>
        printer.Status?.State is not (UniversalPrinterState.Offline or UniversalPrinterState.Connecting or UniversalPrinterState.Preparing)
        || await _context.PrintJobs.AnyAsync(j => j.PrinterId == printer.Id && (j.StartedAt > at || j.EndedAt > at), cancellationToken);

    // The start command that began the job, or null when none did or when a newer one replaced the one an earlier try found.
    private async Task<PrintStart?> FindStartAsync(PrintJob job, PrintStartMatch startMatch, CancellationToken cancellationToken)
    {
        var start = await _context.PrintStarts.FirstOrDefaultAsync(s => s.PrinterId == job.PrinterId, cancellationToken);
        if (start is not null && !start.Began(job))
        {
            start = null;
        }

        return startMatch.Allows(start) ? start : null;
    }

    private static PrinterObservation ToObservation(PrinterStateChanged change, bool isOutdated) =>
        new(change.Current, change.OccurredAt)
        {
            Previous = change.Previous,
            IsOutdated = isOutdated,
            FileName = change.FileName,
            PrintDuration = change.Print?.PrintDuration,
            TotalDuration = change.Print?.TotalDuration,
            Progress = change.Print?.Progress,
            CurrentLayer = change.Print?.CurrentLayer,
            LayersCount = change.Print?.LayersCount,
            FilamentUsedMm = change.Print?.FilamentUsedMm,
            FailureMessage = change.Print?.FailureMessage,
        };
}
