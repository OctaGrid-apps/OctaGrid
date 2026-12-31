using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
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
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Messaging;
using OctaGrid.Protocol.Permissions;
using OctaGrid.Protocol.Places;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.Tests;

/// <summary>The Places view of the dashboard: each printer where it stands, and moving them around.</summary>
[Collection(UiCollection.Name)]
public class PlacesViewTests
{
    private readonly FakePlacesClient _client = new();
    private readonly DashboardFilterTests.FakePrintersClient _printers = new(("A", "bambu"), ("B", "bambu"), ("C", "moonraker"));
    private readonly InMemorySettingsStore _settings = new();
    private readonly Guid _workspaceId = Guid.NewGuid();

    private Guid Id(string printer) => _printers.Printers.Single(p => p.Name == printer).Id;

    private DashboardsViewModel Page(WorkspacePermissions? permissions = null, INotificationService? notifications = null) => new(
        _client,
        _printers,
        new ApplicationState(_settings) { SelectedWorkspace = new Workspace { Id = _workspaceId, Name = "Farm" } },
        new DesignPrinterCommandsClient(),
        new ByteArrayImageCache(),
        _settings,
        notifications,
        permissions: permissions);

    /// <summary>Rack A with two shelves of two: A stands at 1-1 and B at 2-2; C is in no place.</summary>
    private async Task<DashboardsViewModel> RackAsync(INotificationService? notifications = null)
    {
        _client.Add("Rack A", 2, 2);
        _client.Put(Id("A"), "Rack A", 1, 1);
        _client.Put(Id("B"), "Rack A", 2, 2);
        var page = Page(notifications: notifications);
        await page.LoadDataCommand.ExecuteAsync(null);
        return page;
    }

    private static PlacePositionViewModel At(DashboardsViewModel page, string address) =>
        page.Places.Places.SelectMany(p => p.Positions).Single(p => p.Address == address);

    private static Window Show(DashboardsViewModel page, double width = 1200)
    {
        var window = new Window { Content = new DashboardsView { DataContext = page }, Width = width, Height = 800 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static IEnumerable<T> Visible<T>(Visual root)
        where T : Control =>
        root.GetVisualDescendants().OfType<T>().Where(c => c.IsEffectivelyVisible);

    [Fact]
    public async Task Printers_stand_at_their_positions_and_the_others_are_not_placed()
    {
        var page = await RackAsync();

        Assert.Equal("A", At(page, "Rack A 1-1").Tile?.Name);
        Assert.Equal("B", At(page, "Rack A 2-2").Tile?.Name);
        Assert.True(At(page, "Rack A 1-2").IsEmpty);
        Assert.Equal(["C"], page.Places.Unplaced.Select(p => p.Tile!.Name));
        Assert.Equal("2 of 4", page.Places.Places[0].Occupancy);
        Assert.Equal("Rack A, row 1, position 2, empty", At(page, "Rack A 1-2").AccessibleName);
    }

    [Fact]
    public async Task A_place_with_one_row_numbers_only_its_positions()
    {
        _client.Add("Table 1", 3);
        var page = Page();
        await page.LoadDataCommand.ExecuteAsync(null);

        var row = Assert.Single(page.Places.Places[0].Rows);
        Assert.Null(row.Label);
        Assert.Equal(["Table 1 1", "Table 1 2", "Table 1 3"], row.Positions.Select(p => p.Address));
    }

    [Fact]
    public async Task A_disabled_printer_keeps_its_position_but_has_no_card()
    {
        _printers.Printers[0] = _printers.Printers[0] with { Enabled = false };
        var page = await RackAsync();

        var position = At(page, "Rack A 1-1");
        Assert.True(position.Tile!.IsDisabled);
        Assert.Equal("A, disabled", position.Tile.Description);
        Assert.False(position.ActivateCommand.CanExecute(null));
        Assert.DoesNotContain(page.Printers, p => p.Item.Name == "A");
    }

    [Fact]
    public async Task Filters_dim_the_other_printers_and_move_none()
    {
        var page = await RackAsync();
        page.Printers.Single(p => p.Item.Name == "A").Item.State = UniversalPrinterState.Printing;
        page.Printers.Single(p => p.Item.Name == "B").Item.State = UniversalPrinterState.Idle;
        var before = page.Places.Places[0].Rows;

        page.StatusFilters.Single(f => f.State == UniversalPrinterState.Printing).IsSelected = true;

        Assert.False(At(page, "Rack A 1-1").Tile!.IsDimmed);
        Assert.True(At(page, "Rack A 2-2").Tile!.IsDimmed);
        Assert.Same(before, page.Places.Places[0].Rows);

        page.Printers.Single(p => p.Item.Name == "A").Item.State = UniversalPrinterState.Completed;
        Assert.True(At(page, "Rack A 1-1").Tile!.IsDimmed);
    }

    [Theory]
    [InlineData("b", "B")]
    [InlineData("rack a 1", "A")]
    [InlineData(" B ", "B")]
    public async Task The_search_finds_a_printer_by_its_name_or_where_it_stands(string text, string expected)
    {
        var page = await RackAsync();

        page.Search = text;

        var positions = page.Places.Places.SelectMany(p => p.Positions).Concat(page.Places.Unplaced).Where(p => !p.IsEmpty);
        Assert.Equal([expected], positions.Where(p => !p.Tile!.IsDimmed).Select(p => p.Tile!.Name));
        Assert.Equal([expected], page.Printers.Select(p => p.Item.Name));
        Assert.False(page.Places.IsFilterDimmingAll);

        page.Search = "nothing like it";
        Assert.True(page.Places.IsFilterDimmingAll);
        Assert.True(page.IsFilterHidingAll);
    }

    [Fact]
    public async Task A_click_opens_the_card_and_a_second_click_closes_it()
    {
        var page = await RackAsync();
        var position = At(page, "Rack A 1-1");

        await position.ActivateCommand.ExecuteAsync(null);
        Assert.Same(position.Tile!.Card, page.Places.OpenCard);
        Assert.Empty(_client.Moves);

        await position.ActivateCommand.ExecuteAsync(null);
        Assert.Null(page.Places.OpenCard);
    }

    [Fact]
    public async Task While_arranging_two_clicks_move_a_printer()
    {
        var page = await RackAsync();
        page.Places.IsArranging = true;

        await At(page, "Rack A 1-1").ActivateCommand.ExecuteAsync(null);
        Assert.True(At(page, "Rack A 1-1").IsPicked);
        Assert.Contains("Moving A", page.Places.ArrangeHint, StringComparison.Ordinal);

        await At(page, "Rack A 1-2").ActivateCommand.ExecuteAsync(null);

        Assert.True(At(page, "Rack A 1-1").IsEmpty);
        Assert.Equal("A", At(page, "Rack A 1-2").Tile?.Name);
        Assert.Null(page.Places.Picked);
        Assert.False(At(page, "Rack A 1-1").IsPicked);
        Assert.Null(Assert.Single(_client.Moves).Request.OccupantId);
    }

    [Fact]
    public async Task Moving_a_printer_onto_another_swaps_them()
    {
        var page = await RackAsync();
        page.Places.IsArranging = true;

        await At(page, "Rack A 1-1").ActivateCommand.ExecuteAsync(null);
        await At(page, "Rack A 2-2").ActivateCommand.ExecuteAsync(null);

        Assert.Equal("B", At(page, "Rack A 1-1").Tile?.Name);
        Assert.Equal("A", At(page, "Rack A 2-2").Tile?.Name);
        Assert.Equal(Id("B"), Assert.Single(_client.Moves).Request.OccupantId);
    }

    [Fact]
    public async Task A_picked_printer_can_be_put_back_or_taken_out_of_its_place()
    {
        var page = await RackAsync();
        page.Places.IsArranging = true;
        var position = At(page, "Rack A 1-1");

        await position.ActivateCommand.ExecuteAsync(null);
        await position.ActivateCommand.ExecuteAsync(null);
        Assert.Null(page.Places.Picked);
        Assert.Empty(_client.Moves);
        Assert.False(page.Places.TakeOutCommand.CanExecute(null));

        await position.ActivateCommand.ExecuteAsync(null);
        await page.Places.TakeOutCommand.ExecuteAsync(null);

        Assert.True(position.IsEmpty);
        Assert.Equal(["A", "C"], page.Places.Unplaced.Select(p => p.Tile!.Name));
    }

    [Fact]
    public async Task Another_printer_without_a_place_is_picked_instead()
    {
        _client.Add("Table", 1);
        var page = Page();
        await page.LoadDataCommand.ExecuteAsync(null);
        page.Places.IsArranging = true;

        await page.Places.Unplaced[0].ActivateCommand.ExecuteAsync(null);
        await page.Places.Unplaced[1].ActivateCommand.ExecuteAsync(null);

        Assert.Same(page.Places.Unplaced[1], page.Places.Picked);
        Assert.False(page.Places.Unplaced[0].IsPicked);
        Assert.False(page.Places.CanTakeOut);
        Assert.Empty(_client.Moves);
    }

    [Fact]
    public async Task A_refused_move_is_reported_and_shows_where_the_printers_really_are()
    {
        var notifications = new RecordingNotifications();
        var page = await RackAsync(notifications);
        page.Places.IsArranging = true;
        await At(page, "Rack A 1-1").ActivateCommand.ExecuteAsync(null);

        // Someone else put C there meanwhile.
        _client.Put(Id("C"), "Rack A", 1, 2);
        await At(page, "Rack A 1-2").ActivateCommand.ExecuteAsync(null);

        Assert.Single(notifications.Errors);
        Assert.Equal("A", At(page, "Rack A 1-1").Tile?.Name);
        Assert.Equal("C", At(page, "Rack A 1-2").Tile?.Name);
    }

    [Fact]
    public async Task A_pick_is_dropped_when_someone_else_moved_the_printer()
    {
        var page = await RackAsync();
        page.Places.IsArranging = true;
        await At(page, "Rack A 1-1").ActivateCommand.ExecuteAsync(null);

        await _client.UnplacePrinterAsync(Id("A"), TestContext.Current.CancellationToken);
        await page.Places.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Null(page.Places.Picked);
        Assert.False(At(page, "Rack A 1-1").IsPicked);
    }

    [Fact]
    public async Task A_change_of_this_workspace_reads_the_places_again_and_one_of_another_does_not()
    {
        var page = await RackAsync();
        var lists = _client.Lists;
        _client.Put(Id("C"), "Rack A", 1, 2);

        await HeadlessUi.SendAsync(Changed(Guid.NewGuid()));
        Assert.Equal(lists, _client.Lists);

        await HeadlessUi.SendAsync(Changed(_workspaceId));
        Assert.Equal(lists + 1, _client.Lists);
        Assert.Equal("C", At(page, "Rack A 1-2").Tile?.Name);

        static PlaceEntityChanged Changed(Guid workspaceId) =>
            new(new EntityChanged(EntityTypes.Place, Guid.NewGuid(), 2, ChangeKind.Upserted, workspaceId));
    }

    [Fact]
    public async Task Places_that_cannot_be_read_say_why_and_leave_the_cards()
    {
        _client.ListFails = new AgentUnavailableException(Guid.NewGuid(), "The server cannot be reached.");
        var page = Page();
        await page.LoadDataCommand.ExecuteAsync(null);

        Assert.Equal("The server cannot be reached.", page.Places.ErrorMessage);
        Assert.False(page.Places.HasNoPlaces);
        Assert.Equal(3, page.Printers.Count);
        Assert.False(page.HasError);

        _client.ListFails = null;
        await page.Places.RetryCommand.ExecuteAsync(null);
        Assert.False(page.Places.HasError);
        Assert.True(page.Places.HasNoPlaces);
    }

    [Fact]
    public async Task The_cards_show_until_there_is_a_place_and_the_users_choice_wins()
    {
        var page = Page();
        await page.LoadDataCommand.ExecuteAsync(null);
        Assert.Equal(DashboardViewKind.Cards, page.View);

        _client.Add("Table", 2);
        await page.LoadDataCommand.ExecuteAsync(null);
        Assert.Equal(DashboardViewKind.Places, page.View);
        Assert.Null(_settings.ClientSettings.DashboardView);

        page.View = DashboardViewKind.Cards;
        await page.LoadDataCommand.ExecuteAsync(null);
        Assert.Equal(DashboardViewKind.Cards, page.View);
        Assert.Equal(DashboardViewKind.Cards, _settings.ClientSettings.DashboardView);
    }

    [Theory]
    [InlineData(24, PlaceTileSize.Comfortable)]
    [InlineData(25, PlaceTileSize.Compact)]
    public async Task The_tile_size_follows_the_number_of_printers_until_the_user_chooses(int printers, PlaceTileSize expected)
    {
        FillPrinters(printers);
        var page = Page();
        await page.LoadDataCommand.ExecuteAsync(null);
        Assert.Equal(expected, page.Places.TileSize);
        Assert.Null(_settings.ClientSettings.PlaceTileSize);

        var other = expected == PlaceTileSize.Compact ? PlaceTileSize.Comfortable : PlaceTileSize.Compact;
        page.Places.TileSize = other;
        await page.LoadDataCommand.ExecuteAsync(null);
        Assert.Equal(other, page.Places.TileSize);
        Assert.Equal(other, _settings.ClientSettings.PlaceTileSize);
        Assert.All(page.Places.Unplaced, p => Assert.Equal(other == PlaceTileSize.Compact, p.Tile!.IsCompact));
    }

    [Fact]
    public async Task A_printer_that_stopped_needs_attention()
    {
        var page = await RackAsync();
        var tile = At(page, "Rack A 1-1").Tile!;
        tile.Item!.IsConnectorAvailable = true;
        tile.Item.State = UniversalPrinterState.Printing;
        tile.Item.Progress = 0.42;
        Assert.False(tile.NeedsAttention);
        Assert.Equal("A, Printing, 42 percent", tile.Description);

        tile.Item.State = UniversalPrinterState.Paused;
        Assert.True(tile.NeedsAttention);
    }

    [Fact]
    public async Task Another_workspace_leaves_nothing_of_the_one_before()
    {
        _client.Add("Rack A", 2);
        var state = new ApplicationState(_settings) { SelectedWorkspace = new Workspace { Id = _workspaceId, Name = "Farm" } };
        var page = new DashboardsViewModel(
            _client, _printers, state, new DesignPrinterCommandsClient(), new ByteArrayImageCache(), _settings);
        await page.LoadDataCommand.ExecuteAsync(null);
        page.Places.IsArranging = true;

        _printers.ListFails = new InvalidOperationException("internal detail");
        state.SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Other" };
        await page.LoadDataCommand.ExecutionTask!;

        Assert.Empty(page.Places.Places);
        Assert.Empty(page.Places.Unplaced);
        Assert.False(page.Places.IsArranging);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Only_those_who_manage_printers_can_arrange(bool mayManage) => HeadlessUi.RunAsync(() =>
    {
        _client.Add("Rack A", 2);
        Permission[] granted = mayManage ? [Permission.View, Permission.ManagePrinters] : [Permission.View];
        var workspace = new Workspace { Id = _workspaceId, Name = "Farm", Permissions = granted };
        var permissions = new WorkspacePermissions(new ApplicationState(_settings) { SelectedWorkspace = workspace });
        var window = Show(Page(permissions));

        Assert.Equal(mayManage, Visible<ToggleButton>(window).Any(b => AutomationProperties.GetName(b) == "Arrange"));
        Assert.Equal(mayManage, Visible<Button>(window).Any(b => AutomationProperties.GetName(b) == "Add place"));
        window.Close();
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_keyboard_moves_a_printer_and_esc_steps_back() => HeadlessUi.RunAsync(async () =>
    {
        var page = await RackAsync();
        var window = Show(page);
        page.Places.IsArranging = true;
        Dispatcher.UIThread.RunJobs();

        Press("Rack A, row 1, position 1");
        Assert.NotNull(page.Places.Picked);
        PressKey(Key.Escape, PhysicalKey.Escape);
        Assert.Null(page.Places.Picked);
        Assert.True(page.Places.IsArranging);

        Press("Rack A, row 1, position 1");
        Press("Rack A, row 1, position 2, empty");
        Assert.Equal("A", At(page, "Rack A 1-2").Tile?.Name);

        PressKey(Key.Escape, PhysicalKey.Escape);
        Assert.False(page.Places.IsArranging);
        window.Close();

        void Press(string name)
        {
            var button = Visible<Button>(window).Single(b => AutomationProperties.GetName(b) == name);
            Assert.True(button.Focus());
            PressKey(Key.Enter, PhysicalKey.Enter);
            Assert.Same(button, window.FocusManager!.GetFocusedElement());
        }

        void PressKey(Key key, PhysicalKey physicalKey)
        {
            window.KeyPress(key, RawInputModifiers.None, physicalKey, null);
            window.KeyRelease(key, RawInputModifiers.None, physicalKey, null);
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Fact]
    public Task A_large_farm_builds_only_the_tiles_on_screen_and_the_rest_when_they_are_scrolled_to() => HeadlessUi.RunAsync(async () =>
    {
        FillPrinters(200);
        for (var rack = 0; rack < 10; rack++)
        {
            var name = $"Rack {rack}";
            _client.Add(name, 4, 4, 4, 4, 4);
            for (var i = 0; i < 20; i++)
            {
                _client.Put(_printers.Printers[(rack * 20) + i].Id, name, (i / 4) + 1, (i % 4) + 1);
            }
        }

        var page = Page();
        await page.LoadDataCommand.ExecuteAsync(null);
        var window = Show(page);

        var tiles = Visible<PlacePositionTile>(window).ToList();
        Assert.Equal(200, tiles.Count);
        Assert.InRange(tiles.Count(IsBuilt), 1, 80);
        Assert.False(IsBuilt(tiles[^1]));

        tiles[^1].BringIntoView();
        Dispatcher.UIThread.RunJobs();
        Assert.True(IsBuilt(tiles[^1]));
        window.Close();

        static bool IsBuilt(PlacePositionTile tile) => tile.GetVisualDescendants().OfType<PrinterStateBadge>().Any();
    });

    [Fact]
    public Task The_choice_for_an_empty_position_says_where_each_printer_is() => HeadlessUi.RunAsync(async () =>
    {
        var page = await RackAsync();
        page.Printers.Single(p => p.Item.Name == "A").Item.State = UniversalPrinterState.Idle;
        var window = Show(page);
        page.Places.IsArranging = true;

        var choosing = At(page, "Rack A 2-1").ActivateCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        var choice = (PlacePrinterChoiceViewModel)Visible<OctaGrid.Client.Controls.Dialogs.OverlayDialog>(window).Single().Content!;
        Assert.Contains(choice.Printers, p => p is { Name: "A", Details: "Rack A 1-1 · Idle" });
        Assert.Contains(choice.Printers, p => p is { Name: "C", Details: "Not placed · Connecting" });

        choice.Search = "c";
        choice.Search = "not placed";
        Assert.Equal("C", choice.Selected?.Name);
        choice.ConfirmCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        await choosing;

        Assert.Equal("C", At(page, "Rack A 2-1").Tile?.Name);
        Assert.False(page.Places.HasUnplaced);
        window.Close();
    });

    [Fact]
    public Task A_choice_is_refused_when_someone_else_filled_the_position_meanwhile() => HeadlessUi.RunAsync(async () =>
    {
        var notifications = new RecordingNotifications();
        var page = await RackAsync(notifications);
        var window = Show(page);
        page.Places.IsArranging = true;
        var choosing = At(page, "Rack A 2-1").ActivateCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        var choice = (PlacePrinterChoiceViewModel)Visible<OctaGrid.Client.Controls.Dialogs.OverlayDialog>(window).Single().Content!;

        _client.Put(Id("C"), "Rack A", 2, 1);
        await page.Places.LoadAsync(TestContext.Current.CancellationToken);
        choice.Selected = choice.Printers.Single(p => p.Name == "A");
        choice.ConfirmCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        await choosing;

        Assert.Null(Assert.Single(_client.Moves).Request.OccupantId);
        Assert.Single(notifications.Errors);
        Assert.Equal("C", At(page, "Rack A 2-1").Tile?.Name);
        window.Close();
    });

    [Fact]
    public async Task Arranging_ends_when_the_last_place_is_gone()
    {
        var page = await RackAsync();
        page.Places.IsArranging = true;

        _client.Places.Clear();
        await page.Places.LoadAsync(TestContext.Current.CancellationToken);

        Assert.True(page.Places.HasNoPlaces);
        Assert.False(page.Places.IsArranging);
    }

    [Fact]
    public async Task The_counts_follow_a_printer_that_moves_during_a_search()
    {
        var page = await RackAsync();
        foreach (var card in page.Printers.ToList())
        {
            card.Item.IsConnectorAvailable = true;
            card.Item.State = UniversalPrinterState.Idle;
        }

        page.Search = "Rack A";
        Assert.Equal(2, page.StatusFilters.Single(f => f.State == UniversalPrinterState.Idle).Count);

        page.Places.IsArranging = true;
        await page.Places.Unplaced[0].ActivateCommand.ExecuteAsync(null);
        await At(page, "Rack A 1-2").ActivateCommand.ExecuteAsync(null);

        Assert.Equal(3, page.StatusFilters.Single(f => f.State == UniversalPrinterState.Idle).Count);
        Assert.Equal(3, page.Printers.Count);
    }

    [Theory]
    [InlineData("Take out of its place")]
    [InlineData("Cancel move")]
    public Task The_focus_stays_with_the_position_after_a_button_that_hides(string button) => HeadlessUi.RunAsync(async () =>
    {
        var page = await RackAsync();
        var window = Show(page);
        page.Places.IsArranging = true;
        await At(page, "Rack A 1-1").ActivateCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();

        PressEnter(window, Visible<Button>(window).Single(b => b.Content as string == button));

        AssertFocusOn(window, At(page, "Rack A 1-1"));
        window.Close();
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task The_focus_returns_to_the_printer_when_its_card_closes(bool withEsc) => HeadlessUi.RunAsync(async () =>
    {
        var page = await RackAsync();
        var window = Show(page);
        await At(page, "Rack A 1-1").ActivateCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        var close = Visible<Button>(window).Single(b => AutomationProperties.GetName(b) == "Close printer");

        if (withEsc)
        {
            close.Focus();
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Dispatcher.UIThread.RunJobs();
        }
        else
        {
            PressEnter(window, close);
        }

        Assert.Null(page.Places.OpenCard);
        AssertFocusOn(window, At(page, "Rack A 1-1"));
        window.Close();
    });

    [Fact]
    public Task A_search_keeps_the_views_of_the_cards_it_hides() => HeadlessUi.RunAsync(async () =>
    {
        var page = Page();
        await page.LoadDataCommand.ExecuteAsync(null);
        var window = Show(page);
        var before = Visible<PrinterDashboardCard>(window).ToList();
        Assert.Equal(3, before.Count);

        page.Search = "B";
        Dispatcher.UIThread.RunJobs();
        Assert.Same(before[1], Assert.Single(Visible<PrinterDashboardCard>(window)));

        page.Search = string.Empty;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(before, Visible<PrinterDashboardCard>(window));
        window.Close();
    });

    [Theory]
    [InlineData(PlaceTileSize.Compact)]
    [InlineData(PlaceTileSize.Comfortable)]
    public Task The_dot_of_a_new_error_is_not_cut_off(PlaceTileSize size) => HeadlessUi.RunAsync(async () =>
    {
        var page = await RackAsync();
        page.Places.TileSize = size;
        At(page, "Rack A 1-1").Tile!.Item!.SetConditions([new PrinterCondition("e", PrinterSeverity.Error, "Jam") { Since = DateTimeOffset.UnixEpoch }]);
        var window = Show(page);

        var dot = Assert.Single(Visible<Ellipse>(window), e => e.Classes.Contains("unseen-dot"));

        var clip = dot.GetTransformedBounds()!.Value;
        Assert.True(clip.Clip.Contains(clip.Bounds.TransformToAABB(clip.Transform)), $"{clip.Bounds} is cut to {clip.Clip}");
        window.Close();
    });

    [Fact]
    public Task Places_stay_manageable_without_printers() => HeadlessUi.RunAsync(async () =>
    {
        _client.Add("Rack A", 2);
        _printers.Printers.Clear();
        var page = Page();
        await page.LoadDataCommand.ExecuteAsync(null);
        Assert.Equal(DashboardViewKind.Cards, page.View);
        var window = Show(page);

        page.View = DashboardViewKind.Places;
        Dispatcher.UIThread.RunJobs();
        Assert.Single(Visible<PlacesPanel>(window));
        Assert.DoesNotContain(Visible<EmptyState>(window), e => e.Title == "No printers yet");

        page.View = DashboardViewKind.Cards;
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(Visible<PlacesPanel>(window));
        Assert.Contains(Visible<EmptyState>(window), e => e.Title == "No printers yet");

        page.View = DashboardViewKind.Places;
        _client.Places.Clear();
        await page.Places.LoadAsync(TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(Visible<PlacesPanel>(window));
        Assert.Contains(Visible<EmptyState>(window), e => e.Title == "No printers yet");
        window.Close();
    });

    [Fact]
    public Task Places_that_cannot_be_read_are_not_reported_as_missing_printers() => HeadlessUi.RunAsync(async () =>
    {
        await _settings.UpdateAsync(s => s with { DashboardView = DashboardViewKind.Places });
        _printers.Printers.Clear();
        _client.ListFails = new AgentUnavailableException(Guid.NewGuid(), "The server cannot be reached.");
        var page = Page();
        await page.LoadDataCommand.ExecuteAsync(null);
        var window = Show(page);

        Assert.Equal("The places could not be loaded", Assert.Single(Visible<EmptyState>(window)).Title);
        window.Close();
    });

    [Fact]
    public async Task An_automatic_view_stays_when_the_places_cannot_be_read()
    {
        var page = await RackAsync();
        Assert.Equal(DashboardViewKind.Places, page.View);

        _client.ListFails = new AgentUnavailableException(Guid.NewGuid(), "The server cannot be reached.");
        await page.LoadDataCommand.ExecuteAsync(null);

        Assert.Equal(DashboardViewKind.Places, page.View);
    }

    [Fact]
    public Task The_places_follow_the_toolbar_without_a_gap_for_hidden_notices() => HeadlessUi.RunAsync(async () =>
    {
        var page = await RackAsync();
        var window = Show(page);
        var panel = Visible<PlacesPanel>(window).Single();
        var toolbar = Visible<ListBox>(panel).Single(l => AutomationProperties.GetName(l) == "Tile size");
        var places = Visible<ScrollViewer>(panel).First(v => v.Content is StackPanel);

        var gap = places.TranslatePoint(default, panel)!.Value.Y - toolbar.TranslatePoint(new Point(0, toolbar.Bounds.Height), panel)!.Value.Y;

        Assert.InRange(gap, 0, 24);
        window.Close();
    });

    [Theory]
    [InlineData(1200)]
    [InlineData(1500)]
    public Task Everything_ends_at_the_same_right_edge(double width) => HeadlessUi.RunAsync(async () =>
    {
        // Two of these racks fit side by side; the third starts a new row.
        foreach (var name in new[] { "Rack B", "Rack C" })
        {
            _client.Add(name, 3, 3);
        }

        _client.Add("Rack D", 3, 3, 3);
        await _settings.UpdateAsync(s => s with { PlaceTileSize = PlaceTileSize.Compact });
        var page = await RackAsync();
        page.Printers[0].Item.State = UniversalPrinterState.Paused;
        var window = Show(page, width);

        double Right(Control control) => control.TranslatePoint(new Point(control.Bounds.Width, 0), window)!.Value.X;
        var edge = Right(Visible<Button>(window).Single(b => AutomationProperties.GetName(b) == "Refresh printers"));
        var cards = Visible<Border>(window).Where(b => b.Classes.Contains("card")).ToList();
        var rows = cards.GroupBy(c => c.TranslatePoint(default, window)!.Value.Y).Select(row => row.Max(Right)).ToList();

        Assert.True(rows.Count >= 3);
        Assert.All(rows.SkipLast(1), right => Assert.Equal(edge, right, 1d));
        Assert.Equal(edge, Right(Visible<ComboBox>(window).Single()), 1d);
        var addPlace = Visible<Button>(window).Single(b => AutomationProperties.GetName(b) == "Add place");
        var arrange = Visible<ToggleButton>(window).Single(b => AutomationProperties.GetName(b) == "Arrange");
        Assert.Equal(edge, Right(addPlace), 1d);
        Assert.Equal(addPlace.Bounds.Height, arrange.Bounds.Height);
        Assert.Equal(edge, Right(Visible<AttentionStrip>(window).Single()), 1d);

        // What is hidden inside a row takes no room either: the edit buttons of a place, the badges of unused states.
        var rack = cards.Single(c => c.DataContext is PlaceViewModel { Name: "Rack A" });
        var occupancy = Visible<TextBlock>(rack).Single(t => t.Text == "2 of 4");
        Assert.Equal(Right(rack) - rack.Padding.Right - rack.BorderThickness.Right, Right(occupancy), 1d);
        double Left(Control control) => control.TranslatePoint(default, window)!.Value.X;
        var view = Visible<ListBox>(window).Single(l => AutomationProperties.GetName(l) == "Dashboard view");
        Assert.Equal(Left(view), Visible<PrinterStateBadge>(window).Where(b => b.Count is not null).Min(Left), 1d);

        At(page, "Rack A 1-1").ActivateCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(edge, Right(Visible<PrinterDashboardCard>(window).Single()), 1d);
        window.Close();
    });

    [Fact]
    public async Task Places_can_be_filtered_by_the_connector_of_a_disabled_printer()
    {
        _client.Add("Rack A", 2);
        _printers.Printers[2] = _printers.Printers[2] with { Enabled = false };
        var page = Page();
        await page.LoadDataCommand.ExecuteAsync(null);
        Assert.Equal(DashboardViewKind.Places, page.View);

        page.SelectedConnector = page.ConnectorOptions.Single(o => o.ConnectorId == "moonraker");
        Assert.Equal(["C"], page.Places.Unplaced.Where(p => !p.Tile!.IsDimmed).Select(p => p.Tile!.Name));

        // The cards show no disabled printers, so there the connector is no choice and everything shows.
        page.View = DashboardViewKind.Cards;
        Assert.DoesNotContain(page.ConnectorOptions, o => o.ConnectorId == "moonraker");
        Assert.Equal(["A", "B"], page.Printers.Select(p => p.Item.Name));

        page.View = DashboardViewKind.Places;
        Assert.Equal("moonraker", page.SelectedConnector.ConnectorId);
    }

    [Fact]
    public async Task A_workspace_without_places_shows_its_cards_after_one_with_places()
    {
        _client.Add("Rack A", 2);
        var state = new ApplicationState(_settings) { SelectedWorkspace = new Workspace { Id = _workspaceId, Name = "Farm" } };
        var page = new DashboardsViewModel(
            _client, _printers, state, new DesignPrinterCommandsClient(), new ByteArrayImageCache(), _settings);
        await page.LoadDataCommand.ExecuteAsync(null);
        Assert.Equal(DashboardViewKind.Places, page.View);

        _client.Places.Clear();
        state.SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Other" };
        await page.LoadDataCommand.ExecutionTask!;

        Assert.Equal(DashboardViewKind.Cards, page.View);
        Assert.Null(_settings.ClientSettings.DashboardView);
    }

    [Fact]
    public Task Places_that_could_not_be_refreshed_stay_with_a_warning() => HeadlessUi.RunAsync(async () =>
    {
        var page = await RackAsync();
        var window = Show(page);
        Assert.Empty(RetryButtons());

        _client.ListFails = new AgentUnavailableException(Guid.NewGuid(), "The server cannot be reached.");
        page.Places.IsArranging = true;
        await page.Places.Unplaced[0].ActivateCommand.ExecuteAsync(null);
        await At(page, "Rack A 1-2").ActivateCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Single(_client.Moves);
        Assert.Equal("A", At(page, "Rack A 1-1").Tile?.Name);
        var retry = Assert.Single(RetryButtons());

        _client.ListFails = null;
        PressEnter(window, retry);
        Assert.Empty(RetryButtons());
        Assert.Equal("C", At(page, "Rack A 1-2").Tile?.Name);
        window.Close();

        IEnumerable<Button> RetryButtons() => Visible<Button>(window).Where(b => b.Content as string == "Try again");
    });

    private static void PressEnter(Window window, Button button)
    {
        Assert.True(button.Focus());
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Dispatcher.UIThread.RunJobs();
    }

    private static void AssertFocusOn(Window window, PlacePositionViewModel position) =>
        Assert.Same(position, (window.FocusManager!.GetFocusedElement() as Button)?.DataContext);

    private void FillPrinters(int count)
    {
        var template = _printers.Printers[0];
        _printers.Printers.Clear();
        _printers.Printers.AddRange(Enumerable.Range(1, count).Select(i => template with { Id = Guid.NewGuid(), Name = $"P{i:000}" }));
    }

    private sealed class RecordingNotifications : INotificationService
    {
        public List<string> Errors { get; } = [];

        public void Attach(TopLevel topLevel) { }

        public void ShowInfo(string title, string message) { }

        public void ShowSuccess(string title, string message) { }

        public void ShowWarning(string title, string message) { }

        public void ShowError(string title, string message) => Errors.Add(message);

        public ToastContent? FindProgress(object subject) => null;

        public Task RunWithProgressAsync(string title, string? message, Func<IProgress<double?>, CancellationToken, Task> work, object? subject = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
