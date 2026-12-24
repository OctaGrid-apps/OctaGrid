using System.Threading.Channels;

namespace OctaGrid.Connectors.Tests;

/// <summary>A clock that stands still until a test lets the timeouts pass.</summary>
internal sealed class TimeoutClock : TimeProvider
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly Channel<Action> _timers = Channel.CreateUnbounded<Action>();
    private readonly TimeSpan? _only;

    /// <param name="only">When set, only timeouts of this length ever pass.</param>
    public TimeoutClock(TimeSpan? only = null)
    {
        _only = only;
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        if (_only is null || dueTime == _only)
        {
            _timers.Writer.TryWrite(() => callback(state));
        }

        return new IdleTimer();
    }

    /// <summary>
    /// Lets every timeout pass until <paramref name="timedOut"/> completes: a call can reach the server before its
    /// own timer exists. For a call that was answered it changes nothing.
    /// </summary>
    public async Task TimeOutUntilAsync(Task timedOut)
    {
        while (!timedOut.IsCompleted)
        {
            await Task.WhenAny(timedOut, _timers.Reader.WaitToReadAsync(Ct).AsTask());
            while (!timedOut.IsCompleted && _timers.Reader.TryRead(out var fire))
            {
                fire();
            }
        }

        await timedOut;
    }

    private sealed class IdleTimer : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
