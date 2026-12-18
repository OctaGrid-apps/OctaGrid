using System.Threading.Channels;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Testing;

namespace OctaGrid.Client.Tests;

/// <summary>The app looks for updates by itself while it runs, at most once per <see cref="UpdateChecks.Interval" />.</summary>
public sealed class UpdateChecksTests
{
    private static readonly AppUpdateInfo UpToDate = new(false, "1.0.0", null, null, null);
    private static readonly AppUpdateInfo NewVersion = new(true, "1.0.0", "1.1.0", null, null);

    private readonly Channel<Step> _steps = Channel.CreateUnbounded<Step>();
    private readonly Clock _clock;

    public UpdateChecksTests()
    {
        _clock = new Clock(_steps.Writer);
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData(2, 4)]
    [InlineData(7, 0)]
    // A last check in the future: the clock was turned back.
    [InlineData(-2, 0)]
    public async Task The_first_check_waits_until_the_interval_since_the_last_up_to_date_check_has_passed(int? hoursAgo, int expectedWaitHours)
    {
        var settings = new InMemorySettingsStore(new ClientSettings
        {
            LastUpToDateCheck = hoursAgo is { } hours ? _clock.GetUtcNow() - TimeSpan.FromHours(hours) : null,
        });

        await RunAsync(new FakeUpdateService(_steps.Writer, UpToDate), settings, async () =>
            Assert.Equal(TimeSpan.FromHours(expectedWaitHours), await WaitBeforeNextCheckAsync()));
    }

    [Fact]
    public async Task Every_check_that_found_the_app_up_to_date_is_recorded_and_the_next_one_follows_after_the_interval()
    {
        var settings = new InMemorySettingsStore();
        var started = _clock.GetUtcNow();

        // The same result each time: an equal result must be recorded too.
        await RunAsync(new FakeUpdateService(_steps.Writer, UpToDate), settings, async () =>
        {
            Assert.Equal(TimeSpan.Zero, await WaitBeforeNextCheckAsync());
            Assert.Equal(UpdateChecks.Interval, await WaitBeforeNextCheckAsync());
            Assert.Equal(UpdateChecks.Interval, await WaitBeforeNextCheckAsync());
            Assert.IsType<Wait>(await NextStepAsync());
            Assert.Equal(started + UpdateChecks.Interval * 2, settings.ClientSettings.LastUpToDateCheck);
        });
    }

    [Fact]
    public async Task A_failed_check_is_tried_again_after_the_retry_delay_and_is_not_recorded()
    {
        var settings = new InMemorySettingsStore();

        await RunAsync(new FakeUpdateService(_steps.Writer, null, UpToDate), settings, async () =>
        {
            Assert.Equal(TimeSpan.Zero, await WaitBeforeNextCheckAsync());
            Assert.Equal(new Wait(UpdateChecks.RetryDelay), await NextStepAsync());
            Assert.Null(settings.ClientSettings.LastUpToDateCheck);
        });
    }

    [Fact]
    public async Task A_found_update_is_offered_and_not_recorded_and_no_check_replaces_it()
    {
        var settings = new InMemorySettingsStore();
        var state = new ApplicationState(settings, time: _clock);

        await RunAsync(new FakeUpdateService(_steps.Writer, NewVersion), settings, async () =>
        {
            Assert.Equal(TimeSpan.Zero, await WaitBeforeNextCheckAsync());
            for (var waited = TimeSpan.Zero; waited < TimeSpan.FromDays(3);)
            {
                var wait = Assert.IsType<Wait>(await NextStepAsync()).Duration;
                _clock.Inner.Advance(wait);
                waited += wait;
            }

            Assert.True(state.IsUpdateAvailable);
            Assert.Null(settings.ClientSettings.LastUpToDateCheck);
        }, state);
    }

    [Fact]
    public async Task A_build_that_does_not_check_automatically_never_checks()
    {
        var service = new FakeUpdateService(_steps.Writer) { ChecksAutomatically = false };
        var settings = new InMemorySettingsStore();

        await NewChecks(service, new ApplicationState(settings), settings).StartAsync(TestContext.Current.CancellationToken);

        Assert.False(_steps.Reader.TryRead(out _));
    }

    private async Task RunAsync(FakeUpdateService service, InMemorySettingsStore settings, Func<Task> assert, ApplicationState? state = null)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var checks = NewChecks(service, state ?? new ApplicationState(settings, time: _clock), settings);
        var running = Task.Run(() => checks.StartAsync(stop.Token), TestContext.Current.CancellationToken);

        await assert();

        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
    }

    // Applies results on the calling thread: the headless UI thread runs jobs only while a test dispatches to it.
    private UpdateChecks NewChecks(FakeUpdateService service, ApplicationState state, InMemorySettingsStore settings) =>
        new(service, state, settings, _clock, onUiThread: action =>
        {
            action();
            return Task.CompletedTask;
        });

    // A check's result is applied before the wait that follows it starts, so state read after that wait was seen is settled.
    private ValueTask<Step> NextStepAsync() => _steps.Reader.ReadAsync(TestContext.Current.CancellationToken);

    // Lets every wait of the checks pass, and returns how long they waited in all before the next check started.
    private async Task<TimeSpan> WaitBeforeNextCheckAsync()
    {
        var waited = TimeSpan.Zero;
        while (true)
        {
            switch (await NextStepAsync())
            {
                case Check:
                    return waited;
                case Wait wait:
                    _clock.Inner.Advance(wait.Duration);
                    waited += wait.Duration;
                    break;
            }
        }
    }

    private abstract record Step;

    private sealed record Check : Step;

    private sealed record Wait(TimeSpan Duration) : Step;

    /// <summary>A manual clock that reports each wait started on it.</summary>
    private sealed class Clock : TimeProvider
    {
        private readonly ChannelWriter<Step> _steps;

        public Clock(ChannelWriter<Step> steps)
        {
            _steps = steps;
        }

        public ManualTimeProvider Inner { get; } = new();

        public override DateTimeOffset GetUtcNow() => Inner.GetUtcNow();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = Inner.CreateTimer(callback, state, dueTime, period);
            _steps.TryWrite(new Wait(dueTime));
            return timer;
        }
    }

    /// <summary>Answers each check with the next result; a null result fails the check, and the last result repeats.</summary>
    private sealed class FakeUpdateService : IUpdateService
    {
        private readonly Queue<AppUpdateInfo?> _results;
        private readonly ChannelWriter<Step> _steps;

        public FakeUpdateService(ChannelWriter<Step> steps, params AppUpdateInfo?[] results)
        {
            _steps = steps;
            _results = new Queue<AppUpdateInfo?>(results);
        }

        public UpdateChannel Channel => UpdateChannel.Velopack;

        public bool ChecksAutomatically { get; init; } = true;

        public bool IsUpdateSupported => true;

        public Task<AppUpdateInfo> CheckForUpdatesAsync(CancellationToken cancellationToken)
        {
            _steps.TryWrite(new Check());
            var result = _results.Count > 1 ? _results.Dequeue() : _results.Peek();
            return result is null ? Task.FromException<AppUpdateInfo>(new HttpRequestException("Offline")) : Task.FromResult(result);
        }

        public Task DownloadAndApplyUpdateAsync(AppUpdateInfo updateInfo, Action<int>? progressCallback, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task OpenStoreListingAsync() => Task.CompletedTask;
    }
}
