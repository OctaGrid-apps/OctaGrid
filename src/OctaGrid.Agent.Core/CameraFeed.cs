using Microsoft.Extensions.Logging;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink.Replies;

namespace OctaGrid.Agent.Core;

/// <summary>
/// Shares one printer's camera between all its viewers. The connector's stream starts with the first request and stops
/// <see cref="IdleLimit"/> after the last. Only the newest picture is kept, so a slow reader skips pictures instead of
/// falling behind.
/// </summary>
internal sealed class CameraFeed
{
    /// <summary>How long the stream stays open after the last request, so that the next one does not reconnect.</summary>
    public static readonly TimeSpan IdleLimit = TimeSpan.FromSeconds(5);

    // Single damaged pictures are skipped, but a camera that sends nothing else is reported.
    private const int MaxRefusedInARow = 10;

    private sealed class Run
    {
        public bool Ended;
        public ITimer? IdleTimer;
        public CameraFrameReply? Latest;
        public TaskCompletionSource<CameraFrameReply> Next = NewSignal();
        public required CancellationTokenSource Stop;

        // Waiting counts the requests that have not returned yet, including those already given a picture.
        // WaitingForNext counts only those that Next will answer.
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

    /// <summary>
    /// Returns the newest picture, or waits for the next one when the newest is <paramref name="seenSequence"/>.
    /// </summary>
    /// <exception cref="AppException">The camera sends no pictures. The next request reconnects to it.</exception>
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

        // Runs on the thread pool, because a connector may block before its first await.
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
            // A connector has at most one stream at a time, and the previous one may still be closing.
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

            // Marks the exception as observed, because there may be no reader.
            _ = run.Next.Task.Exception;

            // An error that reaches no reader is kept for the next request. Restarting the stream instead would hide
            // the failure and reconnect repeatedly to a camera that fails after each picture.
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
