using System.Threading.Channels;
using OctaGrid.Connectors.Moonraker;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Connectors.Tests;

/// <summary>
/// Klipper says when it is ready, and the session then subscribes again. The server decides how often it says so and how
/// slowly it answers, so the work waiting for it must stay bounded.
/// </summary>
public class MoonrakerReadyTests
{
    private const int ManyReadyMessages = 50;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class NullSink : ITelemetrySink
    {
        public void Send(PrinterTelemetry telemetry)
        {
        }
    }

    /// <summary>A clock that stands still until a test lets the timeouts pass.</summary>
    private sealed class TimeoutClock : TimeProvider
    {
        private readonly Channel<Action> _timers = Channel.CreateUnbounded<Action>();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _timers.Writer.TryWrite(() => callback(state));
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
                while (_timers.Reader.TryRead(out var fire))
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

    private sealed class Session : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        private readonly SemaphoreSlim _actionsChanged = new(0);
        private readonly Task _running;

        public Session(FakeMoonrakerServer server, RecordingLoggers? loggers = null, TimeProvider? time = null)
        {
            Client = new MoonrakerClient(
                new PrinterProfile(Guid.NewGuid(), MoonrakerConnector.Id, new Dictionary<string, string> { ["url"] = server.Address }),
                loggers,
                time: time);
            Client.ActionsChanged += (_, _) => _actionsChanged.Release();
            _running = Client.RunAsync(new NullSink(), _stop.Token);
        }

        public MoonrakerClient Client { get; }

        /// <summary>
        /// The client raises ActionsChanged for each ready message it handled and for each macro list it accepted, so
        /// counting them shows that the messages arrived.
        /// </summary>
        public async Task ActionsChangedAsync(int times)
        {
            for (var i = 0; i < times; i++)
            {
                await _actionsChanged.WaitAsync(Ct);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            await _running;
            await Client.DisposeAsync();
            _stop.Dispose();
            _actionsChanged.Dispose();
        }
    }

    private static async Task SendReadyAsync(FakeMoonrakerServer server, int times)
    {
        for (var i = 0; i < times; i++)
        {
            await server.NotifyReadyAsync(Ct);
        }
    }

    [Fact]
    public async Task Ready_messages_during_a_subscribe_lead_to_one_more_that_fills_the_macros()
    {
        await using var server = new FakeMoonrakerServer(holdSubscribes: true);
        await using (var session = new Session(server))
        {
            await server.SubscribeArrivedAsync(Ct);

            for (var round = 0; round < 2; round++)
            {
                await SendReadyAsync(server, ManyReadyMessages);
                await session.ActionsChangedAsync(ManyReadyMessages + 1);
                Assert.False(session.Client.IsActionListComplete);

                server.AnswerSubscribe();
                await server.SubscribeArrivedAsync(Ct);

                // The macros are read before the subscribe is sent, and only the newest ready message's are accepted.
                Assert.True(session.Client.IsActionListComplete);
            }

            server.AnswerSubscribe();
        }

        Assert.Equal(3, server.SubscribeCount);
    }

    [Fact]
    public async Task A_subscribe_the_printer_cancels_does_not_stop_the_next_one()
    {
        var loggers = new RecordingLoggers();
        await using var server = new FakeMoonrakerServer();
        await using var session = new Session(server, loggers);
        await server.SubscribeArrivedAsync(Ct);
        await loggers.WaitForAsync("Subscribed to Moonraker objects", Ct);

        server.CancelSubscribes = true;
        await SendReadyAsync(server, 1);
        await server.SubscribeArrivedAsync(Ct);
        await loggers.WaitForAsync("Failed to subscribe again", Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);

        server.CancelSubscribes = false;
        await SendReadyAsync(server, 1);
        await server.SubscribeArrivedAsync(Ct);
    }

    [Fact]
    public async Task A_subscribe_that_timed_out_still_counts_until_the_printer_answers_it()
    {
        var loggers = new RecordingLoggers();
        var clock = new TimeoutClock();
        await using var server = new FakeMoonrakerServer(holdSubscribes: true);
        await using var session = new Session(server, loggers, clock);
        await server.SubscribeArrivedAsync(Ct);
        server.AnswerSubscribe();
        await loggers.WaitForAsync("Subscribed to Moonraker objects", Ct);
        await SendReadyAsync(server, 1);
        await server.SubscribeArrivedAsync(Ct);
        await clock.TimeOutUntilAsync(loggers.WaitForAsync("Failed to subscribe again", Ct));

        await SendReadyAsync(server, ManyReadyMessages);
        await session.ActionsChangedAsync(ManyReadyMessages + 3);
        await server.SettleAsync(Ct);
        Assert.Equal(2, server.SubscribeCount);

        server.AnswerSubscribe();
        await server.SubscribeArrivedAsync(Ct);
        Assert.Equal(3, server.SubscribeCount);
        Assert.True(session.Client.IsActionListComplete);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Waiting_ready_messages_end_with_a_dropped_connection(bool subscribeTimedOut)
    {
        var loggers = new RecordingLoggers();
        var clock = new TimeoutClock();
        await using var server = new FakeMoonrakerServer(holdSubscribes: true);
        await using (var session = new Session(server, loggers, clock))
        {
            await server.SubscribeArrivedAsync(Ct);
            server.AnswerSubscribe();
            await SendReadyAsync(server, 1);
            await server.SubscribeArrivedAsync(Ct);
            if (subscribeTimedOut)
            {
                await clock.TimeOutUntilAsync(loggers.WaitForAsync("Failed to subscribe again", Ct));
            }

            await SendReadyAsync(server, ManyReadyMessages);
            await session.ActionsChangedAsync(ManyReadyMessages + 3);

            server.DropConnections();
            await loggers.WaitForAsync("Moonraker connection to", Ct);
        }

        Assert.Equal(2, server.SubscribeCount);
        Assert.Equal(
            subscribeTimedOut ? 1 : 0,
            loggers.Lines.Count(line => line.Contains("Failed to subscribe again", StringComparison.Ordinal)));
    }
}
