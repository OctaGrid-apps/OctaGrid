using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OctaGrid.Client.Controls;
using OctaGrid.Client.Controls.Dialogs;
using OctaGrid.Client.DesignTime;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Client.Views;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Client.Tests;

/// <summary>Arranging on a shared computer: it shows, it ends by itself, and a move by mistake can be undone.</summary>
[Collection(UiCollection.Name)]
public class ArrangePrintersTests
{
    private static readonly TimeSpan UntilWarning = PlacesViewModel.IdleBeforeWarning;
    private static readonly TimeSpan UntilEnd = PlacesViewModel.WarningBeforeEnd;

    private readonly FakePlacesClient _client = new();
    private readonly ManualClock _clock = new();
    private readonly DashboardFilterTests.FakePrintersClient _printers = new(("A", "bambu"), ("B", "bambu"), ("C", "moonraker"));
    private readonly InMemorySettingsStore _settings = new();

    private Guid Id(string printer) => _printers.Printers.Single(p => p.Name == printer).Id;

    /// <summary>Rack A with two rows of two: A stands at 1-1 and B at 2-2; C is in no place.</summary>
    private async Task<DashboardsViewModel> RackAsync()
    {
        _client.Add("Rack A", 2, 2);
        _client.Put(Id("A"), "Rack A", 1, 1);
        _client.Put(Id("B"), "Rack A", 2, 2);
        var page = new DashboardsViewModel(
            _client,
            _printers,
            new ApplicationState(_settings) { SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Farm" } },
            new DesignPrinterCommandsClient(),
            new ByteArrayImageCache(),
            _settings,
            time: _clock);
        await page.LoadDataCommand.ExecuteAsync(null);
        return page;
    }

    private static PlacePositionViewModel At(DashboardsViewModel page, string address) =>
        page.Places.Places.SelectMany(p => p.Positions).Single(p => p.Address == address);

    private static PlacePositionViewModel Unplaced(DashboardsViewModel page, string name) =>
        page.Places.Unplaced.Single(p => p.Tile!.Name == name);

    private static async Task MoveAsync(PlacePositionViewModel from, PlacePositionViewModel to)
    {
        await from.ActivateCommand.ExecuteAsync(null);
        await to.ActivateCommand.ExecuteAsync(null);
    }

    private static string Layout(DashboardsViewModel page) => string.Join(
        " ", page.Places.Places.SelectMany(p => p.Positions).Select(p => p.Tile?.Name ?? "-")) + " | "
        + string.Join(" ", page.Places.Unplaced.Select(p => p.Tile!.Name));

    private static Window Show(DashboardsViewModel page, double width = 1200)
    {
        var window = new Window { Content = new DashboardsView { DataContext = page }, Width = width, Height = 1000 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static Button Button(Window window, string name) => window.GetVisualDescendants().OfType<Button>()
        .Single(b => b.IsEffectivelyVisible && (AutomationProperties.GetName(b) == name || b.Content as string == name));

    private static void Click(Window window, Visual target)
    {
        var at = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private void Wait(TimeSpan time)
    {
        _clock.Advance(time);
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public async Task Every_kind_of_move_can_be_undone_the_last_one_first()
    {
        var page = await RackAsync();
        page.Places.ArrangeCommand.Execute(null);
        var layouts = new Stack<string>([Layout(page)]);
        Assert.False(page.Places.CanUndo);

        await MoveAsync(At(page, "Rack A 1-1"), At(page, "Rack A 1-2"));
        layouts.Push(Layout(page));
        await MoveAsync(At(page, "Rack A 1-2"), At(page, "Rack A 2-2"));
        layouts.Push(Layout(page));
        await MoveAsync(Unplaced(page, "C"), At(page, "Rack A 2-2"));
        layouts.Push(Layout(page));
        await MoveAsync(Unplaced(page, "A"), At(page, "Rack A 1-1"));
        layouts.Push(Layout(page));
        await At(page, "Rack A 1-1").ActivateCommand.ExecuteAsync(null);
        await page.Places.TakeOutCommand.ExecuteAsync(null);
        Assert.Equal("- B - C | A", Layout(page));

        foreach (var before in layouts)
        {
            await page.Places.UndoCommand.ExecuteAsync(null);
            Assert.Equal(before, Layout(page));
        }

        Assert.Equal("A - - B | C", Layout(page));
        Assert.False(page.Places.CanUndo);
    }

    [Fact]
    public async Task A_printer_someone_else_moved_since_is_not_moved_back()
    {
        var page = await RackAsync();
        page.Places.ArrangeCommand.Execute(null);
        await MoveAsync(At(page, "Rack A 1-1"), At(page, "Rack A 1-2"));

        await _client.UnplacePrinterAsync(Id("A"), TestContext.Current.CancellationToken);
        _client.Put(Id("A"), "Rack A", 2, 1);
        await page.Places.LoadAsync(TestContext.Current.CancellationToken);
        await page.Places.UndoCommand.ExecuteAsync(null);

        Assert.Equal("- - A B | C", Layout(page));
        Assert.Contains("stays where it is", page.Places.ArrangeHint, StringComparison.Ordinal);
        Assert.False(page.Places.CanUndo);
    }

    [Fact]
    public async Task A_refused_move_cannot_be_undone()
    {
        var page = await RackAsync();
        page.Places.ArrangeCommand.Execute(null);
        _client.ChangeFails = new ConflictException();

        await MoveAsync(At(page, "Rack A 1-1"), At(page, "Rack A 1-2"));

        Assert.False(page.Places.CanUndo);
    }

    [Fact]
    public async Task An_undo_that_failed_can_be_tried_again()
    {
        var page = await RackAsync();
        page.Places.ArrangeCommand.Execute(null);
        await MoveAsync(At(page, "Rack A 1-1"), At(page, "Rack A 1-2"));
        await MoveAsync(At(page, "Rack A 1-2"), At(page, "Rack A 2-1"));

        _client.ChangeFails = new InvalidOperationException("no connection");
        await page.Places.UndoCommand.ExecuteAsync(null);
        _client.ChangeFails = null;
        _client.ListFails = new InvalidOperationException("no connection");
        await page.Places.UndoCommand.ExecuteAsync(null);
        _client.ListFails = null;
        Assert.Equal("- - A B | C", Layout(page));

        await page.Places.UndoCommand.ExecuteAsync(null);
        await page.Places.UndoCommand.ExecuteAsync(null);
        Assert.Equal("A - - B | C", Layout(page));
    }

    [Fact]
    public async Task A_refused_undo_does_not_block_the_ones_before_it()
    {
        var page = await RackAsync();
        page.Places.ArrangeCommand.Execute(null);
        await MoveAsync(At(page, "Rack A 2-2"), At(page, "Rack A 2-1"));
        await MoveAsync(At(page, "Rack A 1-1"), At(page, "Rack A 1-2"));
        _client.Put(Id("C"), "Rack A", 1, 1);

        await page.Places.UndoCommand.ExecuteAsync(null);
        Assert.Equal("C A B - | ", Layout(page));
        await page.Places.UndoCommand.ExecuteAsync(null);
        Assert.Equal("C A - B | ", Layout(page));
    }

    [Fact]
    public async Task An_undo_knows_where_the_printers_are_when_the_places_shown_are_outdated()
    {
        var page = await RackAsync();
        page.Places.ArrangeCommand.Execute(null);
        await At(page, "Rack A 1-1").ActivateCommand.ExecuteAsync(null);
        _client.ListFails = new InvalidOperationException("no connection");
        await At(page, "Rack A 1-2").ActivateCommand.ExecuteAsync(null);
        Assert.True(page.Places.IsOutdated);
        _client.ListFails = null;

        await page.Places.UndoCommand.ExecuteAsync(null);
        await page.Places.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Equal("A - - B | C", Layout(page));
    }

    [Fact]
    public async Task A_move_that_ends_after_the_workspace_changed_cannot_be_undone_there()
    {
        var page = await RackAsync();
        page.Places.ArrangeCommand.Execute(null);
        var saving = new TaskCompletionSource();
        _client.HoldChanges = saving.Task;
        await At(page, "Rack A 1-1").ActivateCommand.ExecuteAsync(null);
        var move = page.Places.TakeOutCommand.ExecuteAsync(null);

        page.Places.Reset(Guid.NewGuid());
        saving.SetResult();
        await move;

        Assert.False(page.Places.CanUndo);
    }

    [Fact]
    public Task The_focus_stays_when_the_last_move_is_undone_or_a_held_key_ends_a_move() => HeadlessUi.RunAsync(async () =>
    {
        var page = await RackAsync();
        var window = Show(page);
        page.Places.ArrangeCommand.Execute(null);
        await MoveAsync(At(page, "Rack A 1-1"), At(page, "Rack A 1-2"));
        Dispatcher.UIThread.RunJobs();

        HoldEnter("Undo the move of A");
        Assert.Equal("A - - B | C", Layout(page));
        Assert.True(window.GetVisualDescendants().OfType<ArrangeBar>().Single().IsKeyboardFocusWithin);

        await At(page, "Rack A 1-1").ActivateCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        HoldEnter("Cancel move");
        Assert.Null(page.Places.Picked);
        Assert.Same(At(page, "Rack A 1-1"), (window.FocusManager!.GetFocusedElement() as Control)?.DataContext);
        window.Close();

        void HoldEnter(string button)
        {
            Assert.True(Button(window, button).Focus());
            for (var i = 0; i < 4; i++)
            {
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
            }

            window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Fact]
    public Task Arranging_waits_for_a_dialog_it_opened() => HeadlessUi.RunAsync(async () =>
    {
        var page = await RackAsync();
        var window = Show(page);
        page.Places.ArrangeCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(Button(window, "Edit Rack A").Focus());
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Single(window.GetVisualDescendants().OfType<OverlayDialog>());

        Wait(UntilWarning);
        Wait(UntilWarning);
        Wait(UntilWarning);
        Assert.True(page.Places.IsArranging);

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(window.GetVisualDescendants().OfType<OverlayDialog>());
        Assert.NotNull(window.FocusManager!.GetFocusedElement());

        Wait(UntilWarning);
        Wait(UntilEnd);
        Assert.False(page.Places.IsArranging);
        window.Close();
    });

    [Fact]
    public async Task A_move_can_still_be_undone_when_arranging_starts_again()
    {
        var page = await RackAsync();
        page.Places.ArrangeCommand.Execute(null);
        await MoveAsync(At(page, "Rack A 1-1"), At(page, "Rack A 2-2"));
        Assert.Contains("A is now in Rack A 2-2, where B was.", page.Places.ArrangeHint, StringComparison.Ordinal);
        page.Places.EndArrangingCommand.Execute(null);

        page.Places.ArrangeCommand.Execute(null);
        Assert.Equal("Undo the move of A", page.Places.UndoLabel);
        await page.Places.UndoCommand.ExecuteAsync(null);

        Assert.Equal("A - - B | C", Layout(page));
    }

    [Fact]
    public async Task Another_view_ends_the_arranging()
    {
        var page = await RackAsync();
        page.Places.ArrangeCommand.Execute(null);

        page.View = DashboardViewKind.Cards;

        Assert.False(page.Places.IsArranging);
    }

    [Fact]
    public async Task No_printer_is_dimmed_while_the_filters_are_out_of_reach()
    {
        var page = await RackAsync();
        page.Search = "B";
        Assert.True(At(page, "Rack A 1-1").Tile!.IsDimmed);

        page.Places.ArrangeCommand.Execute(null);
        Assert.False(At(page, "Rack A 1-1").Tile!.IsDimmed);

        page.Places.EndArrangingCommand.Execute(null);
        Assert.True(At(page, "Rack A 1-1").Tile!.IsDimmed);
    }

    [Fact]
    public Task Arranging_ends_by_itself_after_a_warning_and_a_click_then_opens_the_printer() => HeadlessUi.RunAsync(async () =>
    {
        var page = await RackAsync();
        var window = Show(page);
        Click(window, Button(window, "Arrange"));
        Assert.True(page.Places.IsArranging);
        await At(page, "Rack A 1-1").ActivateCommand.ExecuteAsync(null);

        Wait(UntilWarning);
        Assert.True(page.Places.IsArranging);
        Assert.Contains("ends in less than 30 seconds", page.Places.ArrangeHint, StringComparison.Ordinal);

        Wait(UntilEnd);
        Assert.False(page.Places.IsArranging);
        Assert.Null(page.Places.Picked);

        Click(window, Button(window, "Rack A, row 2, position 2"));
        Assert.Equal("B", page.Places.OpenCard?.Item.Name);
        Assert.Empty(_client.Moves);
        window.Close();
    });

    [Fact]
    public Task Arranging_goes_on_while_the_page_is_used_but_not_for_a_pointer_that_only_moves() => HeadlessUi.RunAsync(async () =>
    {
        var page = await RackAsync();
        var window = Show(page);
        Click(window, Button(window, "Arrange"));
        var bar = window.GetVisualDescendants().OfType<ArrangeBar>().Single();

        Wait(UntilWarning);
        Click(window, bar.GetVisualDescendants().OfType<TextBlock>().First());
        Assert.False(page.Places.IsEndingSoon);

        Wait(UntilWarning - TimeSpan.FromSeconds(1));
        window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        Wait(UntilEnd);
        Assert.True(page.Places.IsArranging);
        Assert.False(page.Places.IsEndingSoon);

        window.MouseMove(new Point(300, 400));
        Wait(UntilWarning);
        window.MouseMove(new Point(320, 420));
        Wait(UntilEnd);
        Assert.False(page.Places.IsArranging);
        window.Close();
    });

    [Theory]
    [InlineData(1200, "")]
    [InlineData(800, "")]
    [InlineData(1200, "no such printer")]
    public Task Nothing_moves_when_arranging_starts_or_ends(double width, string search) => HeadlessUi.RunAsync(async () =>
    {
        var page = await RackAsync();
        page.Search = search;
        var window = Show(page, width);
        var before = Tiles();

        page.Places.ArrangeCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(before, Tiles());
        await MoveAsync(At(page, "Rack A 1-1"), At(page, "Rack A 1-2"));
        await At(page, "Rack A 1-2").ActivateCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(before, Tiles());

        Wait(UntilWarning);
        Assert.Equal(before, Tiles());
        Wait(UntilEnd);
        Assert.Equal(before, Tiles());
        window.Close();

        List<Rect> Tiles() => window.GetVisualDescendants().OfType<PlacePositionTile>()
            .Select(t => new Rect(t.TranslatePoint(default, window)!.Value, t.Bounds.Size)).ToList();
    });

    [Fact]
    public Task The_bar_takes_the_focus_and_covers_what_is_behind_it() => HeadlessUi.RunAsync(async () =>
    {
        var page = await RackAsync();
        var window = Show(page);
        Assert.True(Button(window, "Arrange").Focus());

        for (var i = 0; i < 3; i++)
        {
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
        }

        window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.True(page.Places.IsArranging);
        var bar = window.GetVisualDescendants().OfType<ArrangeBar>().Single();
        Assert.True(bar.IsKeyboardFocusWithin);
        Assert.False(Button(window, "Refresh printers").IsEffectivelyEnabled);

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.False(page.Places.IsArranging);
        Assert.Same(Button(window, "Places options"), window.FocusManager!.GetFocusedElement());
        window.Close();
    });

    [Fact]
    public Task The_buttons_of_the_bar_do_not_let_its_colour_through() => HeadlessUi.RunAsync(async () =>
    {
        var page = await RackAsync();
        var window = Show(page);
        Click(window, Button(window, "Arrange"));

        var done = Button(window, "Done");
        Assert.Equal(255, Alpha());

        window.MouseMove(done.TranslatePoint(new Point(5, 5), window)!.Value);
        Dispatcher.UIThread.RunJobs();
        Assert.True(done.IsPointerOver);
        Assert.Equal(255, Alpha());
        window.Close();

        int Alpha() => Assert.IsAssignableFrom<ISolidColorBrush>(
            done.GetVisualDescendants().OfType<ContentPresenter>().First().Background).Color.A;
    });

    [Fact]
    public Task Done_and_leaving_the_page_end_the_arranging() => HeadlessUi.RunAsync(async () =>
    {
        var page = await RackAsync();
        var window = Show(page);
        Click(window, Button(window, "Arrange"));
        Click(window, Button(window, "Done"));
        Assert.False(page.Places.IsArranging);

        Click(window, Button(window, "Arrange"));
        window.Content = null;
        Dispatcher.UIThread.RunJobs();
        Assert.False(page.Places.IsArranging);
        window.Close();
    });

    [Fact]
    public Task The_menu_sets_the_tile_size() => HeadlessUi.RunAsync(async () =>
    {
        var page = await RackAsync();
        var window = Show(page);
        var button = Button(window, "Places options");
        Click(window, button);
        var items = ((MenuFlyout)button.Flyout!).Items.OfType<MenuItem>().ToDictionary(i => (string)i.Header!);
        Assert.True(items["Comfortable tiles"].IsChecked);

        items["Compact tiles"].IsChecked = true;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(PlaceTileSize.Compact, page.Places.TileSize);
        Assert.False(items["Comfortable tiles"].IsChecked);
        Assert.Equal(PlaceTileSize.Compact, _settings.ClientSettings.PlaceTileSize);
        window.Close();
    });

    /// <summary>A clock that fires its timers only when a test advances it.</summary>
    private sealed class ManualClock : TimeProvider
    {
        private readonly List<ManualTimer> _timers = [];
        private DateTimeOffset _now = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow() => _now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, () => callback(state));
            timer.Change(dueTime, period);
            _timers.Add(timer);
            return timer;
        }

        public void Advance(TimeSpan by)
        {
            _now += by;
            foreach (var timer in _timers.ToList())
            {
                timer.FireIfDue(_now);
            }
        }
    }

    private sealed class ManualTimer : ITimer
    {
        private readonly ManualClock _clock;
        private readonly Action _fire;
        private DateTimeOffset? _dueAt;

        public ManualTimer(ManualClock clock, Action fire)
        {
            _clock = clock;
            _fire = fire;
        }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            _dueAt = dueTime == Timeout.InfiniteTimeSpan ? null : _clock.GetUtcNow() + dueTime;
            return true;
        }

        public void FireIfDue(DateTimeOffset now)
        {
            if (_dueAt <= now)
            {
                _dueAt = null;
                _fire();
            }
        }

        public void Dispose() => _dueAt = null;

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
