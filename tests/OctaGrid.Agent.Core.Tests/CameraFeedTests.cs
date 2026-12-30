using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Testing;

namespace OctaGrid.Agent.Core.Tests;

/// <summary>One connection to a camera serves everybody who watches, and only while somebody does.</summary>
public sealed class CameraFeedTests : IDisposable
{
    private readonly FakeCamera _camera = new();
    private readonly CancellationTokenSource _session = new();
    private readonly ManualTimeProvider _time = new();
    private readonly CameraFeed _feed;

    public CameraFeedTests()
    {
        _feed = new CameraFeed(_camera, _time, NullLogger.Instance, _session.Token);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _session.Dispose();

    [Fact]
    public async Task Everybody_who_waits_gets_the_next_picture_from_one_connection()
    {
        var first = _feed.NextAsync(null, Ct);
        var second = _feed.NextAsync(null, Ct);
        var stream = await _camera.OpenedAsync();
        stream.Send(Jpeg(1));

        Assert.Equal(Jpeg(1), (await first).Jpeg);
        Assert.Equal(await first, await second);
        Assert.Equal(1, _camera.Connections);
    }

    [Fact]
    public async Task A_picture_that_was_seen_is_not_sent_again_and_one_that_was_missed_is_skipped()
    {
        var pending = _feed.NextAsync(null, Ct);
        var stream = await _camera.OpenedAsync();
        stream.Send(Jpeg(1));
        var seen = await pending;

        var next = _feed.NextAsync(seen.Sequence, Ct);
        Assert.False(next.IsCompleted);
        stream.Send(Jpeg(2));
        var second = await next;
        var third = _feed.NextAsync(second.Sequence, Ct);
        stream.Send(Jpeg(3));
        await third;

        Assert.Equal(Jpeg(2), second.Jpeg);
        Assert.Equal(Jpeg(3), (await _feed.NextAsync(seen.Sequence, Ct)).Jpeg);
    }

    [Fact]
    public async Task The_connection_closes_shortly_after_the_last_request_and_opens_again_for_the_next()
    {
        var pending = _feed.NextAsync(null, Ct);
        var stream = await _camera.OpenedAsync();
        stream.Send(Jpeg(1));
        var seen = await pending;

        _time.Advance(CameraFeed.IdleLimit - TimeSpan.FromSeconds(1));
        Assert.False(stream.Closed.IsCompleted);
        _time.Advance(TimeSpan.FromSeconds(1));
        await stream.Closed.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        var again = _feed.NextAsync(seen.Sequence, Ct);
        (await _camera.OpenedAsync()).Send(Jpeg(2));
        Assert.Equal(Jpeg(2), (await again).Jpeg);
        Assert.Equal(2, _camera.Connections);
    }

    [Fact]
    public async Task A_request_that_still_waits_keeps_the_connection_and_a_cancelled_one_does_not()
    {
        using var caller = new CancellationTokenSource();
        var pending = _feed.NextAsync(null, caller.Token);
        var stream = await _camera.OpenedAsync();
        _time.Advance(CameraFeed.IdleLimit * 3);
        Assert.False(stream.Closed.IsCompleted);

        await caller.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        _time.Advance(CameraFeed.IdleLimit);

        await stream.Closed.WaitAsync(TimeSpan.FromSeconds(5), Ct);
    }

    [Fact]
    public async Task A_failure_reaches_who_waits_and_the_next_request_connects_again()
    {
        var pending = _feed.NextAsync(null, Ct);
        (await _camera.OpenedAsync()).Fail(new CameraUnavailableException("No signal."));

        Assert.Equal("No signal.", (await Assert.ThrowsAsync<CameraUnavailableException>(() => pending)).Message);

        var again = _feed.NextAsync(null, Ct);
        (await _camera.OpenedAsync()).Send(Jpeg(1));
        Assert.Equal(Jpeg(1), (await again).Jpeg);
    }

    [Fact]
    public async Task A_failure_while_nobody_waited_is_told_once_instead_of_connecting_again_at_once()
    {
        var pending = _feed.NextAsync(null, Ct);
        var stream = await _camera.OpenedAsync();
        stream.Send(Jpeg(1));
        var seen = await pending;
        stream.Fail(new CameraUnavailableException("No signal."));
        await stream.Closed.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        await Assert.ThrowsAsync<CameraUnavailableException>(() => _feed.NextAsync(seen.Sequence, Ct));
        Assert.Equal(1, _camera.Connections);
        _ = _feed.NextAsync(seen.Sequence, Ct);
        await _camera.OpenedAsync();
        Assert.Equal(2, _camera.Connections);
    }

    [Fact]
    public async Task A_failure_right_after_a_picture_is_told_to_the_next_request()
    {
        // Again and again, because the failure has to arrive before the reader of the picture goes on.
        for (var i = 1; i <= 200; i++)
        {
            var pending = _feed.NextAsync(null, Ct);
            var stream = await _camera.OpenedAsync();
            stream.Send(Jpeg(1));
            stream.Fail(new CameraUnavailableException("No signal."));
            var seen = await pending;

            await Assert.ThrowsAsync<CameraUnavailableException>(() => _feed.NextAsync(seen.Sequence, Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct));
            Assert.Equal(i, _camera.Connections);
        }
    }

    [Fact]
    public async Task A_new_connection_waits_until_the_last_one_has_closed()
    {
        var pending = _feed.NextAsync(null, Ct);
        var stream = await _camera.OpenedAsync();
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        stream.Cleanup = cleanup.Task;
        stream.Send(Jpeg(1));
        var seen = await pending;
        _time.Advance(CameraFeed.IdleLimit);
        await stream.Closing.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        var again = _feed.NextAsync(seen.Sequence, Ct);
        for (var i = 0; i < 1000; i++)
        {
            await Task.Yield();
        }

        Assert.Equal(1, _camera.Connections);
        cleanup.SetResult();
        (await _camera.OpenedAsync()).Send(Jpeg(2));
        Assert.Equal(Jpeg(2), (await again).Jpeg);
    }

    [Fact]
    public async Task An_unexpected_error_is_not_shown_as_it_is()
    {
        var pending = _feed.NextAsync(null, Ct);
        (await _camera.OpenedAsync()).Fail(new InvalidOperationException("http://user:secret@camera"));

        var error = await Assert.ThrowsAsync<CameraUnavailableException>(() => pending);
        Assert.DoesNotContain("secret", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_damaged_picture_is_skipped_and_a_camera_that_sends_nothing_else_fails()
    {
        var pending = _feed.NextAsync(null, Ct);
        var stream = await _camera.OpenedAsync();
        stream.Send([1, 2, 3]);
        stream.Send(Jpeg(1));
        var seen = await pending;
        Assert.Equal(Jpeg(1), seen.Jpeg);

        var next = _feed.NextAsync(seen.Sequence, Ct);
        for (var i = 0; i < 10; i++)
        {
            stream.Send([1, 2, 3]);
        }

        await Assert.ThrowsAsync<CameraUnavailableException>(() => next);
    }

    [Fact]
    public async Task The_end_of_the_session_ends_the_connection_and_every_request()
    {
        var pending = _feed.NextAsync(null, Ct);
        var stream = await _camera.OpenedAsync();

        await _session.CancelAsync();

        await Assert.ThrowsAsync<NotFoundException>(() => pending);
        await stream.Closed.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await Assert.ThrowsAsync<NotFoundException>(() => _feed.NextAsync(null, Ct));
    }

    internal static byte[] Jpeg(byte id) =>
        [0xFF, 0xD8, 0xFF, 0xC0, 0x00, 0x0B, 0x08, 0x00, 0x10, 0x00, 0x10, 0x01, 0x01, 0x11, 0x00, id];

    internal sealed class FakeCamera : ICameraSource
    {
        private readonly Channel<OpenStream> _opened = Channel.CreateUnbounded<OpenStream>();
        private int _connections;

        public int Connections => Volatile.Read(ref _connections);

        public Task<OpenStream> OpenedAsync() => _opened.Reader.ReadAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);

        public Task<PrinterCamera?> GetCameraAsync(CancellationToken cancellationToken) =>
            Task.FromResult<PrinterCamera?>(new PrinterCamera { Rotation = 90 });

        public async IAsyncEnumerable<byte[]> StreamCameraAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _connections);
            var stream = new OpenStream();
            _opened.Writer.TryWrite(stream);
            try
            {
                await foreach (var frame in stream.Frames.Reader.ReadAllAsync(cancellationToken))
                {
                    yield return frame;
                }
            }
            finally
            {
                stream.SetClosing();
                await stream.Cleanup;
                stream.SetClosed();
            }
        }
    }

    internal sealed class OpenStream
    {
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly TaskCompletionSource _closing = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>What closing the connection waits for.</summary>
        public Task Cleanup { get; set; } = Task.CompletedTask;

        public Task Closed => _closed.Task;

        public Task Closing => _closing.Task;

        public Channel<byte[]> Frames { get; } = Channel.CreateUnbounded<byte[]>();

        public void Fail(Exception exception) => Frames.Writer.Complete(exception);

        public void Send(byte[] frame) => Frames.Writer.TryWrite(frame);

        public void SetClosed() => _closed.TrySetResult();

        public void SetClosing() => _closing.TrySetResult();
    }
}
