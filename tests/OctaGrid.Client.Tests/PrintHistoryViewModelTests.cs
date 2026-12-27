using CommunityToolkit.Mvvm.Messaging;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Messaging;
using OctaGrid.Protocol.PrintHistory;

namespace OctaGrid.Client.Tests;

/// <summary>
/// The print history page: filters and ranges read again, pages follow as the list scrolls, empty and failed reads say
/// so, a changed print job is shown without a manual refresh, and a printer's page opens the history filtered to it.
/// </summary>
public class PrintHistoryViewModelTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeHistory _history = new();
    private readonly ApplicationState _state = new(new InMemorySettingsStore(new ClientSettings()))
    {
        SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Test" },
    };

    private Guid WorkspaceId => _state.SelectedWorkspace!.Id;

    private PrintHistoryViewModel Page() => new(_history, _state, new ByteArrayImageCache(), time: new FixedTime(Now));

    private async Task<PrintHistoryViewModel> Loaded()
    {
        var page = Page();
        page.IsStatisticsExpanded = true;
        await page.LoadDataCommand.ExecuteAsync(null);
        return page;
    }

    [Fact]
    public async Task The_page_shows_the_statistics_and_the_newest_prints_of_the_last_30_days()
    {
        _history.Add(3);

        var page = await Loaded();

        Assert.Equal(3, page.Jobs.Count);
        Assert.True(page.HasStatistics);
        Assert.Equal(Now.AddDays(-30), Assert.Single(_history.HistoryQueries).From);
        Assert.Equal(Now.AddDays(-30), Assert.Single(_history.StatisticsQueries).From);
        Assert.False(page.IsEmpty);
    }

    [Fact]
    public void The_notes_follow_the_loaded_prints_and_a_repeated_note_changes_nothing()
    {
        var page = Page();
        var changes = 0;
        page.PropertyChanged += (_, e) => changes += e.PropertyName == nameof(page.DurationNotes) ? 1 : 0;
        PrintJobRowViewModel Row(int hours) => new(
            new PrintJobResponse(Guid.NewGuid(), Guid.NewGuid(), "Printer", "a.gcode", Now, Now, PrintOutcome.Completed) { PlannedDuration = TimeSpan.FromHours(hours) },
            page);

        page.Jobs.Add(Row(2));
        page.Jobs.Add(Row(2));
        page.Jobs.Add(Row(50));

        Assert.Equal("Slicer estimate 2h\nSlicer estimate 2d 2h", page.DurationNotes);
        Assert.Equal(2, changes);

        page.Jobs.RemoveAt(2);
        Assert.Equal("Slicer estimate 2h", page.DurationNotes);

        page.Jobs.Clear();
        Assert.Empty(page.DurationNotes);
    }

    [Fact]
    public async Task A_workspace_without_prints_says_none_yet_and_a_filter_that_fits_none_says_so() =>
        await HeadlessUi.RunAsync(async () =>
        {
            var page = await Loaded();
            page.SelectedRange = page.Ranges.Single(r => r.Span is null);
            await Settled(page);

            Assert.True(page.IsEmpty);
            Assert.Equal("No prints yet", page.EmptyTitle);

            page.SelectedOutcome = page.Outcomes.Single(o => o.Outcome == PrintOutcome.Failed);
            await Settled(page);

            Assert.True(page.IsEmpty);
            Assert.Equal("No prints match", page.EmptyTitle);
        });

    [Fact]
    public async Task Each_filter_reads_the_history_and_the_statistics_again_with_it() =>
        await HeadlessUi.RunAsync(async () =>
        {
            var printerId = Guid.NewGuid();
            _history.Materials = ["PETG", "PLA"];
            var page = await Loaded();
            page.ShowPrinter(printerId, "Voron");
            await Settled(page);

            page.SelectedMaterial = page.Materials.Single(m => m.Material == "PLA");
            await Settled(page);
            page.SelectedOutcome = page.Outcomes.Single(o => o.Outcome == PrintOutcome.Cancelled);
            await Settled(page);
            page.SelectedRange = page.Ranges.Single(r => r.Span == TimeSpan.FromDays(7));
            await Settled(page);

            var history = _history.HistoryQueries[^1];
            Assert.Equal([printerId], history.PrinterIds!);
            Assert.Equal(["PLA"], history.MaterialTypes!);
            Assert.Equal([PrintOutcome.Cancelled], history.Outcomes!);
            Assert.Equal(Now.AddDays(-7), history.From);
            var statistics = _history.StatisticsQueries[^1];
            Assert.Equal([printerId], statistics.PrinterIds!);
            Assert.Equal(["PLA"], statistics.MaterialTypes!);
            Assert.Equal(["All materials", "PETG", "PLA"], page.Materials.Select(m => m.Label));
        });

    [Fact]
    public async Task Scrolling_to_the_end_reads_the_next_page_until_there_is_none()
    {
        _history.Add(GetPrintHistoryQuery.DefaultLimit + 5);
        var page = await Loaded();

        Assert.True(page.HasMore);
        await page.LoadMoreCommand.ExecuteAsync(null);

        Assert.Equal(GetPrintHistoryQuery.DefaultLimit + 5, page.Jobs.Count);
        Assert.False(page.HasMore);
        Assert.False(page.LoadMoreCommand.CanExecute(null));
        Assert.Equal(page.Jobs.Select(j => j.Job.Id).Distinct().Count(), page.Jobs.Count);
    }

    [Fact]
    public async Task A_change_notice_keeps_the_prints_paged_in_beyond_the_largest_page() =>
        await HeadlessUi.RunAsync(async () =>
        {
            _history.Add(260);
            var page = await Loaded();
            while (page.Jobs.Count < 250)
            {
                await page.LoadMoreCommand.ExecuteAsync(null);
            }

            _history.AddNewest();
            WeakReferenceMessenger.Default.Send(new PrintJobEntityChanged(Changed(WorkspaceId)));
            await Settled(page);

            Assert.Equal(251, page.Jobs.Count);
            Assert.Equal("newest.gcode", page.Jobs[0].FileName);
            Assert.Equal(page.Jobs.Count, page.Jobs.Select(j => j.Job.Id).Distinct().Count());
            await page.LoadMoreCommand.ExecuteAsync(null);
            Assert.Equal(261, page.Jobs.Count);
        });

    [Fact]
    public async Task A_printers_history_stays_on_its_printer_when_the_workspace_changes()
    {
        var printerId = Guid.NewGuid();
        var history = Page().ForPrinter(printerId, "Voron");
        await history.LoadDataCommand.ExecuteAsync(null);

        _state.SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Other" };
        await history.LoadDataCommand.ExecuteAsync(null);

        Assert.Equal(printerId, history.SelectedPrinter.PrinterId);
        Assert.Equal([printerId], _history.HistoryQueries[^1].PrinterIds!);
    }

    [Fact]
    public async Task A_failed_read_says_so_for_the_list_and_the_statistics_on_their_own()
    {
        _history.HistoryFails = new AgentUnavailableException(Guid.NewGuid(), "The agent is offline.");

        var page = await Loaded();

        Assert.True(page.HasError);
        Assert.False(page.IsEmpty);
        Assert.True(page.HasStatistics);

        _history.HistoryFails = null;
        _history.StatisticsFails = new InvalidOperationException("boom");
        await page.LoadDataCommand.ExecuteAsync(null);

        Assert.False(page.HasError);
        Assert.True(page.HasStatisticsError);
        Assert.Equal("The statistics could not be loaded.", page.StatisticsError);
    }

    [Fact]
    public async Task A_print_job_change_in_the_workspace_reads_the_page_again_and_one_elsewhere_does_not() =>
        await HeadlessUi.RunAsync(async () =>
        {
            var page = await Loaded();
            var reads = _history.HistoryQueries.Count;

            _history.Add(1);
            WeakReferenceMessenger.Default.Send(new PrintJobEntityChanged(Changed(Guid.NewGuid())));
            await Settled(page);
            WeakReferenceMessenger.Default.Send(new PrintJobEntityChanged(Changed(WorkspaceId)));
            await Settled(page);

            Assert.Equal(reads + 1, _history.HistoryQueries.Count);
            Assert.Single(page.Jobs);
        });

    [Fact]
    public async Task Many_changes_during_a_read_are_followed_by_one_more_read() =>
        await HeadlessUi.RunAsync(async () =>
        {
            var page = await Loaded();
            var reads = _history.HistoryQueries.Count;
            var answer = _history.HoldAnswers();

            for (var i = 0; i < 20; i++)
            {
                WeakReferenceMessenger.Default.Send(new PrintJobEntityChanged(Changed(WorkspaceId)));
            }

            _history.Add(1);
            answer.SetResult();
            await Signals.Until(page.Jobs, () => page.Jobs.Count == 1);
            await Settled(page);

            Assert.Equal(reads + 2, _history.HistoryQueries.Count);
            Assert.Single(page.Jobs);
        });

    [Fact]
    public async Task A_print_deleted_during_a_read_does_not_come_back() =>
        await HeadlessUi.RunAsync(async () =>
        {
            _history.Add(260);
            var page = await Loaded();
            while (page.Jobs.Count < 250)
            {
                await page.LoadMoreCommand.ExecuteAsync(null);
            }

            // The read under way still holds the print, as the last one of its page.
            var answer = _history.HoldAnswers();
            WeakReferenceMessenger.Default.Send(new PrintJobEntityChanged(Changed(WorkspaceId)));
            var deleted = page.Jobs[GetPrintHistoryQuery.MaxLimit - 1].Job.Id;
            _history.DeleteElsewhere(deleted);
            _history.AddNewest();
            WeakReferenceMessenger.Default.Send(new PrintJobEntityChanged(
                new EntityChanged(EntityTypes.PrintJob, deleted, 1, ChangeKind.Deleted, WorkspaceId)));
            answer.SetResult();
            await Signals.Until(page.Jobs, () => page.Jobs is [{ FileName: "newest.gcode" }, ..]);
            await Settled(page);

            Assert.DoesNotContain(page.Jobs, row => row.Job.Id == deleted);
            Assert.Equal(page.Jobs.Count, page.Jobs.Select(row => row.Job.Id).Distinct().Count());
        });

    [Fact]
    public async Task A_print_changed_while_more_are_read_is_not_shown_as_it_was() =>
        await HeadlessUi.RunAsync(async () =>
        {
            // Beyond the largest page, where the read that follows a change keeps the rows as they are.
            _history.Add(260);
            var page = await Loaded();
            while (page.Jobs.Count < GetPrintHistoryQuery.MaxLimit)
            {
                await page.LoadMoreCommand.ExecuteAsync(null);
            }

            var answer = _history.HoldAnswers();
            WeakReferenceMessenger.Default.Send(new PrintJobEntityChanged(Changed(WorkspaceId)));
            var moreAnswer = _history.HoldAnswers();
            var more = page.LoadMoreCommand.ExecuteAsync(null);

            _history.Rename("220.gcode", "renamed.gcode");
            WeakReferenceMessenger.Default.Send(new PrintJobEntityChanged(Changed(WorkspaceId)));
            moreAnswer.SetResult();
            await more;
            answer.SetResult();
            await Settled(page);

            Assert.DoesNotContain(page.Jobs, row => row.FileName == "220.gcode");
        });

    [Fact]
    public async Task A_filter_chosen_during_the_first_read_is_applied() =>
        await HeadlessUi.RunAsync(async () =>
        {
            _history.Add(1);
            _history.AddRunning();
            var page = Page();
            var answer = _history.HoldAnswers();
            var loading = page.LoadDataCommand.ExecuteAsync(null);

            page.SelectedOutcome = page.Outcomes.Single(o => o.Outcome == PrintOutcome.Failed);
            answer.SetResult();
            await loading;
            await Settled(page);

            Assert.Contains(_history.HistoryQueries, q => q.Outcomes is [PrintOutcome.Failed]);
            Assert.Empty(page.Jobs);
            Assert.True(page.IsEmpty);
        });

    [Fact]
    public async Task A_change_while_a_filter_is_being_read_does_not_say_there_are_no_prints() =>
        await HeadlessUi.RunAsync(async () =>
        {
            _history.Add(3);
            var page = await Loaded();
            var answer = _history.HoldAnswers();

            page.SelectedRange = page.Ranges.Single(r => r.Span is null);
            WeakReferenceMessenger.Default.Send(new PrintJobEntityChanged(Changed(WorkspaceId)));

            Assert.True(page.IsLoading);
            Assert.False(page.IsEmpty);
            answer.SetResult();
            await Settled(page);
            Assert.Equal(3, page.Jobs.Count);
        });

    [Fact]
    public async Task A_print_job_change_during_the_first_read_is_shown() =>
        await HeadlessUi.RunAsync(async () =>
        {
            var page = Page();
            var answer = _history.HoldAnswers();
            var loading = page.LoadDataCommand.ExecuteAsync(null);

            WeakReferenceMessenger.Default.Send(new PrintJobEntityChanged(Changed(WorkspaceId)));
            answer.SetResult();
            await loading;
            await Settled(page);

            Assert.Equal(2, _history.HistoryQueries.Count);
        });

    [Fact]
    public async Task Pictures_load_a_few_at_a_time_and_one_that_prints_share_is_read_once()
    {
        _history.PictureAnswers = new TaskCompletionSource<PrintThumbnail>();
        _history.Add(2, pictureId: Guid.NewGuid());
        for (var i = 0; i < 7; i++)
        {
            _history.Add(1, pictureId: Guid.NewGuid());
        }

        var page = await Loaded();

        Assert.Equal(6, _history.PictureReads);

        _history.PictureAnswers.SetResult(new PrintThumbnail("image/webp", [1, 2, 3]));
        await page.PicturesLoading;

        Assert.Equal(8, _history.PictureReads);
        Assert.All(page.Jobs, job => Assert.Equal([1, 2, 3], job.PictureData));
    }

    [Fact]
    public async Task Pictures_load_after_the_rows_and_a_removed_one_keeps_the_placeholder()
    {
        var shown = Guid.NewGuid();
        var removed = Guid.NewGuid();
        _history.Pictures[shown] = new PrintThumbnail("image/webp", [1, 2, 3]);
        _history.Add(1, pictureId: shown);
        _history.Add(1, pictureId: removed);

        var page = await Loaded();
        await page.PicturesLoading;

        Assert.Equal([1, 2, 3], page.Jobs.Single(j => j.Job.PictureId == shown).PictureData);
        Assert.Empty(page.Jobs.Single(j => j.Job.PictureId == removed).PictureData);
        Assert.False(page.HasError);
    }

    [Fact]
    public async Task A_printer_chosen_before_the_first_read_is_kept()
    {
        var printerId = Guid.NewGuid();
        var page = Page();
        page.ShowPrinter(printerId, "Voron");

        await page.LoadDataCommand.ExecuteAsync(null);

        Assert.Equal(printerId, page.SelectedPrinter.PrinterId);
        Assert.Equal([printerId], _history.HistoryQueries[^1].PrinterIds!);
    }

    [Fact]
    public async Task The_printer_page_reads_its_printers_history_when_the_tab_is_first_shown_and_stops_with_the_page() =>
        await HeadlessUi.RunAsync(async () =>
        {
            var printerId = Guid.NewGuid();
            var history = Page().ForPrinter(printerId, "Voron");
            var (page, _, _) = PrinterPageTabsTests.Create(history: history);
            Assert.Empty(_history.HistoryQueries);

            page.SelectedTabIndex = (int)PrinterPageTab.History;
            await Settled(history);
            page.SelectedTabIndex = (int)PrinterPageTab.Overview;
            page.SelectedTabIndex = (int)PrinterPageTab.History;
            await Settled(history);

            Assert.Equal([printerId], Assert.Single(_history.HistoryQueries).PrinterIds!);
            Assert.True(history.IsPrinterFixed);
            Assert.Equal("Try another time range, outcome or material.", history.EmptyMessage);

            page.Stop();
            WeakReferenceMessenger.Default.Send(new PrintJobEntityChanged(Changed(WorkspaceId)));
            await Settled(history);

            Assert.Single(_history.HistoryQueries);
        });

    [Fact]
    public async Task The_statistics_list_the_five_printers_with_most_prints_until_all_are_asked_for()
    {
        _history.PrinterStatistics = [.. Enumerable.Range(1, 7).Select(n => new PrinterPrintStatistics(Guid.NewGuid(), $"Printer {n}", Ended(n)))];
        var page = await Loaded();

        Assert.Equal(["Printer 7", "Printer 6", "Printer 5", "Printer 4", "Printer 3"], page.ShownPrinterTotals.Select(t => t.Name));
        Assert.True(page.HasMorePrinters);
        Assert.Equal("Show all 7 printers", page.ShowAllPrintersText);

        page.ToggleAllPrintersCommand.Execute(null);

        Assert.Equal(7, page.ShownPrinterTotals.Count);
        Assert.Equal("Show top 5", page.ShowAllPrintersText);
    }

    [Fact]
    public async Task A_row_of_the_statistics_filters_the_history_to_its_printer_or_material() =>
        await HeadlessUi.RunAsync(async () =>
        {
            var printerId = Guid.NewGuid();
            _history.PrinterStatistics = [new PrinterPrintStatistics(printerId, "Voron", Ended(2))];
            _history.Materials = ["PETG"];
            var page = await Loaded();

            page.FilterByCommand.Execute(page.PrinterTotals.Single());
            await Settled(page);
            page.FilterByCommand.Execute(page.MaterialTotals.Single());
            await Settled(page);

            Assert.Equal([printerId], _history.HistoryQueries[^1].PrinterIds!);
            Assert.Equal(["PETG"], _history.HistoryQueries[^1].MaterialTypes!);
            Assert.Equal("Voron", page.SearchedPrinter?.Label);
            Assert.False(page.FilterByCommand.CanExecute(new PrintTotalsViewModel("Not known", Ended(1))));
        });

    [Fact]
    public async Task Clearing_a_search_filter_shows_all_printers_and_materials_again() =>
        await HeadlessUi.RunAsync(async () =>
        {
            var printerId = Guid.NewGuid();
            var page = await Loaded();
            page.ShowPrinter(printerId, "Voron");
            await Settled(page);
            Assert.Equal(["Voron"], page.PrinterChoices.Select(p => p.Label));

            page.SearchedPrinter = null;
            page.SearchedMaterial = null;
            await Settled(page);

            Assert.Null(page.SelectedPrinter.PrinterId);
            Assert.Null(_history.HistoryQueries[^1].PrinterIds);
            Assert.Null(page.SearchedMaterial);
        });

    [Fact]
    public async Task Closed_statistics_are_read_only_when_opened_and_again_only_after_a_change() =>
        await HeadlessUi.RunAsync(async () =>
        {
            _history.Add(1);
            var page = Page();
            await page.LoadDataCommand.ExecuteAsync(null);
            page.SelectedRange = page.Ranges.Single(r => r.Span == TimeSpan.FromDays(7));
            await Settled(page);
            Assert.Empty(_history.StatisticsQueries);

            page.IsStatisticsExpanded = true;
            await Settled(page);
            Assert.True(page.HasStatistics);
            Assert.Equal(Now.AddDays(-7), Assert.Single(_history.StatisticsQueries).From);

            page.IsStatisticsExpanded = false;
            page.IsStatisticsExpanded = true;
            await Settled(page);
            Assert.Single(_history.StatisticsQueries);

            page.IsStatisticsExpanded = false;
            _history.Add(1);
            WeakReferenceMessenger.Default.Send(new PrintJobEntityChanged(Changed(WorkspaceId)));
            await Settled(page);
            Assert.Single(_history.StatisticsQueries);

            page.IsStatisticsExpanded = true;
            await Settled(page);
            Assert.Equal(2, _history.StatisticsQueries.Count);
            Assert.Equal(2, page.Totals?.Prints);
        });

    [Fact]
    public async Task An_outcome_does_not_read_the_open_statistics_again() =>
        await HeadlessUi.RunAsync(async () =>
        {
            var page = await Loaded();

            page.SelectedOutcome = page.Outcomes.Single(o => o.Outcome == PrintOutcome.Failed);
            await Settled(page);

            Assert.Equal(2, _history.HistoryQueries.Count);
            Assert.Single(_history.StatisticsQueries);
            Assert.True(page.HasStatistics);
        });

    [Fact]
    public async Task Statistics_that_failed_are_read_again_when_opened_again() =>
        await HeadlessUi.RunAsync(async () =>
        {
            _history.StatisticsFails = new InvalidOperationException("boom");
            var page = await Loaded();
            Assert.True(page.HasStatisticsError);

            _history.StatisticsFails = null;
            page.IsStatisticsExpanded = false;
            page.IsStatisticsExpanded = true;
            await Settled(page);

            Assert.True(page.HasStatistics);
        });

    [Fact]
    public async Task Trying_again_after_a_filter_failed_does_not_show_the_totals_from_before_it() =>
        await HeadlessUi.RunAsync(async () =>
        {
            var page = await Loaded();
            _history.StatisticsFails = new InvalidOperationException("boom");
            page.SelectedRange = page.Ranges.Single(r => r.Span is null);
            await Settled(page);
            Assert.True(page.HasStatisticsError);

            _history.StatisticsFails = null;
            var answer = _history.HoldAnswers();
            var loading = page.LoadDataCommand.ExecuteAsync(null);

            Assert.False(page.HasStatistics);
            answer.SetResult();
            await loading;
            Assert.True(page.HasStatistics);
        });

    [Fact]
    public async Task The_materials_to_filter_by_are_read_with_the_statistics_closed_and_stay_when_one_is_chosen() =>
        await HeadlessUi.RunAsync(async () =>
        {
            _history.Materials = ["PETG", "PLA"];
            var page = Page();
            await page.LoadDataCommand.ExecuteAsync(null);
            Assert.Empty(page.MaterialChoices);

            await page.LoadMaterialsCommand.ExecuteAsync(null);
            Assert.Equal(["PETG", "PLA"], page.MaterialChoices.Select(m => m.Material));

            page.SearchedMaterial = page.MaterialChoices[1];
            await Settled(page);
            await page.LoadMaterialsCommand.ExecuteAsync(null);

            Assert.Equal(["PETG", "PLA"], page.MaterialChoices.Select(m => m.Material));
            Assert.Single(_history.StatisticsQueries);
        });

    [Fact]
    public async Task Clearing_the_material_reads_the_materials_of_the_other_filters_chosen_meanwhile() =>
        await HeadlessUi.RunAsync(async () =>
        {
            _history.Materials = ["PLA"];
            var page = Page();
            await page.LoadDataCommand.ExecuteAsync(null);
            await page.LoadMaterialsCommand.ExecuteAsync(null);
            page.SearchedMaterial = page.MaterialChoices[0];
            _history.Materials = ["PLA", "TPU"];
            page.SelectedRange = page.Ranges.Single(r => r.Span is null);
            await Settled(page);

            page.SearchedMaterial = null;
            await Settled(page);

            Assert.Equal(["PLA", "TPU"], page.MaterialChoices.Select(m => m.Material));
        });

    [Fact]
    public async Task Materials_are_read_for_a_new_workspace_while_those_of_the_last_one_are_still_awaited() =>
        await HeadlessUi.RunAsync(async () =>
        {
            _history.Materials = ["PLA"];
            var page = Page();
            await page.LoadDataCommand.ExecuteAsync(null);
            var late = _history.HoldAnswers();
            var old = page.LoadMaterialsCommand.ExecuteAsync(null);
            _history.HoldAnswers().SetResult();
            _state.SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Other" };
            await page.LoadDataCommand.ExecuteAsync(null);

            Assert.True(page.LoadMaterialsCommand.CanExecute(null));
            await page.LoadMaterialsCommand.ExecuteAsync(null);

            Assert.Equal(["PLA"], page.MaterialChoices.Select(m => m.Material));
            late.SetResult();
            await old;
        });

    [Fact]
    public async Task A_late_read_of_the_last_workspace_does_not_report_the_failure_of_this_one_again() =>
        await HeadlessUi.RunAsync(async () =>
        {
            var notifications = new PrinterPageTabsTests.RecordingNotifications();
            var page = new PrintHistoryViewModel(_history, _state, new ByteArrayImageCache(), notifications: notifications);
            await page.LoadDataCommand.ExecuteAsync(null);
            var late = _history.HoldAnswers();
            var old = page.LoadMaterialsCommand.ExecuteAsync(null);
            _history.HoldAnswers().SetResult();
            _state.SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Other" };
            await page.LoadDataCommand.ExecuteAsync(null);
            _history.StatisticsFails = new InvalidOperationException("boom");
            await page.LoadMaterialsCommand.ExecuteAsync(null);

            late.SetResult();
            await old;

            Assert.Single(notifications.Errors);
        });

    [Fact]
    public async Task Materials_that_could_not_be_read_say_so_while_the_statistics_are_closed()
    {
        var notifications = new PrinterPageTabsTests.RecordingNotifications();
        var page = new PrintHistoryViewModel(_history, _state, new ByteArrayImageCache(), notifications: notifications);
        await page.LoadDataCommand.ExecuteAsync(null);
        _history.StatisticsFails = new InvalidOperationException("boom");

        await page.LoadMaterialsCommand.ExecuteAsync(null);

        Assert.Equal("Materials not loaded", Assert.Single(notifications.Errors).Title);
    }

    [Fact]
    public async Task Statistics_of_another_workspace_that_arrive_late_are_not_shown() =>
        await HeadlessUi.RunAsync(async () =>
        {
            _history.Materials = ["PLA"];
            var page = Page();
            await page.LoadDataCommand.ExecuteAsync(null);
            var answer = _history.HoldAnswers();
            var reading = page.LoadMaterialsCommand.ExecuteAsync(null);
            Assert.Equal("Loading materials…", page.MaterialPlaceholder);

            _state.SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Other" };
            var loading = page.LoadDataCommand.ExecuteAsync(null);
            answer.SetResult();
            await Task.WhenAll(reading, loading);

            Assert.Empty(page.MaterialChoices);
            Assert.Null(page.Totals);
            Assert.False(page.IsStatisticsLoading);
        });

    private static PrintTotals Ended(int completed) => new(completed, 0, 0, 0, TimeSpan.Zero, 0, 0, 0, 1);

    [Theory]
    [InlineData(PrintOutcome.Cancelled, 0.4, 8.0, true, "40%", "~8 g")]
    [InlineData(PrintOutcome.Completed, 1.0, 6.25, false, null, "6.3 g")]
    [InlineData(PrintOutcome.Failed, 0.25, null, null, "25%", "2.6 m")]
    public void A_row_marks_estimated_filament_and_shows_how_far_an_unfinished_print_got(
        PrintOutcome outcome, double progress, double? grams, bool? estimated, string? progressText, string filamentText)
    {
        var row = new PrintJobRowViewModel(new PrintJobResponse(Guid.NewGuid(), null, "Voron", "a.gcode", Now, Now, outcome)
        {
            Progress = progress,
            FilamentUsedGrams = grams,
            FilamentUsedEstimated = estimated,
            FilamentUsedMm = 2610,
        });

        Assert.Equal(progressText is null ? null : PrintHistoryText.Percent(progress), row.ProgressText);
        Assert.Equal(filamentText.Replace(".", System.Globalization.CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator), row.FilamentText);
        Assert.Equal(estimated == true, row.IsFilamentEstimated);
        Assert.Equal(progressText is null ? "Completed" : $"{row.OutcomeText} at {row.ProgressText}", row.StatusText);
        Assert.Equal(estimated == true ? "Estimated from the file" : null, row.FilamentNote);
    }

    [Fact]
    public void A_running_print_shows_no_progress_because_the_kept_one_is_from_when_it_started()
    {
        var row = new PrintJobRowViewModel(new PrintJobResponse(Guid.NewGuid(), null, "Voron", "a.gcode", Now, null, null) { Progress = 0 });

        Assert.Null(row.ProgressText);
        Assert.Equal("Printing", row.StatusText);
    }

    [Fact]
    public void The_summary_names_only_the_outcomes_that_happened_and_what_the_success_rate_is_out_of()
    {
        var totals = new PrintTotalsViewModel(string.Empty, new PrintTotals(9, 2, 0, 0, TimeSpan.Zero, 0, 0, 0, 9 / 11.0));
        var none = new PrintTotalsViewModel(string.Empty, new PrintTotals(0, 0, 0, 0, TimeSpan.Zero, 0, 0, 0, null));

        Assert.Equal("9 completed • 2 failed", totals.OutcomesText);
        Assert.Equal("9 of 11 finished prints completed", totals.SuccessRateNote);
        Assert.Equal("Not reported by the printers", totals.FilamentNote);
        Assert.Equal(("No prints", "No finished prints"), (none.OutcomesText, none.SuccessRateNote));
    }

    private static EntityChanged Changed(Guid workspaceId) =>
        new(EntityTypes.PrintJob, Guid.NewGuid(), 1, ChangeKind.Upserted, workspaceId);

    // A filter change or a change notice starts a read the test does not await; this waits for it to finish.
    private async Task Settled(PrintHistoryViewModel page)
    {
        while (!_history.Idle || page.IsLoading || page.IsStatisticsLoading)
        {
            await Task.Yield();
        }

        await page.Reloading;
        await page.PicturesLoading;
    }

    private sealed class FixedTime : TimeProvider
    {
        private readonly DateTimeOffset _now;

        public FixedTime(DateTimeOffset now)
        {
            _now = now;
        }

        public override DateTimeOffset GetUtcNow() => _now;
    }

    internal sealed class FakeHistory : IPrintHistoryClient
    {
        private int _pictureReads;
        private readonly List<PrintJobResponse> _jobs = [];
        private Task _answers = Task.CompletedTask;
        private int _running;

        /// <summary>Makes reads of the history made from now on answer only once the returned source completes.</summary>
        public TaskCompletionSource HoldAnswers()
        {
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _answers = release.Task;
            return release;
        }

        public List<GetPrintHistoryQuery> HistoryQueries { get; } = [];

        public List<GetPrintStatisticsQuery> StatisticsQueries { get; } = [];

        public Dictionary<Guid, PrintThumbnail> Pictures { get; } = [];

        public IReadOnlyList<string> Materials { get; set; } = [];

        public IReadOnlyList<PrinterPrintStatistics> PrinterStatistics { get; set; } = [];

        public Exception? HistoryFails { get; set; }

        public Exception? StatisticsFails { get; set; }

        public int PictureReads => _pictureReads;

        /// <summary>Holds every picture back until it is completed.</summary>
        public TaskCompletionSource<PrintThumbnail>? PictureAnswers { get; set; }

        public bool Idle => _running == 0;

        public List<DeletePrintJobsRequest> DeleteRequests { get; } = [];

        public Exception? DeleteFails { get; set; }

        public void AddRunning() =>
            _jobs.Insert(0, new PrintJobResponse(Guid.NewGuid(), Guid.NewGuid(), "Printer", "running.gcode", Now, null, null));

        public void Rename(string fileName, string newName)
        {
            var index = _jobs.FindIndex(j => j.FileName == fileName);
            _jobs[index] = _jobs[index] with { FileName = newName };
        }

        public void AddNewest() =>
            _jobs.Insert(0, new PrintJobResponse(Guid.NewGuid(), Guid.NewGuid(), "Printer", "newest.gcode", Now.AddMinutes(1), null, null));

        public void Add(int count, Guid? pictureId = null)
        {
            for (var i = 0; i < count; i++)
            {
                _jobs.Add(new PrintJobResponse(Guid.NewGuid(), Guid.NewGuid(), "Printer", $"{_jobs.Count}.gcode", Now.AddMinutes(-_jobs.Count), Now, PrintOutcome.Completed)
                {
                    PictureId = pictureId,
                });
            }
        }

        public async Task<PrintHistoryPage> GetHistoryAsync(Guid workspaceId, GetPrintHistoryQuery query, CancellationToken cancellationToken)
        {
            _running++;
            try
            {
                var answers = _answers;
                var matching = _jobs.Where(j => query.Outcomes is null || j.Outcome is { } outcome && query.Outcomes.Contains(outcome)).ToList();
                // Like the service's cursor, it names the last print returned rather than a position.
                var skip = query.Cursor is { } cursor ? matching.FindIndex(j => j.Id.ToString() == cursor) + 1 : 0;
                var page = matching.Skip(skip).Take(query.Limit).ToList();
                var next = skip + page.Count < matching.Count ? page[^1].Id.ToString() : null;
                // Read before the wait, so that a held answer is as old as the read.
                await Task.Yield();
                await answers;
                HistoryQueries.Add(query);
                if (HistoryFails is { } failure)
                {
                    throw failure;
                }

                return new PrintHistoryPage(page, next);
            }
            finally
            {
                _running--;
            }
        }

        public async Task<PrintStatisticsResponse> GetStatisticsAsync(Guid workspaceId, GetPrintStatisticsQuery query, CancellationToken cancellationToken)
        {
            _running++;
            try
            {
                var answers = _answers;
                await Task.Yield();
                await answers;
                StatisticsQueries.Add(query);
                if (StatisticsFails is { } failure)
                {
                    throw failure;
                }

                var totals = new PrintTotals(_jobs.Count, 0, 0, 0, TimeSpan.Zero, 0, 0, 0, _jobs.Count > 0 ? 1 : null);
                return new PrintStatisticsResponse(totals, PrinterStatistics)
                {
                    Materials = [.. Materials.Where(m => query.MaterialTypes is null || query.MaterialTypes.Contains(m)).Select(m => new MaterialPrintStatistics(m, totals))],
                };
            }
            finally
            {
                _running--;
            }
        }

        public Task<PrintThumbnail> GetPictureAsync(Guid pictureId, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _pictureReads);
            if (PictureAnswers is { } answers)
            {
                return answers.Task.WaitAsync(cancellationToken);
            }

            return Pictures.TryGetValue(pictureId, out var picture)
                ? Task.FromResult(picture)
                : Task.FromException<PrintThumbnail>(new NotFoundException("Print picture", pictureId));
        }

        public PrintRepeatPlan? RepeatPlan { get; set; }

        public Task<PrintRepeatPlan> GetRepeatPlanAsync(Guid jobId, CancellationToken cancellationToken) =>
            RepeatPlan is { } plan ? Task.FromResult(plan with { JobId = jobId }) : Task.FromException<PrintRepeatPlan>(new NotFoundException("Print job", jobId));

        public async Task<PrintJobsDeleted> DeleteJobsAsync(Guid workspaceId, DeletePrintJobsRequest request, CancellationToken cancellationToken)
        {
            await Task.Yield();
            if (DeleteFails is { } failure)
            {
                throw failure;
            }

            DeleteRequests.Add(request);
            return new PrintJobsDeleted(_jobs.RemoveAll(j => request.JobIds.Contains(j.Id)), 0);
        }

        /// <summary>Deletes a job as another view would, without this page knowing.</summary>
        public void DeleteElsewhere(Guid jobId) => _jobs.RemoveAll(j => j.Id == jobId);

        public Exception? ClearFails { get; set; }

        public async Task<PrintJobsDeleted> ClearHistoryAsync(Guid workspaceId, CancellationToken cancellationToken)
        {
            await Task.Yield();
            if (ClearFails is { } failure)
            {
                throw failure;
            }

            var deleted = _jobs.RemoveAll(j => j.Outcome is not null);
            return new PrintJobsDeleted(deleted, _jobs.Count);
        }
    }
}
