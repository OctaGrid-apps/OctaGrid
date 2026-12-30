using Microsoft.Extensions.Logging;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink.Replies;

namespace OctaGrid.Agent.Core;

/// <summary>
/// One printer's camera, shared by everybody who watches it. The connector's stream runs only while pictures are asked
/// for: the first request starts it, and it stops <see cref="IdleLimit"/> after the last. Only the newest picture is
/// kept, so a slow reader skips pictures instead of falling behind.
/// </summary>
internal sealed class CameraFeed
{
    /// <summary>How long after the last request the camera is still kept, so that asking again does not reconnect.</summary>
    public static readonly TimeSpan IdleLimit = TimeSpan.FromSeconds(5);

    // A single damaged picture is skipped; a camera that sends nothing else is reported.
    private const int MaxRefusedInARow = 10;

    private sealed class Run
    {
        public bool Ended;
        public ITimer? IdleTimer;
        public CameraFrameReply? Latest;
        public TaskCompletionSource<CameraFrameReply> Next = NewSignal();
        public required CancellationTokenSource Stop;

        // Requests that have not returned yet, and those of them that Next will answer: one that was given a picture
        // counts as waiting until it goes on.
        public int Waiting;
        public int WaitingForNext;
    }

    private readonly Lock _lock = new();
    private readonly ILogger _logger;
    private readonly CancellationToken _sessionStopping;
    private readonly ICameraSource _source;
    private readonly TimeProvider _time;
    private Task _pump = Task.CompletedTask;
    private Run? _run;
    private long _sequence;

    public CameraFeed(ICameraSource source, TimeProvider time, ILogger logger, CancellationToken sessionStopping)
    {
        _source = source;
        _time = time;
        _logger = logger;
        _sessionStopping = sessionStopping;
    }

    /// <summary>The newest picture, or the next one when the newest is the one with <paramref name="seenSequence"/>.</summary>
    /// <exception cref="AppException">The camera sends no pictures. The next request connects to it again.</exception>
    public async Task<CameraFrameReply> NextAsync(long? seenSequence, CancellationToken cancellationToken)
    {
        Run run;
        Task<CameraFrameReply> next;
        lock (_lock)
        {
            if (_sessionStopping.IsCancellationRequested)
            {
                throw NotConnected();
            }

            run = _run ??= Start();
            if (run.Latest is { } latest && latest.Sequence != seenSequence)
            {
                RestartIdleTimer(run);
                return latest;
            }

            next = run.Next.Task;
            if (run.Ended)
            {
                _run = null;
            }

            run.Waiting++;
            run.WaitingForNext++;
        }

        try
        {
            return await next.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (_lock)
            {
                run.Waiting--;
                if (run.Next.Task == next)
                {
                    run.WaitingForNext--;
                }

                RestartIdleTimer(run);
            }
        }
    }

    private Run Start()
    {
        var run = new Run { Stop = CancellationTokenSource.CreateLinkedTokenSource(_sessionStopping) };
        run.IdleTimer = _time.CreateTimer(_ => StopIdle(run), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

        // On its own thread, because a connector may block before its first await.
        var previous = _pump;
        _pump = Task.Run(() => PumpAsync(run, previous, run.Stop.Token), CancellationToken.None);
        return run;
    }

    private void RestartIdleTimer(Run run)
    {
        if (_run == run && run.Waiting == 0)
        {
            run.IdleTimer?.Change(IdleLimit, Timeout.InfiniteTimeSpan);
        }
    }

    private void StopIdle(Run run)
    {
        lock (_lock)
        {
            if (_run != run || run.Waiting > 0)
            {
                return;
            }

            _run = null;
            if (!run.Ended)
            {
                _ = run.Stop.CancelAsync();
            }
        }
    }

    private async Task PumpAsync(Run run, Task previous, CancellationToken cancellationToken)
    {
        AppException reason;
        try
        {
            // A connector has one stream at a time, and the last one may still be closing.
            await previous.ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var refused = 0;
            await foreach (var jpeg in _source.StreamCameraAsync(cancellationToken).ConfigureAwait(false))
            {
                if (jpeg is not null && CameraFrameRules.IsAcceptable(jpeg))
                {
                    refused = 0;
                    Publish(run, jpeg);
                }
                else if (++refused == MaxRefusedInARow)
                {
                    throw new CameraUnavailableException("The camera sends pictures that cannot be shown.");
                }

                cancellationToken.ThrowIfCancellationRequested();
            }

            reason = new CameraUnavailableException("The camera closed the connection.");
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            reason = NotConnected();
        }
        catch (AppException ex)
        {
            reason = ex;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "A camera stream failed");
            reason = new CameraUnavailableException("The camera stopped sending pictures.");
        }

        End(run, reason);
    }

    private void Publish(Run run, byte[] jpeg)
    {
        TaskCompletionSource<CameraFrameReply> next;
        CameraFrameReply frame;
        lock (_lock)
        {
            frame = new CameraFrameReply(++_sequence, jpeg);
            run.Latest = frame;
            next = run.Next;
            run.Next = NewSignal();
            run.WaitingForNext = 0;
        }

        next.TrySetResult(frame);
    }

    private void End(Run run, AppException reason)
    {
        lock (_lock)
        {
            run.Ended = true;
            run.Next.TrySetException(reason);

            // Read here, because perhaps nobody asks for it.
            _ = run.Next.Task.Exception;

            // Without anybody it reaches it is kept for the next request: starting the stream anew instead would hide the
            // failure and connect again and again to a camera that fails after each picture.
            if (_run == run && run.WaitingForNext > 0)
            {
                _run = null;
            }
        }

        run.Stop.Dispose();
    }

    private static NotFoundException NotConnected() => new("The printer is not connected.");

    private static TaskCompletionSource<CameraFrameReply> NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
