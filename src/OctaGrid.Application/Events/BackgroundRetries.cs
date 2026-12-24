using Microsoft.Extensions.DependencyInjection;

namespace OctaGrid.Application.Events;

/// <summary>
/// Work that an event handler could not finish, kept in memory and tried again while the backend runs. A handler hands
/// its failure here instead of failing the event, because a failing delivery would hold up every event saved after it.
/// A restart forgets what is waiting.
/// </summary>
public abstract class BackgroundRetries<TKey> : IBackendLoop
    where TKey : notnull
{
    /// <summary>How long the first retry waits; it doubles while retries keep failing.</summary>
    public static readonly TimeSpan MinDelay = TimeSpan.FromSeconds(30);

    /// <summary>The longest wait between two rounds of retries.</summary>
    public static readonly TimeSpan MaxDelay = TimeSpan.FromMinutes(15);

    private readonly HashSet<TKey> _pending = [];
    private readonly IServiceScopeFactory _scopes;
    private readonly SemaphoreSlim _signal = new(0, 1);
    private readonly TimeProvider _time;

    protected BackgroundRetries(IServiceScopeFactory scopes, TimeProvider? time)
    {
        _scopes = scopes;
        _time = time ?? TimeProvider.System;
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

    /// <summary>Remembers an item to try again. The same item twice is kept once.</summary>
    public void Schedule(TKey key)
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
        TKey[] keys;
        lock (_pending)
        {
            keys = [.. _pending];
        }

        foreach (var key in keys)
        {
            try
            {
                // Each in its own scope: what a failed save leaves in a context must not be saved with the next item.
                await using var scope = _scopes.CreateAsyncScope();
                await RetryAsync(scope.ServiceProvider, key, cancellationToken);
                lock (_pending)
                {
                    _pending.Remove(key);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                StillFailing(ex, key);
            }
        }

        return PendingCount;
    }

    /// <summary>Tries one item, in a scope of its own. Returning means it is done and no longer waits; throwing keeps it waiting.</summary>
    protected abstract Task RetryAsync(IServiceProvider services, TKey key, CancellationToken cancellationToken);

    /// <summary>Reports a try that failed; the item keeps waiting.</summary>
    protected abstract void StillFailing(Exception exception, TKey key);
}
