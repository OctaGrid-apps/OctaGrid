using Microsoft.Extensions.Logging;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Permissions;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.Tests;

/// <summary>The Actions card of the printer page: what it lists, when an action can run, and what is confirmed first.</summary>
public class PrinterActionsTests
{
    private static readonly string Displayed = "v1:" + new string('A', 64);

    private static readonly PrinterActionDescriptor Light =
        new("light", "Light", PrinterActionKind.Toggle, PrinterActionDanger.Low, Enum.GetValues<UniversalPrinterState>()) { IsOn = false, ConfirmationRevision = Displayed };

    private static readonly PrinterActionDescriptor Home =
        new("macro:HOME_LAZY", "HOME_LAZY", PrinterActionKind.Button, PrinterActionDanger.Medium, [UniversalPrinterState.Idle])
        {
            ConfirmationRevision = Displayed,
            Source = PrinterActionSource.Discovered,
        };

    // As the Moonraker connector lists a macro: it cannot tell when it may run.
    private static readonly PrinterActionDescriptor Unset =
        new("macro:SET_PAUSE_NEXT_LAYER", "SET_PAUSE_NEXT_LAYER", PrinterActionKind.Button, PrinterActionDanger.Medium, [])
        {
            Source = PrinterActionSource.Discovered,
        };

    private static readonly PrinterActionDescriptor Purge =
        new("purge", "Purge", PrinterActionKind.Button, PrinterActionDanger.High, [UniversalPrinterState.Idle]) { ConfirmationRevision = Displayed };

    private static WorkspacePermissions As(params Permission[] granted) =>
        new(new ApplicationState(new InMemorySettingsStore())
        {
            SelectedWorkspace = new Workspace { Id = Guid.NewGuid(), Name = "Lab", Permissions = granted },
        });

    private static (PrinterActionsViewModel Actions, PrinterPageTabsTests.FakeCommands Commands, List<string> Asked) Create(
        WorkspacePermissions? permissions = null,
        bool confirm = true,
        INotificationService? notifications = null,
        params PrinterActionDescriptor[] actions)
    {
        var commands = new PrinterPageTabsTests.FakeCommands();
        commands.ActionList.AddRange(actions);
        var asked = new List<string>();
        var vm = new PrinterActionsViewModel(Guid.NewGuid(), commands, permissions, notifications: notifications)
        {
            State = UniversalPrinterState.Idle,
            AskToConfirm = (title, _) =>
            {
                asked.Add(title);
                return Task.FromResult(confirm);
            },
        };
        return (vm, commands, asked);
    }

    [Theory]
    [InlineData(true, "right-click it and choose Customize")]
    [InlineData(false, "someone who may customize actions")]
    public async Task An_action_without_states_does_not_run_and_its_group_says_how_many_need_setup(bool expert, string how)
    {
        var (actions, commands, _) = Create(As(Admin), actions: [Home, Unset, Unset with { Id = "macro:OTHER" }]);
        actions.IsExpertMode = expert;
        await actions.LoadCommand.ExecuteAsync(null);

        var unset = actions.Actions.Single(a => a.Action.Id == Unset.Id);
        Assert.True(unset.NeedsSetup);
        Assert.False(unset.RunCommand.CanExecute(null));
        Assert.Contains(how, unset.ToolTip, StringComparison.Ordinal);
        Assert.False(actions.Actions.Single(a => a.Action.Id == Home.Id).NeedsSetup);
        Assert.Equal("2 macros need setup before they can run.", Assert.Single(actions.Groups).SetupNotice);
        Assert.Empty(commands.Runs);
    }

    [Fact]
    public async Task A_setup_made_for_code_that_changed_needs_setup_again_and_keeps_only_its_look()
    {
        var change = new PrinterActionOverride(Unset.Id) { Name = "Pause next layer", AvailableStates = [UniversalPrinterState.Printing], Revision = "old" };
        var edited = Unset with { Revision = "new" };
        var (actions, commands, _) = Create(As(Admin), actions: [PrinterActionOverrideRules.Apply(edited, change)]);
        commands.Overrides[Unset.Id] = change;
        actions.IsExpertMode = true;
        await actions.LoadCommand.ExecuteAsync(null);

        var item = Assert.Single(actions.Actions);
        Assert.True(item.NeedsSetup);
        Assert.Contains("code changed", item.ToolTip, StringComparison.Ordinal);

        var dialog = new PrinterActionCustomizeViewModel(Guid.NewGuid(), commands, item.Action, change);
        Assert.Equal(("Pause next layer", false), (dialog.Name, dialog.KeepStates));
        Assert.Empty(dialog.States.Selected);
        Assert.Equal("new", dialog.ToOverride().Revision);
    }

    [Fact]
    public async Task Customizing_an_action_without_states_needs_a_choice_of_when_it_may_run()
    {
        var commands = new PrinterPageTabsTests.FakeCommands();
        var dialog = new PrinterActionCustomizeViewModel(Guid.NewGuid(), commands, Unset);
        Assert.Equal((false, false), (dialog.CanKeepStates, dialog.KeepStates));

        await dialog.SaveCommand.ExecuteAsync(null);
        Assert.NotEmpty(dialog.Errors);
        Assert.Empty(commands.Overrides);

        dialog.States.Groups.Single(g => g.Group == ActionStateGroup.Printing).IsChecked = true;
        await dialog.SaveCommand.ExecuteAsync(null);

        Assert.Equal([UniversalPrinterState.Preparing, UniversalPrinterState.Printing], Assert.Single(commands.Overrides.Values).AvailableStates);
    }

    [Fact]
    public async Task Only_actions_the_user_may_run_are_listed()
    {
        var (actions, _, _) = Create(As(Permission.View, Permission.ControlPrint), actions: [Light, Home, Purge]);

        await actions.LoadCommand.ExecuteAsync(null);

        Assert.Equal(["Light", "HOME_LAZY"], actions.Actions.Select(a => a.Name));
    }

    [Fact]
    public async Task A_reader_sees_that_there_is_nothing_to_run()
    {
        var (actions, _, _) = Create(As(Permission.View), actions: [Light, Home]);

        await actions.LoadCommand.ExecuteAsync(null);

        Assert.True(actions.IsEmpty);
    }

    [Fact]
    public async Task An_action_outside_its_states_stays_listed_but_cannot_run_and_says_when_it_can()
    {
        var (actions, _, _) = Create(actions: [Home]);
        await actions.LoadCommand.ExecuteAsync(null);
        var home = actions.Actions.Single();

        actions.State = UniversalPrinterState.Printing;

        Assert.False(home.RunCommand.CanExecute(null));
        Assert.Equal("Available when the printer is Idle.", home.UnavailableReason);

        actions.State = UniversalPrinterState.Idle;

        Assert.True(home.RunCommand.CanExecute(null));
        Assert.Null(home.UnavailableReason);
    }

    [Fact]
    public async Task Nothing_runs_on_an_offline_printer()
    {
        var (actions, _, _) = Create(actions: [Light]);
        await actions.LoadCommand.ExecuteAsync(null);

        actions.State = UniversalPrinterState.Offline;

        Assert.False(actions.Actions.Single().ToggleCommand.CanExecute(null));
    }

    [Fact]
    public async Task An_old_descriptor_cannot_borrow_a_revision_from_a_later_list()
    {
        var (actions, commands, _) = Create(actions: [Light with { ConfirmationRevision = null }]);
        await actions.LoadCommand.ExecuteAsync(null);
        commands.ActionList[0] = Light;

        await Assert.Single(actions.Actions).ToggleCommand.ExecuteAsync(null);

        Assert.Empty(commands.Runs);
    }

    [Fact]
    public async Task A_low_danger_toggle_runs_without_asking_and_shows_the_new_state()
    {
        var (actions, commands, asked) = Create(actions: [Light]);
        await actions.LoadCommand.ExecuteAsync(null);
        var light = actions.Actions.Single();

        await light.ToggleCommand.ExecuteAsync(null);

        Assert.Empty(asked);
        var run = Assert.Single(commands.Runs);
        Assert.Equal(Displayed, run.ConfirmedRevision);
        Assert.Equal(("light", (bool?)true), (run.ActionId, run.On));
        Assert.True(light.IsOn);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task A_macro_runs_only_after_the_user_confirms(bool confirm, int runs)
    {
        var (actions, commands, asked) = Create(confirm: confirm, actions: [Home]);
        await actions.LoadCommand.ExecuteAsync(null);

        await actions.Actions.Single().RunCommand.ExecuteAsync(null);

        Assert.Equal(["Run HOME_LAZY?"], asked);
        Assert.Equal(runs, commands.Runs.Count);
    }

    [Fact]
    public async Task A_refused_run_is_reported_and_the_toggle_keeps_the_printers_state()
    {
        var notifications = new PrinterPageTabsTests.RecordingNotifications();
        var (actions, commands, _) = Create(notifications: notifications, actions: [Light]);
        commands.RunFailure = new ActionUnavailableException("Light cannot run now: the printer is Busy.");
        await actions.LoadCommand.ExecuteAsync(null);
        var light = actions.Actions.Single();

        await light.ToggleCommand.ExecuteAsync(null);

        Assert.False(light.IsOn);
        Assert.Contains(notifications.Errors, e => e.Message == "Light cannot run now: the printer is Busy.");
    }

    [Fact]
    public async Task An_unexpected_failure_logs_what_failed_but_not_the_message()
    {
        var commands = new PrinterPageTabsTests.FakeCommands { RunFailure = new InvalidOperationException("M587 P\"hunter2\" was refused") };
        commands.ActionList.Add(Light);
        using var logs = new ErrorLog();
        var actions = new PrinterActionsViewModel(Guid.NewGuid(), commands, logger: logs.CreateLogger<PrinterActionsViewModel>())
        {
            State = UniversalPrinterState.Idle,
        };
        await actions.LoadCommand.ExecuteAsync(null);

        await actions.Actions.Single().ToggleCommand.ExecuteAsync(null);

        var line = Assert.Single(logs.Messages);
        Assert.Contains(typeof(InvalidOperationException).FullName!, line, StringComparison.Ordinal);
        Assert.Contains(nameof(PrinterPageTabsTests.FakeCommands), line, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", line, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("lightbulb", "fluent:lightbulb-20-regular")]
    [InlineData("arrow-sync", "fluent:arrow-sync-20-regular")]
    [InlineData("rocket", "fluent:rocket-20-regular")]
    public void A_fluent_icon_name_is_drawn_with_its_20px_regular_icon(string name, string expected)
    {
        Assert.Equal(expected, PrinterActionIconKeys.For(name));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("no-such-icon")]
    [InlineData("circle-20-filled")]
    [InlineData("Lightbulb")]
    [InlineData("fluent:lightbulb")]
    [InlineData("lightbulb-20-regular\n")]
    public void An_unknown_or_malformed_icon_name_is_drawn_with_the_generic_icon(string? name)
    {
        Assert.Equal(PrinterActionIconKeys.Generic, PrinterActionIconKeys.For(name));
    }

    [Theory]
    [InlineData(ConnectorCapabilities.Actions, true, 1)]
    [InlineData(ConnectorCapabilities.None, false, 0)]
    public void The_page_shows_and_reads_actions_only_for_a_connector_that_offers_them(ConnectorCapabilities capabilities, bool shown, int requests)
    {
        var (page, commands, _) = PrinterPageTabsTests.Create(capabilities);

        Assert.Equal(shown, page.HasActions);
        Assert.Equal(requests, commands.ActionRequests);
    }

    [Fact]
    public void The_page_reads_the_actions_of_an_offline_printer_so_its_own_actions_are_listed()
    {
        var (page, commands, _) = PrinterPageTabsTests.Create(ConnectorCapabilities.Actions, state: UniversalPrinterState.Offline);

        Assert.Equal(1, commands.ActionRequests);
        Assert.True(page.PrinterActions.IsLoaded);
    }

    [Fact]
    public void The_page_reads_the_actions_again_when_the_printer_connects()
    {
        var (page, commands, item) = PrinterPageTabsTests.Create(ConnectorCapabilities.Actions);
        item.State = UniversalPrinterState.Offline;

        item.State = UniversalPrinterState.Idle;

        Assert.Equal(2, commands.ActionRequests);
        Assert.Equal(UniversalPrinterState.Idle, page.PrinterActions.State);
    }

    private static readonly PrinterActionDescriptor Fan =
        new("fan", "Set fan", PrinterActionKind.Button, PrinterActionDanger.Medium, [UniversalPrinterState.Idle])
        {
            ConfirmationRevision = Displayed,
            Parameters = [new SettingField("speed", "Speed", SettingFieldType.Number, DefaultValue: "50") { Minimum = 0, Maximum = 100 }],
        };

    private static readonly UserPrinterAction Preheat =
        new(Guid.NewGuid(), "Preheat", "M140 S60", PrinterActionDanger.Medium, [UniversalPrinterState.Idle]);

    [Theory]
    [InlineData("80", true)]
    [InlineData(null, false)]
    public async Task An_action_with_parameters_asks_for_its_values_and_confirms_in_one_step(string? entered, bool runs)
    {
        var (actions, commands, asked) = Create(actions: [Fan]);
        PrinterActionRunViewModel? shown = null;
        actions.AskForValues = (_, dialog) =>
        {
            shown = dialog;
            return Task.FromResult<IReadOnlyDictionary<string, string>?>(
                entered is null ? null : new Dictionary<string, string> { ["speed"] = entered });
        };
        await actions.LoadCommand.ExecuteAsync(null);

        await actions.Actions.Single().RunCommand.ExecuteAsync(null);

        Assert.Empty(asked);
        Assert.NotNull(shown);
        Assert.True(shown.HasWarning);
        Assert.Equal("50", Assert.Single(shown.Fields).Value);
        Assert.Equal(runs ? ["80"] : [], commands.Runs.Select(r => r.Arguments["speed"]));
    }

    [Theory]
    [InlineData("120", false)]
    [InlineData("abc", false)]
    [InlineData("100", true)]
    public void The_values_dialog_refuses_what_the_agent_would_refuse(string value, bool valid)
    {
        var dialog = new PrinterActionRunViewModel(Fan, null);
        var speed = Assert.Single(dialog.Fields);
        speed.Value = value;

        Assert.Equal(valid, dialog.Validate());
        Assert.Equal(valid, speed.Error is null);
    }

    [Theory]
    [InlineData("hello world", false)]
    [InlineData("hello_world", true)]
    public void The_values_dialog_refuses_text_a_users_action_could_not_send(string value, bool valid)
    {
        var note = UserPrinterActionRules.ToDescriptor(new UserPrinterAction(
            Guid.NewGuid(), "Note", "M117 {note}", PrinterActionDanger.Medium, [UniversalPrinterState.Idle])
        {
            Parameters = [new SettingField("note", "Note", SettingFieldType.Text)],
        });
        var dialog = new PrinterActionRunViewModel(note, null);
        var field = Assert.Single(dialog.Fields);
        field.Value = value;

        Assert.Equal(valid, dialog.Validate());
        Assert.Equal(valid, field.Error is null);
    }

    [Theory]
    [InlineData(true, true, true, true)]
    [InlineData(false, true, true, false)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, false, false)]
    public async Task The_printers_own_actions_are_edited_only_in_Expert_mode_by_users_who_may_send_commands_to_a_console(
        bool expert, bool mayCommand, bool console, bool canEdit)
    {
        var granted = mayCommand
            ? new[] { Permission.View, Permission.ControlPrint, Permission.SendCommands }
            : [Permission.View, Permission.ControlPrint];
        var commands = new PrinterPageTabsTests.FakeCommands();
        commands.ActionList.AddRange([Home, UserPrinterActionRules.ToDescriptor(Preheat)]);
        var actions = new PrinterActionsViewModel(Guid.NewGuid(), commands, As(granted), supportsCommands: console)
        {
            State = UniversalPrinterState.Idle,
        };
        await actions.LoadCommand.ExecuteAsync(null);

        actions.IsExpertMode = expert;

        Assert.Equal(canEdit, actions.CanEditUserActions);
        Assert.Equal([false, canEdit], actions.Actions.Select(a => a.CanEdit));
    }

    [Fact]
    public async Task Deleting_the_printers_own_action_is_confirmed_and_removes_that_action()
    {
        var commands = new PrinterPageTabsTests.FakeCommands();
        commands.ActionList.Add(UserPrinterActionRules.ToDescriptor(Preheat));
        var asked = new List<string>();
        var actions = new PrinterActionsViewModel(Guid.NewGuid(), commands, supportsCommands: true)
        {
            State = UniversalPrinterState.Idle,
            IsExpertMode = true,
            AskToConfirm = (title, _) =>
            {
                asked.Add(title);
                return Task.FromResult(true);
            },
        };
        await actions.LoadCommand.ExecuteAsync(null);

        await actions.DeleteUserActionCommand.ExecuteAsync(actions.Actions.Single());

        Assert.Equal(["Delete Preheat?"], asked);
        Assert.Equal([Preheat.Id], commands.Deleted);
    }

    [Fact]
    public async Task An_action_the_backend_refuses_stays_in_the_editor_with_the_reasons()
    {
        var commands = new PrinterPageTabsTests.FakeCommands
        {
            SaveFailure = new ValidationException("Gcode", "Line 1 is longer than 256 characters."),
        };
        var editor = new UserActionEditorViewModel(Guid.NewGuid(), commands) { Name = "Home", Gcode = "G28" };

        await editor.SaveCommand.ExecuteAsync(null);

        Assert.Equal(["Line 1 is longer than 256 characters."], editor.Errors);
    }

    [Fact]
    public async Task A_mistake_the_editor_can_see_is_shown_without_asking_the_backend()
    {
        var commands = new PrinterPageTabsTests.FakeCommands();
        var editor = new UserActionEditorViewModel(Guid.NewGuid(), commands) { Name = "Preheat", Gcode = "M140 S{bed}" };

        await editor.SaveCommand.ExecuteAsync(null);

        Assert.Contains(editor.Errors, e => e.Contains("{bed}", StringComparison.Ordinal));
        Assert.Empty(commands.Saved);
    }

    [Fact]
    public async Task A_new_action_shows_once_the_agent_has_it_without_reopening_the_page()
    {
        var commands = new PrinterPageTabsTests.FakeCommands();
        var reads = 0;
        var actions = new PrinterActionsViewModel(Guid.NewGuid(), commands, supportsCommands: true)
        {
            State = UniversalPrinterState.Idle,
            IsExpertMode = true,
            AskToEdit = (_, _) => Task.FromResult<UserPrinterAction?>(Preheat),
            // The agent has the action from the third read on, as when the outbox delivers it a moment after the save.
            Delay = _ =>
            {
                if (++reads == 2)
                {
                    commands.ActionList.Add(UserPrinterActionRules.ToDescriptor(Preheat));
                }

                return Task.CompletedTask;
            },
        };
        await actions.LoadCommand.ExecuteAsync(null);

        await actions.NewUserActionCommand.ExecuteAsync(null);

        Assert.Equal(["Preheat"], actions.Actions.Select(a => a.Name));
        Assert.Equal(2, reads);
    }

    [Fact]
    public async Task An_edit_that_only_changes_when_the_action_may_run_shows_once_the_agent_has_it()
    {
        var commands = new PrinterPageTabsTests.FakeCommands();
        commands.ActionList.Add(UserPrinterActionRules.ToDescriptor(Preheat));
        commands.UserActions.Add(Preheat);
        var printingOnly = Preheat with { AvailableStates = [UniversalPrinterState.Printing] };
        var reads = 0;
        var actions = new PrinterActionsViewModel(Guid.NewGuid(), commands, supportsCommands: true)
        {
            State = UniversalPrinterState.Idle,
            IsExpertMode = true,
            AskToEdit = (_, _) => Task.FromResult<UserPrinterAction?>(printingOnly),
            Delay = _ =>
            {
                if (++reads == 1)
                {
                    commands.ActionList[0] = UserPrinterActionRules.ToDescriptor(printingOnly);
                }

                return Task.CompletedTask;
            },
        };
        await actions.LoadCommand.ExecuteAsync(null);
        Assert.True(actions.Actions.Single().IsAvailable);

        await actions.EditUserActionCommand.ExecuteAsync(actions.Actions.Single());

        Assert.False(actions.Actions.Single().IsAvailable);
    }

    private static readonly PrinterActionDescriptor Warm =
        new("user:0193c0de000070008000000000000001", "Warm up", PrinterActionKind.Button, PrinterActionDanger.Medium, [UniversalPrinterState.Idle])
        {
            Source = PrinterActionSource.UserDefined,
        };

    private static IEnumerable<(string Title, string[] Names)> GroupsOf(PrinterActionsViewModel actions) =>
        actions.Groups.Select(g => (g.Title, g.Items.Select(i => i.Name).ToArray()));

    [Fact]
    public async Task Actions_are_grouped_by_where_they_come_from()
    {
        var (actions, _, _) = Create(actions: [Warm, Home, Light, Purge]);

        await actions.LoadCommand.ExecuteAsync(null);

        Assert.Equal([("Printer", ["Light", "Purge"]), ("Macros", ["HOME_LAZY"]), ("Custom", ["Warm up"])], GroupsOf(actions));
    }

    [Fact]
    public async Task A_hidden_action_is_left_out_until_edit_mode_lists_it_and_can_be_shown_again()
    {
        var (actions, commands, _) = Create(actions: [Light, Home]);
        await actions.LoadCommand.ExecuteAsync(null);
        var home = actions.Actions.Single(a => a.Name == "HOME_LAZY");

        await actions.HideActionCommand.ExecuteAsync(home);

        Assert.Equal(["macro:HOME_LAZY"], commands.Hidden);
        Assert.Equal([("Printer", ["Light"])], GroupsOf(actions));
        Assert.Equal((1, true), (actions.HiddenCount, home.CanUnhide));

        actions.IsEditing = true;
        Assert.Equal([("Printer", ["Light"]), ("Macros", ["HOME_LAZY"])], GroupsOf(actions));

        await actions.UnhideActionCommand.ExecuteAsync(home);
        Assert.Empty(commands.Hidden);
        Assert.Equal(0, actions.HiddenCount);
    }

    [Fact]
    public async Task In_edit_mode_an_action_does_not_run_and_only_managers_can_edit()
    {
        var (actions, commands, _) = Create(As(Admin), actions: [Light, Home]);
        await actions.LoadCommand.ExecuteAsync(null);
        actions.IsEditing = true;
        var home = actions.Actions.Single(a => a.Name == "HOME_LAZY");

        await home.RunCommand.ExecuteAsync(null);
        await actions.Actions.Single(a => a.Name == "Light").ToggleCommand.ExecuteAsync(null);

        Assert.True(actions.CanArrange);
        Assert.All(actions.Actions, a => Assert.True(a.IsEditing));
        Assert.Empty(commands.Runs);

        var (viewer, _, _) = Create(As(Permission.View, Permission.ControlPrint), actions: [Light]);
        await viewer.LoadCommand.ExecuteAsync(null);
        viewer.IsEditing = true;
        Assert.False(viewer.CanArrange);
        Assert.False(viewer.Actions.Single().IsEditing);
    }

    [Theory]
    [InlineData("Purge", "Light", false, new[] { "purge", "light", "fan" })]
    [InlineData("Light", "Fan", true, new[] { "purge", "fan", "light" })]
    [InlineData("Fan", "Light", false, new[] { "fan", "light", "purge" })]
    [InlineData("Light", "Purge", true, new[] { "purge", "light", "fan" })]
    public async Task A_dropped_action_lands_just_before_or_after_the_one_it_was_dropped_on(string dragged, string target, bool after, string[] order)
    {
        var (actions, commands, _) = Create(As(Admin), actions: [Light, Purge, Fan]);
        await actions.LoadCommand.ExecuteAsync(null);
        actions.IsEditing = true;
        PrinterActionItemViewModel Named(string name) => actions.Actions.Single(a => string.Equals(a.Action.Id, name, StringComparison.OrdinalIgnoreCase));
        var drop = new PrinterActionDrop(Named(dragged), Named(target), after);

        await actions.DropActionCommand.ExecuteAsync(drop);

        Assert.Equal(order, Assert.Single(commands.Orders));
        Assert.Equal(order, actions.Groups.Single().Items.Select(i => i.Action.Id));
    }

    [Fact]
    public async Task An_action_is_dropped_only_in_edit_mode_and_in_its_own_group()
    {
        var (actions, commands, _) = Create(As(Admin), actions: [Light, Purge, Home]);
        await actions.LoadCommand.ExecuteAsync(null);
        var light = actions.Actions.Single(a => a.Name == "Light");
        var purge = actions.Actions.Single(a => a.Name == "Purge");
        var home = actions.Actions.Single(a => a.Name == "HOME_LAZY");

        Assert.False(actions.CanDrop(new PrinterActionDrop(light, purge, true)));
        actions.IsEditing = true;
        Assert.True(actions.CanDrop(new PrinterActionDrop(light, purge, true)));
        Assert.False(actions.CanDrop(new PrinterActionDrop(light, home, false)));
        Assert.False(actions.CanDrop(new PrinterActionDrop(light, light, true)));

        await actions.DropActionCommand.ExecuteAsync(new PrinterActionDrop(light, home, false));
        Assert.Empty(commands.Orders);
    }

    [Fact]
    public async Task Hidden_actions_are_read_with_the_list_and_a_card_with_only_hidden_ones_says_so()
    {
        var (actions, commands, _) = Create(actions: [Light]);
        commands.Hidden.Add("light");

        await actions.LoadCommand.ExecuteAsync(null);

        Assert.Empty(actions.Groups);
        Assert.True(actions.AllHidden);
        Assert.False(actions.IsEmpty);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task Only_users_who_may_manage_the_printer_hide_actions(bool manage, bool hides)
    {
        Permission[] granted = manage ? [Permission.View, Permission.ControlPrint, Permission.ManagePrinters] : [Permission.View, Permission.ControlPrint];
        var (actions, commands, _) = Create(As(granted), actions: [Light]);
        await actions.LoadCommand.ExecuteAsync(null);
        var light = Assert.Single(actions.Actions);

        await actions.HideActionCommand.ExecuteAsync(light);

        Assert.Equal((hides, hides), (light.HasMenu, commands.Hidden.Count == 1));
    }

    [Fact]
    public async Task Hide_all_hides_only_the_actions_of_its_group_that_need_setup()
    {
        var pinned = Unset with { Id = "macro:PINNED", IsPinnedByDefault = true };
        var (actions, commands, _) = Create(actions: [Light, Home, Unset, Unset with { Id = "macro:OTHER" }, pinned]);
        commands.Pinned.Add(pinned.Id);
        await actions.LoadCommand.ExecuteAsync(null);
        var macros = actions.Groups.Single(g => g.Title == "Macros");
        Assert.True(macros.CanHideUnset);
        Assert.False(actions.Groups.Single(g => g.Title == "Printer").CanHideUnset);

        await actions.HideUnsetActionsCommand.ExecuteAsync(macros);

        Assert.Equal([Unset.Id, "macro:OTHER"], commands.Hidden.Order(StringComparer.Ordinal).Reverse());
        var left = actions.Groups.Single(g => g.Title == "Macros");
        Assert.Equal(["HOME_LAZY"], left.Items.Select(i => i.Name));
        Assert.Equal((false, false), (left.HasSetupNotice, left.CanHideUnset));

        actions.IsEditing = true;
        var editing = actions.Groups.Single(g => g.Title == "Macros");
        Assert.Equal((3, false), (editing.Items.Count, editing.CanHideUnset));
    }

    [Fact]
    public async Task Hide_all_is_not_offered_to_users_who_may_not_manage_the_printer()
    {
        var (actions, commands, _) = Create(As(Permission.View, Permission.ControlPrint), actions: [Unset]);
        await actions.LoadCommand.ExecuteAsync(null);
        var macros = Assert.Single(actions.Groups);

        await actions.HideUnsetActionsCommand.ExecuteAsync(macros);

        Assert.Equal((true, false), (macros.HasSetupNotice, macros.CanHideUnset));
        Assert.Empty(commands.Hidden);
    }

    [Fact]
    public async Task Hide_all_that_fails_midway_reports_it_once_and_shows_what_is_left()
    {
        var notifications = new PrinterPageTabsTests.RecordingNotifications();
        var (actions, commands, _) = Create(
            notifications: notifications,
            actions: [Unset, Unset with { Id = "macro:B", Name = "B" }, Unset with { Id = "macro:C", Name = "C" }]);
        commands.RefusesToHide = "macro:B";
        await actions.LoadCommand.ExecuteAsync(null);

        await actions.HideUnsetActionsCommand.ExecuteAsync(Assert.Single(actions.Groups));

        Assert.Equal([Unset.Id], commands.Hidden);
        Assert.Equal("The printer hides too many actions.", Assert.Single(notifications.Errors).Message);
        var left = Assert.Single(actions.Groups);
        Assert.Equal(["B", "C"], left.Items.Select(i => i.Name));
        Assert.Equal("2 macros need setup before they can run.", left.SetupNotice);
    }

    [Fact]
    public async Task A_choice_written_with_numbers_is_saved_with_the_numbers_each_choice_stands_for()
    {
        var commands = new PrinterPageTabsTests.FakeCommands();
        var editor = new UserActionEditorViewModel(Guid.NewGuid(), commands) { Name = "Preheat", Gcode = "M104 S{material.nozzle}\nM140 S{material.bed}" };
        editor.AddParameterCommand.Execute(null);
        var material = Assert.Single(editor.Parameters);
        material.Key = "material";
        material.Type = SettingFieldType.Choice;
        material.ChoicesHaveValues = true;
        material.NamedChoices = "PLA: nozzle=200, bed=60\nPETG: nozzle=240, bed=80";
        material.DefaultValue = "PLA";

        // Outside a dialog the editor cannot close itself, so only what it sent is checked.
        await editor.SaveCommand.ExecuteAsync(null);

        var saved = Assert.Single(commands.Saved);
        Assert.Equal(["PLA", "PETG"], Assert.Single(saved.Parameters).Choices);
        Assert.Equal(["M104 S240", "M140 S80"], UserPrinterActionRules.Render(saved, new Dictionary<string, string> { ["material"] = "PETG" }));

        var reopened = Assert.Single(new UserActionEditorViewModel(Guid.NewGuid(), commands, saved).Parameters);
        Assert.Equal((true, "PLA: nozzle=200, bed=60" + Environment.NewLine + "PETG: nozzle=240, bed=80"), (reopened.ChoicesHaveValues, reopened.NamedChoices));
    }

    [Theory]
    [InlineData("PLA nozzle=200", "after a colon")]
    [InlineData("PLA: nozzle hot", "a name and a number")]
    public async Task A_choice_line_the_editor_cannot_read_is_shown_without_asking_the_backend(string line, string expected)
    {
        var commands = new PrinterPageTabsTests.FakeCommands();
        var editor = new UserActionEditorViewModel(Guid.NewGuid(), commands) { Name = "Preheat", Gcode = "M104 S{material.nozzle}" };
        editor.AddParameterCommand.Execute(null);
        var material = editor.Parameters[0];
        (material.Key, material.Type, material.ChoicesHaveValues, material.NamedChoices) = ("material", SettingFieldType.Choice, true, line);

        await editor.SaveCommand.ExecuteAsync(null);

        Assert.Contains(editor.Errors, e => e.Contains(expected, StringComparison.Ordinal));
        Assert.Empty(commands.Saved);
    }

    private static readonly Permission[] Admin = [Permission.View, Permission.ControlPrint, Permission.SendCommands, Permission.ManagePrinters];

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    public async Task The_connectors_actions_are_customized_only_in_Expert_mode_by_users_who_may_send_commands(bool expert, bool mayCommand, bool canCustomize)
    {
        var granted = mayCommand ? Admin : [Permission.View, Permission.ControlPrint, Permission.ManagePrinters];
        var (actions, commands, _) = Create(As(granted), actions: [Home, Light, Warm]);
        commands.Overrides["light"] = new PrinterActionOverride("light") { Color = "D64545" };
        await actions.LoadCommand.ExecuteAsync(null);

        actions.IsExpertMode = expert;

        Assert.Equal([canCustomize, canCustomize, false], actions.Actions.Select(a => a.CanCustomize));
        Assert.Equal([false, true, false], actions.Actions.Select(a => a.IsCustomized));
    }

    [Fact]
    public async Task A_customized_action_shows_once_the_agent_has_the_change()
    {
        var (actions, commands, _) = Create(As(Admin), actions: [Home]);
        await actions.LoadCommand.ExecuteAsync(null);
        actions.IsExpertMode = true;
        PrinterActionOverride? change = null;
        actions.AskToCustomize = (title, dialog) =>
        {
            Assert.Equal("Customize HOME_LAZY", title);
            dialog.Name = "Home";
            dialog.Color.Selected = ActionColorPickerViewModel.Palette[2];
            change = dialog.ToOverride();
            commands.Overrides[change.ActionId] = change;
            return Task.FromResult<PrinterActionOverride?>(change);
        };
        var waits = 0;

        // The agent shows the change from the third read on, as when the outbox delivers it a moment after the save.
        actions.Delay = _ =>
        {
            if (++waits == 2)
            {
                commands.ActionList[0] = PrinterActionOverrideRules.Apply(Home, change);
            }

            return Task.CompletedTask;
        };

        await actions.CustomizeActionCommand.ExecuteAsync(actions.Actions.Single());

        var home = actions.Actions.Single();
        Assert.Equal(("Home", "#4C9AFF", true), (home.Name, home.Color, home.IsCustomized));
        Assert.Equal(2, waits);
    }

    [Fact]
    public async Task The_customize_dialog_keeps_what_is_left_empty_and_sends_only_what_the_user_changed()
    {
        var commands = new PrinterPageTabsTests.FakeCommands();
        var dialog = new PrinterActionCustomizeViewModel(Guid.NewGuid(), commands, Home);
        Assert.Equal(("HOME_LAZY", "As the printer says (Asks first)", false), (dialog.NamePlaceholder, dialog.SelectedDanger.Label, dialog.CanReset));
        Assert.True(PrinterActionOverrideRules.IsEmpty(dialog.ToOverride()));

        dialog.SelectedDanger = dialog.DangerChoices.Single(c => c.Danger == PrinterActionDanger.Low);
        dialog.KeepStates = false;
        dialog.States.Exact.Single(s => s.State == UniversalPrinterState.Paused).IsChecked = true;

        // Outside a dialog it cannot close itself, so only what it sent is checked.
        await dialog.SaveCommand.ExecuteAsync(null);

        var sent = Assert.Single(commands.Overrides.Values);
        Assert.Equal(new PrinterActionOverride(Home.Id) { Danger = PrinterActionDanger.Low, AvailableStates = sent.AvailableStates }, sent);
        Assert.Equal([UniversalPrinterState.Idle, UniversalPrinterState.Paused], sent.AvailableStates);
    }

    [Fact]
    public async Task A_change_the_dialog_can_see_is_wrong_is_shown_without_asking_the_backend()
    {
        var commands = new PrinterPageTabsTests.FakeCommands();
        var dialog = new PrinterActionCustomizeViewModel(Guid.NewGuid(), commands, Home) { Icon = "Fire!", KeepStates = false };
        foreach (var state in dialog.States.Exact)
        {
            state.IsChecked = false;
        }

        await dialog.SaveCommand.ExecuteAsync(null);

        Assert.Equal(2, dialog.Errors.Count);
        Assert.Empty(commands.Overrides);
    }

    [Fact]
    public void A_new_action_may_run_when_the_printer_is_ready_including_after_a_failed_print()
    {
        var editor = new UserActionEditorViewModel(Guid.NewGuid(), new PrinterPageTabsTests.FakeCommands());

        Assert.False(editor.States.ShowsExact);
        Assert.Equal(["Ready"], editor.States.Groups.Where(g => g.IsChecked).Select(g => g.Label));
        Assert.Equal(
            [UniversalPrinterState.Idle, UniversalPrinterState.Completed, UniversalPrinterState.Cancelled, UniversalPrinterState.Failed],
            editor.ToAction().AvailableStates);
        Assert.Equal("Runs when the printer is ready.", editor.States.Summary);
    }

    [Fact]
    public void Group_chips_add_their_states_in_the_order_a_print_goes_through_them()
    {
        var states = new ActionStatesViewModel([]);

        states.Groups.Single(g => g.Group == ActionStateGroup.Paused).IsChecked = true;
        states.Groups.Single(g => g.Group == ActionStateGroup.Printing).IsChecked = true;

        Assert.Equal([UniversalPrinterState.Preparing, UniversalPrinterState.Printing, UniversalPrinterState.Paused], states.Selected);
        Assert.Equal("Runs when the printer is printing or paused.", states.Summary);
    }

    [Fact]
    public void States_that_match_no_whole_groups_open_as_exact_states_and_are_kept_as_they_are()
    {
        var states = new ActionStatesViewModel([UniversalPrinterState.Idle, UniversalPrinterState.Paused]);

        Assert.True(states.ShowsExact);
        Assert.Equal([UniversalPrinterState.Idle, UniversalPrinterState.Paused], states.Selected);
    }

    [Fact]
    public void Offline_and_Connecting_are_never_offered_or_kept_since_no_action_can_run_then()
    {
        // As a connector may declare them.
        var states = new ActionStatesViewModel([UniversalPrinterState.Offline, UniversalPrinterState.Connecting, .. ActionStateGroup.Ready.States]);

        Assert.False(states.ShowsExact);
        Assert.DoesNotContain(states.Exact, c => c.State is UniversalPrinterState.Offline or UniversalPrinterState.Connecting);
        Assert.Equal(ActionStateGroup.Ready.States.Order(), states.Selected.Order());
    }

    [Fact]
    public void Switching_between_groups_and_exact_states_keeps_whole_groups_only()
    {
        var states = new ActionStatesViewModel(ActionStateGroup.Ready.States);

        states.SwitchViewCommand.Execute(null);
        Assert.Equal(ActionStateGroup.Ready.States.Order(), states.Selected.Order());
        states.Exact.Single(c => c.State == UniversalPrinterState.Completed).IsChecked = false;
        states.Exact.Single(c => c.State == UniversalPrinterState.Paused).IsChecked = true;
        states.SwitchViewCommand.Execute(null);

        Assert.Equal([UniversalPrinterState.Paused], states.Selected);
    }

    [Fact]
    public void Every_icon_the_picker_offers_is_one_the_app_can_draw()
    {
        Assert.Equal(25, ActionIconChoice.Common.Count);
        Assert.Equal(ActionIconChoice.Common.Count, ActionIconChoice.Common.Select(c => c.Name).Distinct().Count());
        Assert.All(ActionIconChoice.Common, c => Assert.NotEqual(PrinterActionIconKeys.Generic, c.Key));
    }

    [Fact]
    public async Task A_drop_saves_the_whole_order_and_leaves_the_other_groups_in_place()
    {
        var (actions, commands, _) = Create(As(Admin), actions: [Light, Home, Purge, Warm]);
        await actions.LoadCommand.ExecuteAsync(null);
        actions.IsEditing = true;
        var light = actions.Actions.First();

        await actions.DropActionCommand.ExecuteAsync(new PrinterActionDrop(light, actions.Actions.Single(a => a.Name == "Purge"), true));

        Assert.Equal(["macro:HOME_LAZY", "purge", "light", "user:0193c0de000070008000000000000001"], Assert.Single(commands.Orders));
        Assert.Equal([("Printer", ["Purge", "Light"]), ("Macros", ["HOME_LAZY"]), ("Custom", ["Warm up"])], GroupsOf(actions));
    }

    [Fact]
    public async Task No_drop_is_taken_while_one_is_saved_and_the_order_keeps_actions_the_user_may_not_run()
    {
        var (actions, commands, _) = Create(As(Permission.View, Permission.ControlPrint, Permission.ManagePrinters), actions: [Light, Purge, Home, Fan]);
        await actions.LoadCommand.ExecuteAsync(null);
        Assert.DoesNotContain(actions.Actions, a => a.Action.Id == Purge.Id);
        actions.IsEditing = true;
        var light = actions.Actions.First();
        var fan = actions.Actions.Single(a => a.Action.Id == Fan.Id);
        commands.OrderGate = new TaskCompletionSource();

        var first = actions.DropActionCommand.ExecuteAsync(new PrinterActionDrop(light, fan, true));
        Assert.False(actions.CanDrop(new PrinterActionDrop(fan, light, true)));
        await actions.DropActionCommand.ExecuteAsync(new PrinterActionDrop(fan, light, true));
        commands.OrderGate.SetResult();
        await first;

        Assert.Equal(["purge", "macro:HOME_LAZY", "fan", "light"], Assert.Single(commands.Orders));
        Assert.True(actions.CanDrop(new PrinterActionDrop(light, fan, false)));
    }

    [Theory]
    [InlineData("purge", true)]
    [InlineData("macro:HOME_LAZY", false)]
    public async Task Only_a_dangerous_action_is_confirmed_with_a_warning(string id, bool dangerous)
    {
        var (actions, commands, _) = Create(As(Admin), actions: [Home, Purge]);
        ConfirmViewModel? shown = null;
        actions.AskToConfirm = (_, confirm) =>
        {
            shown = confirm;
            return Task.FromResult(true);
        };
        await actions.LoadCommand.ExecuteAsync(null);

        await actions.Actions.Single(a => a.Action.Id == id).RunCommand.ExecuteAsync(null);

        Assert.NotNull(shown);
        Assert.Equal(dangerous, shown.HasWarning);
        Assert.Single(commands.Runs);
    }

    [Theory]
    [InlineData(PrinterActionDanger.Low, false)]
    [InlineData(PrinterActionDanger.High, false)]
    [InlineData(PrinterActionDanger.Low, true)]
    [InlineData(PrinterActionDanger.High, true)]
    public void A_danger_level_says_who_may_run_it_only_where_others_share_the_workspace(PrinterActionDanger danger, bool shared)
    {
        var help = ActionDangerChoice.Explain(danger, shared);

        Assert.Equal(shared, help.Contains("can run it", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_change_that_leaves_the_printers_action_looking_the_same_is_not_waited_for()
    {
        var (actions, commands, _) = Create(As(Admin), actions: [Home]);
        await actions.LoadCommand.ExecuteAsync(null);
        actions.IsExpertMode = true;
        actions.AskToCustomize = (_, _) => Task.FromResult<PrinterActionOverride?>(new PrinterActionOverride(Home.Id) { Name = Home.Name });
        var reads = commands.ActionRequests;

        await actions.CustomizeActionCommand.ExecuteAsync(actions.Actions.Single());

        Assert.Equal(reads, commands.ActionRequests);
    }

    [Fact]
    public async Task Only_users_who_may_manage_the_printer_move_actions()
    {
        var (actions, commands, _) = Create(As(Permission.View, Permission.ControlPrint, Permission.SendCommands), actions: [Light, Purge]);
        await actions.LoadCommand.ExecuteAsync(null);
        actions.IsEditing = true;
        var drop = new PrinterActionDrop(actions.Actions.First(), actions.Actions.Last(), true);

        await actions.DropActionCommand.ExecuteAsync(drop);

        Assert.False(actions.CanDrop(drop));
        Assert.Empty(commands.Orders);
    }

    [Theory]
    [InlineData("3fb68b", "#3fb68b")]
    [InlineData("#3FB68B", null)]
    [InlineData("red", null)]
    [InlineData(null, null)]
    public void An_action_is_drawn_in_its_colour_only_when_it_is_six_hex_digits(string? color, string? expected)
    {
        var item = new PrinterActionItemViewModel(Light with { Color = color }, (_, _) => Task.CompletedTask);

        Assert.Equal((expected, expected is not null), (item.Color, item.HasColor));
    }

    [Fact]
    public async Task The_editor_saves_any_danger_level_and_a_colour_and_shows_them_again()
    {
        var commands = new PrinterPageTabsTests.FakeCommands();
        var editor = new UserActionEditorViewModel(Guid.NewGuid(), commands) { Name = "Lights on", Gcode = "SET_LED LED=chamber WHITE=1" };
        Assert.Equal(PrinterActionDanger.High, editor.SelectedDanger.Danger);
        editor.SelectedDanger = UserActionEditorViewModel.DangerChoices[0];
        editor.Color.Selected = ActionColorPickerViewModel.Palette[7];

        await editor.SaveCommand.ExecuteAsync(null);

        var saved = Assert.Single(commands.Saved);
        Assert.Equal((PrinterActionDanger.Low, "E0B03A"), (saved.Danger, saved.Color));
        var reopened = new UserActionEditorViewModel(Guid.NewGuid(), commands, saved);
        Assert.Equal((PrinterActionDanger.Low, "Yellow"), (reopened.SelectedDanger.Danger, reopened.Color.Selected?.Label));
    }
}
