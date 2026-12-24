using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Application.Agents;
using OctaGrid.Data;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink.Replies;
using OctaGrid.Protocol.AgentLink.Requests;

namespace OctaGrid.Application.PrintHistory;

/// <summary>
/// Records on a print job what its file says about the print (<see cref="PrintJob.RecordFileDetails"/>), asked of the
/// job's agent once after the job started. A job whose printer had no such file is recorded as asked, so it is not
/// asked again.
/// </summary>
public sealed class PrintJobFileDetails
{
    /// <summary>How long the agent may take to read the file, which for a Bambu 3MF means a download over FTPS.</summary>
    public static readonly TimeSpan AgentTimeout = TimeSpan.FromMinutes(2);

    // The job is saved on every state change its printer reports, so a save may meet one.
    private const int SaveAttempts = 3;

    // A year: longer than any print, and well inside what a TimeSpan holds.
    private const double MaxPlannedSeconds = 365 * 24 * 3600;

    private readonly OctaGridContext _context;
    private readonly IAgentLink _link;
    private readonly ILogger<PrintJobFileDetails> _logger;
    private readonly TimeProvider _time;

    public PrintJobFileDetails(OctaGridContext context, IAgentLink link, TimeProvider? time = null, ILogger<PrintJobFileDetails>? logger = null)
    {
        _context = context;
        _link = link;
        _time = time ?? TimeProvider.System;
        _logger = logger ?? NullLogger<PrintJobFileDetails>.Instance;
    }

    /// <summary>
    /// Asks the job's agent for its file's details and records them. Returns without asking when they were recorded
    /// already, or when the job, its printer or its agent is gone.
    /// </summary>
    /// <exception cref="AgentUnavailableException">The job's agent cannot be reached.</exception>
    /// <exception cref="TimeoutException">The agent did not answer within <see cref="AgentTimeout"/>.</exception>
    public async Task RecordAsync(Guid printJobId, CancellationToken cancellationToken)
    {
        var job = await _context.PrintJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == printJobId, cancellationToken);
        if (job is not { FileDetailsRecorded: false, PrinterId: { } printerId, FileName: { } fileName })
        {
            return;
        }

        var agentId = await _context.Printers
            .Where(p => p.Id == printerId)
            .Select(p => p.AgentId)
            .FirstOrDefaultAsync(cancellationToken);
        if (agentId is null)
        {
            return;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(AgentTimeout);
        // Waited on with its own limit as well: a connector may not stop its read when the token is cancelled.
        var reply = await _link.SendAsync(agentId.Value, new GetPrintJobDetailsRequest(printerId, fileName, job.StartedPlate), timeout.Token)
            .WaitAsync(AgentTimeout, _time, cancellationToken);
        var details = reply.Details is { } read ? ToFileDetails(read) : null;

        for (var attempt = 1; ; attempt++)
        {
            var tracked = await _context.PrintJobs.FirstOrDefaultAsync(j => j.Id == printJobId, cancellationToken);
            if (tracked is null || tracked.FileDetailsRecorded)
            {
                return;
            }

            tracked.RecordFileDetails(details);
            try
            {
                await _context.SaveChangesAsync(cancellationToken);
                _logger.LogInformation("Recorded the file details of print job {PrintJobId}", printJobId);
                return;
            }
            catch (ConflictException)
            {
                // The failed save leaves the job and its staged outbox row tracked; another save on this
                // context, for this job or the next one, would save that row again.
                _context.ChangeTracker.Clear();
                if (attempt >= SaveAttempts)
                {
                    throw;
                }
            }
        }
    }

    private static PrintFileDetails ToFileDetails(PrintJobDetails read) =>
        new(
            read.FileName,
            read.FileSize,
            read.ModifiedAt,
            read.EstimatedTimeSeconds is { } seconds && double.IsFinite(seconds) && seconds is >= 0 and <= MaxPlannedSeconds
                ? TimeSpan.FromSeconds(seconds)
                : null,
            read.FilamentWeightGrams,
            read.FilamentLengthMm,
            read.MaterialType,
            read.Colors ?? []);
}
