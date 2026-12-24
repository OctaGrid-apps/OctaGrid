using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Data;

namespace OctaGrid.Application.Events;

/// <summary>
/// Deletes delivered events from the outbox once <see cref="Retention"/> has passed since their delivery, so the table
/// does not grow for ever. Events that still wait, and those given up after
/// <see cref="OutboxDispatcher.MaxAttempts"/>, are never deleted here.
/// </summary>
public sealed class OutboxExpiry : IBackendLoop
{
    /// <summary>How long the loop waits between two passes.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromHours(6);

    /// <summary>How long a delivered event is kept, to look into what happened.</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromDays(7);

    /// <summary>How many events one statement deletes, so that other saves do not wait long for the database.</summary>
    public const int BatchSize = 1000;

    private readonly ILogger<OutboxExpiry> _logger;
    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _time;

    public OutboxExpiry(IServiceScopeFactory scopes, TimeProvider? time = null, ILogger<OutboxExpiry>? logger = null)
    {
        _scopes = scopes;
        _time = time ?? TimeProvider.System;
        _logger = logger ?? NullLogger<OutboxExpiry>.Instance;
    }

    /// <summary>Runs a pass at once and then every <see cref="Interval"/>, until cancelled.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        // SQLite's async methods run synchronously, and a first pass over a large outbox would hold up the host's start.
        await Task.Yield();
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
                    _logger.LogWarning(ex, "Could not delete old delivered events from the outbox; trying again later");
                }

                await Task.Delay(Interval, _time, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>Deletes every event delivered longer ago than <see cref="Retention"/>, once.</summary>
    public async Task ExpireAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<OctaGridContext>();
        var deliveredBefore = _time.GetUtcNow() - Retention;
        var total = 0;
        int deleted;
        do
        {
            deleted = await context.OutboxMessages
                .Where(m => m.ProcessedAt < deliveredBefore)
                .OrderBy(m => m.Sequence)
                .Take(BatchSize)
                .ExecuteDeleteAsync(cancellationToken);
            total += deleted;
        }
        while (deleted == BatchSize);

        if (total > 0)
        {
            _logger.LogInformation("Deleted {EventCount} delivered events from the outbox", total);
        }
    }
}
