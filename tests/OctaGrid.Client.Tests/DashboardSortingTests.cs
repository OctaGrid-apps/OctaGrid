using Avalonia;
using CommunityToolkit.Mvvm.Messaging;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OctaGrid.Client.Controls;
using OctaGrid.Client.DesignTime;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Client.Views;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Messaging;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.Tests;

/// <summary>The order of the dashboard's cards: it follows the user, never a printer.</summary>
[Collection(UiCollection.Name)]
public class DashboardSortingTests
{
    private readonly Clock _clock = new();
    private readonly DashboardFilterTests.FakePrintersClient _printers =
        new(("P10", "bambu"), ("P2", "bambu"), ("P1", "bambu"), ("P3", "bambu"), ("P4", "bambu"));
    private readonly InMemorySettingsStore _settings = new();

    private async Task<DashboardsViewModel> PageAsync(DashboardSortOrder sort = DashboardSortOrder.Name, ConnectorCatalog? connectors = null, bool loads = true)
    {
        for (var i = 0; i < _printers.Printers.Count; i++)
        {
            _printers.Printers[i] = _printers.Printers[i] with { AgentId = DesignOctaGridClient.DesignAgentId };
        }

        await _settings.UpdateAsync(s => s with { DashboardSort = sort, DashboardView = DashboardViewKind.Cards });
        var page = new DashboardsViewModel(
            new FakePlacesClient(),
            _printers,
            new ApplicationState(_settings) { SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Farm" } },
            new DesignPrinterCommandsClient(),
            new ByteArrayImageCache(),
            _settings,
            connectors: connectors ?? Connectors(Bambu),
            time: _clock);
        if (loads)
        {
            await page.LoadDataCommand.ExecuteAsync(null);
        }

        return page;
    }

    /// <summary>P1 offline, P2 prints for an hour more, P3 finished, P4 paused with 10 minutes left, P10 prints for 5 more.</summary>
    private static void Report(DashboardsViewModel page)
    {
        Set(page, "P1", UniversalPrinterState.Offline);
        Set(page, "P2", UniversalPrinterState.Printing, 60);
        Set(page, "P3", UniversalPrinterState.Completed);
        Set(page, "P4", UniversalPrinterState.Paused, 10);
        Set(page, "P10", UniversalPrinterState.Printing, 5);
    }

    private static void Set(DashboardsViewModel page, string name, UniversalPrinterState state, int? minutesLeft = null)
    {
        var item = page.Cards.Single(c => c.Item.Name == name).Item;
        item.RemainingTime = minutesLeft is { } minutes ? TimeSpan.FromMinutes(minutes) : null;
        item.State = state;
    }

    private static string Order(DashboardsViewModel page) => string.Join(" ", page.Printers.Select(p => p.Item.Name));

    private static readonly ConnectorDescriptor Bambu = new("bambu", "Bambu", "1.0.0", "Bambu", ConnectorCapabilities.None, []);

    private static ConnectorCatalog Connectors(params ConnectorDescriptor[] known)
    {
        var connectors = new ConnectorCatalog(new DesignPrinterCommandsClient(), new DesignOctaGridClient());
        connectors.Set(DesignOctaGridClient.DesignAgentId, known);
        return connectors;
    }

    /// <summary>Makes the page load the printers again the next time it is shown.</summary>
    private static void PrinterDeleted() =>
        WeakReferenceMessenger.Default.Send(new PrinterEntityDelete(new EntityChanged(EntityTypes.Printer, Guid.NewGuid(), 1, ChangeKind.Deleted, Guid.NewGuid())));

    private void LetThemReport() => _clock.Now += TimeSpan.FromSeconds(11);

    [Theory]
    [InlineData(DashboardSortOrder.Name, "P1 P2 P3 P4 P10")]
    [InlineData(DashboardSortOrder.NeedsAttention, "P4 P3 P2 P10 P1")]
    [InlineData(DashboardSortOrder.TimeLeft, "P3 P10 P4 P2 P1")]
    public async Task The_cards_are_in_the_order_the_user_chose(DashboardSortOrder sort, string expected)
    {
        var page = await PageAsync();
        Report(page);

        page.SortByCommand.Execute(sort);

        Assert.Equal(expected, Order(page));
        Assert.Equal(sort, _settings.ClientSettings.DashboardSort);
    }

    [Fact]
    public async Task A_printer_without_an_estimate_is_behind_those_with_one()
    {
        var page = await PageAsync();
        Report(page);
        Set(page, "P2", UniversalPrinterState.Preparing);

        page.SortByCommand.Execute(DashboardSortOrder.TimeLeft);

        Assert.Equal("P3 P10 P4 P2 P1", Order(page));
    }

    [Fact]
    public async Task What_printers_report_moves_no_card_until_the_user_sorts_again_or_opens_the_page()
    {
        var page = await PageAsync(DashboardSortOrder.TimeLeft);
        Report(page);
        LetThemReport();

        Set(page, "P2", UniversalPrinterState.Completed);
        Set(page, "P10", UniversalPrinterState.Error);
        Assert.Equal("P3 P10 P4 P2 P1", Order(page));

        page.SortByCommand.Execute(DashboardSortOrder.TimeLeft);
        Assert.Equal("P2 P3 P4 P10 P1", Order(page));

        Set(page, "P4", UniversalPrinterState.Completed);
        Assert.Equal("P2 P3 P4 P10 P1", Order(page));
        Set(page, "P1", UniversalPrinterState.Completed);
        await page.ShowCommand.ExecuteAsync(null);
        Assert.Equal("P1 P2 P3 P4 P10", Order(page));
    }

    [Fact]
    public async Task After_a_start_the_saved_order_follows_the_first_reports_until_someone_reaches_for_a_card()
    {
        var page = await PageAsync(DashboardSortOrder.TimeLeft);
        Assert.Equal("P1 P2 P3 P4 P10", Order(page));

        Report(page);
        Assert.Equal("P3 P10 P4 P2 P1", Order(page));

        page.AreCardsInUse = true;
        Set(page, "P1", UniversalPrinterState.Completed);
        Assert.Equal("P3 P10 P4 P2 P1", Order(page));

        page.AreCardsInUse = false;
        Assert.Equal("P1 P3 P10 P4 P2", Order(page));
    }

    [Fact]
    public async Task A_refresh_sorts_by_what_was_known_before_it()
    {
        var page = await PageAsync(DashboardSortOrder.TimeLeft);
        Report(page);
        LetThemReport();
        Set(page, "P2", UniversalPrinterState.Completed);

        await page.RefreshPrintersCommand.ExecuteAsync(null);

        Assert.Equal("P2 P3 P10 P4 P1", Order(page));

        await page.RefreshPrintersCommand.ExecuteAsync(null);
        Assert.Equal("P2 P3 P10 P4 P1", Order(page));
    }

    [Fact]
    public async Task An_error_reported_right_after_a_start_puts_its_printer_first()
    {
        var page = await PageAsync(DashboardSortOrder.NeedsAttention);
        Report(page);

        page.Cards.Single(c => c.Item.Name == "P10").Item.SetConditions(
            [new PrinterCondition("E1", PrinterSeverity.Error, "Nozzle clogged")]);

        Assert.Equal("P10 P4 P3 P2 P1", Order(page));
    }

    [Theory]
    [InlineData(false, "P3 P10 P4 P2 P1")]
    [InlineData(true, "P1 P2 P3 P4 P10")]
    public async Task A_connector_that_loads_late_still_gets_its_printers_sorted_unless_someone_reached_for_a_card(bool reached, string expected)
    {
        var connectors = Connectors();
        var page = await PageAsync(DashboardSortOrder.TimeLeft, connectors);
        LetThemReport();
        if (reached)
        {
            page.AreCardsInUse = true;
        }

        connectors.Set(DesignOctaGridClient.DesignAgentId, [Bambu]);
        await page.LoadDataCommand.ExecuteAsync(null);
        Assert.All(page.Cards, c => Assert.True(c.Item.IsConnectorAvailable));
        Report(page);

        Assert.Equal(expected, Order(page));
    }

    [Fact]
    public async Task A_printer_that_lost_its_connector_is_not_sorted_by_what_it_last_reported()
    {
        var connectors = Connectors(Bambu);
        var page = await PageAsync(DashboardSortOrder.TimeLeft, connectors);
        Report(page);
        LetThemReport();

        connectors.Set(DesignOctaGridClient.DesignAgentId, []);
        await page.LoadDataCommand.ExecuteAsync(null);
        page.SortByCommand.Execute(DashboardSortOrder.TimeLeft);

        Assert.Equal("P1 P2 P3 P4 P10", Order(page));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_sorting_load_that_ends_when_someone_reached_the_cards_waits_until_they_leave(bool refreshes)
    {
        var page = await PageAsync(DashboardSortOrder.TimeLeft);
        Report(page);
        LetThemReport();
        Set(page, "P2", UniversalPrinterState.Completed);
        PrinterDeleted();
        var list = new TaskCompletionSource();
        _printers.HoldNextList = list.Task;

        var load = (refreshes ? page.RefreshPrintersCommand : page.ShowCommand).ExecuteAsync(null);
        page.AreCardsInUse = true;
        list.SetResult();
        await load;
        Assert.Equal("P3 P10 P4 P2 P1", Order(page));

        page.AreCardsInUse = false;
        Assert.Equal("P2 P3 P10 P4 P1", Order(page));
    }

    [Fact]
    public async Task A_printer_that_stays_silent_through_two_refreshes_is_not_sorted_by_what_it_reported_before_them()
    {
        var page = await PageAsync(DashboardSortOrder.TimeLeft);
        Report(page);
        await page.RefreshPrintersCommand.ExecuteAsync(null);
        LetThemReport();

        await page.RefreshPrintersCommand.ExecuteAsync(null);

        Assert.Equal("P1 P2 P3 P4 P10", Order(page));
    }

    [Fact]
    public async Task A_printer_that_lost_its_connector_during_a_refresh_is_not_sorted_by_what_it_last_reported()
    {
        var connectors = Connectors(Bambu);
        var page = await PageAsync(DashboardSortOrder.TimeLeft, connectors);
        Report(page);
        var list = new TaskCompletionSource();
        _printers.HoldNextList = list.Task;

        var load = page.RefreshPrintersCommand.ExecuteAsync(null);
        connectors.Set(DesignOctaGridClient.DesignAgentId, []);
        list.SetResult();
        await load;

        Assert.Equal("P1 P2 P3 P4 P10", Order(page));
    }

    [Fact]
    public async Task Losing_a_connector_does_not_let_the_other_cards_move()
    {
        var other = _printers.Printers.FindIndex(p => p.Name == "P1");
        _printers.Printers[other] = _printers.Printers[other] with { ConnectorId = "other" };
        var connectors = Connectors(Bambu, Bambu with { Id = "other" });
        var page = await PageAsync(DashboardSortOrder.TimeLeft, connectors);
        Report(page);
        LetThemReport();

        connectors.Set(DesignOctaGridClient.DesignAgentId, [Bambu]);
        await page.LoadDataCommand.ExecuteAsync(null);
        Set(page, "P2", UniversalPrinterState.Completed);

        Assert.Equal("P3 P10 P4 P2 P1", Order(page));
    }

    [Fact]
    public async Task A_printer_that_stays_silent_after_a_refresh_is_not_sorted_by_what_it_last_reported()
    {
        var page = await PageAsync(DashboardSortOrder.TimeLeft);
        Report(page);
        await page.RefreshPrintersCommand.ExecuteAsync(null);
        LetThemReport();

        page.SortByCommand.Execute(DashboardSortOrder.TimeLeft);

        Assert.Equal("P1 P2 P3 P4 P10", Order(page));
    }

    [Fact]
    public async Task Opening_the_page_without_being_able_to_load_it_leaves_no_sorting_for_later()
    {
        var page = await PageAsync(DashboardSortOrder.TimeLeft);
        Report(page);
        LetThemReport();
        Set(page, "P2", UniversalPrinterState.Completed);
        PrinterDeleted();
        _printers.ListFails = new InvalidOperationException();
        await Assert.ThrowsAsync<InvalidOperationException>(() => page.ShowCommand.ExecuteAsync(null));
        _printers.ListFails = null;

        await page.LoadDataCommand.ExecuteAsync(null);

        Assert.Equal("P3 P10 P4 P2 P1", Order(page));
    }

    [Fact]
    public async Task A_load_that_comes_by_itself_moves_no_card_in_the_order_of_names_either()
    {
        var page = await PageAsync();
        _printers.Printers.Insert(0, new PrinterResponse(Guid.NewGuid(), "P0", "bambu", new Dictionary<string, string>(), [], true, 1));

        await page.LoadDataCommand.ExecuteAsync(null);

        Assert.Equal("P1 P2 P3 P4 P10 P0", Order(page));
    }

    [Fact]
    public async Task An_order_picked_during_a_load_that_comes_by_itself_stays()
    {
        var page = await PageAsync();
        Report(page);
        LetThemReport();
        var list = new TaskCompletionSource();
        _printers.HoldNextList = list.Task;

        var load = page.LoadDataCommand.ExecuteAsync(null);
        page.SortByCommand.Execute(DashboardSortOrder.TimeLeft);
        page.AreCardsInUse = true;
        list.SetResult();
        await load;

        Assert.Equal("P3 P10 P4 P2 P1", Order(page));
    }

    [Fact]
    public async Task An_order_picked_during_a_refresh_stays()
    {
        var page = await PageAsync();
        Report(page);
        LetThemReport();
        var list = new TaskCompletionSource();
        _printers.HoldNextList = list.Task;

        var refresh = page.RefreshPrintersCommand.ExecuteAsync(null);
        page.SortByCommand.Execute(DashboardSortOrder.TimeLeft);
        page.AreCardsInUse = true;
        list.SetResult();
        await refresh;

        Assert.Equal("P3 P10 P4 P2 P1", Order(page));
    }

    [Fact]
    public async Task A_load_that_comes_by_itself_moves_no_card_and_adds_new_ones_at_the_end()
    {
        var page = await PageAsync(DashboardSortOrder.TimeLeft);
        Report(page);
        LetThemReport();
        Set(page, "P2", UniversalPrinterState.Completed);
        _printers.Printers.Insert(0, new PrinterResponse(Guid.NewGuid(), "P0", "bambu", new Dictionary<string, string>(), [], true, 1));

        await page.LoadDataCommand.ExecuteAsync(null);

        Assert.Equal("P3 P10 P4 P2 P1 P0", Order(page));
    }

    [Fact]
    public Task The_page_moves_the_cards_without_building_them_again() => HeadlessUi.RunAsync(async () =>
    {
        var page = await PageAsync();
        Report(page);
        var window = Show(page);
        var views = window.GetVisualDescendants().OfType<PrinterDashboardCard>().ToHashSet();
        Assert.Equal("P1 P2 P3 P4 P10", Shown());

        page.SortByCommand.Execute(DashboardSortOrder.TimeLeft);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("P3 P10 P4 P2 P1", Shown());
        Assert.True(views.SetEquals(window.GetVisualDescendants().OfType<PrinterDashboardCard>()));

        page.Search = "P1";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("P10 P1", Shown());
        window.Close();

        string Shown() => string.Join(" ", window.GetVisualDescendants().OfType<PrinterDashboardCard>()
            .Where(c => c.IsEffectivelyVisible)
            .OrderBy(c => c.TranslatePoint(default, window)!.Value.Y)
            .ThenBy(c => c.TranslatePoint(default, window)!.Value.X)
            .Select(c => ((PrinterDashboardCardViewModel)c.DataContext!).Item.Name));
    });

    [Theory]
    [InlineData(RawInputModifiers.None, "P3 P10 P4 P2 P1")]
    [InlineData(RawInputModifiers.Shift, "P1 P2 P4 P10 P3")]
    public Task The_keyboard_goes_through_all_cards_in_the_order_shown_every_time(RawInputModifiers modifiers, string expected) => HeadlessUi.RunAsync(async () =>
    {
        var page = await PageAsync();
        Report(page);
        page.SortByCommand.Execute(DashboardSortOrder.TimeLeft);
        var window = Show(page);
        var laps = new List<List<string>>();
        var wasOnCard = false;
        for (var i = 0; i < 200 && (laps.Count < 3 || wasOnCard); i++)
        {
            window.KeyPressQwerty(PhysicalKey.Tab, modifiers);
            window.KeyReleaseQwerty(PhysicalKey.Tab, modifiers);
            Dispatcher.UIThread.RunJobs();
            var card = (window.FocusManager!.GetFocusedElement() as Visual)?.FindAncestorOfType<PrinterDashboardCard>(includeSelf: true);
            if (card is not null && !wasOnCard)
            {
                laps.Add([]);
            }

            wasOnCard = card is not null;
            if (card?.DataContext is PrinterDashboardCardViewModel { Item.Name: var name } && laps[^1].LastOrDefault() != name)
            {
                laps[^1].Add(name);
            }
        }

        Assert.Equal([expected, expected, expected], laps.Select(lap => string.Join(" ", lap)));
        window.Close();
    });

    [Fact]
    public Task The_pointer_on_the_cards_ends_the_sorting_after_a_start() => HeadlessUi.RunAsync(async () =>
    {
        var page = await PageAsync(DashboardSortOrder.TimeLeft);
        var window = Show(page);
        window.MouseMove(new Point(500, 300));
        Dispatcher.UIThread.RunJobs();

        Report(page);

        Assert.Equal("P1 P2 P3 P4 P10", Order(page));
        window.Close();
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Cards_stay_under_a_pointer_that_rests_on_them_and_are_sorted_when_it_leaves(bool refreshes) => HeadlessUi.RunAsync(async () =>
    {
        var page = await PageAsync(DashboardSortOrder.TimeLeft, loads: refreshes);
        var window = Show(page);
        window.MouseMove(new Point(500, 300));
        Dispatcher.UIThread.RunJobs();

        await (refreshes ? page.RefreshPrintersCommand : page.LoadDataCommand).ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        Report(page);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("P1 P2 P3 P4 P10", Order(page));

        LetThemReport();
        window.MouseMove(new Point(500, 5));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("P3 P10 P4 P2 P1", Order(page));

        window.MouseMove(new Point(500, 300));
        Set(page, "P1", UniversalPrinterState.Completed);
        window.MouseMove(new Point(500, 5));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("P3 P10 P4 P2 P1", Order(page));
        window.Close();
    });

    [Fact]
    public Task The_menu_sorts_and_picking_the_same_order_sorts_again() => HeadlessUi.RunAsync(async () =>
    {
        var page = await PageAsync();
        LetThemReport();
        Report(page);
        var window = Show(page);
        var button = window.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Sort printers");
        Assert.True(button.IsEffectivelyVisible);

        Pick();
        Assert.Equal("P3 P10 P4 P2 P1", Order(page));
        Set(page, "P1", UniversalPrinterState.Completed);
        var scroll = window.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "CardsScroll");
        scroll.Offset = new Vector(0, 200);
        Dispatcher.UIThread.RunJobs();
        Assert.True(scroll.Offset.Y > 0);
        Pick();
        Assert.Equal(0, scroll.Offset.Y);
        Assert.Equal("P1 P3 P10 P4 P2", Order(page));

        page.View = DashboardViewKind.Places;
        Dispatcher.UIThread.RunJobs();
        Assert.False(button.IsEffectivelyVisible);
        window.Close();

        void Pick()
        {
            button.Flyout!.ShowAt(button);
            Dispatcher.UIThread.RunJobs();
            var items = ((MenuFlyout)button.Flyout).Items.OfType<MenuItem>().ToList();
            Assert.True(items[2].Focus());
            var menu = TopLevel.GetTopLevel(items[2])!;
            menu.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            menu.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            button.Flyout.ShowAt(button);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal([false, false, true], items.Select(i => i.IsChecked));
            button.Flyout.Hide();
            Dispatcher.UIThread.RunJobs();
        }
    });

    private static Window Show(DashboardsViewModel page)
    {
        var window = new Window { Content = new DashboardsView { DataContext = page }, Width = 1000, Height = 900 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
