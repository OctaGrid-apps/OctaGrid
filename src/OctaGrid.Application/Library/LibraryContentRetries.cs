using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace OctaGrid.Application.Library;

/// <summary>
/// Library content whose deletion failed, kept in memory and tried again while the backend runs, so that storage which
/// is unavailable does not hold up the outbox's other events. A restart forgets what is waiting: that content stays in
/// the storage. Every host that runs <see cref="Events.OutboxDispatcher"/> also runs <see cref="RunAsync"/>.
/// </summary>
public sealed class LibraryContentRetries
{
    /// <summary>How long the first retry waits; it doubles while retries keep failing.</summary>
    public static readonly TimeSpan MinDelay = TimeSpan.FromSeconds(30);

    /// <summary>The longest wait between two rounds of retries.</summary>
    public static readonly TimeSpan MaxDelay = TimeSpan.FromMinutes(15);

    private readonly ILogger<LibraryContentRetries> _logger;
    private readonly HashSet<LibraryFileKey> _pending = [];
    private readonly IServiceScopeFactory _scopes;
    private readonly SemaphoreSlim _signal = new(0, 1);
    private readonly TimeProvider _time;

    public LibraryContentRetries(IServiceScopeFactory scopes, TimeProvider? time = null, ILogger<LibraryContentRetries>? logger = null)
    {
        _scopes = scopes;
        _time = time ?? TimeProvider.System;
        _logger = logger ?? NullLogger<LibraryContentRetries>.Instance;
    }

    /// <summary>How many items wait for another try.</summary>
    public int PendingCount
    {
        get
        {
            lock (_pending)
            {
                return _pending.Count;
            }
        }
    }

    /// <summary>Remembers an item to delete again. The same item twice is kept once.</summary>
    public void Schedule(LibraryFileKey key)
    {
        lock (_pending)
        {
            _pending.Add(key);
        }

        try
        {
            _signal.Release();
        }
        catch (SemaphoreFullException)
        {
        }
    }

    /// <summary>Tries what waits again, with growing pauses, until cancelled.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var delay = MinDelay;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                while (PendingCount == 0)
                {
                    delay = MinDelay;
                    await _signal.WaitAsync(cancellationToken);
                }

                await Task.Delay(delay, _time, cancellationToken);
                delay = await RetryPendingAsync(cancellationToken) > 0
                    ? TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaxDelay.Ticks))
                    : MinDelay;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>Tries every waiting item once.</summary>
    /// <returns>How many items still wait.</returns>
    public async Task<int> RetryPendingAsync(CancellationToken cancellationToken)
    {
        LibraryFileKey[] keys;
        lock (_pending)
        {
            keys = [.. _pending];
        }

        await using var scope = _scopes.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<ILibraryFileStore>();
        foreach (var key in keys)
        {
            try
            {
                await store.DeleteAsync(key, cancellationToken);
                lock (_pending)
                {
                    _pending.Remove(key);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "Could not delete the {Item} of library file {FileId} yet; trying again later", key.Item, key.FileId);
            }
        }

        return PendingCount;
    }
}
