using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Application.Events;
using OctaGrid.Data;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Application.PrintHistory;

/// <summary>
/// Applies each workspace's <see cref="PrintHistoryLimits.PictureRetention"/>: ended jobs that started before it stop
/// showing their picture. Then, whatever the retention, pictures no job shows are removed once
/// <see cref="UnshownGrace"/> has passed since a job last took them, as those left by a retention or by deleted jobs;
/// their images are deleted after the removal is saved (<see cref="PrintPictureRemover"/>). Job rows are never removed
/// here.
/// </summary>
public sealed class PrintPictureExpiry : IBackendLoop
{
    /// <summary>How long the loop waits between two passes.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromHours(6);

    /// <summary>
    /// How long a picture no job shows is kept after a job last took it: a capture takes a picture before its job
    /// shows it.
    /// </summary>
    public static readonly TimeSpan UnshownGrace = TimeSpan.FromHours(1);

    private const int BatchSize = 500;

    private readonly ILogger<PrintPictureExpiry> _logger;
    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _time;

    public PrintPictureExpiry(IServiceScopeFactory scopes, TimeProvider? time = null, ILogger<PrintPictureExpiry>? logger = null)
    {
        _scopes = scopes;
        _time = time ?? TimeProvider.System;
        _logger = logger ?? NullLogger<PrintPictureExpiry>.Instance;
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
                    await ExpireAsync(cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    _logger.LogWarning(ex, "Could not apply the print history's picture retention; trying again later");
                }

                await Task.Delay(Interval, _time, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>Applies the retention of every workspace that has pictures, and removes the pictures no job shows, once.</summary>
    public async Task ExpireAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<OctaGridContext>();
        var limits = scope.ServiceProvider.GetRequiredService<IPrintHistoryLimits>();
        var workspaceIds = await context.PrintPictures.AsNoTracking()
            .Select(p => p.WorkspaceId)
            .Distinct()
            .ToListAsync(cancellationToken);
        // Each workspace on its own: one that keeps failing must not keep the ones after it past their retention.
        // What a workspace leaves is done by the next pass.
        foreach (var workspaceId in workspaceIds)
        {
            try
            {
                var retention = (await limits.ForWorkspaceAsync(workspaceId, cancellationToken)).PictureRetention;
                await ExpireAsync(context, workspaceId, retention is { } kept ? _time.GetUtcNow() - kept : null, cancellationToken);
            }
            catch (ConflictException ex)
            {
                // A job or picture changed while it was read, as when a capture takes a picture being removed.
                context.ChangeTracker.Clear();
                _logger.LogInformation(ex, "Print history pictures of workspace {WorkspaceId} changed meanwhile; the rest expire later", workspaceId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                context.ChangeTracker.Clear();
                _logger.LogWarning(ex, "Could not apply the picture retention of workspace {WorkspaceId}; trying again later", workspaceId);
            }
        }
    }

    private async Task ExpireAsync(OctaGridContext context, Guid workspaceId, DateTimeOffset? cutoff, CancellationToken cancellationToken)
    {
        var forgotten = 0;
        while (cutoff is { } before)
        {
            // Only ended jobs: a running one is saved on every state change its printer reports, and one left running
            // for longer than the retention would make every batch conflict. It expires on a pass after it ends.
            var jobs = await context.PrintJobs
                .Where(j => j.WorkspaceId == workspaceId && j.PictureId != null && j.Outcome != null && j.StartedAt < before)
                .Take(BatchSize)
                .ToListAsync(cancellationToken);
            if (jobs.Count == 0)
            {
                break;
            }

            foreach (var job in jobs)
            {
                job.ForgetPicture();
            }

            await context.SaveChangesAsync(cancellationToken);
            context.ChangeTracker.Clear();
            forgotten += jobs.Count;
        }

        // Only pictures no job took lately: one a capture just made or found is about to be shown. A capture that takes
        // a picture after it was read here rotates its version, so its removal conflicts. Removing pictures by what no
        // job shows, rather than by the jobs above, also finishes what an earlier pass or a deletion of jobs left.
        var takenBefore = _time.GetUtcNow() - UnshownGrace;
        var removed = 0;
        while (true)
        {
            var pictures = await context.PrintPictures
                .Where(p => p.WorkspaceId == workspaceId && p.LastTakenAt < takenBefore && !context.PrintJobs.Any(j => j.PictureId == p.Id))
                .Take(BatchSize)
                .ToListAsync(cancellationToken);
            if (pictures.Count == 0)
            {
                break;
            }

            foreach (var picture in pictures)
            {
                picture.MarkRemoved();
            }

            context.PrintPictures.RemoveRange(pictures);
            await context.SaveChangesAsync(cancellationToken);
            context.ChangeTracker.Clear();
            removed += pictures.Count;
        }

        if (forgotten > 0 || removed > 0)
        {
            _logger.LogInformation(
                "Print history of workspace {WorkspaceId}: {JobCount} jobs stopped showing their picture, {PictureCount} pictures removed",
                workspaceId, forgotten, removed);
        }
    }
}
