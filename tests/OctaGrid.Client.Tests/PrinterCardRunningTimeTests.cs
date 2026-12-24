using CommunityToolkit.Mvvm.Messaging;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Messaging;
using OctaGrid.Protocol.PrintHistory;
using static OctaGrid.Client.Tests.PrinterPageTabsTests;

namespace OctaGrid.Client.Tests;

/// <summary>
/// How long the running job has run, for a printer that reports only the time left (Bambu Lab): taken from the start
/// the print history saw.
/// </summary>
public class PrinterCardRunningTimeTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

    private readonly Guid _workspaceId = Guid.NewGuid();
    private readonly ManualTime _time = new(Now);
    private readonly JobsOfPrinter _history = new();
    private readonly PrinterStatusWidget _item = new() { Id = Guid.NewGuid(), Name = "H2D", State = UniversalPrinterState.Idle };

    // Held, because the messenger holds the card only weakly.
    private readonly PrinterDashboardCardViewModel _card;

    public PrinterCardRunningTimeTests()
    {
        // The timer's ticks are then shown at once, as the UI thread would show them.
        var context = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            _card = CardOf(_item);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(context);
        }
    }

    [Fact]
    public void A_job_seen_to_start_shows_how_long_ago_it_started_and_keeps_counting()
    {
        _history.Job = Running(Now.AddHours(-2), startObserved: true);

        Send(UniversalPrinterState.Printing);

        Assert.Equal(TimeSpan.FromHours(2), _item.ElapsedTime);
        Assert.True(_item.HasOnlyRunningFor);

        _time.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(TimeSpan.FromHours(2) + TimeSpan.FromSeconds(1), _item.RunningFor);
    }

    [Fact]
    public void A_job_first_seen_already_running_shows_no_elapsed_time()
    {
        _history.Job = Running(Now.AddMinutes(-5), startObserved: false);

        Send(UniversalPrinterState.Printing);

        Assert.Null(_item.RunningFor);
        Assert.False(_item.HasElapsedTime);
    }

    [Fact]
    public void A_job_the_history_records_after_the_first_report_is_shown_once_it_is_announced()
    {
        Send(UniversalPrinterState.Preparing);
        Assert.Null(_item.RunningFor);

        _history.Job = Running(Now.AddMinutes(-1), startObserved: true);
        WeakReferenceMessenger.Default.Send(new PrintJobEntityChanged(
            new EntityChanged(EntityTypes.PrintJob, _history.Job.Id, 1, ChangeKind.Upserted, _workspaceId)));

        Assert.Equal(TimeSpan.FromMinutes(1), _item.RunningFor);
    }

    [Fact]
    public void A_job_change_is_read_only_by_the_card_of_its_printer()
    {
        var others = Enumerable.Range(0, 9).Select(_ => CardOf(new PrinterStatusWidget { Id = Guid.NewGuid(), Name = "H2D" })).ToList();
        foreach (var card in others.Append(_card))
        {
            Send(UniversalPrinterState.Printing, printerId: card.Item.Id);
        }

        var queries = _history.Queries;
        WeakReferenceMessenger.Default.Send(new PrintJobEntityChanged(
            new EntityChanged(EntityTypes.PrintJob, Guid.NewGuid(), 1, ChangeKind.Upserted, _workspaceId) { PrinterId = _item.Id }));

        Assert.Equal(queries + 1, _history.Queries);
        others.ForEach(card => card.Detach());
    }

    [Fact]
    public void An_ended_job_shows_no_elapsed_time()
    {
        _history.Job = Running(Now.AddHours(-2), startObserved: true);
        Send(UniversalPrinterState.Printing);

        Send(UniversalPrinterState.Completed);

        Assert.Null(_item.RunningFor);
        Assert.False(_item.HasElapsedTime);
    }

    [Fact]
    public void A_printer_that_reports_its_own_elapsed_time_is_not_looked_up()
    {
        _history.Job = Running(Now.AddHours(-2), startObserved: true);

        Send(UniversalPrinterState.Printing, printDuration: TimeSpan.FromMinutes(30));

        Assert.Equal(0, _history.Queries);
        Assert.Null(_item.RunningFor);
        Assert.Equal(TimeSpan.FromMinutes(30), _item.ElapsedTime);
    }

    private PrinterDashboardCardViewModel CardOf(PrinterStatusWidget item) =>
        new(item, new FakeCommands(), new ByteArrayImageCache(), timeProvider: _time, printHistory: _history, workspaceId: _workspaceId);

    private PrintJobResponse Running(DateTimeOffset startedAt, bool startObserved) =>
        new(Guid.NewGuid(), _item.Id, _item.Name, "Cube", startedAt, null, null) { StartObserved = startObserved };

    private void Send(UniversalPrinterState state, TimeSpan? printDuration = null, Guid? printerId = null) =>
        WeakReferenceMessenger.Default.Send(
            new PrinterTelemetryData(new PrinterTelemetry(printerId ?? _item.Id)
            {
                State = state,
                PrintStatus = new PrintStatus { FileName = "Cube", PrintDuration = printDuration, TotalDuration = printDuration },
            }),
            printerId ?? _item.Id);

    private sealed class JobsOfPrinter : IPrintHistoryClient
    {
        public PrintJobResponse? Job { get; set; }

        public int Queries { get; private set; }

        public Task<PrintHistoryPage> GetHistoryAsync(Guid workspaceId, GetPrintHistoryQuery query, CancellationToken cancellationToken)
        {
            Queries++;
            var jobs = Job is { } job && query.PrinterIds?.Contains(job.PrinterId!.Value) == true ? [job] : Array.Empty<PrintJobResponse>();
            return Task.FromResult(new PrintHistoryPage(jobs, null));
        }

        public Task<PrintStatisticsResponse> GetStatisticsAsync(Guid workspaceId, GetPrintStatisticsQuery query, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<PrintThumbnail> GetPictureAsync(Guid pictureId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<PrintRepeatPlan> GetRepeatPlanAsync(Guid jobId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<PrintJobsDeleted> DeleteJobsAsync(Guid workspaceId, DeletePrintJobsRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<PrintJobsDeleted> ClearHistoryAsync(Guid workspaceId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    /// <summary>A clock that moves only when told to, and runs its timers' callbacks as it passes them.</summary>
    private sealed class ManualTime : TimeProvider
    {
        private readonly List<ManualTimer> _timers = [];
        private DateTimeOffset _now;

        public ManualTime(DateTimeOffset now)
        {
            _now = now;
        }

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by)
        {
            _now += by;
            foreach (var timer in _timers.Where(t => !t.Disposed).ToList())
            {
                timer.Callback(timer.State);
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(callback, state);
            _timers.Add(timer);
            return timer;
        }

        private sealed class ManualTimer : ITimer
        {
            public ManualTimer(TimerCallback callback, object? state)
            {
                Callback = callback;
                State = state;
            }

            public TimerCallback Callback { get; }

            public object? State { get; }

            public bool Disposed { get; private set; }

            public bool Change(TimeSpan dueTime, TimeSpan period) => !Disposed;

            public void Dispose() => Disposed = true;

            public ValueTask DisposeAsync()
            {
                Disposed = true;
                return ValueTask.CompletedTask;
            }
        }
    }
}
