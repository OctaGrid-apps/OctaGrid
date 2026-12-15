using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Client.ViewModels;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Permissions;

namespace OctaGrid.Client.Tests;

/// <summary>The Actions card of the printer page: what it lists, when an action can run, and what is confirmed first.</summary>
public class PrinterActionsTests
{
    private static readonly PrinterActionDescriptor Light =
        new("light", "Light", PrinterActionKind.Toggle, PrinterActionDanger.Low, Enum.GetValues<UniversalPrinterState>()) { IsOn = false };

    private static readonly PrinterActionDescriptor Home =
        new("macro:HOME_LAZY", "HOME_LAZY", PrinterActionKind.Button, PrinterActionDanger.Medium, [UniversalPrinterState.Idle])
        {
            Source = PrinterActionSource.Discovered,
        };

    private static readonly PrinterActionDescriptor Purge =
        new("purge", "Purge", PrinterActionKind.Button, PrinterActionDanger.High, [UniversalPrinterState.Idle]);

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
            AskToConfirm = (title, _, _) =>
            {
                asked.Add(title);
                return Task.FromResult(confirm);
            },
        };
        return (vm, commands, asked);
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
    public async Task A_low_danger_toggle_runs_without_asking_and_shows_the_new_state()
    {
        var (actions, commands, asked) = Create(actions: [Light]);
        await actions.LoadCommand.ExecuteAsync(null);
        var light = actions.Actions.Single();

        await light.ToggleCommand.ExecuteAsync(null);

        Assert.Empty(asked);
        var run = Assert.Single(commands.Runs);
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
    public void An_unknown_icon_key_is_drawn_with_the_generic_icon()
    {
        Assert.Equal(PrinterActionIconKeys.Generic, PrinterActionIconKeys.For("rocket"));
        Assert.NotEqual(PrinterActionIconKeys.Generic, PrinterActionIconKeys.For(PrinterActionIcons.Light));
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
    public void The_page_reads_the_actions_again_when_the_printer_connects()
    {
        var (page, commands, item) = PrinterPageTabsTests.Create(ConnectorCapabilities.Actions);
        item.State = UniversalPrinterState.Offline;

        item.State = UniversalPrinterState.Idle;

        Assert.Equal(2, commands.ActionRequests);
        Assert.Equal(UniversalPrinterState.Idle, page.PrinterActions.State);
    }
}
