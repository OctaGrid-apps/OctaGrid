using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Messaging;
using OctaGrid.Client.Controls;
using OctaGrid.Client.DesignTime;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Client.Views;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.Tests;

/// <summary>The dashboard's strip of printers that wait for someone.</summary>
[Collection(UiCollection.Name)]
public class AttentionStripTests
{
    private readonly FakePlacesClient _client = new();
    private readonly InMemorySettingsStore _settings = new();
    private readonly DashboardFilterTests.FakePrintersClient _printers =
        new(("A", "bambu"), ("B", "bambu"), ("C", "moonraker"), ("D", "moonraker"), ("E", "bambu"));

    private async Task<DashboardsViewModel> PageAsync()
    {
        var page = new DashboardsViewModel(
            _client,
            _printers,
            new ApplicationState(_settings) { SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Farm" } },
            new DesignPrinterCommandsClient(),
            new ByteArrayImageCache(),
            _settings);
        await page.LoadDataCommand.ExecuteAsync(null);
        page.Attention.Capacity = 10;
        return page;
    }

    private static PrinterStatusWidget Item(DashboardsViewModel page, string name) =>
        page.Cards.Single(c => c.Item.Name == name).Item;

    private static IEnumerable<string> Names(DashboardsViewModel page) => page.Attention.Shown.Select(i => i.Item.Name);

    private static bool HasItems(DashboardsViewModel page) => page.Attention.Items.Count > 0;

    private static PrinterCondition Error(string message) =>
        new("e", PrinterSeverity.Error, message) { Since = DateTimeOffset.UnixEpoch };

    [Theory]
    [InlineData(UniversalPrinterState.Error, true)]
    [InlineData(UniversalPrinterState.Failed, true)]
    [InlineData(UniversalPrinterState.Paused, true)]
    [InlineData(UniversalPrinterState.Printing, false)]
    [InlineData(UniversalPrinterState.Completed, false)]
    [InlineData(UniversalPrinterState.Cancelled, false)]
    [InlineData(UniversalPrinterState.Offline, false)]
    public async Task A_printer_is_listed_while_its_state_waits_for_someone(UniversalPrinterState state, bool isListed)
    {
        var page = await PageAsync();
        Assert.False(HasItems(page));

        Item(page, "A").State = state;
        Assert.Equal(isListed, HasItems(page));

        Item(page, "A").State = UniversalPrinterState.Idle;
        Assert.False(HasItems(page));
    }

    [Fact]
    public async Task A_new_error_is_listed_until_the_user_saw_it()
    {
        var page = await PageAsync();
        Item(page, "A").State = UniversalPrinterState.Printing;

        Item(page, "A").SetConditions([Error("Nozzle clogged")]);
        Assert.Equal("Nozzle clogged", Assert.Single(page.Attention.Shown).Details);

        Item(page, "A").MarkConditionsSeen();
        Assert.False(HasItems(page));
    }

    [Fact]
    public async Task It_says_where_the_printer_stands_and_what_is_wrong()
    {
        _client.Add("Rack A", 2, 2);
        _client.Put(_printers.Printers[0].Id, "Rack A", 2, 1);
        var page = await PageAsync();
        Item(page, "A").State = UniversalPrinterState.Paused;
        var item = Assert.Single(page.Attention.Shown);
        Assert.Equal("Rack A 2-1", item.Details);

        Item(page, "A").SetConditions([new PrinterCondition("w", PrinterSeverity.Warning, "Filament ran out"), new PrinterCondition("i", PrinterSeverity.Info, "Door open")]);

        Assert.Equal("Rack A 2-1 · Filament ran out", item.Details);
        Assert.Equal("A, Paused, Rack A 2-1 · Filament ran out", item.Description);
    }

    [Fact]
    public async Task The_most_serious_come_first_and_then_by_name()
    {
        var page = await PageAsync();
        Item(page, "A").State = UniversalPrinterState.Paused;
        Item(page, "B").SetConditions([Error("Jam")]);
        Item(page, "C").State = UniversalPrinterState.Failed;
        Item(page, "E").State = UniversalPrinterState.Error;
        Item(page, "D").State = UniversalPrinterState.Error;

        Assert.Equal(["D", "E", "C", "B", "A"], Names(page));
    }

    [Fact]
    public async Task Filters_do_not_hide_a_printer_that_waits()
    {
        var page = await PageAsync();
        Item(page, "A").State = UniversalPrinterState.Failed;

        page.Search = "C";
        page.StatusFilters.Single(f => f.State == UniversalPrinterState.Idle).IsSelected = true;

        Assert.Equal(["A"], Names(page));
    }

    [Fact]
    public async Task A_deleted_or_disabled_printer_leaves_the_strip()
    {
        var page = await PageAsync();
        Item(page, "A").State = UniversalPrinterState.Failed;
        Item(page, "B").State = UniversalPrinterState.Failed;

        _printers.Printers[1] = _printers.Printers[1] with { Enabled = false };
        _printers.Printers.RemoveAt(0);
        await page.LoadDataCommand.ExecuteAsync(null);

        Assert.False(HasItems(page));
    }

    [Fact]
    public async Task What_does_not_fit_is_in_the_list_of_all()
    {
        var page = await PageAsync();
        page.Attention.Capacity = 2;
        PauseAll(page);

        Assert.Equal(["A", "B"], Names(page));
        Assert.Equal(["A", "B", "C", "D", "E"], page.Attention.Items.Select(i => i.Item.Name));
        Assert.True(page.Attention.HasMore);
        Assert.Equal("Show all 5", page.Attention.ShowAllLabel);

        page.Attention.Capacity = 5;
        Assert.Equal(5, page.Attention.Shown.Count);
        Assert.False(page.Attention.HasMore);
    }

    [Fact]
    public async Task Once_shown_it_stays_until_the_page_changes_anyway()
    {
        var page = await PageAsync();
        Assert.False(page.Attention.IsShown);

        Item(page, "A").State = UniversalPrinterState.Paused;
        Item(page, "A").State = UniversalPrinterState.Printing;
        Assert.True(page.Attention.IsShown);
        Assert.Equal("Nothing needs attention", page.Attention.Title);

        await page.ShowCommand.ExecuteAsync(null);
        Assert.False(page.Attention.IsShown);

        Item(page, "A").State = UniversalPrinterState.Paused;
        await page.ShowCommand.ExecuteAsync(null);
        Assert.True(page.Attention.IsShown);

        Item(page, "A").State = UniversalPrinterState.Printing;
        page.View = page.View == DashboardViewKind.Cards ? DashboardViewKind.Places : DashboardViewKind.Cards;
        Assert.False(page.Attention.IsShown);
    }

    [Theory]
    [InlineData(DashboardViewKind.Cards)]
    [InlineData(DashboardViewKind.Places)]
    public Task It_moves_no_printer_by_itself(DashboardViewKind view) => HeadlessUi.RunAsync(async () =>
    {
        for (var i = 0; i < 25; i++)
        {
            _printers.Printers.Add(_printers.Printers[0] with { Id = Guid.NewGuid(), Name = $"P{i:00}" });
        }

        _client.Add("Rack A", 5, 5, 5, 5, 5, 5);
        for (var i = 0; i < 30; i++)
        {
            _client.Put(_printers.Printers[i].Id, "Rack A", (i / 5) + 1, (i % 5) + 1);
        }

        var page = await PageAsync();
        page.View = view;
        var window = Show(page);
        var scroll = window.GetVisualDescendants().OfType<ScrollViewer>()
            .Where(s => s.IsEffectivelyVisible && s.Extent.Height > s.Viewport.Height).MaxBy(s => s.Extent.Height)!;
        var last = view == DashboardViewKind.Cards
            ? (Control)window.GetVisualDescendants().OfType<PrinterDashboardCard>().Last()
            : window.GetVisualDescendants().OfType<PlacePositionTile>().Last(t => t.IsEffectivelyVisible);
        (Point?, double) Layout()
        {
            Dispatcher.UIThread.RunJobs();
            return (last.TranslatePoint(default, window), scroll.Viewport.Height);
        }

        scroll.ScrollToEnd();
        var before = Layout();

        Item(page, "B").State = UniversalPrinterState.Paused;
        Assert.Equal(before.Item1, Layout().Item1);
        Assert.True(window.GetVisualDescendants().OfType<AttentionStrip>().Single().IsEffectivelyVisible);

        scroll.ScrollToEnd();
        var shown = Layout();
        PauseAll(page);
        Assert.Equal(shown, Layout());
        foreach (var card in page.Cards)
        {
            card.Item.State = UniversalPrinterState.Printing;
        }

        Assert.Equal(shown, Layout());
        window.Close();
    });

    [Theory]
    [InlineData(1100)]
    [InlineData(1200)]
    [InlineData(1400)]
    public Task It_shows_as_many_as_fit_however_they_came(double width) => HeadlessUi.RunAsync(async () =>
    {
        var page = await PageAsync();
        var window = Show(page, width);
        var shown = new List<int>();
        foreach (var card in page.Cards)
        {
            card.Item.State = UniversalPrinterState.Paused;
            Dispatcher.UIThread.RunJobs();
            shown.Add(page.Attention.Shown.Count);
        }

        for (var count = 4; count > 0; count--)
        {
            page.Cards[count].Item.State = UniversalPrinterState.Printing;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(shown[count - 1], page.Attention.Shown.Count);
        }

        PauseAll(page);
        Dispatcher.UIThread.RunJobs();
        var strip = window.GetVisualDescendants().OfType<AttentionStrip>().Single();
        var row = strip.FindControl<Panel>("Row")!;
        var button = Buttons(strip).Last();
        var end = button.TranslatePoint(new Point(button.Bounds.Width, 0), row)!.Value.X;
        Assert.InRange(end, 0, row.Bounds.Width);
        Assert.True(end + button.Bounds.Width > row.Bounds.Width, "One more printer would fit.");
        window.Close();
    });

    [Fact]
    public Task The_focus_stays_when_another_printer_moves_back() => HeadlessUi.RunAsync(async () =>
    {
        var page = await PageAsync();
        Item(page, "E").State = UniversalPrinterState.Error;
        Item(page, "A").State = UniversalPrinterState.Failed;
        Item(page, "B").State = UniversalPrinterState.Failed;
        var window = Show(page, 1600);
        var strip = window.GetVisualDescendants().OfType<AttentionStrip>().Single();
        var focused = Buttons(strip).Single(b => ((AttentionItemViewModel)b.DataContext!).Item.Name == "B");
        focused.Focus();

        Item(page, "E").State = UniversalPrinterState.Failed;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(["A", "B", "E"], Names(page));
        Assert.Same(focused, window.FocusManager!.GetFocusedElement());
        window.Close();
    });

    [Theory]
    [InlineData("A")]
    [InlineData("B")]
    public Task The_focus_stays_when_another_printer_overtakes(string focusedName) => HeadlessUi.RunAsync(async () =>
    {
        var page = await PageAsync();
        foreach (var name in new[] { "A", "B", "C" })
        {
            Item(page, name).State = UniversalPrinterState.Paused;
        }

        var window = Show(page, 1600);
        var strip = window.GetVisualDescendants().OfType<AttentionStrip>().Single();
        var focused = Buttons(strip).Single(b => ((AttentionItemViewModel)b.DataContext!).Item.Name == focusedName);
        focused.Focus();

        Item(page, focusedName == "A" ? "B" : "C").State = UniversalPrinterState.Failed;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(focusedName == "A" ? ["B", "A", "C"] : ["C", "A", "B"], Names(page));
        Assert.Same(focused, window.FocusManager!.GetFocusedElement());
        window.Close();
    });

    [Fact]
    public Task An_open_list_says_when_nothing_is_left() => HeadlessUi.RunAsync(async () =>
    {
        var page = await PageAsync();
        PauseAll(page);
        var window = Show(page);
        var showAll = window.GetVisualDescendants().OfType<AttentionStrip>().Single().FindControl<Button>("ShowAllButton")!;
        var flyout = (Flyout)showAll.Flyout!;
        flyout.ShowAt(showAll);
        Dispatcher.UIThread.RunJobs();
        IEnumerable<string?> Texts() => ((Control)flyout.Content!).GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.IsEffectivelyVisible).Select(t => t.Text);
        Assert.DoesNotContain("Nothing needs attention", Texts());

        foreach (var card in page.Cards)
        {
            card.Item.State = UniversalPrinterState.Printing;
        }

        Dispatcher.UIThread.RunJobs();
        Assert.True(flyout.IsOpen);
        Assert.Equal(["Nothing needs attention"], Texts());
        window.Close();
    });

    [Fact]
    public Task The_list_of_all_opens_a_printer_and_closes() => HeadlessUi.RunAsync(async () =>
    {
        var page = await PageAsync();
        PauseAll(page);
        var window = Show(page);
        var showAll = window.GetVisualDescendants().OfType<AttentionStrip>().Single().FindControl<Button>("ShowAllButton")!;
        var flyout = (Flyout)showAll.Flyout!;
        flyout.ShowAt(showAll);
        Dispatcher.UIThread.RunJobs();
        var buttons = Buttons((Control)flyout.Content!).ToList();
        Assert.Equal(5, buttons.Count);
        Assert.Single(buttons.Select(b => b.TranslatePoint(default, (Control)flyout.Content!)!.Value.X).Distinct());

        PrinterDashboardCardViewModel? opened = null;
        WeakReferenceMessenger.Default.Register<OpenPrinterPageRequested>(this, (_, m) => opened = m.Card);
        buttons[4].Focus();
        var popup = TopLevel.GetTopLevel(buttons[4])!;
        popup.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        popup.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        WeakReferenceMessenger.Default.Unregister<OpenPrinterPageRequested>(this);

        Assert.Equal("E", opened?.Item.Name);
        Assert.False(flyout.IsOpen);
        window.Close();
    });

    [Fact]
    public Task A_hidden_strip_leaves_a_button_that_lists_the_printers() => HeadlessUi.RunAsync(async () =>
    {
        var page = await PageAsync();
        PauseAll(page);
        var window = Show(page);
        var strip = window.GetVisualDescendants().OfType<AttentionStrip>().Single();
        var button = window.GetVisualDescendants().OfType<AttentionButton>().Single();
        Assert.False(button.IsEffectivelyVisible);

        PressEnter(window, strip.HideButton);
        Assert.False(strip.IsEffectivelyVisible);
        Assert.True(button.IsEffectivelyVisible);
        Assert.True(_settings.ClientSettings.IsAttentionPanelHidden);
        Assert.Same(button.ShowButton, window.FocusManager!.GetFocusedElement());

        // A new problem counts up there, but does not bring the strip back.
        Item(page, "A").State = UniversalPrinterState.Printing;
        Dispatcher.UIThread.RunJobs();
        var width = button.Bounds.Width;
        Item(page, "A").State = UniversalPrinterState.Failed;
        Dispatcher.UIThread.RunJobs();
        Assert.False(strip.IsEffectivelyVisible);
        Assert.Equal(width, button.Bounds.Width);

        PressEnter(window, button.ShowButton);
        var flyout = (Flyout)button.ShowButton.Flyout!;
        Assert.True(flyout.IsOpen);
        Assert.Equal(5, Buttons((Control)flyout.Content!).Count());

        PressEnter(window, button.ShowAsPanelButton);
        Assert.False(flyout.IsOpen);
        Assert.True(strip.IsEffectivelyVisible);
        Assert.False(button.IsEffectivelyVisible);
        Assert.False(_settings.ClientSettings.IsAttentionPanelHidden);
        Assert.Same(strip.HideButton, window.FocusManager!.GetFocusedElement());
        window.Close();
    });

    [Fact]
    public Task A_held_key_only_hides_or_shows_the_strip() => HeadlessUi.RunAsync(async () =>
    {
        var page = await PageAsync();
        PauseAll(page);
        var window = Show(page);
        var strip = window.GetVisualDescendants().OfType<AttentionStrip>().Single();
        var button = window.GetVisualDescendants().OfType<AttentionButton>().Single();

        HoldEnter(strip.HideButton);
        Assert.True(page.Attention.IsHidden);
        Assert.False(button.ShowButton.Flyout!.IsOpen);

        PressEnter(window, button.ShowButton);
        HoldEnter(button.ShowAsPanelButton);
        Assert.False(page.Attention.IsHidden);
        window.Close();

        void HoldEnter(Button focused)
        {
            Assert.True(focused.Focus());
            for (var i = 0; i < 3; i++)
            {
                TopLevel.GetTopLevel(window.FocusManager!.GetFocusedElement() as Visual ?? window)!
                    .KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
            }

            window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Fact]
    public async Task A_hidden_strip_stays_hidden_the_next_time()
    {
        await _settings.UpdateAsync(s => s with { IsAttentionPanelHidden = true }, TestContext.Current.CancellationToken);
        var page = await PageAsync();
        PauseAll(page);

        Assert.False(page.Attention.IsStripVisible);
        Assert.Equal(5, page.Attention.Count);
    }

    [Fact]
    public async Task A_strip_that_is_asked_for_shows_also_when_nothing_waits()
    {
        await _settings.UpdateAsync(s => s with { IsAttentionPanelHidden = true }, TestContext.Current.CancellationToken);
        var page = await PageAsync();

        page.Attention.ShowStripCommand.Execute(null);

        Assert.True(page.Attention.IsStripVisible);
        Assert.Equal("Nothing needs attention", page.Attention.Title);
    }

    private static void PressEnter(Window window, Button button)
    {
        Assert.True(button.Focus());
        var root = TopLevel.GetTopLevel(button)!;
        root.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        root.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
    }

    private static void PauseAll(DashboardsViewModel page)
    {
        foreach (var card in page.Cards)
        {
            card.Item.State = UniversalPrinterState.Paused;
        }
    }

    private static IEnumerable<Button> Buttons(Control root) =>
        root.GetVisualDescendants().OfType<Button>().Where(b => b.DataContext is AttentionItemViewModel);

    private static Window Show(DashboardsViewModel page, double width = 1200)
    {
        var window = new Window { Content = new DashboardsView { DataContext = page }, Width = width, Height = 800 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }
}
