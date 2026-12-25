using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Messaging;
using OctaGrid.Client.Controls;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Messaging;
using OctaGrid.Protocol.Permissions;
using OctaGrid.Testing;

namespace OctaGrid.Client.Tests;

/// <summary>Pinned actions: first on the printer page, where they are ordered, and the first four on the dashboard card.</summary>
[Collection(UiCollection.Name)]
public class PinnedActionsTests
{
    private static readonly Permission[] Admin = [Permission.View, Permission.ControlPrint, Permission.SendCommands, Permission.ManagePrinters];

    private readonly PrinterPageTabsTests.FakeCommands _commands = new();
    private readonly ManualTimeProvider _time = new();

    private static readonly string Displayed = "v1:" + new string('A', 64);
    private static readonly string Edited = "v1:" + new string('B', 64);

    private static PrinterActionDescriptor Action(string id, PrinterActionDanger danger = PrinterActionDanger.Low) =>
        new(id, id.ToUpperInvariant(), PrinterActionKind.Button, danger, [UniversalPrinterState.Idle]) { ConfirmationRevision = Displayed };

    private static WorkspacePermissions As(params Permission[] granted) =>
        new(new ApplicationState(new InMemorySettingsStore())
        {
            SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Lab", Permissions = granted },
        });

    private async Task<PrinterActionsViewModel> OpenPage(INotificationService? notifications = null)
    {
        var page = new PrinterActionsViewModel(Guid.NewGuid(), _commands, As(Admin), notifications: notifications) { State = UniversalPrinterState.Idle };
        await page.LoadCommand.ExecuteAsync(null);
        return page;
    }

    private PrinterDashboardCardViewModel Card(UniversalPrinterState state = UniversalPrinterState.Idle, WorkspacePermissions? permissions = null)
    {
        _commands.ConnectorList.Add(new ConnectorDescriptor("acme", "Acme", "1.0.0", "Acme", ConnectorCapabilities.Actions, []));
        var item = new PrinterStatusWidget { Id = Guid.NewGuid(), Name = "Voron", State = state, ConnectorId = "acme", AgentId = _commands.AgentId };
        return new PrinterDashboardCardViewModel(
            item, _commands, new ByteArrayImageCache(), timeProvider: _time, connectors: _commands.Catalog(), permissions: permissions);
    }

    private static string[] OnCard(PrinterDashboardCardViewModel card) => [.. card.PinnedActions.DashboardActions.Select(a => a.Action.Id)];

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task An_open_dialog_keeps_the_original_revision_after_a_code_only_refresh(bool dashboard, bool parameters)
    {
        var action = Action("fan", PrinterActionDanger.Medium) with
        {
            IsPinnedByDefault = true,
            Parameters = parameters ? [new SettingField("speed", "Speed", SettingFieldType.Number) { Minimum = 0, Maximum = 100 }] : [],
        };
        _commands.ActionList.Add(action);
        var actions = dashboard ? Card().PinnedActions : await OpenPage();
        PrinterActionItemViewModel Button() => Assert.Single(dashboard ? actions.DashboardActions : actions.Actions);
        var decision = new TaskCompletionSource<bool>();
        actions.AskToConfirm = (_, _) => decision.Task;
        actions.AskForValues = async (_, _) => await decision.Task ? new Dictionary<string, string> { ["speed"] = "35" } : null;
        var running = Button().RunCommand.ExecuteAsync(null);
        Assert.False(running.IsCompleted);

        _commands.ActionList[0] = action with { ConfirmationRevision = Edited };
        await actions.LoadCommand.ExecuteAsync(null);
        Assert.Equal(Edited, Button().Action.ConfirmationRevision);
        decision.SetResult(true);
        await running;

        var run = Assert.Single(_commands.Runs);
        Assert.Equal(Displayed, run.ConfirmedRevision);
        if (parameters)
        {
            Assert.Equal("35", run.Arguments["speed"]);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_changed_direct_action_is_refreshed_without_replaying_it(bool dashboard)
    {
        var action = Action("home") with { IsPinnedByDefault = true };
        _commands.ActionList.Add(action);
        var notifications = new PrinterPageTabsTests.RecordingNotifications();
        var actions = dashboard ? Card().PinnedActions : await OpenPage(notifications);
        _commands.ActionList[0] = action with { ConfirmationRevision = Edited };
        _commands.RunFailure = new ActionChangedException("Definition changed. Review and try again.");

        await Assert.Single(dashboard ? actions.DashboardActions : actions.Actions).RunCommand.ExecuteAsync(null);

        Assert.Equal(Displayed, Assert.Single(_commands.Runs).ConfirmedRevision);
        Assert.Equal(Edited, Assert.Single(dashboard ? actions.DashboardActions : actions.Actions).Action.ConfirmationRevision);
        if (!dashboard)
        {
            Assert.Contains("changed", Assert.Single(notifications.Errors.Concat(notifications.Warnings)).Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static string[] GroupsOf(PrinterActionsViewModel page) =>
        [.. page.Groups.Select(g => $"{g.Title}: {string.Join(' ', g.Items.Select(i => i.Action.Id))}")];

    [Fact]
    public async Task Pinning_moves_an_action_to_the_pinned_group_and_unpinning_puts_it_back()
    {
        _commands.ActionList.AddRange([Action("a"), Action("b"), Action("c")]);
        var page = await OpenPage();

        await page.PinActionCommand.ExecuteAsync(page.Actions[2]);
        await page.PinActionCommand.ExecuteAsync(page.Actions[0]);

        Assert.Equal(["c", "a"], _commands.Pinned);
        Assert.Equal(["Pinned: c a", "Printer: b"], GroupsOf(page));

        await page.UnpinActionCommand.ExecuteAsync(page.Actions[2]);

        Assert.Equal(["a"], _commands.Pinned);
        Assert.Equal(["Pinned: a", "Printer: b c"], GroupsOf(page));
    }

    [Fact]
    public async Task Dragging_a_pinned_action_orders_the_pins_and_keeps_one_the_printer_does_not_list()
    {
        _commands.ActionList.AddRange([Action("a"), Action("b"), Action("c")]);
        _commands.Pinned.AddRange(["a", "macro:MISSING", "b"]);
        var page = await OpenPage();
        page.IsEditing = true;
        var pinned = page.Groups[0].Items;

        Assert.False(page.CanDrop(new PrinterActionDrop(pinned[0], page.Groups[1].Items[0], true)));
        await page.DropActionCommand.ExecuteAsync(new PrinterActionDrop(pinned[1], pinned[0], After: false));

        Assert.Equal(["b", "a", "macro:MISSING"], _commands.Pinned);
        Assert.Equal(["b", "a"], page.Groups[0].Items.Select(i => i.Action.Id));
        Assert.Empty(_commands.Orders);
    }

    [Fact]
    public async Task A_pin_keeps_what_someone_else_pinned_meanwhile()
    {
        _commands.ActionList.AddRange([Action("a"), Action("b")]);
        var page = await OpenPage();
        _commands.Pinned.Add("b");

        await page.PinActionCommand.ExecuteAsync(page.Actions[0]);

        Assert.Equal(["Pinned: b a"], GroupsOf(page));
    }

    [Fact]
    public async Task A_pin_saved_by_someone_else_at_the_same_moment_is_kept()
    {
        _commands.ActionList.AddRange([Action("a"), Action("b")]);
        var notifications = new PrinterPageTabsTests.RecordingNotifications();
        var page = await OpenPage(notifications);
        _commands.BeforePinsSaved = () =>
        {
            _commands.BeforePinsSaved = null;
            _commands.Pinned.Add("b");
            _commands.PrinterVersion++;
        };

        await page.PinActionCommand.ExecuteAsync(page.Actions[0]);

        Assert.Equal(["b", "a"], _commands.Pinned);
        Assert.Equal(["Pinned: b a"], GroupsOf(page));
        Assert.Empty(notifications.Errors);
    }

    [Fact]
    public async Task Pinning_gives_up_when_the_printer_keeps_changing()
    {
        _commands.ActionList.Add(Action("a"));
        var notifications = new PrinterPageTabsTests.RecordingNotifications();
        var page = await OpenPage(notifications);
        _commands.BeforePinsSaved = () => _commands.PrinterVersion++;

        await page.PinActionCommand.ExecuteAsync(page.Actions[0]);

        Assert.Single(notifications.Errors);
        Assert.Equal(["Printer: a"], GroupsOf(page));
        Assert.False(page.IsMoving);
    }

    [Fact]
    public async Task A_pin_that_is_not_saved_is_reported_and_changes_nothing()
    {
        _commands.ActionList.Add(Action("a"));
        _commands.SaveFailure = new ValidationException("actionIds", "Too many.");
        var notifications = new PrinterPageTabsTests.RecordingNotifications();
        var page = await OpenPage(notifications);

        await page.PinActionCommand.ExecuteAsync(page.Actions[0]);

        Assert.Single(notifications.Errors);
        Assert.Equal(["Printer: a"], GroupsOf(page));
        Assert.False(page.IsMoving);
    }

    [Fact]
    public void The_card_shows_the_first_four_pins_in_order_without_hidden_ones_and_those_the_user_may_not_run()
    {
        _commands.ActionList.AddRange([Action("a"), Action("b"), Action("c"), Action("d"), Action("e"), Action("f"), Action("risky", PrinterActionDanger.High)]);
        _commands.Pinned.AddRange(["f", "risky", "e", "d", "c", "b"]);
        _commands.Hidden.Add("e");

        var card = Card(permissions: As(Permission.View, Permission.ControlPrint));

        Assert.Equal(["f", "d", "c", "b"], OnCard(card));
    }

    [Fact]
    public async Task The_connectors_default_pins_apply_until_a_user_unpins_them()
    {
        _commands.ActionList.AddRange([Action("home"), Action("light") with { IsPinnedByDefault = true }]);
        Assert.Equal(["light"], OnCard(Card()));
        var page = await OpenPage();

        await page.PinActionCommand.ExecuteAsync(page.Actions[0]);
        Assert.Equal(["light", "home"], _commands.Pinned);

        await page.UnpinActionCommand.ExecuteAsync(page.Actions[0]);
        await page.UnpinActionCommand.ExecuteAsync(page.Actions[1]);

        Assert.Empty(_commands.Pinned);
        Assert.Equal(["light"], _commands.Unpinned);
        Assert.Empty(OnCard(Card()));
        Assert.Equal(["Printer: home light"], GroupsOf(await OpenPage()));

        await page.PinActionCommand.ExecuteAsync(page.Actions[1]);
        Assert.Equal(["light"], _commands.Pinned);
        Assert.Empty(_commands.Unpinned);
    }

    [Fact]
    public async Task A_pin_made_before_the_printer_lists_its_default_keeps_the_default()
    {
        _commands.ActionList.Add(Action("mine") with { Source = PrinterActionSource.UserDefined });
        var page = await OpenPage();

        await page.PinActionCommand.ExecuteAsync(page.Actions[0]);
        _commands.ActionList.Add(Action("light") with { IsPinnedByDefault = true });

        Assert.Equal(["mine", "light"], OnCard(Card()));
    }

    [Fact]
    public void A_light_switched_elsewhere_shows_on_the_card_without_replacing_its_button()
    {
        var light = Action("light") with { Kind = PrinterActionKind.Toggle, IsOn = false, IsPinnedByDefault = true };
        _commands.ActionList.Add(light);
        var card = Card();
        var button = card.PinnedActions.DashboardActions.Single();

        _commands.ActionList[0] = light with { IsOn = true };
        ActionsChanged(card.Item.Id);

        Assert.Same(button, card.PinnedActions.DashboardActions.Single());
        Assert.True(button.IsOn);
    }

    [Fact]
    public void Actions_the_printer_lists_later_appear_on_the_card()
    {
        var card = Card();
        Assert.Empty(OnCard(card));

        _commands.ActionList.Add(Action("light") with { IsPinnedByDefault = true });
        ActionsChanged(card.Item.Id);

        Assert.Equal(["light"], OnCard(card));
    }

    [Fact]
    public async Task A_refresh_during_a_run_keeps_the_action_busy_and_then_shows_its_result()
    {
        var light = Action("light") with { Kind = PrinterActionKind.Toggle, IsOn = false, IsPinnedByDefault = true };
        _commands.ActionList.Add(light);
        var card = Card();
        var run = new TaskCompletionSource();
        _commands.RunGate = run.Task;
        var running = card.PinnedActions.DashboardActions.Single().ToggleCommand.ExecuteAsync(null);

        _commands.ActionList.Add(Action("new"));
        ActionsChanged(card.Item.Id);

        var shown = card.PinnedActions.DashboardActions.Single();
        Assert.False(shown.ToggleCommand.CanExecute(null));
        run.SetResult();
        await running;
        Assert.Equal(Displayed, Assert.Single(_commands.Runs).ConfirmedRevision);
        Assert.True(shown.IsOn);
        Assert.True(shown.ToggleCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_completed_toggle_does_not_overwrite_the_state_of_its_replacement()
    {
        var light = Action("light") with { Kind = PrinterActionKind.Toggle, IsOn = false, IsPinnedByDefault = true };
        _commands.ActionList.Add(light);
        var card = Card();
        var accepted = new TaskCompletionSource();
        _commands.RunGate = accepted.Task;
        var running = Assert.Single(card.PinnedActions.DashboardActions).ToggleCommand.ExecuteAsync(null);
        Assert.Equal((Displayed, (bool?)true), Assert.Single(_commands.Runs.Select(r => (r.ConfirmedRevision, r.On))));

        _commands.ActionList[0] = light with { ConfirmationRevision = Edited };
        ActionsChanged(card.Item.Id);
        var replacement = Assert.Single(card.PinnedActions.DashboardActions);
        Assert.Equal(Edited, replacement.Action.ConfirmationRevision);
        Assert.False(replacement.ToggleCommand.CanExecute(null));
        accepted.SetResult();
        await running;

        Assert.True(replacement.ToggleCommand.CanExecute(null));
        Assert.False(replacement.IsOn);
        await replacement.ToggleCommand.ExecuteAsync(null);
        Assert.Equal([(Displayed, (bool?)true), (Edited, (bool?)true)], _commands.Runs.Select(r => (r.ConfirmedRevision, r.On)));
    }

    [Fact]
    public async Task A_pin_saved_while_the_actions_are_read_stays_shown()
    {
        _commands.ActionList.Add(Action("a"));
        var page = await OpenPage();
        var list = new TaskCompletionSource();
        _commands.ListGate = list.Task;
        var loading = page.LoadCommand.ExecuteAsync(null);

        await page.PinActionCommand.ExecuteAsync(page.Actions[0]);
        list.SetResult();
        await loading;

        Assert.Equal(["Pinned: a"], GroupsOf(page));
    }

    [Fact]
    public async Task A_change_reported_while_the_actions_are_read_is_read_too()
    {
        var page = await OpenPage();
        var list = new TaskCompletionSource();
        _commands.ListGate = list.Task;
        var loading = page.LoadCommand.ExecuteAsync(null);

        _commands.ActionList.Add(Action("a"));
        page.Refresh();
        list.SetResult();
        await loading;

        Assert.Equal(["Printer: a"], GroupsOf(page));
    }

    [Fact]
    public async Task A_change_reported_while_a_read_fails_is_read_again()
    {
        var page = await OpenPage();
        var list = new TaskCompletionSource();
        _commands.ListGate = list.Task;
        var loading = page.LoadCommand.ExecuteAsync(null);

        _commands.ActionList.Add(Action("a"));
        page.Refresh();
        _commands.ListGate = Task.CompletedTask;
        list.SetException(new NotFoundException("The printer is not connected."));
        await loading;

        Assert.False(page.HasLoadError);
        Assert.Equal(["Printer: a"], GroupsOf(page));
    }

    [Fact]
    public async Task A_replaced_read_that_fails_leaves_the_newer_one_its_reported_change()
    {
        var page = await OpenPage();
        var older = new TaskCompletionSource();
        var newer = new TaskCompletionSource();
        _commands.ListGate = older.Task;
        var replaced = page.LoadCommand.ExecuteAsync(null);
        _commands.ListGate = newer.Task;
        var loading = page.LoadCommand.ExecuteAsync(null);

        _commands.ActionList.Add(Action("a"));
        page.Refresh();
        older.SetException(new NotFoundException("The printer is not connected."));
        Assert.True(page.IsLoading);
        newer.SetResult();
        await loading;
        await replaced.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);

        Assert.False(page.IsLoading);
        Assert.False(page.HasLoadError);
        Assert.Equal(["Printer: a"], GroupsOf(page));
    }

    [Fact]
    public async Task An_action_with_choices_keeps_its_button_when_the_same_list_is_read_again()
    {
        _commands.ActionList.Add(WithChoices());
        var page = await OpenPage();
        var button = page.Actions[0];

        _commands.ActionList[0] = WithChoices();
        page.Refresh();

        Assert.Same(button, page.Actions[0]);

        static PrinterActionDescriptor WithChoices() =>
            Action("speed") with { Parameters = [new SettingField("mode", "Mode", SettingFieldType.Choice, Choices: ["silent", "sport"])] };
    }

    [Fact]
    public void Changes_reported_while_the_card_reads_do_not_replace_its_running_read()
    {
        var list = new TaskCompletionSource();
        _commands.ListGate = list.Task;
        _commands.ActionList.Add(Action("light") with { IsPinnedByDefault = true });
        var card = Card();

        ActionsChanged(card.Item.Id);
        ActionsChanged(card.Item.Id);
        Assert.Equal(1, _commands.ActionRequests);
        list.SetResult();

        Assert.Equal(["light"], OnCard(card));
        Assert.Equal(2, _commands.ActionRequests);
    }

    [Fact]
    public void An_open_page_reads_changed_actions_until_it_is_closed()
    {
        var (page, commands, item) = PrinterPageTabsTests.Create(ConnectorCapabilities.Actions);
        page.Card.Detach();

        commands.ActionList.Add(Action("a"));
        ActionsChanged(item.Id);
        Assert.Equal(["Printer: a"], GroupsOf(page.PrinterActions));

        page.Stop();
        commands.ActionList.Add(Action("b"));
        ActionsChanged(item.Id);
        Assert.Equal(["Printer: a"], GroupsOf(page.PrinterActions));
    }

    [Fact]
    public async Task An_open_page_shows_what_someone_else_pinned_until_it_is_closed()
    {
        var (page, commands, item) = PrinterPageTabsTests.Create(ConnectorCapabilities.Actions);
        page.Card.Detach();
        commands.ActionList.AddRange([Action("a"), Action("b"), Action("c")]);
        ActionsChanged(item.Id);

        commands.Pinned.Add("b");
        commands.Hidden.Add("c");
        await Saved(Guid.NewGuid());
        Assert.Equal(["Printer: a b c"], GroupsOf(page.PrinterActions));
        await Saved(item.Id);
        Assert.Equal(["Pinned: b", "Printer: a"], GroupsOf(page.PrinterActions));

        page.Stop();
        commands.Pinned.Add("a");
        await Saved(item.Id);
        Assert.Equal(["Pinned: b", "Printer: a"], GroupsOf(page.PrinterActions));
    }

    [Fact]
    public async Task A_moved_action_stays_in_place_while_the_agent_still_lists_the_old_order()
    {
        var (page, commands, item) = PrinterPageTabsTests.Create(ConnectorCapabilities.Actions);
        page.Card.Detach();
        commands.ActionList.AddRange([Action("a"), Action("b")]);
        ActionsChanged(item.Id);
        var actions = page.PrinterActions;
        actions.IsEditing = true;
        var shown = actions.Groups[0].Items;

        await actions.DropActionCommand.ExecuteAsync(new PrinterActionDrop(shown[1], shown[0], After: false));
        await Saved(item.Id);

        Assert.Equal(["Printer: b a"], GroupsOf(actions));
    }

    private static Task Saved(Guid printerId) =>
        HeadlessUi.SendAsync(new PrinterEntityUpsert(new EntityChanged(EntityTypes.Printer, printerId, 1, ChangeKind.Upserted, Guid.NewGuid())));

    [Fact]
    public async Task An_action_the_printer_did_not_confirm_is_a_warning_not_a_failure()
    {
        _commands.ActionList.Add(Action("home"));
        _commands.RunFailure = new UnconfirmedCommandException("Check the printer.");
        var notifications = new PrinterPageTabsTests.RecordingNotifications();
        var page = await OpenPage(notifications);

        await page.Actions[0].RunCommand.ExecuteAsync(null);

        Assert.Equal([("HOME was not confirmed", "Check the printer.")], notifications.Warnings);
        Assert.Empty(notifications.Errors);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("unconfirmed")]
    public async Task An_action_that_was_sent_cannot_be_sent_again_for_two_seconds(string? outcome)
    {
        _commands.ActionList.Add(Action("home"));
        _commands.Pinned.Add("home");
        _commands.RunFailure = outcome is null ? null : new UnconfirmedCommandException("Check the printer.");
        var card = Card();

        await card.PinnedActions.DashboardActions.Single().RunCommand.ExecuteAsync(null);
        _commands.ActionList.Add(Action("new"));
        ActionsChanged(card.Item.Id);

        var shown = card.PinnedActions.DashboardActions.Single();
        _time.Advance(TimeSpan.FromSeconds(1.9));
        Assert.False(shown.RunCommand.CanExecute(null));
        _time.Advance(TimeSpan.FromSeconds(0.1));
        Assert.True(shown.RunCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_run_that_failed_can_be_tried_again_at_once()
    {
        _commands.ActionList.Add(Action("home"));
        _commands.Pinned.Add("home");
        _commands.RunFailure = new NotFoundException("The printer is not connected.");
        var home = Card().PinnedActions.DashboardActions.Single();

        await home.RunCommand.ExecuteAsync(null);

        Assert.True(home.RunCommand.CanExecute(null));
    }

    private static void ActionsChanged(Guid printerId) =>
        WeakReferenceMessenger.Default.Send(new PrinterActionsChangedData(new PrinterActionsChanged(printerId)), printerId);

    [Fact]
    public void Someone_who_may_not_command_the_printer_gets_no_expert_mode_hint()
    {
        Assert.True(Actions(As(Admin)).ShowExpertModeHint);
        Assert.False(Actions(As(Permission.View, Permission.ControlPrint)).ShowExpertModeHint);

        PrinterActionsViewModel Actions(WorkspacePermissions permissions) => new(Guid.NewGuid(), _commands, permissions, supportsCommands: true);
    }

    [Fact]
    public void A_printer_without_pins_is_asked_for_its_actions_once()
    {
        _commands.ActionList.Add(Action("a"));

        var card = Card();

        Assert.False(card.PinnedActions.HasDashboardActions);
        Assert.Equal(1, _commands.ActionRequests);
    }

    [Fact]
    public void A_card_reads_its_actions_and_what_is_saved_about_them_in_one_request()
    {
        _commands.ActionList.AddRange([Action("a"), Action("b")]);
        _commands.Pinned.AddRange(["a", "b"]);
        _commands.Hidden.Add("b");

        var card = Card();

        Assert.Equal(["a"], OnCard(card));
        Assert.Equal(1, _commands.ActionReads);
    }

    [Fact]
    public async Task An_open_page_reads_what_is_pinned_and_hidden_again_in_one_request_without_the_agent()
    {
        _commands.ActionList.AddRange([Action("a"), Action("b")]);
        var page = await OpenPage();
        var (reads, agentRequests) = (_commands.ActionReads, _commands.ActionRequests);
        _commands.Pinned.Add("a");
        _commands.Hidden.Add("b");

        await page.RefreshPinsAsync();

        Assert.Equal(["Pinned: a"], GroupsOf(page));
        Assert.Equal((reads + 1, agentRequests), (_commands.ActionReads, _commands.ActionRequests));
    }

    [Fact]
    public async Task A_change_to_the_printer_reads_its_pins_again_until_the_card_is_detached()
    {
        _commands.ActionList.AddRange([Action("a"), Action("b")]);
        var card = Card();
        _commands.Pinned.Add("a");

        await Saved(Guid.NewGuid());
        Assert.Empty(OnCard(card));
        await Saved(card.Item.Id);
        Assert.Equal(["a"], OnCard(card));

        card.Detach();
        _commands.Pinned.Add("b");
        await Saved(card.Item.Id);
        Assert.Equal(["a"], OnCard(card));
    }

    [Fact]
    public async Task An_action_the_printer_lists_only_after_it_came_online_appears_on_the_card()
    {
        _commands.Pinned.Add("a");
        var card = Card(UniversalPrinterState.Offline);

        WeakReferenceMessenger.Default.Send(
            new PrinterTelemetryData(new PrinterTelemetry(card.Item.Id) { State = UniversalPrinterState.Idle }), card.Item.Id);
        Assert.Empty(OnCard(card));

        _commands.ActionList.Add(Action("a"));
        var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        card.PinnedActions.DashboardActions.CollectionChanged += (_, _) =>
        {
            if (card.PinnedActions.DashboardActions.Count > 0)
            {
                shown.TrySetResult();
            }
        };
        _time.Advance(TimeSpan.FromSeconds(2));
        await shown.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.True(card.PinnedActions.DashboardActions.Single().IsAvailable);
    }

    [Fact]
    public async Task A_question_asked_on_the_card_names_the_printer()
    {
        _commands.ActionList.Add(Action("home", PrinterActionDanger.Medium));
        _commands.Pinned.Add("home");
        var card = Card();
        var asked = new List<string>();
        card.PinnedActions.AskToConfirm = (title, _) =>
        {
            asked.Add(title);
            return Task.FromResult(true);
        };

        await card.PinnedActions.DashboardActions.Single().RunCommand.ExecuteAsync(null);

        Assert.Equal(["Run HOME on Voron?"], asked);
        Assert.Equal("home", Assert.Single(_commands.Runs).ActionId);
    }

    [Fact]
    public async Task Four_pinned_actions_fit_on_the_card_as_icons_named_on_hover()
    {
        await HeadlessUi.Run(() =>
        {
            _commands.ActionList.AddRange([Action("a"), Action("b"), Action("c"), Action("d") with { Kind = PrinterActionKind.Toggle }]);
            _commands.Pinned.AddRange(["a", "b", "c", "d"]);
            var control = new PrinterDashboardCard { DataContext = Card() };
            var window = new Window { Content = control, Width = 400, Height = 500 };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var row = control.GetVisualDescendants().OfType<ItemsControl>().Single(i => i.Name == "PinnedActionButtons");
            var buttons = row.GetVisualDescendants().OfType<Button>().Where(b => b.IsVisible).ToList();

            Assert.Equal(["A", "B", "C", "D"], buttons.Select(b => ToolTip.GetTip(b)));
            Assert.IsType<ToggleButton>(buttons[3]);
            Assert.DoesNotContain(row.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible);
            var right = buttons[3].TranslatePoint(new(buttons[3].Bounds.Width, 0), row)!.Value.X;
            Assert.True(right <= row.Bounds.Width, $"the buttons end at {right} of {row.Bounds.Width}");
            window.Close();
        });
    }
}
