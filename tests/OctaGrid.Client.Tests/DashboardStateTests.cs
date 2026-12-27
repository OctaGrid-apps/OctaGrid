using System.Collections.Concurrent;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Controls;
using OctaGrid.Client.DesignTime;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Client.Views;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Dashboards;
using OctaGrid.Protocol.Messaging;

namespace OctaGrid.Client.Tests;

/// <summary>The dashboard keeps its cards while the user is on other pages, and reloads only what changed.</summary>
[Collection(UiCollection.Name)]
public class DashboardStateTests
{
    private static (DashboardsViewModel Page, DashboardFilterTests.FakePrintersClient Printers) Create()
    {
        var settings = new InMemorySettingsStore();
        var state = new ApplicationState(settings)
        {
            SelectedWorkspace = new Workspace { Id = DesignOctaGridClient.DefaultWorkspaceId, Name = "Default" },
        };
        var printers = new DashboardFilterTests.FakePrintersClient(("A", "bambu"), ("B", "moonraker"));
        var page = new DashboardsViewModel(
            new DesignOctaGridClient(), printers, state, new DesignPrinterCommandsClient(), new ByteArrayImageCache(), settings);
        return (page, printers);
    }

    private static Task PrinterChanged(Guid printerId) =>
        HeadlessUi.SendAsync(new PrinterEntityUpsert(
            new EntityChanged(EntityTypes.Printer, printerId, 2, ChangeKind.Upserted, DesignOctaGridClient.DefaultWorkspaceId)));

    [Fact]
    public async Task Showing_the_page_again_keeps_the_cards_and_what_they_know()
    {
        var (page, _) = Create();
        await page.ShowCommand.ExecuteAsync(null);
        var cards = page.Printers.ToList();
        cards[0].Item.State = UniversalPrinterState.Printing;

        await page.ShowCommand.ExecuteAsync(null);

        Assert.Equal(cards, page.Printers);
        Assert.Equal(UniversalPrinterState.Printing, page.Printers[0].Item.State);
    }

    [Fact]
    public async Task A_printer_changed_elsewhere_is_picked_up_and_the_other_cards_are_kept()
    {
        var (page, printers) = Create();
        await page.ShowCommand.ExecuteAsync(null);
        var kept = page.Printers[0];
        kept.Item.State = UniversalPrinterState.Idle;

        var b = printers.Printers[1];
        printers.Printers[1] = b with { Name = "B renamed" };
        printers.Printers.Add(printers.Printers[0] with { Id = Guid.NewGuid(), Name = "C" });
        await PrinterChanged(b.Id);
        await page.ShowCommand.ExecuteAsync(null);

        Assert.Equal(["A", "B renamed", "C"], page.Printers.Select(p => p.Item.Name));
        Assert.Same(kept, page.Printers[0]);
        Assert.Equal(UniversalPrinterState.Idle, kept.Item.State);
    }

    [Fact]
    public async Task A_printer_moved_to_another_connector_gets_a_new_card()
    {
        var (page, printers) = Create();
        await page.ShowCommand.ExecuteAsync(null);
        var before = page.Printers[1];

        printers.Printers[1] = printers.Printers[1] with { ConnectorId = "bambu" };
        await PrinterChanged(printers.Printers[1].Id);
        await page.ShowCommand.ExecuteAsync(null);

        Assert.NotSame(before, page.Printers[1]);
    }

    [Fact]
    public async Task A_removed_printer_card_stops_receiving_telemetry()
    {
        var (page, printers) = Create();
        await page.ShowCommand.ExecuteAsync(null);
        var removed = page.Printers[1];

        printers.Printers.RemoveAt(1);
        await PrinterChanged(removed.Item.Id);
        await page.ShowCommand.ExecuteAsync(null);
        WeakReferenceMessenger.Default.Send(
            new PrinterTelemetryData(new PrinterTelemetry(removed.Item.Id) { State = UniversalPrinterState.Printing }),
            removed.Item.Id);

        Assert.DoesNotContain(removed, page.Printers);
        Assert.False(removed.Item.IsStateKnown);
    }

    [Fact]
    public async Task Loads_that_start_together_run_one_after_the_other()
    {
        var settings = new InMemorySettingsStore();
        var state = new ApplicationState(settings)
        {
            SelectedWorkspace = new Workspace { Id = DesignOctaGridClient.DefaultWorkspaceId, Name = "Default" },
        };
        var dashboards = new GatedDashboardsClient();
        var page = new DashboardsViewModel(
            dashboards, new DashboardFilterTests.FakePrintersClient(("A", "bambu")), state, new DesignPrinterCommandsClient(), new ByteArrayImageCache(), settings);

        // A second load starts while the first waits for the dashboard list.
        var shown = page.ShowCommand.ExecuteAsync(null);
        state.SelectedWorkspace = new Workspace { Id = DesignOctaGridClient.DefaultWorkspaceId, Name = "Renamed" };
        dashboards.Release.SetResult();
        await shown;
        await dashboards.SecondList.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(1, dashboards.MostAtOnce);
        Assert.Equal(1, dashboards.Created);
    }

    /// <summary>A workspace without dashboards whose list waits for <see cref="Release"/>.</summary>
    private sealed class GatedDashboardsClient : IDashboardsClient
    {
        private readonly List<DashboardResponse> _items = [];
        private int _inFlight;
        private int _lists;

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource SecondList { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Created { get; private set; }

        public int MostAtOnce { get; private set; }

        public Task<DashboardResponse> CreateDashboardAsync(Guid workspaceId, CreateDashboardRequest request, CancellationToken cancellationToken)
        {
            Created++;
            var created = new DashboardResponse(Guid.NewGuid(), request.Name, request.Type, true, 1);
            _items.Add(created);
            return Task.FromResult(created);
        }

        public async Task<IReadOnlyList<DashboardResponse>> GetDashboardListAsync(Guid workspaceId, CancellationToken cancellationToken)
        {
            MostAtOnce = Math.Max(MostAtOnce, ++_inFlight);
            try
            {
                await Release.Task;
                return _items.ToList();
            }
            finally
            {
                _inFlight--;
                if (++_lists == 2)
                {
                    SecondList.SetResult();
                }
            }
        }

        public Task DeleteDashboardAsync(Guid dashboardId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<DashboardResponse> SetDefaultDashboardAsync(Guid dashboardId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<DashboardResponse> UpdateDashboardAsync(Guid dashboardId, UpdateDashboardRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Refresh_starts_every_card_over()
    {
        var (page, _) = Create();
        await page.ShowCommand.ExecuteAsync(null);
        var before = page.Printers.ToList();

        await page.RefreshPrintersCommand.ExecuteAsync(null);

        Assert.All(page.Printers, card => Assert.DoesNotContain(card, before));
    }

    [Fact]
    public async Task A_refresh_that_fails_leaves_no_cards_that_get_no_more_updates()
    {
        var (page, printers) = Create();
        await page.ShowCommand.ExecuteAsync(null);

        printers.ListFails = new InvalidOperationException("internal detail");
        await page.RefreshPrintersCommand.ExecuteAsync(null);

        Assert.Empty(page.Printers);
        Assert.Equal("The dashboard could not be loaded.", page.ErrorMessage);
    }

    [Fact]
    public async Task A_reload_that_fails_keeps_the_cards_it_has()
    {
        var (page, printers) = Create();
        await page.ShowCommand.ExecuteAsync(null);
        var cards = page.Printers.ToList();

        printers.ListFails = new InvalidOperationException("internal detail");
        await Assert.ThrowsAnyAsync<Exception>(() => page.LoadDataCommand.ExecuteAsync(null));

        Assert.Equal(cards, page.Printers);
        Assert.False(page.HasError);
    }

    [Fact]
    public Task A_reload_that_fails_after_a_rename_is_reported() => HeadlessUi.RunAsync(async () =>
    {
        var settings = new InMemorySettingsStore();
        var workspaceId = Guid.NewGuid();
        var state = new ApplicationState(settings) { SelectedWorkspace = new Workspace { Id = workspaceId, Name = "Lab" } };
        var printers = new DashboardFilterTests.FakePrintersClient(("A", "bambu"));
        var page = new DashboardsViewModel(
            new DesignOctaGridClient(), printers, state, new DesignPrinterCommandsClient(), new ByteArrayImageCache(), settings);
        await page.ShowCommand.ExecuteAsync(null);
        var failure = new InvalidOperationException("internal detail");
        printers.ListFails = failure;
        var reported = new List<Exception>();
        DispatcherUnhandledExceptionEventHandler report = (_, e) =>
        {
            reported.Add(e.Exception);
            e.Handled = true;
        };

        Dispatcher.UIThread.UnhandledException += report;
        try
        {
            state.SelectedWorkspace = new Workspace { Id = workspaceId, Name = "Renamed" };
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            Dispatcher.UIThread.UnhandledException -= report;
        }

        Assert.Equal([failure], reported);
        Assert.Single(page.Printers);
    });

    [Fact]
    public Task The_cards_are_centered_and_a_partial_last_row_keeps_its_columns() => HeadlessUi.RunAsync(() =>
    {
        var settings = new InMemorySettingsStore();
        var state = new ApplicationState(settings) { SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Lab" } };
        var printers = new DashboardFilterTests.FakePrintersClient(("A", "bambu"), ("B", "bambu"), ("C", "bambu"));
        var page = new DashboardsViewModel(
            new DesignOctaGridClient(), printers, state, new DesignPrinterCommandsClient(), new ByteArrayImageCache(), settings);
        var window = new Window { Content = new DashboardsView { DataContext = page }, Width = 1000, Height = 700 };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        PrinterListPageTests.AssertCentered(window, page.Printers);
        window.Close();
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_workspace_that_cannot_be_loaded_shows_why_instead_of_the_one_before() => HeadlessUi.RunAsync(async () =>
    {
        var settings = new InMemorySettingsStore();
        var state = new ApplicationState(settings) { SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "First" } };
        var printers = new DashboardFilterTests.FakePrintersClient(("A", "bambu"));
        var page = new DashboardsViewModel(
            new DesignOctaGridClient(), printers, state, new DesignPrinterCommandsClient(), new ByteArrayImageCache(), settings);
        var window = new Window { Content = new DashboardsView { DataContext = page }, Width = 1000, Height = 700 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.Single(page.Printers);

        printers.ListFails = new AgentUnavailableException(Guid.NewGuid(), "The server cannot be reached.");
        state.SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Second" };
        Dispatcher.UIThread.RunJobs();

        Assert.Empty(page.Printers);
        Assert.Equal([ConnectorFilterOption.All], page.ConnectorOptions);
        var error = window.GetVisualDescendants().OfType<EmptyState>().Single(e => e.IsEffectivelyVisible);
        Assert.Equal("The server cannot be reached.", error.Message);

        printers.ListFails = null;
        await ((IAsyncRelayCommand)error.GetVisualDescendants().OfType<Button>().Single().Command!).ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();

        Assert.Single(page.Printers);
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<EmptyState>(), e => e.IsEffectivelyVisible);
        window.Close();
    });

    [Theory]
    [InlineData(nameof(DashboardsViewModel.LoadDataCommand))]
    [InlineData(nameof(DashboardsViewModel.ShowCommand))]
    [InlineData(nameof(DashboardsViewModel.RefreshPrintersCommand))]
    public async Task Selecting_another_workspace_cancels_the_load_of_the_one_before(string startedBy)
    {
        var settings = new InMemorySettingsStore();
        var state = new ApplicationState(settings) { SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "First" } };
        var dashboards = new StuckDashboardsClient();
        var page = new DashboardsViewModel(
            dashboards, new DashboardFilterTests.FakePrintersClient(), state, new DesignPrinterCommandsClient(), new ByteArrayImageCache(), settings);
        var second = Guid.NewGuid();

        var command = startedBy switch
        {
            nameof(page.LoadDataCommand) => page.LoadDataCommand,
            nameof(page.ShowCommand) => page.ShowCommand,
            _ => page.RefreshPrintersCommand,
        };
        _ = command.ExecuteAsync(null);
        state.SelectedWorkspace = new Workspace { Id = second, Name = "Second" };

        await dashboards.Asked(second).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Renaming_the_workspace_does_not_drop_a_refresh_that_waits()
    {
        var settings = new InMemorySettingsStore();
        var workspaceId = Guid.NewGuid();
        var state = new ApplicationState(settings) { SelectedWorkspace = new Workspace { Id = workspaceId, Name = "Lab" } };
        var printers = new DashboardFilterTests.FakePrintersClient(("A", "bambu"));
        var page = new DashboardsViewModel(
            new DesignOctaGridClient(), printers, state, new DesignPrinterCommandsClient(), new ByteArrayImageCache(), settings);
        await page.ShowCommand.ExecuteAsync(null);
        var before = page.Printers.Single();
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        printers.HoldNextList = held.Task;
        var loading = page.LoadDataCommand.ExecuteAsync(null);
        var refreshing = page.RefreshPrintersCommand.ExecuteAsync(null);

        state.SelectedWorkspace = new Workspace { Id = workspaceId, Name = "Renamed" };
        held.SetResult();
        await Task.WhenAll(loading, refreshing, page.LoadDataCommand.ExecutionTask!);

        Assert.NotSame(before, page.Printers.Single());
    }

    /// <summary>Answers no list of dashboards; a list ends only when it is cancelled.</summary>
    private sealed class StuckDashboardsClient : IDashboardsClient
    {
        private readonly ConcurrentDictionary<Guid, TaskCompletionSource> _asked = [];

        public Task Asked(Guid workspaceId) => Source(workspaceId).Task;

        public async Task<IReadOnlyList<DashboardResponse>> GetDashboardListAsync(Guid workspaceId, CancellationToken cancellationToken)
        {
            Source(workspaceId).TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return [];
        }

        private TaskCompletionSource Source(Guid workspaceId) =>
            _asked.GetOrAdd(workspaceId, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

        public Task<DashboardResponse> CreateDashboardAsync(Guid workspaceId, CreateDashboardRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task DeleteDashboardAsync(Guid dashboardId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<DashboardResponse> SetDefaultDashboardAsync(Guid dashboardId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<DashboardResponse> UpdateDashboardAsync(Guid dashboardId, UpdateDashboardRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    [Fact]
    public async Task A_message_the_user_has_seen_is_not_new_again_after_a_refresh()
    {
        var (page, _) = Create();
        await page.ShowCommand.ExecuteAsync(null);
        PrinterCondition[] conditions =
            [new PrinterCondition("filament.low", PrinterSeverity.Warning, "Low") { Since = DateTimeOffset.UnixEpoch }];
        page.Printers[0].Item.SetConditions(conditions);
        page.Printers[0].Item.MarkConditionsSeen();

        await page.RefreshPrintersCommand.ExecuteAsync(null);
        page.Printers[0].Item.SetConditions(conditions);
        page.Printers[1].Item.SetConditions(conditions);

        Assert.Null(page.Printers[0].Item.UnseenSeverity);
        Assert.Equal(PrinterSeverity.Warning, page.Printers[1].Item.UnseenSeverity);
    }
}
