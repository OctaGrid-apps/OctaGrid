using Avalonia;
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
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Client.Tests;

/// <summary>Filling a place: an empty position, then one printer after another.</summary>
[Collection(UiCollection.Name)]
public class FillPlacesTests
{
    private readonly FakePlacesClient _client = new();
    private readonly DashboardFilterTests.FakePrintersClient _printers =
        new(("A", "bambu"), ("B", "bambu"), ("C", "moonraker"), ("D", "moonraker"), ("E", "moonraker"));
    private readonly InMemorySettingsStore _settings = new();

    /// <summary>Rack A with two rows of two, where A stands at 1-2, and an empty Table; the others are in no place.</summary>
    private async Task<DashboardsViewModel> RackAsync()
    {
        _client.Add("Rack A", 2, 2);
        _client.Add("Table", 2);
        _client.Put(Id("A"), "Rack A", 1, 2);
        var page = new DashboardsViewModel(
            _client,
            _printers,
            new ApplicationState(_settings) { SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Farm" } },
            new DesignPrinterCommandsClient(),
            new ByteArrayImageCache(),
            _settings);
        await page.LoadDataCommand.ExecuteAsync(null);
        page.Places.ArrangeCommand.Execute(null);
        return page;
    }

    private Guid Id(string printer) => _printers.Printers.Single(p => p.Name == printer).Id;

    private static PlacePositionViewModel At(DashboardsViewModel page, string address) =>
        page.Places.Places.SelectMany(p => p.Positions).Single(p => p.Address == address);

    private static Task ClickAsync(DashboardsViewModel page, string printerOrAddress) =>
        page.Places.AllPositions().Single(p => p.Tile?.Name == printerOrAddress || p.Address == printerOrAddress)
            .ActivateCommand.ExecuteAsync(null);

    private static string Layout(DashboardsViewModel page) => string.Join(
        " ", page.Places.Places.SelectMany(p => p.Positions).Select(p => p.Tile?.Name ?? "-")) + " | "
        + string.Join(" ", page.Places.Unplaced.Select(p => p.Tile!.Name));

    private static Window Show(DashboardsViewModel page)
    {
        var window = new Window { Content = new DashboardsView { DataContext = page }, Width = 1200, Height = 1000 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static void Press(Window window, PhysicalKey key, int times = 1)
    {
        for (var i = 0; i < times; i++)
        {
            window.KeyPressQwerty(key, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
        }

        window.KeyReleaseQwerty(key, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
    }

    private static object? Focused(Window window) => (window.FocusManager!.GetFocusedElement() as Control)?.DataContext;

    private static Button TileOf(Window window, PlacePositionViewModel position) => window.GetVisualDescendants()
        .OfType<PlacePositionTile>().Single(t => t.DataContext == position).GetVisualDescendants().OfType<Button>().First();

    [Fact]
    public async Task Printers_go_to_one_free_position_after_another_until_the_place_is_full()
    {
        var page = await RackAsync();

        await ClickAsync(page, "Rack A 1-1");
        Assert.Equal("1 · next", At(page, "Rack A 1-1").EmptyText);
        Assert.StartsWith("Next: Rack A 1-1.", page.Places.ArrangeHint, StringComparison.Ordinal);

        await ClickAsync(page, "C");
        Assert.Equal("C is now in Rack A 1-1. Next: Rack A 2-1.", page.Places.ArrangeHint);
        await ClickAsync(page, "B");
        await ClickAsync(page, "E");

        Assert.Equal("C A B E - - | D", Layout(page));
        Assert.Null(page.Places.Next);
        Assert.Contains("No position after it is free.", page.Places.ArrangeHint, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_printers_to_place_are_in_the_order_of_their_numbers_and_stay_when_one_leaves()
    {
        var printers = new DashboardFilterTests.FakePrintersClient(("P10", "bambu"), ("P2", "bambu"), ("P1", "bambu"));
        _client.Add("Rack A", 2);
        var page = new DashboardsViewModel(
            _client,
            printers,
            new ApplicationState(_settings) { SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Farm" } },
            new DesignPrinterCommandsClient(),
            new ByteArrayImageCache(),
            _settings);
        await page.LoadDataCommand.ExecuteAsync(null);
        page.Places.ArrangeCommand.Execute(null);
        Assert.Equal("- - | P1 P2 P10", Layout(page));

        var last = page.Places.Unplaced[2];
        await ClickAsync(page, "Rack A 1");
        await ClickAsync(page, "P2");
        Assert.Equal("P2 - | P1 P10", Layout(page));
        Assert.Equal("Not placed (2)", page.Places.UnplacedTitle);
        Assert.Same(last, page.Places.Unplaced[1]);

        await page.Places.UndoCommand.ExecuteAsync(null);
        Assert.Equal("- - | P1 P2 P10", Layout(page));
    }

    [Fact]
    public async Task The_filling_ends_with_the_last_printer_that_is_not_placed()
    {
        var page = await RackAsync();
        await ClickAsync(page, "Table 1");
        await ClickAsync(page, "B");
        await ClickAsync(page, "C");
        await ClickAsync(page, "Rack A 1-1");
        await ClickAsync(page, "D");
        await ClickAsync(page, "E");

        Assert.Equal("D A E - B C | ", Layout(page));
        Assert.Null(page.Places.Next);
        Assert.Equal("E is now in Rack A 2-1. Choose the next printer, or Done.", page.Places.ArrangeHint);
    }

    [Fact]
    public async Task A_printer_from_a_place_goes_there_alone()
    {
        var page = await RackAsync();
        await ClickAsync(page, "Table 2");
        await ClickAsync(page, "A");

        Assert.Equal("- - - - - A | B C D E", Layout(page));
        Assert.Null(page.Places.Next);
    }

    [Fact]
    public async Task Another_empty_position_goes_on_from_there_and_the_same_one_stops()
    {
        var page = await RackAsync();
        await ClickAsync(page, "Rack A 1-1");
        await ClickAsync(page, "Table 1");
        Assert.Same(At(page, "Table 1"), page.Places.Next);
        Assert.False(At(page, "Rack A 1-1").IsNext);

        await ClickAsync(page, "Table 1");
        Assert.Null(page.Places.Next);
        await ClickAsync(page, "B");
        Assert.Equal("B", page.Places.Picked?.Tile?.Name);
        Assert.Empty(_client.Moves);
    }

    [Fact]
    public async Task An_undone_printer_gives_its_position_to_the_next_one()
    {
        var page = await RackAsync();
        await ClickAsync(page, "Rack A 1-1");
        await ClickAsync(page, "B");

        await page.Places.UndoCommand.ExecuteAsync(null);
        Assert.Equal("B is back. Next: Rack A 1-1.", page.Places.ArrangeHint);
        await ClickAsync(page, "C");

        Assert.Equal("C A - - - - | B D E", Layout(page));
    }

    // The backend announces every move, which starts a second read that makes the first one outdated.
    private async Task WithAnnouncedChangeAsync(DashboardsViewModel page, Func<Task> change, int readsBefore = 0)
    {
        for (var i = 0; i < readsBefore; i++)
        {
            _client.HoldLists.Enqueue(Task.CompletedTask);
        }

        var first = new TaskCompletionSource();
        var second = new TaskCompletionSource();
        _client.HoldLists.Enqueue(first.Task);
        _client.HoldLists.Enqueue(second.Task);

        var changing = change();
        var announced = page.Places.LoadAsync(TestContext.Current.CancellationToken);
        first.SetResult();
        Assert.False(changing.IsCompleted);
        second.SetResult();
        await announced;
        await changing;
    }

    [Fact]
    public async Task The_next_position_is_right_when_a_second_read_overtakes_the_first()
    {
        var page = await RackAsync();
        await ClickAsync(page, "Rack A 1-1");
        await WithAnnouncedChangeAsync(page, () => ClickAsync(page, "B"));
        Assert.Same(At(page, "Rack A 2-1"), page.Places.Next);

        await WithAnnouncedChangeAsync(page, () => page.Places.UndoCommand.ExecuteAsync(null), readsBefore: 1);
        Assert.Equal("B is back. Next: Rack A 1-1.", page.Places.ArrangeHint);

        await ClickAsync(page, "B");
        await ClickAsync(page, "C");
        await ClickAsync(page, "D");
        await ClickAsync(page, "Table 1");
        await WithAnnouncedChangeAsync(page, () => ClickAsync(page, "E"));
        Assert.Null(page.Places.Next);
    }

    [Fact]
    public async Task Undoing_the_printer_that_ended_the_filling_goes_on_with_it()
    {
        var page = await RackAsync();
        await ClickAsync(page, "Table 2");
        await ClickAsync(page, "B");
        Assert.Null(page.Places.Next);

        await page.Places.UndoCommand.ExecuteAsync(null);
        Assert.Same(At(page, "Table 2"), page.Places.Next);

        page.Places.StopFillingCommand.Execute(null);
        await ClickAsync(page, "Table 1");
        await ClickAsync(page, "B");
        page.Places.StopFillingCommand.Execute(null);
        await page.Places.UndoCommand.ExecuteAsync(null);
        Assert.Null(page.Places.Next);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Undoing_a_move_from_before_this_filling_leaves_the_next_position(bool wasPicked)
    {
        var page = await RackAsync();
        if (wasPicked)
        {
            await ClickAsync(page, "B");
            await ClickAsync(page, "Rack A 2-2");
        }
        else
        {
            await ClickAsync(page, "Rack A 2-2");
            await ClickAsync(page, "B");
            await ClickAsync(page, "Rack A 1-1");
            page.Places.StopFillingCommand.Execute(null);
        }

        await ClickAsync(page, "Table 1");
        await page.Places.UndoCommand.ExecuteAsync(null);

        Assert.Equal("- A - - - - | B C D E", Layout(page));
        Assert.Same(At(page, "Table 1"), page.Places.Next);
    }

    [Fact]
    public async Task Undo_leaves_a_new_start_chosen_after_the_filling_ended()
    {
        var page = await RackAsync();
        await ClickAsync(page, "Rack A 2-2");
        await ClickAsync(page, "B");
        await ClickAsync(page, "Table 1");

        await page.Places.UndoCommand.ExecuteAsync(null);

        Assert.Same(At(page, "Table 1"), page.Places.Next);
    }

    [Fact]
    public Task The_filling_goes_on_when_its_place_is_renamed_while_the_list_is_open() => HeadlessUi.RunAsync(async () =>
    {
        var page = await RackAsync();
        var window = Show(page);
        await ClickAsync(page, "Table 1");
        var choosing = page.Places.ChooseNextCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();

        var index = _client.Places.FindIndex(p => p.Name == "Table");
        _client.Places[index] = _client.Places[index] with { Name = "Bench" };
        await page.Places.LoadAsync(TestContext.Current.CancellationToken);
        var choice = (PlacePrinterChoiceViewModel)window.GetVisualDescendants()
            .OfType<OctaGrid.Client.Controls.Dialogs.OverlayDialog>().Single().Content!;
        choice.Selected = choice.Printers.Single(p => p.Name == "D");
        choice.ConfirmCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        await choosing;

        Assert.Same(At(page, "Bench 2"), page.Places.Next);
        window.Close();
    });

    [Fact]
    public async Task Undoing_a_printer_that_came_from_a_place_goes_on_with_the_filling()
    {
        var page = await RackAsync();
        await ClickAsync(page, "Table 1");
        await ClickAsync(page, "A");
        await page.Places.UndoCommand.ExecuteAsync(null);

        Assert.Equal("- A - - - - | B C D E", Layout(page));
        Assert.Same(At(page, "Table 1"), page.Places.Next);
    }

    [Fact]
    public async Task The_filling_goes_on_when_its_place_is_renamed()
    {
        var page = await RackAsync();
        await ClickAsync(page, "Table 1");
        var index = _client.Places.FindIndex(p => p.Name == "Table");
        _client.Places[index] = _client.Places[index] with { Name = "Bench" };
        await page.Places.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Same(At(page, "Bench 1"), page.Places.Next);
        Assert.True(At(page, "Bench 1").IsNext);
    }

    [Fact]
    public Task A_held_key_acts_once_also_when_the_filling_ends_or_a_printer_is_refused() => HeadlessUi.RunAsync(async () =>
    {
        var page = await RackAsync();
        var window = Show(page);

        await ClickAsync(page, "Table 2");
        Hold("B");
        Assert.Equal("- A - - - B | C D E", Layout(page));
        Assert.Null(page.Places.Picked);

        await ClickAsync(page, "Table 1");
        Hold("A");
        Assert.Equal("- - - - A B | C D E", Layout(page));
        Assert.Null(page.Places.Next);

        await ClickAsync(page, "Rack A 1-1");
        _client.Moves.Clear();
        _client.ChangeFails = new ConflictException();
        Hold("C");
        Assert.Single(_client.Moves);

        page.Places.StopFillingCommand.Execute(null);
        Hold("C");
        Assert.Equal("C", page.Places.Picked?.Tile?.Name);
        window.Close();

        void Hold(string printer)
        {
            Dispatcher.UIThread.RunJobs();
            Assert.True(TileOf(window, page.Places.AllPositions().Single(p => p.Tile?.Name == printer)).Focus());
            Press(window, PhysicalKey.Enter, times: 4);
        }
    });

    [Fact]
    public async Task A_new_start_says_nothing_about_the_last_one()
    {
        var page = await RackAsync();
        await ClickAsync(page, "Table 2");
        await ClickAsync(page, "B");
        await ClickAsync(page, "Rack A 1-1");

        Assert.StartsWith("Next: Rack A 1-1.", page.Places.ArrangeHint, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refused_printer_can_be_tried_again()
    {
        var page = await RackAsync();
        await ClickAsync(page, "Rack A 1-1");
        _client.ChangeFails = new ConflictException();
        await ClickAsync(page, "B");
        Assert.Same(At(page, "Rack A 1-1"), page.Places.Next);

        _client.ChangeFails = null;
        await ClickAsync(page, "B");
        Assert.Equal("B A - - - - | C D E", Layout(page));
    }

    [Fact]
    public async Task The_filling_stops_when_someone_else_fills_the_position()
    {
        var page = await RackAsync();
        await ClickAsync(page, "Rack A 1-1");
        _client.Put(Id("D"), "Rack A", 1, 1);
        await page.Places.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Null(page.Places.Next);
        Assert.False(At(page, "Rack A 1-1").IsNext);
    }

    [Fact]
    public async Task Stopping_during_a_move_is_not_undone_when_it_ends()
    {
        var page = await RackAsync();
        await ClickAsync(page, "Rack A 1-1");
        var held = new TaskCompletionSource();
        _client.HoldChanges = held.Task;
        var filling = ClickAsync(page, "B");
        page.Places.BackCommand.Execute(null);
        held.SetResult();
        await filling;

        Assert.Equal("B A - - - - | C D E", Layout(page));
        Assert.Null(page.Places.Next);
        Assert.True(page.Places.IsArranging);
    }

    [Fact]
    public async Task The_end_of_arranging_ends_the_filling()
    {
        var page = await RackAsync();
        await ClickAsync(page, "Rack A 1-1");
        page.Places.EndArrangingCommand.Execute(null);

        Assert.Null(page.Places.Next);
        Assert.Equal("1 · empty", At(page, "Rack A 1-1").EmptyText);
    }

    [Fact]
    public Task A_double_click_places_one_printer() => HeadlessUi.RunAsync(async () =>
    {
        var page = await RackAsync();
        var window = Show(page);
        await ClickAsync(page, "Rack A 1-1");
        Dispatcher.UIThread.RunJobs();

        DoubleClick(window, page.Places.Unplaced[0]);

        Assert.Equal("B A - - - - | C D E", Layout(page));
        window.Close();
    });

    private static void DoubleClick(Window window, PlacePositionViewModel position)
    {
        var at = TileOf(window, position).TranslatePoint(new Point(20, 20), window)!.Value;
        for (var i = 0; i < 2; i++)
        {
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }
    }

    [Fact]
    public Task A_double_click_or_a_held_key_does_what_one_click_does() => HeadlessUi.RunAsync(async () =>
    {
        var page = await RackAsync();
        var window = Show(page);
        DoubleClick(window, At(page, "Table 1"));
        Assert.Same(At(page, "Table 1"), page.Places.Next);

        DoubleClick(window, At(page, "Rack A 1-2"));
        Assert.Equal("- - - - A - | B C D E", Layout(page));
        Assert.Null(page.Places.Next);

        Assert.True(TileOf(window, At(page, "Table 2")).Focus());
        Press(window, PhysicalKey.Enter, times: 4);
        Assert.Same(At(page, "Table 2"), page.Places.Next);
        window.Close();
    });

    [Fact]
    public Task The_keyboard_goes_on_with_the_printer_after_the_placed_one() => HeadlessUi.RunAsync(async () =>
    {
        var page = await RackAsync();
        var window = Show(page);
        await ClickAsync(page, "Rack A 1-1");
        Dispatcher.UIThread.RunJobs();
        Assert.True(TileOf(window, page.Places.Unplaced[1]).Focus(NavigationMethod.Tab));

        Press(window, PhysicalKey.Enter, times: 4);
        Assert.Equal("C A - - - - | B D E", Layout(page));
        Assert.Equal("D", (Focused(window) as PlacePositionViewModel)?.Tile?.Name);

        Press(window, PhysicalKey.Enter);
        Press(window, PhysicalKey.Enter);
        Assert.Equal("C A D E - - | B", Layout(page));
        Assert.Equal("B", (Focused(window) as PlacePositionViewModel)?.Tile?.Name);

        await ClickAsync(page, "Table 1");
        Press(window, PhysicalKey.Enter);
        Assert.Equal("C A D E B - | ", Layout(page));
        Assert.Same(At(page, "Table 1"), Focused(window));
        window.Close();
    });

    [Fact]
    public Task The_bar_offers_the_list_and_keeps_the_focus_when_its_buttons_go() => HeadlessUi.RunAsync(async () =>
    {
        var page = await RackAsync();
        var window = Show(page);
        await ClickAsync(page, "Table 2");
        Dispatcher.UIThread.RunJobs();

        Assert.True(BarButton("Choose from a list").Focus());
        Press(window, PhysicalKey.Enter);
        var choice = (PlacePrinterChoiceViewModel)window.GetVisualDescendants()
            .OfType<OctaGrid.Client.Controls.Dialogs.OverlayDialog>().Single().Content!;
        choice.Selected = choice.Printers.Single(p => p.Name == "D");
        choice.ConfirmCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("- A - - - D | B C E", Layout(page));
        Assert.Null(page.Places.Next);
        Assert.NotNull(window.FocusManager!.GetFocusedElement());

        await ClickAsync(page, "Table 1");
        Dispatcher.UIThread.RunJobs();
        Assert.True(BarButton("Stop filling").Focus());
        Press(window, PhysicalKey.Enter, times: 3);
        Assert.Null(page.Places.Next);
        Assert.Same(At(page, "Table 1"), Focused(window));
        window.Close();

        Button BarButton(string text) => window.GetVisualDescendants().OfType<ArrangeBar>().Single()
            .GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible && b.Content as string == text);
    });
}
