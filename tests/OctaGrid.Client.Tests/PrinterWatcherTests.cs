using OctaGrid.Client.Contracts;
using OctaGrid.Client.DesignTime;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Messaging;
using OctaGrid.Testing;
using static OctaGrid.Client.Tests.TemperatureHistoryTests;

namespace OctaGrid.Client.Tests;

public class PrinterWatcherTests
{
    private readonly PrinterTelemetryArrivals _arrivals = new();
    private readonly FakeTelemetryClient _client = new();
    private readonly FakeMessages _messages = new();
    private readonly TemperatureHistoryStore _store = new();
    private readonly ManualTimeProvider _time = new();
    private readonly PrinterWatcher _watcher;

    public PrinterWatcherTests()
    {
        _watcher = new PrinterWatcher(_client, _messages, _store, arrivals: _arrivals, time: _time, random: new ShortestDelay());
    }

    [Fact]
    public async Task Watching_a_printer_sends_the_set_and_fills_its_state_and_history()
    {
        var printer = Guid.NewGuid();
        _client.History = [Sample(0, 200), Sample(1, 201)];

        _watcher.Watch(printer, withHistory: true);
        await _watcher.Synced;

        var (PrinterIds, Resume) = Assert.Single(_client.Calls);
        Assert.Equal([printer], PrinterIds);
        Assert.Equal(DateTimeOffset.MinValue, Resume[printer]);
        Assert.Equal([200.0, 201], _store.GetOrCreate(printer).Snapshot().Select(s => Value(s)));
        Assert.Equal(UniversalPrinterState.Idle, Assert.Single(_messages.States).State);
    }

    [Fact]
    public async Task A_second_watch_asks_for_the_state_again_from_where_the_history_ends()
    {
        var printer = Guid.NewGuid();
        _client.History = [Sample(0, 200)];
        _watcher.Watch(printer, withHistory: true);
        await _watcher.Synced;

        _watcher.Watch(printer, withHistory: true);
        await _watcher.Synced;

        var (PrinterIds, Resume) = _client.Calls[^1];
        Assert.Equal([printer], PrinterIds);
        Assert.Equal(Sample(0, 200).Time, Resume[printer]);
        Assert.Equal(2, _messages.States.Count);
    }

    [Fact]
    public async Task A_watch_that_draws_no_history_asks_only_for_the_state()
    {
        var printer = Guid.NewGuid();

        _watcher.Watch(printer);
        await _watcher.Synced;

        Assert.Equal(DateTimeOffset.MaxValue, Assert.Single(_client.Calls).Resume[printer]);
        Assert.Single(_messages.States);
    }

    [Fact]
    public async Task A_chart_opened_later_gets_what_live_samples_did_not_cover()
    {
        var printer = Guid.NewGuid();
        var history = _store.GetOrCreate(printer);
        _client.History = [Sample(0, 200)];
        var chart = _watcher.Watch(printer, withHistory: true);
        await _watcher.Synced;
        chart.Dispose();
        await _watcher.Synced;

        // Nothing was watched from second 1 to 9; the dashboard brings live samples from second 10 on.
        _client.History = [];
        _watcher.Watch(printer);
        await _watcher.Synced;
        history.Add(Sample(10, 210));

        _client.History = [Sample(5, 205), Sample(10, 210)];
        _watcher.Watch(printer, withHistory: true);
        await _watcher.Synced;

        Assert.Equal(Sample(0, 200).Time, _client.Calls[^1].Resume[printer]);
        Assert.Equal([200.0, 205, 210], history.Snapshot().Select(s => Value(s)));

        _watcher.Watch(printer, withHistory: true);
        await _watcher.Synced;
        Assert.Equal(Sample(10, 210).Time, _client.Calls[^1].Resume[printer]);
    }

    [Fact]
    public async Task A_chart_opened_after_the_agents_clock_stepped_back_asks_from_the_new_time()
    {
        var printer = Guid.NewGuid();
        var history = _store.GetOrCreate(printer);
        history.Add(Sample(100, 200));
        var card = _watcher.Watch(printer);
        await _watcher.Synced;
        history.Add(Sample(50, 201));
        card.Dispose();
        await _watcher.Synced;

        _watcher.Watch(printer, withHistory: true);
        await _watcher.Synced;

        Assert.Equal(Sample(50, 201).Time, _client.Calls[^1].Resume[printer]);
    }

    [Fact]
    public async Task History_that_did_not_arrive_is_asked_for_again()
    {
        var printer = Guid.NewGuid();
        _client.Fail = true;
        _watcher.Watch(printer, withHistory: true);
        await _watcher.Synced;
        _client.Fail = false;
        _store.GetOrCreate(printer).Add(Sample(10, 210));

        _time.Advance(PrinterWatcher.MinRetryDelay);
        await _watcher.Synced;

        Assert.Equal(DateTimeOffset.MinValue, _client.Calls[^1].Resume[printer]);
    }

    [Fact]
    public async Task The_printer_page_loads_the_history_and_lists_its_sensors()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        var printer = Guid.NewGuid();
        var card = new PrinterDashboardCardViewModel(
            new PrinterStatusWidget { Id = printer, Name = "A", ConnectorId = "bambu", IsConnectorAvailable = true },
            new DesignPrinterCommandsClient(),
            new ByteArrayImageCache(),
            temperatureHistory: _store.GetOrCreate(printer),
            watcher: _watcher);
        await _watcher.Synced;
        _client.History = [Sample(0, 200)];

        var page = new PrinterPageViewModel(card, () => { }, new InMemorySettingsStore());
        await _watcher.Synced;

        Assert.Equal(DateTimeOffset.MinValue, _client.Calls[^1].Resume[printer]);
        Assert.Equal([TemperatureSensorIds.Nozzle, TemperatureSensorIds.Bed], page.TemperatureChart.Lines.Select(l => l.Key));

        card.Detach();
        page.Stop();
        await _watcher.Synced;
        Assert.Empty(_client.Calls[^1].PrinterIds);
    }

    [Fact]
    public void History_that_arrives_while_the_printer_page_opens_is_listed()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        var printer = Guid.NewGuid();
        var history = _store.GetOrCreate(printer);
        var card = new PrinterDashboardCardViewModel(
            new PrinterStatusWidget { Id = printer, Name = "A", ConnectorId = "bambu", IsConnectorAvailable = true },
            new DesignPrinterCommandsClient(),
            new ByteArrayImageCache(),
            temperatureHistory: history);

        // The chart reads the settings right after it took its first copy of the history.
        var settings = new CallbackSettingsStore(() => history.Merge([Sample(0, 200)]));
        var page = new PrinterPageViewModel(card, () => { }, settings);

        Assert.Equal([TemperatureSensorIds.Nozzle, TemperatureSensorIds.Bed], page.TemperatureChart.Lines.Select(l => l.Key));
        page.Stop();
    }

    [Fact]
    public async Task A_printer_stays_watched_until_its_last_watch_ends()
    {
        var printer = Guid.NewGuid();
        var first = _watcher.Watch(printer);
        var second = _watcher.Watch(printer);
        await _watcher.Synced;
        var calls = _client.Calls.Count;

        first.Dispose();
        first.Dispose();
        await _watcher.Synced;
        Assert.Equal(calls, _client.Calls.Count);

        second.Dispose();
        await _watcher.Synced;
        Assert.Empty(_client.Calls[^1].PrinterIds);
        Assert.Empty(_client.Calls[^1].Resume);
    }

    [Fact]
    public async Task The_answer_does_not_overwrite_a_state_that_arrived_live_while_it_was_on_its_way()
    {
        var waited = Guid.NewGuid();
        var quiet = Guid.NewGuid();
        _client.DuringCall = () => _arrivals.Record(waited);

        _watcher.Watch(waited);
        _watcher.Watch(quiet);
        await _watcher.Synced;

        Assert.DoesNotContain(_messages.States, s => s.PrinterId == waited);
        Assert.Contains(_messages.States, s => s.PrinterId == quiet);
    }

    [Fact]
    public async Task State_that_did_not_arrive_is_asked_for_again_with_the_next_change()
    {
        var printer = Guid.NewGuid();
        _client.Fail = true;
        _watcher.Watch(printer);
        await _watcher.Synced;

        _client.Fail = false;
        _watcher.Watch(Guid.NewGuid());
        await _watcher.Synced;

        Assert.Contains(printer, _client.Calls[^1].Resume.Keys);
        Assert.Contains(_messages.States, s => s.PrinterId == printer);
    }

    [Fact]
    public async Task A_failed_call_is_made_again_without_a_change()
    {
        var printer = Guid.NewGuid();
        _client.Fail = true;
        _watcher.Watch(printer);
        await _watcher.Synced;
        _client.Fail = false;

        _time.Advance(PrinterWatcher.MinRetryDelay);
        await _watcher.Synced;

        Assert.Equal(2, _client.Calls.Count);
        Assert.Contains(printer, _client.Calls[^1].Resume.Keys);
        Assert.Contains(_messages.States, s => s.PrinterId == printer);

        _time.Advance(PrinterWatcher.MaxRetryDelay);
        await _watcher.Synced;
        Assert.Equal(2, _client.Calls.Count);
    }

    [Fact]
    public async Task Retries_become_rarer_while_calls_keep_failing_and_start_over_after_a_success()
    {
        _client.Fail = true;
        _watcher.Watch(Guid.NewGuid());
        await _watcher.Synced;

        // Half of 1, 2, 4, 8, 16 and then at most 30 seconds.
        foreach (var seconds in new[] { 0.5, 1, 2, 4, 8, 15, 15 })
        {
            await AssertNextRetryAfter(TimeSpan.FromSeconds(seconds));
        }

        _client.Fail = false;
        await AssertNextRetryAfter(TimeSpan.FromSeconds(15));
        _client.Fail = true;
        _watcher.Watch(Guid.NewGuid());
        await _watcher.Synced;

        await AssertNextRetryAfter(TimeSpan.FromSeconds(0.5));
    }

    private async Task AssertNextRetryAfter(TimeSpan delay)
    {
        var calls = _client.Calls.Count;
        _time.Advance(delay - TimeSpan.FromMilliseconds(1));
        await _watcher.Synced;
        Assert.Equal(calls, _client.Calls.Count);

        _time.Advance(TimeSpan.FromMilliseconds(1));
        await _watcher.Synced;
        Assert.Equal(calls + 1, _client.Calls.Count);
    }

    [Fact]
    public async Task A_change_does_not_wait_for_the_retry_and_replaces_it()
    {
        _client.Fail = true;
        _watcher.Watch(Guid.NewGuid());
        await _watcher.Synced;
        _client.Fail = false;

        _watcher.Watch(Guid.NewGuid());
        await _watcher.Synced;
        Assert.Equal(2, _client.Calls.Count);

        _time.Advance(PrinterWatcher.MaxRetryDelay);
        await _watcher.Synced;
        Assert.Equal(2, _client.Calls.Count);
    }

    [Fact]
    public async Task A_call_without_an_answer_is_given_up_and_made_again()
    {
        var printer = Guid.NewGuid();
        _client.Hang = true;
        var calling = _client.FirstCall();
        _watcher.Watch(printer);
        await calling;
        _client.Hang = false;

        _time.Advance(PrinterWatcher.CallTimeout);
        await _watcher.Synced.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        _time.Advance(PrinterWatcher.MinRetryDelay);
        await _watcher.Synced;

        Assert.Equal(2, _client.Calls.Count);
        Assert.Contains(_messages.States, s => s.PrinterId == printer);
    }

    [Fact]
    public async Task A_card_watches_its_printer_until_it_is_detached()
    {
        var printer = Guid.NewGuid();
        var card = new PrinterDashboardCardViewModel(
            new PrinterStatusWidget { Id = printer, Name = "A", ConnectorId = "bambu", IsConnectorAvailable = true },
            new DesignPrinterCommandsClient(),
            new ByteArrayImageCache(),
            watcher: _watcher);
        await _watcher.Synced;
        Assert.Equal([printer], _client.Calls[^1].PrinterIds);

        card.Detach();
        await _watcher.Synced;

        Assert.Empty(_client.Calls[^1].PrinterIds);
    }

    [Fact]
    public async Task An_open_console_is_sent_until_the_last_one_of_its_printer_closes()
    {
        var printer = Guid.NewGuid();
        _watcher.Watch(printer);
        var first = _watcher.WatchConsole(printer);
        var second = _watcher.WatchConsole(printer);
        await _watcher.Synced;
        Assert.Equal([printer], _client.OpenConsoles);
        await first.Started.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        first.Dispose();
        first.Dispose();
        await _watcher.Synced;
        Assert.Equal([printer], _client.OpenConsoles);

        second.Dispose();
        await _watcher.Synced;
        Assert.Empty(_client.OpenConsoles);
        Assert.Equal([printer], _client.Calls[^1].PrinterIds);
    }

    [Fact]
    public async Task A_console_starts_only_once_a_call_that_names_it_succeeds()
    {
        _client.Fail = true;
        var console = _watcher.WatchConsole(Guid.NewGuid());
        await _watcher.Synced;
        Assert.False(console.Started.IsCompleted);

        _client.Fail = false;
        _time.Advance(PrinterWatcher.MinRetryDelay);
        await _watcher.Synced;

        await console.Started.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_console_closed_while_the_call_runs_never_starts()
    {
        _client.Fail = true;
        var console = _watcher.WatchConsole(Guid.NewGuid());
        await _watcher.Synced;
        _client.Fail = false;
        _client.DuringCall = console.Dispose;

        _time.Advance(PrinterWatcher.MinRetryDelay);
        await _watcher.Synced;

        Assert.Empty(_client.OpenConsoles);
        Assert.False(console.Started.IsCompleted);
    }

    /// <summary>Makes every retry come as early as it can: after half of its longest delay.</summary>
    private sealed class ShortestDelay : Random
    {
        public override double NextDouble() => 0;
    }

    private sealed class FakeTelemetryClient : IPrinterTelemetryClient
    {
        private readonly Lock _gate = new();
        private readonly List<(IReadOnlyCollection<Guid> PrinterIds, IReadOnlyDictionary<Guid, DateTimeOffset> Resume)> _calls = [];

        public List<(IReadOnlyCollection<Guid> PrinterIds, IReadOnlyDictionary<Guid, DateTimeOffset> Resume)> Calls
        {
            get
            {
                lock (_gate)
                {
                    return _calls.ToList();
                }
            }
        }

        /// <summary>The consoles named by the last call.</summary>
        public IReadOnlyCollection<Guid> OpenConsoles { get; private set; } = [];

        public bool Fail { get; set; }

        /// <summary>Calls made while this is set are never answered; they end only when they are cancelled.</summary>
        public bool Hang { get; set; }

        /// <summary>Runs while a call is in progress, as live telemetry arriving before the answer.</summary>
        public Action? DuringCall { get; set; }

        public IReadOnlyList<TelemetrySample> History { get; set; } = [];

        private readonly TaskCompletionSource _called = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Completes once a call has begun.</summary>
        public Task FirstCall() => _called.Task;

        public async Task<IReadOnlyList<PrinterBackfill>> WatchAsync(
            IReadOnlyCollection<Guid> printerIds,
            IReadOnlyCollection<Guid> consoleIds,
            IReadOnlyDictionary<Guid, DateTimeOffset>? resume,
            CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                _calls.Add((printerIds.ToList(), resume ?? new Dictionary<Guid, DateTimeOffset>()));
                OpenConsoles = consoleIds;
            }

            var hang = Hang;
            _called.TrySetResult();
            if (hang)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            DuringCall?.Invoke();

            if (Fail)
            {
                throw new InvalidOperationException("The backend is not reachable.");
            }

            IReadOnlyList<PrinterBackfill> backfills = (resume?.Keys ?? [])
                .Select(id => new PrinterBackfill(id, new PrinterTelemetry(id) { State = UniversalPrinterState.Idle }, History))
                .ToList();
            return backfills;
        }
    }

    private sealed class FakeMessages : IClientMessageHandler
    {
        private readonly Lock _gate = new();
        private readonly List<PrinterTelemetry> _states = [];

        public List<PrinterTelemetry> States
        {
            get
            {
                lock (_gate)
                {
                    return _states.ToList();
                }
            }
        }

        public void Handle(EntityChanged entity)
        {
        }

        public void Handle(PrinterTelemetry telemetryMessage, TelemetrySample? sample)
        {
            lock (_gate)
            {
                _states.Add(telemetryMessage);
            }
        }

        public void Handle(PrinterEventRecorded recorded)
        {
        }

        public void Handle(PrinterConsoleLineRecorded recorded)
        {
        }

        public void Handle(PrinterActionsChanged changed)
        {
        }

        public void Handle(AgentConnectorsChanged changed)
        {
        }
    }

    private sealed class CallbackSettingsStore : InMemorySettingsStore
    {
        private Action? _onFirstRead;

        public CallbackSettingsStore(Action onFirstRead) => _onFirstRead = onFirstRead;

        public override ClientSettings ClientSettings
        {
            get
            {
                Interlocked.Exchange(ref _onFirstRead, null)?.Invoke();
                return base.ClientSettings;
            }
        }
    }
}
