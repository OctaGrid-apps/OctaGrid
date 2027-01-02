using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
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

namespace OctaGrid.Client.Tests;

/// <summary>The card that opens beside a printer in the Places view.</summary>
[Collection(UiCollection.Name)]
public class PrinterPeekTests
{
    private static readonly Size Card = new(400, 300);
    private static readonly Size Area = new(1000, 700);

    private readonly FakePlacesClient _client = new();
    private readonly DashboardFilterTests.FakePrintersClient _printers =
        new(("A", "bambu"), ("B", "bambu"), ("C", "moonraker"), ("D", "moonraker"));

    [Theory]
    [InlineData(0, 100, 208, 100)] // right of the tile
    [InlineData(700, 100, 292, 100)] // no room there: left of it
    [InlineData(0, 600, 208, 400)] // pushed up to stay on the page
    public void The_card_goes_beside_the_tile(double x, double y, double expectedX, double expectedY) =>
        Assert.Equal(new Point(expectedX, expectedY), PrinterPeek.Place(new Rect(x, y, 200, 100), Card, Area, 8));

    [Theory]
    [InlineData(100, 208)] // below the tile
    [InlineData(500, 192)] // no room there: above it
    public void In_a_narrow_window_the_card_goes_below_or_above(double y, double expectedY) =>
        Assert.Equal(new Point(150, expectedY), PrinterPeek.Place(new Rect(150, y, 200, 100), Card, new Size(600, 700), 8));

    [Theory]
    [InlineData(50, 100)] // more room on the right
    [InlineData(250, 0)] // more room on the left
    public void Without_room_around_the_tile_the_card_stays_on_the_page(double x, double expectedX) =>
        Assert.Equal(new Point(expectedX, 0), PrinterPeek.Place(new Rect(x, 0, 200, 100), Card, new Size(500, 300), 8));

    [Theory]
    [InlineData(1400)]
    [InlineData(700)]
    public Task Opening_and_closing_moves_nothing(double width) => HeadlessUi.RunAsync(async () =>
    {
        var (page, window) = await ShowAsync(width);
        var before = Bounds(window);

        Click(window, Tile(window, "A"));
        Assert.Equal("A", page.Places.OpenCard?.Item.Name);
        Assert.Equal(before, Bounds(window));
        var card = BoundsIn(window, OpenCard(window)!);
        Assert.False(card.Intersects(BoundsIn(window, Tile(window, "A"))));
        Assert.True(new Rect(window.ClientSize).Contains(card));

        Click(window, Tile(window, "A"));
        Assert.Null(OpenCard(window));
        Assert.Equal(before, Bounds(window));
        window.Close();
    });

    [Fact]
    public Task One_click_opens_another_printer() => HeadlessUi.RunAsync(async () =>
    {
        var (page, window) = await ShowAsync();
        Click(window, Tile(window, "C"));
        var first = BoundsIn(window, OpenCard(window)!);
        Assert.True(Position(window, "C").IsOpen);

        Click(window, Tile(window, "A"));

        Assert.Equal("A", page.Places.OpenCard?.Item.Name);
        Assert.NotEqual(first, BoundsIn(window, OpenCard(window)!));
        Assert.False(Position(window, "C").IsOpen);
        Assert.True(Position(window, "A").IsOpen);
        window.Close();
    });

    [Fact]
    public Task A_click_elsewhere_closes_the_card_and_still_counts() => HeadlessUi.RunAsync(async () =>
    {
        var (page, window) = await ShowAsync();
        Click(window, Tile(window, "A"));
        var arrange = window.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Arrange");

        Click(window, arrange);

        Assert.Null(OpenCard(window));
        Assert.True(page.Places.IsArranging);
        window.Close();
    });

    [Fact]
    public Task A_click_on_the_card_keeps_it_open() => HeadlessUi.RunAsync(async () =>
    {
        var (_, window) = await ShowAsync();
        Click(window, Tile(window, "A"));

        window.MouseDown(BoundsIn(window, OpenCard(window)!).TopLeft + new Point(200, 20), MouseButton.Left);
        window.MouseUp(BoundsIn(window, OpenCard(window)!).TopLeft + new Point(200, 20), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        Assert.NotNull(OpenCard(window));
        window.Close();
    });

    [Theory]
    [InlineData(40)]
    [InlineData(300)] // the tile is out of view
    public Task The_card_closes_when_its_tile_is_scrolled_and_the_page_stays_there(double offset) => HeadlessUi.RunAsync(async () =>
    {
        var (_, window) = await ShowAsync(height: 500);
        Click(window, Tile(window, "A"));
        Assert.NotNull(OpenCard(window));

        var scroll = Tile(window, "A").GetVisualAncestors().OfType<ScrollViewer>().Last();
        scroll.Offset = new Vector(0, offset);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(offset, scroll.Offset.Y);
        Assert.Null(OpenCard(window));
        window.Close();
    });

    [Fact]
    public Task The_card_closes_when_the_window_gets_narrower() => HeadlessUi.RunAsync(async () =>
    {
        var (_, window) = await ShowAsync();
        Click(window, Tile(window, "A"));

        window.Width = 600;
        Dispatcher.UIThread.RunJobs();

        Assert.Null(OpenCard(window));
        window.Close();
    });

    [Fact]
    public Task Esc_closes_the_card_from_one_of_its_buttons() => HeadlessUi.RunAsync(async () =>
    {
        var (_, window) = await ShowAsync();
        Click(window, Tile(window, "A"));
        Assert.True(OpenCard(window)!.GetVisualDescendants().OfType<Button>().First().Focus());

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        Assert.Null(OpenCard(window));
        Assert.Same(Position(window, "A"), (window.FocusManager!.GetFocusedElement() as Button)?.DataContext);
        window.Close();
    });

    [Fact]
    public Task A_screen_reader_is_offered_the_card() => HeadlessUi.RunAsync(async () =>
    {
        var (_, window) = await ShowAsync();
        Click(window, Tile(window, "A"));

        var peer = ControlAutomationPeer.CreatePeerForElement((Control)window.FocusManager!.GetFocusedElement()!);

        Assert.Equal("A", peer.GetName());
        Assert.True(peer.IsControlElement());
        Assert.True(peer.IsContentElement());
        window.Close();
    });

    [Fact]
    public Task The_second_click_of_a_double_click_presses_nothing_on_the_card() => HeadlessUi.RunAsync(async () =>
    {
        // Too small for the card to fit beside, below or above the tile.
        var (_, window) = await ShowAsync(500, 480);
        var tile = BoundsIn(window, Tile(window, "A"));
        Click(window, Tile(window, "A"));
        var presses = 0;
        var card = OpenCard(window)!;
        Assert.True(BoundsIn(window, card).Contains(tile.Center));
        card.AddHandler(InputElement.PointerPressedEvent, (_, e) => presses += e.Handled ? 0 : 1, handledEventsToo: true);

        window.MouseDown(tile.Center, MouseButton.Left);
        window.MouseUp(tile.Center, MouseButton.Left);
        Assert.Equal(0, presses);

        window.MouseDown(tile.Center, MouseButton.Left);
        window.MouseUp(tile.Center, MouseButton.Left);
        Assert.Equal(1, presses);
        window.Close();
    });

    [Fact]
    public Task The_card_closes_with_the_view() => HeadlessUi.RunAsync(async () =>
    {
        var (page, window) = await ShowAsync();
        Click(window, Tile(window, "A"));

        page.View = DashboardViewKind.Cards;

        Assert.Null(page.Places.OpenCard);
        window.Close();
    });

    [Fact]
    public Task The_card_stays_open_when_the_printers_are_read_again() => HeadlessUi.RunAsync(async () =>
    {
        var (page, window) = await ShowAsync();
        Click(window, Tile(window, "A"));
        var before = page.Places.OpenCard;
        Assert.True(OpenCard(window)!.GetVisualDescendants().OfType<Button>().First().Focus());

        await page.RefreshPrintersCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();

        Assert.NotSame(before, page.Places.OpenCard);
        Assert.Equal("A", page.Places.OpenCard?.Item.Name);
        Assert.Same(page.Places.OpenCard, OpenCard(window)?.DataContext);
        Assert.True(window.GetVisualDescendants().OfType<PrinterPeek>().Single().IsKeyboardFocusWithin);
        window.Close();
    });

    private async Task<(DashboardsViewModel Page, Window Window)> ShowAsync(double width = 1400, double height = 900)
    {
        _client.Add("Rack A", 4, 4, 4, 4);
        var settings = new InMemorySettingsStore();
        await settings.UpdateAsync(s => s with { DashboardView = DashboardViewKind.Places });
        var page = new DashboardsViewModel(
            _client,
            _printers,
            new ApplicationState(settings) { SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Farm" } },
            new DesignPrinterCommandsClient(),
            new ByteArrayImageCache(),
            settings);
        await page.LoadDataCommand.ExecuteAsync(null);
        foreach (var card in page.Cards)
        {
            card.Item.State = UniversalPrinterState.Printing;
        }

        var window = new Window { Content = new DashboardsView { DataContext = page }, Width = width, Height = height };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (page, window);
    }

    private static PlacePositionTile Tile(Window window, string name) =>
        window.GetVisualDescendants().OfType<PlacePositionTile>()
            .Single(t => (t.DataContext as PlacePositionViewModel)?.Tile?.Name == name);

    private static PlacePositionViewModel Position(Window window, string name) => (PlacePositionViewModel)Tile(window, name).DataContext!;

    private static PrinterDashboardCard? OpenCard(Window window) =>
        window.GetVisualDescendants().OfType<PrinterPeek>().Single()
            .GetVisualDescendants().OfType<PrinterDashboardCard>().SingleOrDefault(c => c.IsEffectivelyVisible);

    private static Rect BoundsIn(Window window, Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);

    private static List<Rect> Bounds(Window window) =>
        [.. window.GetVisualDescendants().OfType<PlacePositionTile>().Select(t => BoundsIn(window, t))];

    private static void Click(Window window, Control control)
    {
        var at = BoundsIn(window, control).Center;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }
}
