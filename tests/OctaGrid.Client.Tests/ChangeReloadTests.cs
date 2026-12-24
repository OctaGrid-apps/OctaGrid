using CommunityToolkit.Mvvm.Messaging;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.DesignTime;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Protocol.Messaging;
using OctaGrid.Protocol.Printers;
using OctaGrid.Testing;

namespace OctaGrid.Client.Tests;

/// <summary>How much the history and library pages read again when the backend announces changes.</summary>
public class ChangeReloadTests
{
    // Longer than a page waits between two reads.
    private static readonly TimeSpan LongEnough = TimeSpan.FromSeconds(5);

    private readonly PrintHistoryViewModelTests.FakeHistory _history = new();
    private readonly LibraryViewModelTests.FakeLibrary _library = new();
    private readonly DashboardFilterTests.FakePrintersClient _printers = new();
    private readonly ManualTimeProvider _time = new();
    private readonly ApplicationState _state = new(new InMemorySettingsStore(new ClientSettings()))
    {
        SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Test" },
    };

    private Guid WorkspaceId => _state.SelectedWorkspace!.Id;

    [Fact]
    public async Task Many_job_changes_at_once_are_read_at_once_and_one_more_time() =>
        await HeadlessUi.RunAsync(async () =>
        {
            var page = await HistoryPage();
            var reads = _history.HistoryQueries.Count;

            var waiting = _time.NextTimerCreated();
            for (var i = 0; i < 20; i++)
            {
                SendJobChange();
            }

            await Until(waiting);
            Assert.Equal(reads + 1, _history.HistoryQueries.Count);

            _history.AddNewest();
            waiting = _time.NextTimerCreated();
            _time.Advance(LongEnough);
            await Until(waiting);

            Assert.Equal(reads + 2, _history.HistoryQueries.Count);
            Assert.Equal(reads + 2, _history.StatisticsQueries.Count);
            Assert.Equal("newest.gcode", page.Jobs[0].FileName);
            page.Stop();
        });

    [Fact]
    public async Task A_job_change_after_a_quiet_time_is_read_at_once() =>
        await HeadlessUi.RunAsync(async () =>
        {
            var page = await HistoryPage();
            for (var i = 1; i <= 2; i++)
            {
                var reads = _history.HistoryQueries.Count;
                var waiting = _time.NextTimerCreated();
                SendJobChange();
                await Until(waiting);

                Assert.Equal(reads + 1, _history.HistoryQueries.Count);
                _time.Advance(LongEnough);
            }

            page.Stop();
        });

    [Fact]
    public async Task A_stopped_history_does_not_read_the_changes_that_still_waited() =>
        await HeadlessUi.RunAsync(async () =>
        {
            var page = await HistoryPage();
            var waiting = _time.NextTimerCreated();
            SendJobChange();
            SendJobChange();
            await Until(waiting);
            var reads = _history.HistoryQueries.Count;

            page.Stop();
            _time.Advance(LongEnough);
            // The page goes on after its wait before the test does: both are posted to the UI thread, in order.
            await Task.Yield();

            Assert.True(_history.Idle);
            Assert.Equal(reads, _history.HistoryQueries.Count);
        });

    [Fact]
    public async Task A_history_of_one_printer_ignores_the_jobs_of_others_but_not_of_an_unknown_one() =>
        await HeadlessUi.RunAsync(async () =>
        {
            var page = await HistoryPage();
            var shown = Guid.NewGuid();
            page.ShowPrinter(shown, "Voron");
            await page.Reloading;
            var reads = _history.HistoryQueries.Count;

            SendJobChange(Guid.NewGuid());
            Assert.True(_history.Idle);
            Assert.Equal(reads, _history.HistoryQueries.Count);

            foreach (var printerId in new Guid?[] { shown, null })
            {
                reads = _history.HistoryQueries.Count;
                var waiting = _time.NextTimerCreated();
                SendJobChange(printerId);
                await Until(waiting);
                Assert.Equal(reads + 1, _history.HistoryQueries.Count);
                _time.Advance(LongEnough);
            }

            page.Stop();
        });

    [Fact]
    public async Task The_printers_to_filter_by_are_read_again_when_a_printer_changes_and_not_when_a_job_does() =>
        await HeadlessUi.RunAsync(async () =>
        {
            var page = await HistoryPage();
            var lists = _printers.Lists;
            var reads = _history.HistoryQueries.Count;

            var waiting = _time.NextTimerCreated();
            SendJobChange();
            await page.Reloading;
            Assert.Equal(lists, _printers.Lists);
            Assert.Equal(reads + 1, _history.HistoryQueries.Count);
            await Until(waiting);

            var printer = Guid.NewGuid();
            waiting = _time.NextTimerCreated();
            WeakReferenceMessenger.Default.Send(new PrinterEntityUpsert(new EntityChanged(EntityTypes.Printer, printer, 1, ChangeKind.Upserted, WorkspaceId)));
            await Until(waiting);
            Assert.Equal(lists + 1, _printers.Lists);

            _time.Advance(LongEnough);
            waiting = _time.NextTimerCreated();
            WeakReferenceMessenger.Default.Send(new PrinterEntityDelete(new EntityChanged(EntityTypes.Printer, printer, 2, ChangeKind.Deleted, WorkspaceId)));
            await Until(waiting);
            Assert.Equal(lists + 2, _printers.Lists);

            WeakReferenceMessenger.Default.Send(new PrinterEntityUpsert(new EntityChanged(EntityTypes.Printer, printer, 1, ChangeKind.Upserted, Guid.NewGuid())));
            _time.Advance(LongEnough);
            Assert.Equal(lists + 2, _printers.Lists);
            Assert.Equal(reads + 1, _history.HistoryQueries.Count);
            page.Stop();
        });

    [Fact]
    public async Task Many_library_changes_at_once_are_read_at_once_and_one_more_time() =>
        await HeadlessUi.RunAsync(async () =>
        {
            var page = new LibraryViewModel(
                _library, _state, new ByteArrayImageCache(), new PrinterPageTabsTests.RecordingNotifications(), time: _time);
            await page.LoadDataCommand.ExecuteAsync(null);
            var reads = _library.Loads;

            var waiting = _time.NextTimerCreated();
            for (var i = 0; i < 20; i++)
            {
                WeakReferenceMessenger.Default.Send(new LibraryEntityChanged(
                    new EntityChanged(EntityTypes.LibraryFile, Guid.NewGuid(), 1, ChangeKind.Upserted, WorkspaceId)));
            }

            Assert.Equal(reads + 1, _library.Loads);

            await Until(waiting);
            _library.AddFile("last.gcode");
            waiting = _time.NextTimerCreated();
            _time.Advance(LongEnough);
            await Until(waiting);
            _time.Advance(LongEnough);

            Assert.Equal(reads + 2, _library.Loads);
            Assert.Equal("last.gcode", Assert.Single(page.Files).Name);
        });

    [Fact]
    public async Task A_printer_list_answered_late_does_not_replace_a_newer_one() =>
        await HeadlessUi.RunAsync(async () =>
        {
            var page = await HistoryPage();
            var late = new TaskCompletionSource();
            _printers.HoldNextList = late.Task;
            var loading = page.LoadDataCommand.ExecuteAsync(null);
            _printers.Printers.Add(new PrinterResponse(Guid.NewGuid(), "Voron", "moonraker", new Dictionary<string, string>(), [], true, 1));

            var waiting = _time.NextTimerCreated();
            WeakReferenceMessenger.Default.Send(new PrinterEntityUpsert(
                new EntityChanged(EntityTypes.Printer, _printers.Printers[0].Id, 1, ChangeKind.Upserted, WorkspaceId)));
            await Until(waiting);
            late.SetResult();
            await loading;

            Assert.Equal("Voron", Assert.Single(page.PrinterChoices).Label);
            page.Stop();
        });

    [Fact]
    public async Task A_job_change_while_only_the_printers_are_still_read_keeps_the_prints_shown() =>
        await HeadlessUi.RunAsync(async () =>
        {
            _history.Add(1);
            var late = new TaskCompletionSource();
            _printers.HoldNextList = late.Task;
            var page = new PrintHistoryViewModel(_history, _state, new ByteArrayImageCache(), printers: _printers, time: _time);
            var loading = page.LoadDataCommand.ExecuteAsync(null);
            await Signals.Until(page, () => page is { IsLoading: false, IsStatisticsLoading: false });

            var again = _history.HoldAnswers();
            SendJobChange();

            Assert.Single(page.Jobs);
            Assert.False(page.IsLoading);
            again.SetResult();
            late.SetResult();
            await loading;
            await page.Reloading;
            page.Stop();
        });

    [Fact]
    public async Task A_history_stopped_while_it_is_read_reads_no_pictures() =>
        await HeadlessUi.RunAsync(async () =>
        {
            _history.Add(1, pictureId: Guid.NewGuid());
            var page = new PrintHistoryViewModel(_history, _state, new ByteArrayImageCache(), time: _time);
            var late = _history.HoldAnswers();
            var loading = page.LoadDataCommand.ExecuteAsync(null);

            page.Stop();
            late.SetResult();
            await loading;
            await page.PicturesLoading;

            Assert.Equal(0, _history.PictureReads);
        });

    [Fact]
    public async Task A_history_stopped_while_a_print_is_deleted_is_not_read_again() =>
        await HeadlessUi.RunAsync(async () =>
        {
            _history.Add(2);
            var page = await HistoryPage();
            page.AskToConfirm = (_, _, _) => Task.FromResult(true);
            var reads = _history.HistoryQueries.Count;

            var deleting = page.DeleteJobCommand.ExecuteAsync(page.Jobs[0]);
            page.Stop();
            await deleting;
            await page.Reloading;

            Assert.Single(_history.DeleteRequests);
            Assert.Equal(reads, _history.HistoryQueries.Count);
        });

    [Fact]
    public async Task A_job_change_after_the_workspace_was_switched_reads_the_printers_of_the_new_one() =>
        await HeadlessUi.RunAsync(async () =>
        {
            var page = await HistoryPage();
            var before = WorkspaceId;
            var lists = _printers.Lists;
            _state.SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Other" };

            var waiting = _time.NextTimerCreated();
            WeakReferenceMessenger.Default.Send(new PrintJobEntityChanged(
                new EntityChanged(EntityTypes.PrintJob, Guid.NewGuid(), 1, ChangeKind.Upserted, before)));
            await Until(waiting);

            Assert.Equal(lists + 1, _printers.Lists);
            page.Stop();
        });

    // The time limit only guards against a hang: the wait ends when the page starts waiting on the clock.
    private static Task Until(Task waiting) => waiting.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

    private async Task<PrintHistoryViewModel> HistoryPage()
    {
        var page = new PrintHistoryViewModel(_history, _state, new ByteArrayImageCache(), printers: _printers, time: _time);
        await page.LoadDataCommand.ExecuteAsync(null);
        return page;
    }

    private void SendJobChange(Guid? printerId = null) =>
        WeakReferenceMessenger.Default.Send(new PrintJobEntityChanged(
            new EntityChanged(EntityTypes.PrintJob, Guid.NewGuid(), 1, ChangeKind.Upserted, WorkspaceId) { PrinterId = printerId }));
}
