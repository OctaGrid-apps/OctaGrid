using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Application.Agents;
using OctaGrid.Data;
using OctaGrid.Data.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink.Requests;

namespace OctaGrid.Application.PrintHistory;

/// <summary>
/// Gives print jobs their <see cref="PrintPicture"/>: asks the job's agent for the picture of the print its printer
/// reports (<see cref="GetPrintJobPictureRequest"/>), which is the started plate's when OctaGrid started it, and keeps a
/// scaled-down copy. Jobs whose source pictures have the
/// same bytes share one copy.
/// </summary>
public sealed class PrintPictures
{
    /// <summary>How long the agent may take to give the picture before the capture fails, to be retried.</summary>
    public static readonly TimeSpan AgentTimeout = TimeSpan.FromMinutes(2);

    // A running job is saved on every state change it follows, so attaching the picture can lose a race with one.
    private const int AttachAttempts = 3;

    private readonly OctaGridContext _context;
    private readonly IAgentLink _link;
    private readonly ILogger<PrintPictures> _logger;
    private readonly IPrintPictureStore _store;
    private readonly TimeProvider _time;

    public PrintPictures(
        OctaGridContext context, IAgentLink link, IPrintPictureStore store, TimeProvider? time = null, ILogger<PrintPictures>? logger = null)
    {
        _context = context;
        _link = link;
        _store = store;
        _time = time ?? TimeProvider.System;
        _logger = logger ?? NullLogger<PrintPictures>.Instance;
    }

    /// <summary>
    /// Captures the picture of a job that has none. Returns without one when the job, its printer, its agent or the
    /// picture is gone or was never there, or when the picture cannot be decoded.
    /// </summary>
    /// <exception cref="Extensions.Models.Exceptions.AgentUnavailableException">The job's agent cannot be reached.</exception>
    /// <exception cref="TimeoutException">The agent did not give the picture within <see cref="AgentTimeout"/>.</exception>
    /// <exception cref="Extensions.Models.Exceptions.StorageUnavailableException">The picture could not be stored.</exception>
    public async Task CaptureAsync(Guid printJobId, CancellationToken cancellationToken)
    {
        var job = await _context.PrintJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == printJobId, cancellationToken);
        if (job is not { PictureId: null, PrinterId: { } printerId, FileName: { } fileName })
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
        var reply = await _link.SendAsync(agentId.Value, new GetPrintJobPictureRequest(printerId, fileName, job.StartedAt), timeout.Token)
            .WaitAsync(AgentTimeout, _time, cancellationToken);
        if (reply.Thumbnail?.Data is not { Length: > 0 } source)
        {
            _logger.LogDebug("Printer {PrinterId} has no picture of print job {PrintJobId}", printerId, printJobId);
            return;
        }

        var picture = await FindOrAddAsync(job.WorkspaceId, source, cancellationToken);
        if (picture is null)
        {
            _logger.LogWarning("The picture of print job {PrintJobId} on printer {PrinterId} could not be read; the job has none", printJobId, printerId);
            return;
        }

        await AttachAsync(printJobId, picture, cancellationToken);
    }

    /// <summary>Whether the job still runs. A job that is gone does not.</summary>
    public Task<bool> IsRunningAsync(Guid printJobId, CancellationToken cancellationToken) =>
        _context.PrintJobs.AnyAsync(j => j.Id == printJobId && j.Outcome == null, cancellationToken);

    private async Task<PrintPicture?> FindOrAddAsync(Guid workspaceId, byte[] source, CancellationToken cancellationToken)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(source));
        for (var attempt = 1; ; attempt++)
        {
            var existing = await _context.PrintPictures
                .FirstOrDefaultAsync(p => p.WorkspaceId == workspaceId && p.SourceSha256 == hash, cancellationToken);
            if (existing is null)
            {
                return await AddAsync(workspaceId, hash, source, cancellationToken);
            }

            // Taken before the job shows it, so retention, which removes only pictures not taken since its cutoff,
            // leaves it alone; a removal that read it before conflicts on its version instead.
            existing.Take(_time.GetUtcNow());
            try
            {
                await _context.SaveChangesAsync(cancellationToken);
                return existing;
            }
            catch (ConflictException) when (attempt < AttachAttempts)
            {
                // Removed (or taken by another capture) since it was read: look again.
                _context.Entry(existing).State = EntityState.Detached;
            }
        }
    }

    private async Task<PrintPicture?> AddAsync(Guid workspaceId, string hash, byte[] source, CancellationToken cancellationToken)
    {
        if (PrintPictureEncoder.Encode(source) is not { } encoded)
        {
            return null;
        }

        var picture = PrintPicture.Create(
            Guid.CreateVersion7(), workspaceId, hash, EncodedPicture.ContentType, encoded.Width, encoded.Height, encoded.Data.Length,
            _time.GetUtcNow());
        // Stored before the row is saved, so no saved row is ever without its image.
        await _store.SaveAsync(workspaceId, picture.Id, encoded.Data, cancellationToken);
        _context.PrintPictures.Add(picture);
        try
        {
            await _context.SaveChangesAsync(cancellationToken);
            return picture;
        }
        catch (DbUpdateException)
        {
            _context.Entry(picture).State = EntityState.Detached;
            await DeleteUnsavedAsync(picture, cancellationToken);
            // Another capture of the same picture saved it first; any other failure keeps its own cause.
            if (await Find(workspaceId, hash, cancellationToken) is { } saved)
            {
                return saved;
            }

            throw;
        }
    }

    private async Task AttachAsync(Guid printJobId, PrintPicture picture, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            var job = await _context.PrintJobs.FirstOrDefaultAsync(j => j.Id == printJobId, cancellationToken);
            if (job is null || job.PictureId is not null)
            {
                return;
            }

            job.ShowPicture(picture);
            try
            {
                await _context.SaveChangesAsync(cancellationToken);
                _logger.LogInformation("Print job {PrintJobId} shows picture {PictureId}", printJobId, picture.Id);
                return;
            }
            catch (ConflictException) when (attempt < AttachAttempts)
            {
                // The failed save leaves the job and its staged outbox row tracked; the next one would save that row again.
                _context.ChangeTracker.Clear();
            }
        }
    }

    private Task<PrintPicture?> Find(Guid workspaceId, string hash, CancellationToken cancellationToken) =>
        _context.PrintPictures
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.WorkspaceId == workspaceId && p.SourceSha256 == hash, cancellationToken);

    private async Task DeleteUnsavedAsync(PrintPicture picture, CancellationToken cancellationToken)
    {
        try
        {
            await _store.DeleteAsync(picture.WorkspaceId, picture.Id, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Could not delete the image of unsaved print picture {PictureId}", picture.Id);
        }
    }
}
