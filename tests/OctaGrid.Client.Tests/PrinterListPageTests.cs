using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Controls;
using OctaGrid.Client.DesignTime;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Client.Views;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Messaging;
using OctaGrid.Protocol.Permissions;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.Tests;

/// <summary>The Printers page: its empty state, its count, the state of its printers and the row whose printer is being switched on or off.</summary>
[Collection(UiCollection.Name)]
public class PrinterListPageTests
{
    private static readonly Guid Agent = Guid.NewGuid();
    private static readonly ConnectorDescriptor Acme = new("acme.printer", "Acme", "1.0.0", "Acme", ConnectorCapabilities.None, []);
    private static readonly ConnectorDescriptor Other = new("other.printer", "Other", "1.0.0", "Other", ConnectorCapabilities.None, []);

    private readonly ApplicationState _appState = new(new InMemorySettingsStore()) { SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Lab" } };
    private readonly ConnectorCatalog _catalog = new(new DesignPrinterCommandsClient(), new DesignOctaGridClient());
    private readonly PrintersClient _client = new();
    private readonly TelemetryClient _telemetry = new();
    private readonly PrinterWatcher _watcher;
    private readonly ErrorLog _errors = new();

    public PrinterListPageTests()
    {
        _watcher = new PrinterWatcher(_telemetry, new MessageHandler());
        _catalog.Set(Agent, [Acme, Other]);
    }

    [Fact]
    public async Task The_page_claims_no_printers_only_after_a_load_found_none()
    {
        _client.Failure = new AgentUnavailableException(Guid.NewGuid(), "The agent is not connected.");
        var vm = Page();
        await Assert.ThrowsAnyAsync<Exception>(() => vm.LoadDataCommand.ExecuteAsync(null));
        Assert.False(vm.HasNoPrinters);

        _client.Failure = null;
        await vm.LoadDataCommand.ExecuteAsync(null);
        Assert.True(vm.HasNoPrinters);
    }

    [Fact]
    public async Task The_count_and_the_empty_state_follow_printers_being_added_and_deleted()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var vm = Page();
            await vm.LoadDataCommand.ExecuteAsync(null);

            var first = _client.Add("Voron");
            Upserted(first);
            Assert.False(vm.HasNoPrinters);
            Assert.Equal("1 printer", vm.PrinterCountText);

            var second = _client.Add("Prusa");
            Upserted(second);
            Assert.Equal("2 printers", vm.PrinterCountText);

            Deleted(first);
            Deleted(second);
            Assert.True(vm.HasNoPrinters);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_empty_state_offers_create_and_import_only_to_those_who_may_add_printers(bool mayManagePrinters)
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var vm = Page(mayManagePrinters ? As(Permission.View, Permission.ManagePrinters) : As(Permission.View));
            await vm.LoadDataCommand.ExecuteAsync(null);
            var window = Show(vm);

            var emptyState = window.GetVisualDescendants().OfType<EmptyState>().Single(e => e.IsEffectivelyVisible);
            Assert.Equal("No printers yet", emptyState.Title);
            var buttons = emptyState.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(b => b.GetVisualDescendants().OfType<TextBlock>().Single().Text);
            Assert.Equal(mayManagePrinters ? ["Create new printer", "Import printers"] : [], buttons);

            window.Close();
        });
    }

    [Fact]
    public async Task The_list_offers_no_card_for_adding_a_printer_after_the_last_one()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            _client.Add("Voron");
            var vm = Page();
            await vm.LoadDataCommand.ExecuteAsync(null);
            var window = Show(vm);

            Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == "Connect a printer");

            window.Close();
        });
    }

    [Fact]
    public async Task A_printer_whose_workspace_was_left_while_it_was_read_is_not_edited()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            _client.Add("Voron");
            var vm = Page();
            await vm.LoadDataCommand.ExecuteAsync(null);
            var window = Show(vm);
            var read = _client.HoldNextRead();

            var editing = vm.EditPrinterCommand.ExecuteAsync(vm.Printers[0]);
            _appState.SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Other" };
            read.SetResult();
            Dispatcher.UIThread.RunJobs();

            Assert.True(editing.IsCompletedSuccessfully);
            window.Close();
        });
    }

    [Fact]
    public async Task Switching_a_printer_locks_only_its_row_until_it_is_saved()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var first = _client.Add("Voron");
            var second = _client.Add("Prusa");
            var vm = Page();
            await vm.LoadDataCommand.ExecuteAsync(null);
            var window = Show(vm);

            Click(Toggle(window, first));
            Assert.False(Toggle(window, first).IsEffectivelyEnabled);
            Assert.True(Busy(window, first).IsEffectivelyVisible);
            Assert.True(Toggle(window, second).IsEffectivelyEnabled);
            Assert.False(Busy(window, second).IsEffectivelyVisible);

            // The second printer is switched while the first is still being saved: both saves must reach the backend.
            Click(Toggle(window, second));
            Assert.Equal([first, second], _client.Saves.Select(s => s.PrinterId));
            Assert.All(_client.Saves, s => Assert.True(s.Enabled));
            Assert.All(_client.Saves, s => Assert.False(s.CancellationToken.IsCancellationRequested));

            _client.Saves[0].Done.SetResult();
            Dispatcher.UIThread.RunJobs();
            Assert.True(Toggle(window, first).IsEffectivelyEnabled);
            Assert.False(Toggle(window, second).IsEffectivelyEnabled);

            _client.Saves[1].Done.SetResult();
            await vm.ChangePrinterEnabledCommand.ExecutionTask!;
            Dispatcher.UIThread.RunJobs();
            Assert.True(Toggle(window, second).IsEffectivelyEnabled);

            window.Close();
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_row_replaced_while_its_switch_is_saved_stays_locked_until_then(bool reload)
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var printer = _client.Add("Voron");
            var vm = Page();
            await vm.LoadDataCommand.ExecuteAsync(null);
            var switched = vm.Printers.Single();
            var switching = vm.ChangePrinterEnabledCommand.ExecuteAsync(switched);

            if (reload)
            {
                await vm.LoadDataCommand.ExecuteAsync(null);
            }
            else
            {
                Upserted(printer, version: 2);
            }

            var replacement = vm.Printers.Single();
            Assert.NotSame(switched, replacement);
            Assert.True(replacement.IsChangingEnabled);

            _client.Saves[0].Done.SetResult();
            await switching;
            Assert.False(replacement.IsChangingEnabled);
        });
    }

    [Fact]
    public async Task A_row_is_unlocked_when_saving_fails()
    {
        _client.Add("Voron");
        var vm = Page();
        await vm.LoadDataCommand.ExecuteAsync(null);
        var item = vm.Printers.Single();

        var switching = vm.ChangePrinterEnabledCommand.ExecuteAsync(item);
        Assert.True(item.IsChangingEnabled);
        _client.Saves[0].Done.SetException(new NotFoundException("The printer is gone."));

        await Assert.ThrowsAsync<NotFoundException>(() => switching);
        Assert.False(item.IsChangingEnabled);
    }

    [Fact]
    public async Task Only_an_enabled_printer_with_an_available_connector_shows_its_state()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var enabled = _client.Add("Voron", enabled: true, Agent);
            var disabled = _client.Add("Prusa", enabled: false, Agent);
            var unavailable = _client.Add("Ender", enabled: true, agentId: null);
            _telemetry.State = null;
            var vm = Page();
            await vm.LoadDataCommand.ExecuteAsync(null);
            var window = Show(vm);

            Assert.Equal([enabled], await WatchedAsync());
            Assert.Equal(UniversalPrinterState.Connecting, Badge(window, enabled).State);
            Assert.True(Badge(window, enabled).IsEffectivelyVisible);
            Assert.False(Badge(window, disabled).IsEffectivelyVisible);
            Assert.False(Badge(window, unavailable).IsEffectivelyVisible);

            Report(enabled, UniversalPrinterState.Printing);
            Assert.Equal(UniversalPrinterState.Printing, Badge(window, enabled).State);

            window.Close();
        });
    }

    [Fact]
    public async Task The_switch_stays_in_place_when_its_printer_is_enabled_and_disabled()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var printer = _client.Add("Voron", enabled: false, Agent);
            var vm = Page();
            await vm.LoadDataCommand.ExecuteAsync(null);
            var window = Show(vm);
            var disabled = Position();

            _client.Change(printer, p => p with { Enabled = true, Version = 2 });
            Upserted(printer, version: 2);
            await WatchedAsync();
            Assert.True(Badge(window, printer).IsEffectivelyVisible);
            Assert.Equal(disabled, Position());

            _client.Change(printer, p => p with { Enabled = false, Version = 3 });
            Upserted(printer, version: 3);
            await WatchedAsync();
            Assert.Equal(disabled, Position());

            window.Close();

            Point? Position() => Toggle(window, printer).TranslatePoint(default, window);
        });
    }

    [Fact]
    public async Task The_state_the_printer_already_had_is_shown_without_waiting_for_a_report()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var printer = _client.Add("Voron", enabled: true, Agent);
            _telemetry.State = UniversalPrinterState.Paused;
            var vm = Page();
            await vm.LoadDataCommand.ExecuteAsync(null);
            await WatchedAsync();

            Assert.Equal(UniversalPrinterState.Paused, Row(vm, printer).LiveState?.State);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_state_survives_an_edit_and_a_reload(bool reload)
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var printer = _client.Add("Voron", enabled: true, Agent);
            var vm = Page();
            await vm.LoadDataCommand.ExecuteAsync(null);
            await WatchedAsync();
            Report(printer, UniversalPrinterState.Printing);
            var calls = _telemetry.Calls;

            _client.Change(printer, p => p with { Name = "Voron 2.4", Version = 2 });
            if (reload)
            {
                await vm.LoadDataCommand.ExecuteAsync(null);
            }
            else
            {
                Upserted(printer, version: 2);
            }

            Assert.Equal("Voron 2.4", Row(vm, printer).Name);
            Assert.Equal(UniversalPrinterState.Printing, Row(vm, printer).LiveState?.State);
            Assert.Equal([printer], await WatchedAsync());
            Assert.Equal(calls, _telemetry.Calls);
        });
    }

    [Fact]
    public async Task A_printer_moved_to_another_connector_is_connecting_again()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var printer = _client.Add("Voron", enabled: true, Agent);
            _telemetry.State = null;
            var vm = Page();
            await vm.LoadDataCommand.ExecuteAsync(null);
            Report(printer, UniversalPrinterState.Printing);

            _client.Change(printer, p => p with { ConnectorId = Other.Id, Version = 2 });
            Upserted(printer, version: 2);

            Assert.Equal(UniversalPrinterState.Connecting, Row(vm, printer).LiveState?.State);
            Assert.Equal([printer], await WatchedAsync());
        });
    }

    [Fact]
    public async Task Enabling_a_printer_watches_it_and_disabling_or_deleting_it_stops_that()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var first = _client.Add("Voron", enabled: false, Agent);
            var second = _client.Add("Prusa", enabled: true, Agent);
            var vm = Page();
            await vm.LoadDataCommand.ExecuteAsync(null);
            Assert.Equal([second], await WatchedAsync());

            _client.Change(first, p => p with { Enabled = true, Version = 2 });
            Upserted(first, version: 2);
            Assert.Equal(new[] { first, second }.Order(), (await WatchedAsync()).Order());

            _client.Change(first, p => p with { Enabled = false, Version = 3 });
            Upserted(first, version: 3);
            Assert.Null(Row(vm, first).LiveState);
            Assert.Equal([second], await WatchedAsync());

            Deleted(second);
            Assert.Empty(await WatchedAsync());
        });
    }

    [Fact]
    public async Task Rows_follow_their_connector_becoming_available_and_unavailable()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var printer = _client.Add("Voron", enabled: true, Agent);
            _catalog.Set(Agent, []);
            var vm = Page();
            await vm.LoadDataCommand.ExecuteAsync(null);
            Assert.False(Row(vm, printer).IsConnectorAvailable);
            Assert.Empty(await WatchedAsync());

            _catalog.Set(Agent, [Acme]);
            var available = Row(vm, printer);
            Assert.True(available.IsConnectorAvailable);
            Assert.Equal("Acme", available.ConnectorName);
            Assert.Equal([printer], await WatchedAsync());

            _catalog.Set(Agent, [Acme, Other]);
            Assert.Same(available, Row(vm, printer));

            _catalog.Set(Agent, []);
            Assert.False(Row(vm, printer).IsConnectorAvailable);
            Assert.Empty(await WatchedAsync());
        });
    }

    [Fact]
    public async Task Selecting_another_workspace_shows_and_watches_only_its_printers()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            _client.Add("Voron", enabled: true, Agent);
            var vm = Page();
            await vm.LoadDataCommand.ExecuteAsync(null);
            var row = vm.Printers[0];

            _appState.SelectedWorkspace = new Workspace { Id = _appState.GetWorkspaceId(), Name = "Renamed" };
            Assert.Same(row, vm.Printers[0]);

            _client.Clear();
            var other = _client.Add("Prusa", enabled: true, Agent);
            _appState.SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Garage" };

            Assert.Equal([other], vm.Printers.Select(p => p.Id));
            Assert.Equal([other], await WatchedAsync());

            _appState.SelectedWorkspace = null;
            Assert.Empty(vm.Printers);
            Assert.Empty(await WatchedAsync());
        });
    }

    [Fact]
    public async Task A_load_that_ends_after_another_workspace_was_selected_is_dropped()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            _client.Add("Voron", enabled: true, Agent);
            var slow = _client.HoldNextList();
            var vm = Page();
            var loading = vm.LoadDataCommand.ExecuteAsync(null);

            _client.Clear();
            var other = _client.Add("Prusa", enabled: true, Agent);
            _appState.SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Garage" };
            slow.SetResult();
            await loading;

            Assert.Equal([other], vm.Printers.Select(p => p.Id));
            Assert.Equal([other], await WatchedAsync());
        });
    }

    [Fact]
    public async Task An_older_read_that_ends_last_does_not_replace_a_newer_row()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var printer = _client.Add("Voron", enabled: false, Agent);
            var vm = Page();
            await vm.LoadDataCommand.ExecuteAsync(null);

            _client.Change(printer, p => p with { Enabled = true, Version = 2 });
            var slow = _client.HoldNextRead();
            Upserted(printer, version: 2);
            _client.Change(printer, p => p with { Enabled = false, Version = 3 });
            Upserted(printer, version: 3);
            slow.SetResult();
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(3, Row(vm, printer).Version);
            Assert.Empty(await WatchedAsync());
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_workspace_selected_after_a_failed_switch_or_after_none_is_loaded(bool failedSwitch)
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var printer = _client.Add("Voron", enabled: true, Agent);
            var vm = Page();
            await vm.LoadDataCommand.ExecuteAsync(null);

            if (failedSwitch)
            {
                // The command rethrows the failure on the UI thread, where the app reports it to the user.
                var failure = new AgentUnavailableException(Agent, "The agent is not connected.");
                var reported = new List<Exception>();
                DispatcherUnhandledExceptionEventHandler report = (_, e) =>
                {
                    reported.Add(e.Exception);
                    e.Handled = true;
                };
                Dispatcher.UIThread.UnhandledException += report;
                _client.Failure = failure;
                _appState.SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Garage" };
                Dispatcher.UIThread.RunJobs();
                Dispatcher.UIThread.UnhandledException -= report;
                _client.Failure = null;
                Assert.Equal([failure], reported);
            }
            else
            {
                _appState.SelectedWorkspace = null;
            }

            Assert.Empty(vm.Printers);
            _appState.SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Attic" };

            Assert.Equal([printer], vm.Printers.Select(p => p.Id));
        });
    }

    [Fact]
    public async Task A_printer_saved_before_the_first_load_logs_no_error_and_is_listed_once_loaded()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var printer = _client.Add("Voron");
            var vm = Page();

            Upserted(printer);
            Assert.Empty(_errors.Messages);
            Assert.Empty(vm.Printers);

            await vm.LoadDataCommand.ExecuteAsync(null);
            AssertListed(vm, printer);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Printers_saved_while_a_load_runs_are_current_once_it_ends(bool reload)
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var changed = _client.Add("Voron");
            var vm = Page();
            if (reload)
            {
                await vm.LoadDataCommand.ExecuteAsync(null);
            }

            var slow = _client.HoldNextList();
            var loading = vm.LoadDataCommand.ExecuteAsync(null);
            _client.Change(changed, p => p with { Name = "Voron 2.4", Version = 2 });
            Upserted(changed, version: 2);
            var added = _client.Add("Prusa");
            Upserted(added);
            slow.SetResult();
            await loading;

            AssertListed(vm, changed, added);
            Assert.Equal("Voron 2.4", Row(vm, changed).Name);
            Assert.Empty(_errors.Messages);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_printer_deleted_while_a_load_runs_is_not_listed_once_it_ends(bool reload)
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var deleted = _client.Add("Voron");
            var kept = _client.Add("Prusa");
            var vm = Page();
            if (reload)
            {
                await vm.LoadDataCommand.ExecuteAsync(null);
            }

            var slow = _client.HoldNextList();
            var loading = vm.LoadDataCommand.ExecuteAsync(null);
            Deleted(deleted);
            slow.SetResult();
            await loading;

            AssertListed(vm, kept);
        });
    }

    [Fact]
    public async Task Two_notifications_of_a_new_printer_add_one_row()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var vm = Page();
            await vm.LoadDataCommand.ExecuteAsync(null);

            var printer = _client.Add("Voron");
            var first = _client.HoldNextRead();
            Upserted(printer);
            var second = _client.HoldNextRead();
            _client.Change(printer, p => p with { Version = 2 });
            Upserted(printer, version: 2);
            second.SetResult();
            Dispatcher.UIThread.RunJobs();
            first.SetResult();
            Dispatcher.UIThread.RunJobs();

            AssertListed(vm, printer);
            Assert.Equal(2, Row(vm, printer).Version);
            Assert.Empty(_errors.Messages);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_printer_deleted_while_its_change_is_read_is_not_listed(bool isNew)
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var vm = Page();
            var printer = isNew ? Guid.Empty : _client.Add("Voron");
            await vm.LoadDataCommand.ExecuteAsync(null);
            if (isNew)
            {
                printer = _client.Add("Voron");
            }

            _client.Change(printer, p => p with { Version = 2 });
            var slow = _client.HoldNextRead();
            Upserted(printer, version: 2);
            Deleted(printer, version: 2);
            slow.SetResult();
            Dispatcher.UIThread.RunJobs();

            AssertListed(vm);
            Assert.True(vm.HasNoPrinters);
            Assert.Empty(_errors.Messages);
        });
    }

    [Fact]
    public async Task A_printer_deleted_before_its_change_is_read_logs_no_error()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var printer = _client.Add("Voron");
            var vm = Page();
            await vm.LoadDataCommand.ExecuteAsync(null);

            _client.Clear();
            Upserted(printer, version: 2);
            Assert.Empty(_errors.Messages);

            Deleted(printer, version: 2);
            AssertListed(vm);
        });
    }

    private static void AssertListed(PrinterListViewModel vm, params Guid[] printerIds)
    {
        Assert.Equal(printerIds, vm.Printers.Select(p => p.Id));
        Assert.Equal(printerIds.Length, vm.PrinterCount);
    }

    [Fact]
    public async Task A_printer_moved_to_another_connector_while_a_reload_runs_keeps_its_new_state()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var printer = _client.Add("Voron", enabled: true, Agent);
            var vm = Page();
            await vm.LoadDataCommand.ExecuteAsync(null);
            var slow = _client.HoldNextList();
            var loading = vm.LoadDataCommand.ExecuteAsync(null);

            _client.Change(printer, p => p with { ConnectorId = Other.Id, Version = 2 });
            Upserted(printer, version: 2);
            await WatchedAsync();
            Report(printer, UniversalPrinterState.Printing);
            var moved = Row(vm, printer);
            slow.SetResult();
            await loading;

            Assert.Same(moved.LiveState, Row(vm, printer).LiveState);
            Assert.Equal(UniversalPrinterState.Printing, Row(vm, printer).LiveState?.State);
            Assert.Equal(Other.Id, Row(vm, printer).ConnectorId);
        });
    }

    [Fact]
    public async Task An_older_load_is_shown_when_the_newer_one_failed_and_nothing_is_listed()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var printer = _client.Add("Voron", enabled: true, Agent);
            var slow = _client.HoldNextList();
            var vm = Page();
            var older = vm.LoadDataCommand.ExecuteAsync(null);

            _client.Failure = new AgentUnavailableException(Agent, "The agent is not connected.");
            await Assert.ThrowsAsync<AgentUnavailableException>(() => vm.LoadDataCommand.ExecuteAsync(null));
            slow.SetResult();
            await older;

            Assert.Equal([printer], vm.Printers.Select(p => p.Id));
        });
    }

    [Fact]
    public async Task An_older_load_of_a_workspace_selected_again_does_not_bring_back_older_rows()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var printer = _client.Add("Voron", enabled: true, Agent);
            var workspace = _appState.SelectedWorkspace;
            var slow = _client.HoldNextList();
            var vm = Page();
            var loading = vm.LoadDataCommand.ExecuteAsync(null);

            _appState.SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Garage" };
            _client.Change(printer, p => p with { Enabled = false, Version = 2 });
            Upserted(printer, version: 2);
            var added = _client.Add("Prusa", enabled: true, Agent);
            Upserted(added);
            _appState.SelectedWorkspace = workspace;

            // Reading the changes again cannot repair the rows, so they must not have been replaced.
            _client.ReadFailure = new AgentUnavailableException(Agent, "The agent is not connected.");
            slow.SetResult();
            await loading;
            Dispatcher.UIThread.RunJobs();

            Assert.Equal([printer, added], vm.Printers.Select(p => p.Id));
            Assert.Equal(2, Row(vm, printer).Version);
            Assert.Equal([added], await WatchedAsync());
        });
    }

    [Fact]
    public async Task The_cards_are_centered_and_a_partial_last_row_keeps_its_columns()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            _client.Add("Voron");
            _client.Add("Prusa");
            _client.Add("Bambu");
            var vm = Page();
            await vm.LoadDataCommand.ExecuteAsync(null);
            var window = Show(vm);

            AssertCentered(window, vm.Printers);
            window.Close();
        });
    }

    /// <summary>Expects three cards in a window that fits two columns.</summary>
    internal static void AssertCentered(Window window, object items)
    {
        var list = window.GetVisualDescendants().OfType<ItemsControl>().Single(c => ReferenceEquals(c.ItemsSource, items));
        var page = list.GetVisualAncestors().OfType<Border>().First(b => b.Classes.Contains("page"));
        var cards = Enumerable.Range(0, 3)
            .Select(i => list.ContainerFromIndex(i)!)
            .Select(c => new Rect(c.TranslatePoint(default, page)!.Value, c.Bounds.Size))
            .ToList();

        Assert.Equal(cards[0].Y, cards[1].Y);
        Assert.True(cards[2].Y > cards[0].Y);
        Assert.Equal(cards[0].X, page.Bounds.Width - cards[1].Right, tolerance: 1);
        Assert.Equal(cards[0].X, cards[2].X);
    }

    [Fact]
    public async Task The_page_knows_of_an_address_change_until_the_printer_stops_reporting_it()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var printer = _client.Add("H2S", enabled: true, agentId: Agent);
            var vm = Page();
            await vm.LoadDataCommand.ExecuteAsync(null);
            await WatchedAsync();
            Assert.False(vm.HasAddressChanges);

            ReportAddress(printer, "192.168.1.109");
            Assert.True(vm.HasAddressChanges);

            Report(printer, UniversalPrinterState.Offline);
            Assert.False(vm.HasAddressChanges);
        });
    }

    [Theory]
    [InlineData(true, true, "Update address", "Not now")]
    [InlineData(true, false, "Edit printer", "Not now")]
    [InlineData(false, false, "", "Close")]
    public async Task The_address_dialog_offers_what_the_user_may_do(bool mayManage, bool mayExport, string confirm, string cancel)
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var printer = _client.Add("H2S", enabled: true, agentId: Agent);
            _client.Change(printer, p => p with { Settings = new Dictionary<string, string> { ["url"] = "192.168.1.101" }, SecretKeys = ["apiKey"] });
            Permission[] granted = [Permission.View, .. mayManage ? [Permission.ManagePrinters] : Array.Empty<Permission>(),
                .. mayExport ? [Permission.ExportPrinterSecrets] : Array.Empty<Permission>()];
            var vm = Page(As(granted));
            await vm.LoadDataCommand.ExecuteAsync(null);
            await WatchedAsync();
            ReportAddress(printer, "192.168.1.109");
            ConfirmViewModel? shown = null;
            vm.ShowAddressDialog = dialog =>
            {
                shown = dialog;
                return Task.FromResult(false);
            };

            await vm.ShowAddressChangeCommand.ExecuteAsync(Row(vm, printer));

            Assert.NotNull(shown);
            Assert.Contains("H2S is saved with the address 192.168.1.101, but OctaGrid found it at 192.168.1.109.", shown.Message);
            Assert.Equal(confirm, shown.ConfirmText);
            Assert.Equal(cancel, shown.CancelText);
            Assert.Null(_client.Updated);
        });
    }

    [Fact]
    public async Task Updating_the_address_changes_only_the_address_and_keeps_the_saved_secrets()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var printer = _client.Add("H2S", enabled: true, agentId: Agent);
            _client.Change(printer, p => p with
            {
                Settings = new Dictionary<string, string> { ["url"] = "192.168.1.101", ["serialNumber"] = "S1" },
                SecretKeys = ["apiKey"],
                Version = 7,
            });
            var vm = Page();
            await vm.LoadDataCommand.ExecuteAsync(null);
            await WatchedAsync();
            ReportAddress(printer, "192.168.1.109");
            vm.ShowAddressDialog = _ => Task.FromResult(true);

            await vm.ShowAddressChangeCommand.ExecuteAsync(Row(vm, printer));

            var request = Assert.IsType<UpdatePrinterRequest>(_client.Updated);
            Assert.Equal("192.168.1.109", request.Settings!["url"]);
            Assert.Equal("S1", request.Settings["serialNumber"]);
            Assert.Null(request.Secrets);
            Assert.Equal(7, request.Version);
            Assert.True(request.Enabled);
        });
    }

    [Fact]
    public async Task No_address_dialog_opens_once_the_found_address_is_saved()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var printer = _client.Add("H2S", enabled: true, agentId: Agent);
            _client.Change(printer, p => p with { Settings = new Dictionary<string, string> { ["url"] = "192.168.1.109" } });
            var vm = Page();
            await vm.LoadDataCommand.ExecuteAsync(null);
            await WatchedAsync();
            ReportAddress(printer, "192.168.1.109");
            var shown = false;
            vm.ShowAddressDialog = _ => Task.FromResult(shown = true);

            await vm.ShowAddressChangeCommand.ExecuteAsync(Row(vm, printer));

            Assert.False(shown);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task No_address_dialog_opens_when_the_workspace_or_the_printer_changed_meanwhile(bool switchesWorkspace)
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var printer = _client.Add("H2S", enabled: true, agentId: Agent);
            var vm = Page();
            await vm.LoadDataCommand.ExecuteAsync(null);
            await WatchedAsync();
            ReportAddress(printer, "192.168.1.109");
            var row = Row(vm, printer);
            var shown = false;
            vm.ShowAddressDialog = _ => Task.FromResult(shown = true);
            var read = _client.HoldNextRead();
            if (!switchesWorkspace)
            {
                // The row still shows the old connector: its change notification has not arrived.
                _client.Change(printer, p => p with { Settings = new Dictionary<string, string> { ["serialNumber"] = "S2" }, Version = 2 });
            }

            var running = vm.ShowAddressChangeCommand.ExecuteAsync(row);
            if (switchesWorkspace)
            {
                _appState.SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Home" };
            }

            read.SetResult();
            await running;

            Assert.False(shown);
        });
    }

    [Theory]
    [InlineData(false, "192.168.1.109")]
    [InlineData(true, "192.168.1.101")]
    public async Task The_edit_dialog_gets_the_found_address_only_while_the_printer_is_unchanged(bool changes, string expected)
    {
        await HeadlessUi.RunAsync(async () =>
        {
            _catalog.Set(Agent, [Acme with { Settings = [new SettingField("url", "Address", SettingFieldType.Url)] }, Other]);
            var printer = _client.Add("H2S", enabled: true, agentId: Agent);
            _client.Change(printer, p => p with { Settings = new Dictionary<string, string> { ["url"] = "192.168.1.101" }, SecretKeys = ["apiKey"] });
            var vm = Page(As(Permission.View, Permission.ManagePrinters));
            await vm.LoadDataCommand.ExecuteAsync(null);
            await WatchedAsync();
            ReportAddress(printer, "192.168.1.109");
            vm.ShowAddressDialog = _ =>
            {
                if (changes)
                {
                    _client.Change(printer, p => p with { Version = 2 });
                }

                return Task.FromResult(true);
            };
            string? entered = null;
            vm.ShowEditDialog = editor =>
            {
                entered = editor.Item.Fields.Single(f => f.Key == "url").Value;
                return Task.CompletedTask;
            };

            await vm.ShowAddressChangeCommand.ExecuteAsync(Row(vm, printer));

            Assert.Equal(expected, entered);
        });
    }

    private static void ReportAddress(Guid printerId, string address)
    {
        new MessageHandler().Handle(
            new PrinterTelemetry(printerId)
            {
                State = UniversalPrinterState.Idle,
                Conditions = [new PrinterCondition("connection.address_changed", PrinterSeverity.Info, "Moved.") { SuggestedAddress = address }],
            },
            sample: null);
        Dispatcher.UIThread.RunJobs();
    }

    private PrinterListViewModel Page(WorkspacePermissions? permissions = null) => new(
        _client,
        new PrinterPageTabsTests.RecordingNotifications(),
        _appState,
        new DesignPrinterCommandsClient(),
        _errors,
        permissions,
        _catalog,
        watcher: _watcher);

    /// <summary>The printers the backend was told to stream, once it knows the latest set and its answer was handled.</summary>
    private async Task<IReadOnlyCollection<Guid>> WatchedAsync()
    {
        await _watcher.Synced;
        Dispatcher.UIThread.RunJobs();
        return _telemetry.Watched;
    }

    private static void Report(Guid printerId, UniversalPrinterState state)
    {
        new MessageHandler().Handle(new PrinterTelemetry(printerId) { State = state }, sample: null);
        Dispatcher.UIThread.RunJobs();
    }

    private static PrinterListItem Row(PrinterListViewModel vm, Guid printerId) => vm.Printers.Single(p => p.Id == printerId);

    private static WorkspacePermissions As(params Permission[] granted) =>
        new(new ApplicationState(new InMemorySettingsStore())
        {
            SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Lab", Permissions = granted },
        });

    private static Window Show(PrinterListViewModel vm)
    {
        var window = new Window { Content = new PrinterListView { DataContext = vm }, Width = 1000, Height = 700 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static ToggleSwitch Toggle(Window window, Guid printerId) => InRow<ToggleSwitch>(window, printerId);

    private static ProgressBar Busy(Window window, Guid printerId) => InRow<ProgressBar>(window, printerId);

    private static PrinterStateBadge Badge(Window window, Guid printerId) => InRow<PrinterStateBadge>(window, printerId);

    private static T InRow<T>(Window window, Guid printerId)
        where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.DataContext is PrinterListItem item && item.Id == printerId);

    private static void Click(ToggleSwitch toggle)
    {
        toggle.IsChecked = !toggle.IsChecked;
        toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static void Upserted(Guid printerId, long version = 1) =>
        WeakReferenceMessenger.Default.Send(new PrinterEntityUpsert(new EntityChanged(EntityTypes.Printer, printerId, version, ChangeKind.Upserted, Guid.NewGuid())));

    private static void Deleted(Guid printerId, long version = 1) =>
        WeakReferenceMessenger.Default.Send(new PrinterEntityDelete(new EntityChanged(EntityTypes.Printer, printerId, version, ChangeKind.Deleted, Guid.NewGuid())));

    private sealed record Save(Guid PrinterId, bool Enabled, CancellationToken CancellationToken)
    {
        public TaskCompletionSource Done { get; } = new();
    }

    private sealed class PrintersClient : IPrintersClient
    {
        private readonly List<PrinterResponse> _printers = [];
        private TaskCompletionSource? _held;
        private TaskCompletionSource? _heldRead;

        public Exception? Failure { get; set; }

        /// <summary>Fails reading a single printer.</summary>
        public Exception? ReadFailure { get; set; }

        /// <summary>The switches asked for; each waits until the test completes it.</summary>
        public List<Save> Saves { get; } = [];

        public Guid Add(string name, bool enabled = false, Guid? agentId = null)
        {
            var id = Guid.NewGuid();
            _printers.Add(new PrinterResponse(id, name, Acme.Id, new Dictionary<string, string>(), [], enabled, 1, agentId));
            return id;
        }

        public void Change(Guid printerId, Func<PrinterResponse, PrinterResponse> change)
        {
            var index = _printers.FindIndex(p => p.Id == printerId);
            _printers[index] = change(_printers[index]);
        }

        public void Clear() => _printers.Clear();

        /// <summary>The next list is read at once but answered only when the test completes the result.</summary>
        public TaskCompletionSource HoldNextList() => _held = new TaskCompletionSource();

        public async Task<IReadOnlyList<PrinterResponse>> GetPrintersListAsync(Guid workspaceId, GetPrintersQuery query, CancellationToken cancellationToken)
        {
            if (Failure is { } failure)
            {
                throw failure;
            }

            IReadOnlyList<PrinterResponse> printers = [.. _printers];
            if (_held is { } held)
            {
                _held = null;
                await held.Task;
            }

            return printers;
        }

        /// <summary>The next single printer is read at once but answered only when the test completes the result.</summary>
        public TaskCompletionSource HoldNextRead() => _heldRead = new TaskCompletionSource();

        public async Task<PrinterResponse> GetPrinterAsync(Guid workspaceId, Guid printerId, CancellationToken cancellationToken)
        {
            if (ReadFailure is { } failure)
            {
                throw failure;
            }

            var printer = _printers.SingleOrDefault(p => p.Id == printerId) ?? throw new NotFoundException("The printer is gone.");
            if (_heldRead is { } held)
            {
                _heldRead = null;
                await held.Task;
            }

            return printer;
        }

        public Task SetPrinterEnabledAsync(Guid printerId, bool state, CancellationToken cancellationToken)
        {
            var save = new Save(printerId, state, cancellationToken);
            Saves.Add(save);
            return save.Done.Task;
        }

        public Task<PrinterResponse> CreatePrinterAsync(Guid workspaceId, CreatePrinterRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task DeletePrinterAsync(Guid printerId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task ExportPrinterProfilesAsync(Guid workspaceId, ExportPrinterProfilesRequest request, Stream destination, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<PrinterResponse>> ImportPrinterProfilesAsync(Guid workspaceId, ImportPrinterProfilesRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<PrinterProfilesFile> ReadPrinterProfilesAsync(Guid workspaceId, Stream content, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<PrinterResponse> UpdateIdentityAsync(Guid printerId, UpdatePrinterIdentityRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public UpdatePrinterRequest? Updated { get; private set; }

        public Task<PrinterResponse> UpdatePrinterAsync(Guid printerId, UpdatePrinterRequest request, CancellationToken cancellationToken)
        {
            Updated = request;
            return Task.FromResult(_printers.Single(p => p.Id == printerId));
        }
    }

    // Read only after the watcher's call has ended, so nothing here is shared between threads at the same time.
    private sealed class TelemetryClient : IPrinterTelemetryClient
    {
        public int Calls { get; private set; }

        /// <summary>The state every printer has when it is asked for, or null when the backend knows none.</summary>
        public UniversalPrinterState? State { get; set; } = UniversalPrinterState.Idle;

        public IReadOnlyCollection<Guid> Watched { get; private set; } = [];

        public Task<IReadOnlyList<PrinterBackfill>> WatchAsync(
            IReadOnlyCollection<Guid> printerIds,
            IReadOnlyCollection<Guid> consoleIds,
            IReadOnlyDictionary<Guid, DateTimeOffset>? resume,
            CancellationToken cancellationToken)
        {
            Calls++;
            Watched = printerIds;
            return Task.FromResult<IReadOnlyList<PrinterBackfill>>(State is { } state
                ? [.. (resume?.Keys ?? []).Select(id => new PrinterBackfill(id, new PrinterTelemetry(id) { State = state }, []))]
                : []);
        }
    }
}
