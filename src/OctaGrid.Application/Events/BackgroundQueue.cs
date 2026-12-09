using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;

namespace OctaGrid.Application.Events;

/// <summary>
/// Work an event handler hands off instead of doing it, taken one item at a time while the backend runs, so that work
/// which waits on a printer or an agent does not hold up every event saved after it. An item that fails goes to its
/// <see cref="BackgroundRetries{TKey}"/>. A restart forgets what is waiting, like the retries. Every host that runs
/// <see cref="OutboxDispatcher"/> also runs each of these.
/// </summary>
public abstract class BackgroundQueue<TKey>
    where TKey : notnull
{
    private readonly Channel<TKey> _queue = Channel.CreateUnbounded<TKey>(new UnboundedChannelOptions { SingleReader = true });
    private readonly BackgroundRetries<TKey> _retries;
    private readonly IServiceScopeFactory _scopes;

    protected BackgroundQueue(IServiceScopeFactory scopes, BackgroundRetries<TKey> retries)
    {
        _scopes = scopes;
        _retries = retries;
    }

    /// <summary>Queues an item and returns at once.</summary>
    public void Enqueue(TKey key) => _queue.Writer.TryWrite(key);

    /// <summary>Works through what is queued, in order, until cancelled.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var key in _queue.Reader.ReadAllAsync(cancellationToken))
            {
                await RunOneAsync(key, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>Works through what is queued now, and returns. For tests, which do not run the loop.</summary>
    public async Task ProcessPendingAsync(CancellationToken cancellationToken)
    {
        while (_queue.Reader.TryRead(out var key))
        {
            await RunOneAsync(key, cancellationToken);
        }
    }

    /// <summary>Does the work of one item, in a scope of its own.</summary>
    protected abstract Task ProcessAsync(IServiceProvider services, TKey key, CancellationToken cancellationToken);

    /// <summary>Reports an item whose work failed and is tried again later.</summary>
    protected abstract void Failed(Exception exception, TKey key);

    private async Task RunOneAsync(TKey key, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            await ProcessAsync(scope.ServiceProvider, key, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            Failed(ex, key);
            _retries.Schedule(key);
        }
    }
}
