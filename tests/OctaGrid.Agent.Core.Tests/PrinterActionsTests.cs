using OctaGrid.Agent.Core.Connectors;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;

using OctaGrid.Protocol.AgentLink.Notifications;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Agent.Core.Tests;

/// <summary>
/// The agent runs only an action the printer's connector lists, in one of the action's states, for a user allowed to run
/// one that dangerous, with values that fit it. Anything else never reaches the connector.
/// </summary>
public sealed class PrinterActionsTests : IAsyncDisposable
{
    private const string ConnectorId = "acme.fake";

    private static readonly IReadOnlyDictionary<string, string> NoValues = new Dictionary<string, string>();

    private static readonly PrinterActionDescriptor Light =
        new("light", "Light", PrinterActionKind.Toggle, PrinterActionDanger.Low, Enum.GetValues<UniversalPrinterState>());

    private static readonly PrinterActionDescriptor Purge =
        new("purge", "Purge", PrinterActionKind.Button, PrinterActionDanger.Medium, [UniversalPrinterState.Idle])
        {
            Parameters = [new SettingField("length", "Length", SettingFieldType.Number) { Minimum = 1, Maximum = 100 }],
        };

    private static readonly PrinterActionDescriptor PowerOff =
        new("power-off", "Power off", PrinterActionKind.Button, PrinterActionDanger.High, [UniversalPrinterState.Idle]);

    // As a connector lists a macro it found: it cannot tell when it is safe to run.
    private static readonly PrinterActionDescriptor Macro =
        new("macro:HOME_LAZY", "HOME_LAZY", PrinterActionKind.Button, PrinterActionDanger.Medium, []);

    private readonly ActionSession _session = new([Light, Purge, PowerOff, Macro]);
    private readonly Guid _printerId = Guid.NewGuid();
    private PrinterOrchestrator? _orchestrator;

    public async ValueTask DisposeAsync()
    {
        if (_orchestrator is not null)
        {
            await _orchestrator.DisposeAsync();
        }
    }

    private async Task<PrinterOrchestrator> Start(
        IPrinterSession session,
        UniversalPrinterState state = UniversalPrinterState.Idle,
        List<PrinterActionsOffered>? offered = null)
    {
        _orchestrator = new PrinterOrchestrator(
            new ConnectorRegistry().Add(new FakeConnector(ConnectorId, _ => session)),
            new FakeTelemetry(),
            dataRoot: Path.Combine(Path.GetTempPath(), "octagrid-tests"));
        if (offered is not null)
        {
            _orchestrator.ActionsOffered += offered.Add;
        }

        await _orchestrator.ApplyProfilesAsync([new PrinterProfile(_printerId, ConnectorId, new Dictionary<string, string>())]);
        if (session is ActionSession actions)
        {
            await actions.Started;
            actions.Report(_printerId, state);
        }

        return _orchestrator;
    }

    [Fact]
    public async Task An_action_that_fits_reaches_the_connector()
    {
        var orchestrator = await Start(_session);
        var run = new PrinterActionRun("purge", new Dictionary<string, string> { ["length"] = "30" });

        await orchestrator.RunActionAsync(_printerId, run, PrinterActionDanger.Medium, CancellationToken.None);

        Assert.Equal([run], _session.Runs);
    }

    [Fact]
    public async Task An_action_is_refused_outside_its_states_as_the_printer_last_reported_them()
    {
        var orchestrator = await Start(_session, UniversalPrinterState.Printing);
        var run = new PrinterActionRun("purge", new Dictionary<string, string> { ["length"] = "30" });

        var refused = await Assert.ThrowsAsync<ActionUnavailableException>(
            () => orchestrator.RunActionAsync(_printerId, run, PrinterActionDanger.High, CancellationToken.None));

        Assert.Contains("Printing", refused.Message);
        Assert.Empty(_session.Runs);
    }

    [Fact]
    public async Task An_action_without_states_is_refused_until_a_user_sets_it_up()
    {
        var orchestrator = await Start(_session);

        var refused = await Assert.ThrowsAsync<ActionUnavailableException>(
            () => orchestrator.RunActionAsync(_printerId, new PrinterActionRun(Macro.Id, NoValues), PrinterActionDanger.High, CancellationToken.None));

        Assert.Contains("not set up", refused.Message);
        Assert.Empty(_session.Runs);
    }

    [Fact]
    public async Task The_connectors_action_ids_are_reported_when_the_printer_comes_online_and_after_the_first_settings_push_only_when_they_change()
    {
        var offered = new List<PrinterActionsOffered>();
        var orchestrator = await Start(_session, offered: offered);
        string[] all = ["light", "macro:HOME_LAZY", "power-off", "purge"];

        _session.Report(_printerId, UniversalPrinterState.Offline);
        _session.Report(_printerId, UniversalPrinterState.Idle);
        _session.ChangeActions([Light, Purge, PowerOff, Macro]);
        _session.ChangeActions([Purge, Light]);
        _session.ChangeActions([Light, Purge]);
        orchestrator.SetActionSettings(new Dictionary<Guid, PrinterActionSettings>());
        orchestrator.SetActionSettings(new Dictionary<Guid, PrinterActionSettings>());

        Assert.Equal<string[]>([all, ["light", "purge"], ["light", "purge"]], offered.Select(o => o.ActionIds.ToArray()));
        Assert.All(offered, o => Assert.Equal(_printerId, o.PrinterId));
    }

    [Fact]
    public async Task A_changed_setting_of_a_printer_is_announced_once_the_agent_lists_it()
    {
        var orchestrator = await Start(_session);
        var announced = new List<Guid>();
        orchestrator.ActionsChanged += changed => announced.Add(changed.PrinterId);

        orchestrator.SetActionSettings(Settings("drop"));
        orchestrator.SetActionSettings(Settings("drop"));
        Assert.Equal([_printerId], announced);

        orchestrator.SetActionSettings(Settings("fire"));
        Assert.Equal([_printerId, _printerId], announced);

        // Each push holds the settings of every printer, so another one changes each time.
        Dictionary<Guid, PrinterActionSettings> Settings(string icon) => new()
        {
            [_printerId] = new() { Overrides = [new PrinterActionOverride("purge") { Icon = icon }] },
            [Guid.NewGuid()] = new() { Order = ["light"] },
        };
    }

    [Theory]
    [InlineData("old")]
    [InlineData(null)]
    public async Task A_setup_made_for_other_code_keeps_its_look_but_not_its_danger_and_states(string? savedRevision)
    {
        var edited = Macro with { Revision = "new" };
        var session = new ActionSession([edited]);
        var orchestrator = await Start(session);
        orchestrator.SetActionSettings(new Dictionary<Guid, PrinterActionSettings>
        {
            [_printerId] = new()
            {
                Overrides =
                [
                    new PrinterActionOverride(Macro.Id)
                    {
                        Name = "Home", Danger = PrinterActionDanger.Low, AvailableStates = [UniversalPrinterState.Idle], Revision = savedRevision,
                    },
                ],
            },
        });

        var listed = Assert.Single(await orchestrator.GetActionsAsync(_printerId, CancellationToken.None));

        Assert.Equal(("Home", PrinterActionDanger.Medium), (listed.Name, listed.Danger));
        Assert.Empty(listed.AvailableStates);
        await Assert.ThrowsAsync<ActionUnavailableException>(
            () => orchestrator.RunActionAsync(_printerId, new PrinterActionRun(Macro.Id, NoValues), PrinterActionDanger.High, CancellationToken.None));
    }

    [Fact]
    public async Task An_action_declared_for_every_state_runs_while_printing()
    {
        var orchestrator = await Start(_session, UniversalPrinterState.Printing);

        await orchestrator.RunActionAsync(_printerId, new PrinterActionRun("light", NoValues, On: false), PrinterActionDanger.Low, CancellationToken.None);

        Assert.Single(_session.Runs);
    }

    [Theory]
    [InlineData("power-off", PrinterActionDanger.Medium)]
    [InlineData("purge", PrinterActionDanger.Low)]
    public async Task An_action_more_dangerous_than_the_user_may_run_is_forbidden(string actionId, PrinterActionDanger maxDanger)
    {
        var orchestrator = await Start(_session);
        var values = actionId == "purge" ? new Dictionary<string, string> { ["length"] = "30" } : NoValues;

        await Assert.ThrowsAsync<ForbiddenException>(
            () => orchestrator.RunActionAsync(_printerId, new PrinterActionRun(actionId, values), maxDanger, CancellationToken.None));

        Assert.Empty(_session.Runs);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("101")]
    [InlineData("NaN")]
    [InlineData("30\nG28")]
    public async Task A_value_outside_what_the_action_declares_never_reaches_the_connector(string length)
    {
        var orchestrator = await Start(_session);
        var run = new PrinterActionRun("purge", new Dictionary<string, string> { ["length"] = length });

        var refused = await Assert.ThrowsAsync<ValidationException>(
            () => orchestrator.RunActionAsync(_printerId, run, PrinterActionDanger.High, CancellationToken.None));

        Assert.Contains("length", refused.Errors.Keys);
        Assert.Empty(_session.Runs);
    }

    [Fact]
    public async Task An_action_the_connector_does_not_list_is_not_found()
    {
        var orchestrator = await Start(_session);

        await Assert.ThrowsAsync<NotFoundException>(
            () => orchestrator.RunActionAsync(_printerId, new PrinterActionRun("G28", NoValues), PrinterActionDanger.High, CancellationToken.None));

        Assert.Empty(_session.Runs);
    }

    [Fact]
    public async Task A_printer_whose_connector_has_no_actions_lists_none_and_runs_none()
    {
        var orchestrator = await Start(new MinimalSession());

        Assert.Empty(await orchestrator.GetActionsAsync(_printerId, CancellationToken.None));
        await Assert.ThrowsAsync<ValidationException>(
            () => orchestrator.RunActionAsync(_printerId, new PrinterActionRun("light", NoValues, On: true), PrinterActionDanger.High, CancellationToken.None));
    }

    [Fact]
    public async Task A_printer_without_a_session_fails_as_not_found()
    {
        var orchestrator = await Start(_session);

        await Assert.ThrowsAsync<NotFoundException>(() => orchestrator.GetActionsAsync(Guid.NewGuid(), CancellationToken.None));
        await Assert.ThrowsAsync<NotFoundException>(
            () => orchestrator.RunActionAsync(Guid.NewGuid(), new PrinterActionRun("light", NoValues, On: true), PrinterActionDanger.High, CancellationToken.None));
    }

    [Theory]
    [InlineData(UniversalPrinterState.Idle, "60", true)]
    [InlineData(UniversalPrinterState.Idle, "200", false)]
    [InlineData(UniversalPrinterState.Printing, "60", false)]
    public async Task A_users_action_reaches_a_printer_without_a_console_whole_once_it_is_checked(UniversalPrinterState state, string bed, bool runs)
    {
        var session = new GcodeSession();
        var orchestrator = await Start(session, state);
        var action = new UserPrinterAction(Guid.NewGuid(), "Preheat", "G28\nM140 S{bed}", PrinterActionDanger.Medium, [UniversalPrinterState.Idle])
        {
            Parameters = [new SettingField("bed", "Bed", SettingFieldType.Number) { Minimum = 0, Maximum = 110 }],
        };
        orchestrator.SetActionSettings(new Dictionary<Guid, PrinterActionSettings> { [_printerId] = new() { UserActions = [action] } });
        var run = new PrinterActionRun(UserPrinterActionRules.ActionIdOf(action.Id), new Dictionary<string, string> { ["bed"] = bed });

        Assert.Contains(await orchestrator.GetActionsAsync(_printerId, CancellationToken.None), a => a.Id == run.ActionId);
        var failure = await Record.ExceptionAsync(() => orchestrator.RunActionAsync(_printerId, run, PrinterActionDanger.Medium, CancellationToken.None));

        Assert.Equal(runs, failure is null);
        Assert.Equal<IReadOnlyList<string>>(runs ? [["G28", "M140 S60"]] : [], session.Gcode);
        Assert.Empty(session.Runs);
    }

    [Fact]
    public async Task A_users_action_is_not_offered_by_a_printer_whose_connector_takes_no_commands()
    {
        var orchestrator = await Start(_session);
        var action = new UserPrinterAction(Guid.NewGuid(), "Home", "G28", PrinterActionDanger.Medium, [UniversalPrinterState.Idle]);
        orchestrator.SetActionSettings(new Dictionary<Guid, PrinterActionSettings> { [_printerId] = new() { UserActions = [action] } });

        var offered = await orchestrator.GetActionsAsync(_printerId, CancellationToken.None);

        Assert.DoesNotContain(offered, a => a.Source == PrinterActionSource.UserDefined);
        await Assert.ThrowsAsync<NotFoundException>(() => orchestrator.RunActionAsync(
            _printerId, new PrinterActionRun(UserPrinterActionRules.ActionIdOf(action.Id), NoValues), PrinterActionDanger.High, CancellationToken.None));
    }

    [Fact]
    public async Task Actions_are_listed_as_users_changed_and_ordered_them()
    {
        var orchestrator = await Start(_session);
        orchestrator.SetActionSettings(new Dictionary<Guid, PrinterActionSettings>
        {
            [_printerId] = new()
            {
                Overrides = [new PrinterActionOverride("purge") { Name = " Prime ", Icon = "drop", Color = "3FB68B" }],
                Order = ["power-off", "purge"],
            },
        });

        var listed = await orchestrator.GetActionsAsync(_printerId, CancellationToken.None);

        Assert.Equal(["power-off", "purge", "light", "macro:HOME_LAZY"], listed.Select(a => a.Id));
        var purge = listed[1];
        Assert.Equal(("Prime", "drop", "3FB68B"), (purge.Name, purge.Icon, purge.Color));
        Assert.Equal(Purge.Parameters, purge.Parameters);
    }

    [Fact]
    public async Task A_changed_danger_and_states_decide_who_runs_an_action_and_when()
    {
        var orchestrator = await Start(_session, UniversalPrinterState.Paused);
        orchestrator.SetActionSettings(new Dictionary<Guid, PrinterActionSettings>
        {
            [_printerId] = new()
            {
                Overrides =
                [
                    new PrinterActionOverride("purge") { Danger = PrinterActionDanger.Low, AvailableStates = [UniversalPrinterState.Paused] },
                    new PrinterActionOverride("light") { Danger = PrinterActionDanger.High },
                ],
            },
        });
        var purge = new PrinterActionRun("purge", new Dictionary<string, string> { ["length"] = "30" });

        await orchestrator.RunActionAsync(_printerId, purge, PrinterActionDanger.Low, CancellationToken.None);
        await Assert.ThrowsAsync<ForbiddenException>(() => orchestrator.RunActionAsync(
            _printerId, new PrinterActionRun("light", NoValues, On: true), PrinterActionDanger.Medium, CancellationToken.None));

        Assert.Equal([purge], _session.Runs);
    }

    [Fact]
    public async Task With_two_changes_of_one_action_the_list_and_a_run_both_follow_the_last()
    {
        var orchestrator = await Start(_session);
        orchestrator.SetActionSettings(new Dictionary<Guid, PrinterActionSettings>
        {
            [_printerId] = new()
            {
                Overrides =
                [
                    new PrinterActionOverride("light") { Danger = PrinterActionDanger.Low },
                    new PrinterActionOverride("light") { Danger = PrinterActionDanger.High },
                ],
            },
        });

        var listed = await orchestrator.GetActionsAsync(_printerId, CancellationToken.None);

        Assert.Equal(PrinterActionDanger.High, listed.Single(a => a.Id == "light").Danger);
        await Assert.ThrowsAsync<ForbiddenException>(() => orchestrator.RunActionAsync(
            _printerId, new PrinterActionRun("light", NoValues, On: true), PrinterActionDanger.Medium, CancellationToken.None));
    }

    [Fact]
    public async Task A_change_that_breaks_the_rules_is_not_applied()
    {
        var orchestrator = await Start(_session);
        orchestrator.SetActionSettings(new Dictionary<Guid, PrinterActionSettings>
        {
            [_printerId] = new() { Overrides = [new PrinterActionOverride("power-off") { Danger = PrinterActionDanger.Low, AvailableStates = [] }] },
        });

        var listed = await orchestrator.GetActionsAsync(_printerId, CancellationToken.None);

        Assert.Equal(PowerOff, listed.Single(a => a.Id == "power-off"));
        await Assert.ThrowsAsync<ForbiddenException>(() => orchestrator.RunActionAsync(
            _printerId, new PrinterActionRun("power-off", NoValues), PrinterActionDanger.Low, CancellationToken.None));
    }

    private sealed class GcodeSession : ActionSession, IUserActions
    {
        public GcodeSession()
            : base([Light])
        {
        }

        public List<IReadOnlyList<string>> Gcode { get; } = [];

        public Task RunGcodeAsync(IReadOnlyList<string> commands, CancellationToken cancellationToken)
        {
            Gcode.Add(commands);
            return Task.CompletedTask;
        }
    }

    private class ActionSession : IPrinterSession, IPrinterActions
    {
        private IReadOnlyList<PrinterActionDescriptor> _actions;
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private ITelemetrySink? _telemetry;

        public ActionSession(IReadOnlyList<PrinterActionDescriptor> actions)
        {
            _actions = actions;
        }

        public List<PrinterActionRun> Runs { get; } = [];

        public Task Started => _started.Task;

        public void Report(Guid printerId, UniversalPrinterState state) =>
            _telemetry!.Send(new PrinterTelemetry(printerId) { State = state });

        public event EventHandler? ActionsChanged;

        public void ChangeActions(IReadOnlyList<PrinterActionDescriptor> actions)
        {
            _actions = actions;
            ActionsChanged?.Invoke(this, EventArgs.Empty);
        }

        public async Task RunAsync(ITelemetrySink telemetry, CancellationToken cancellationToken)
        {
            _telemetry = telemetry;
            _started.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        public Task<IReadOnlyList<PrinterActionDescriptor>> GetActionsAsync(CancellationToken cancellationToken) =>
            Task.FromResult(_actions);

        public Task RunActionAsync(PrinterActionRun run, CancellationToken cancellationToken)
        {
            Runs.Add(run);
            return Task.CompletedTask;
        }

        public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken cancellationToken) =>
            Task.FromResult(ConnectionTestResult.Ok());

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
