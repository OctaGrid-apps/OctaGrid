using System.Text.Json;
using Microsoft.Extensions.Logging;
using OctaGrid.Agent.Core.Connectors;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;

using OctaGrid.Protocol;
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
        List<PrinterActionsOffered>? offered = null,
        IPrinterSession? replacement = null,
        SettingField? address = null,
        ILoggerFactory? loggers = null)
    {
        var first = true;
        _orchestrator = new PrinterOrchestrator(
            new ConnectorRegistry().Add(new FakeConnector(ConnectorId, _ => first ? session : replacement ?? session, address is null ? [] : [address])),
            new FakeTelemetry(),
            loggerFactory: loggers,
            dataRoot: Path.Combine(Path.GetTempPath(), "octagrid-tests"));
        if (offered is not null)
        {
            _orchestrator.ActionsOffered += offered.Add;
        }

        var settings = address is null ? NoValues : new Dictionary<string, string> { [address.Key] = "http://printer-a.test" };
        await _orchestrator.ApplyProfilesAsync([new PrinterProfile(_printerId, ConnectorId, settings)]);
        first = false;
        if (session is ActionSession actions)
        {
            await actions.Started;
            actions.Report(_printerId, state);
        }

        return _orchestrator;
    }

    private async Task<PrinterActionRun> ConfirmAsync(PrinterActionRun run)
    {
        var listed = await _orchestrator!.GetActionsAsync(_printerId, CancellationToken.None);
        var action = listed.Single(a => a.Id == run.ActionId);
        Assert.Matches("^v1:[A-F0-9]{64}$", action.ConfirmationRevision);
        return run with { ConfirmedRevision = action.ConfirmationRevision };
    }

    private void AssertDispatched(PrinterActionRun expected)
    {
        var sent = Assert.Single(_session.Runs);
        Assert.Equal(expected.Arguments, sent.Arguments);
        Assert.Equal(expected, sent with { Arguments = expected.Arguments });
    }

    [Fact]
    public async Task An_action_that_fits_reaches_the_connector()
    {
        var orchestrator = await Start(_session);
        var run = await ConfirmAsync(new PrinterActionRun("purge", new Dictionary<string, string> { ["length"] = "30" }));

        await orchestrator.RunActionAsync(_printerId, run, PrinterActionDanger.Medium, CancellationToken.None);

        AssertDispatched(run);
    }

    [Fact]
    public async Task An_action_is_refused_outside_its_states_as_the_printer_last_reported_them()
    {
        var orchestrator = await Start(_session, UniversalPrinterState.Printing);
        var run = await ConfirmAsync(new PrinterActionRun("purge", new Dictionary<string, string> { ["length"] = "30" }));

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
    public async Task Reporting_actions_again_sends_a_list_that_became_empty_too()
    {
        var offered = new List<PrinterActionsOffered>();
        var orchestrator = await Start(_session, offered: offered);
        _session.ChangeActions([]);
        offered.Clear();

        orchestrator.ReportActionsAgain();

        Assert.Empty(Assert.Single(offered).ActionIds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_list_that_could_not_be_read_when_actions_were_reported_again_is_sent_the_next_time(bool isEmpty)
    {
        var offered = new List<PrinterActionsOffered>();
        var orchestrator = await Start(_session, offered: offered);
        _session.ChangeActions(isEmpty ? [] : [Light]);
        offered.Clear();
        _session.AfterLookup = () => throw new IOException("The printer did not answer.");
        orchestrator.ReportActionsAgain();
        Assert.Empty(offered);
        _session.AfterLookup = () => Task.CompletedTask;

        orchestrator.ReportActionsAgain();

        Assert.Equal<string>(isEmpty ? [] : [Light.Id], Assert.Single(offered).ActionIds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Actions_reported_again_while_the_printer_is_offline_are_sent_once_it_is_back(bool isEmpty)
    {
        var offered = new List<PrinterActionsOffered>();
        var orchestrator = await Start(_session, offered: offered);
        _session.ChangeActions(isEmpty ? [] : [Light]);
        offered.Clear();
        _session.Report(_printerId, UniversalPrinterState.Offline);
        orchestrator.ReportActionsAgain();
        Assert.Empty(offered);

        _session.Report(_printerId, UniversalPrinterState.Idle);
        _session.Report(_printerId, UniversalPrinterState.Offline);
        _session.Report(_printerId, UniversalPrinterState.Idle);

        Assert.Equal<string>(isEmpty ? [] : [Light.Id], Assert.Single(offered).ActionIds);
    }

    [Fact]
    public async Task Reporting_actions_again_leaves_out_an_empty_list_of_a_printer_that_may_not_have_loaded_it()
    {
        var session = new ActionSession([]);
        var offered = new List<PrinterActionsOffered>();
        var orchestrator = await Start(session, offered: offered);

        orchestrator.ReportActionsAgain();

        Assert.Empty(offered);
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

        var run = await ConfirmAsync(new PrinterActionRun("light", NoValues, On: false));
        await orchestrator.RunActionAsync(_printerId, run, PrinterActionDanger.Low, CancellationToken.None);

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
        var run = await ConfirmAsync(new PrinterActionRun("purge", new Dictionary<string, string> { ["length"] = length }));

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
        var run = await ConfirmAsync(new PrinterActionRun(UserPrinterActionRules.ActionIdOf(action.Id), new Dictionary<string, string> { ["bed"] = bed }));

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
        var purge = await ConfirmAsync(new PrinterActionRun("purge", new Dictionary<string, string> { ["length"] = "30" }));

        await orchestrator.RunActionAsync(_printerId, purge, PrinterActionDanger.Low, CancellationToken.None);
        await Assert.ThrowsAsync<ForbiddenException>(() => orchestrator.RunActionAsync(
            _printerId, new PrinterActionRun("light", NoValues, On: true), PrinterActionDanger.Medium, CancellationToken.None));

        AssertDispatched(purge);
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
            [_printerId] = new() { Overrides = [new PrinterActionOverride("power-off") { Danger = PrinterActionDanger.Low, Color = "red" }] },
        });

        var listed = await orchestrator.GetActionsAsync(_printerId, CancellationToken.None);

        Assert.Equal(PowerOff, listed.Single(a => a.Id == "power-off") with { ConfirmationRevision = null });
        await Assert.ThrowsAsync<ForbiddenException>(() => orchestrator.RunActionAsync(
            _printerId, new PrinterActionRun("power-off", NoValues), PrinterActionDanger.Low, CancellationToken.None));
    }

    [Fact]
    public async Task A_change_with_only_states_this_agent_does_not_know_never_lets_the_action_run()
    {
        var change = JsonSerializer.Deserialize<PrinterActionOverride>(
            """{"actionId":"light","name":"Lamp","danger":"High","availableStates":["Levitating"]}""", ProtocolJson.Options)!;
        var orchestrator = await Start(_session);
        orchestrator.SetActionSettings(new Dictionary<Guid, PrinterActionSettings> { [_printerId] = new() { Overrides = [change] } });

        var light = (await orchestrator.GetActionsAsync(_printerId, CancellationToken.None)).Single(a => a.Id == "light");
        var run = await ConfirmAsync(new PrinterActionRun("light", NoValues, On: true));

        Assert.Equal(("Lamp", PrinterActionDanger.High), (light.Name, light.Danger));
        Assert.Empty(light.AvailableStates);
        await Assert.ThrowsAsync<ActionUnavailableException>(
            () => orchestrator.RunActionAsync(_printerId, run, PrinterActionDanger.High, CancellationToken.None));
        Assert.Empty(_session.Runs);
    }

    [Fact]
    public async Task An_unrelated_toggle_at_handoff_does_not_block_a_confirmed_user_action()
    {
        var session = new GcodeSession();
        var orchestrator = await Start(session);
        var action = new UserPrinterAction(Guid.NewGuid(), "Home", "G28", PrinterActionDanger.Medium, [UniversalPrinterState.Idle]);
        orchestrator.SetActionSettings(new Dictionary<Guid, PrinterActionSettings> { [_printerId] = new() { UserActions = [action] } });
        var run = await ConfirmAsync(new PrinterActionRun(UserPrinterActionRules.ActionIdOf(action.Id), NoValues));

        await orchestrator.RunActionAsync(_printerId, run, PrinterActionDanger.Medium, CancellationToken.None,
            onSending: _ => session.ChangeActions([Light with { IsOn = true }]));

        Assert.Equal(["G28"], Assert.Single(session.Gcode));
        Assert.Empty(session.Runs);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_edit_after_confirmation_never_dispatches_the_replacement(bool userDefined)
    {
        var session = new GcodeSession();
        var orchestrator = await Start(session);
        var action = new UserPrinterAction(Guid.NewGuid(), "Home", "G28", PrinterActionDanger.Medium, [UniversalPrinterState.Idle]);
        var id = userDefined ? UserPrinterActionRules.ActionIdOf(action.Id) : Light.Id;
        void Apply(string script, string name) => orchestrator.SetActionSettings(new Dictionary<Guid, PrinterActionSettings>
        {
            [_printerId] = new()
            {
                UserActions = [action with { Gcode = script }],
                Overrides = [new PrinterActionOverride(Light.Id) { Name = name }],
            },
        });

        Apply("G28", "Lamp");
        var run = await ConfirmAsync(new PrinterActionRun(id, NoValues, userDefined ? null : true));
        Apply("G28 X", "Cabinet light");

        var failure = await Record.ExceptionAsync(() => orchestrator.RunActionAsync(_printerId, run, PrinterActionDanger.High, CancellationToken.None));
        Assert.Empty(session.Gcode);
        Assert.Empty(session.Runs);
        Assert.IsType<ActionChangedException>(failure);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("v1:XYZ")]
    [InlineData("v2:")]
    public async Task An_unverifiable_run_never_reaches_the_connector(string? token)
    {
        var orchestrator = await Start(_session);
        var run = new PrinterActionRun("light", NoValues, true) { ConfirmedRevision = token };

        await Assert.ThrowsAsync<ActionChangedException>(
            () => orchestrator.RunActionAsync(_printerId, run, PrinterActionDanger.High, CancellationToken.None));

        Assert.Empty(_session.Runs);
    }

    [Fact]
    public async Task A_confirmation_covers_the_effective_definition_even_when_the_values_still_fit()
    {
        var orchestrator = await Start(_session);
        var run = await ConfirmAsync(new PrinterActionRun("purge", new Dictionary<string, string> { ["length"] = "30" }));
        var length = Assert.Single(Purge.Parameters);
        PrinterActionDescriptor[] edits =
        [
            Purge with { Name = "Prime" },
            Purge with { Description = "Clear nozzle" },
            Purge with { Danger = PrinterActionDanger.High },
            Purge with { Revision = "new-code" },
            Purge with { AvailableStates = [UniversalPrinterState.Idle, UniversalPrinterState.Paused] },
            Purge with { Parameters = [length with { Maximum = 80 }] },
            Purge with { Parameters = [length with { Minimum = 2 }] },
            Purge with { Parameters = [length with { DefaultValue = "10" }] },
        ];

        foreach (var edit in edits)
        {
            _session.ChangeActions([edit]);
            Assert.NotEqual(run.ConfirmedRevision, (await ConfirmAsync(run)).ConfirmedRevision);
            await Assert.ThrowsAsync<ActionChangedException>(
                () => orchestrator.RunActionAsync(_printerId, run, PrinterActionDanger.High, CancellationToken.None));
            Assert.Empty(_session.Runs);
        }
    }

    [Fact]
    public async Task A_confirmation_survives_cosmetic_edits_telemetry_and_equivalent_reload()
    {
        var orchestrator = await Start(_session);
        var run = await ConfirmAsync(new PrinterActionRun("light", NoValues, true));
        await orchestrator.DisposeAsync();
        var updated = Light with
        {
            IsOn = true,
            IsPinnedByDefault = true,
            Color = "3FB68B",
            Icon = "drop",
            AvailableStates = Light.AvailableStates.Reverse().ToArray(),
        };
        var restarted = new ActionSession([PowerOff with { Revision = "2" }, updated]);
        orchestrator = await Start(restarted, UniversalPrinterState.Printing);
        orchestrator.SetActionSettings(new Dictionary<Guid, PrinterActionSettings> { [_printerId] = new() { Order = ["light"] } });

        Assert.Equal(run.ConfirmedRevision, (await ConfirmAsync(run)).ConfirmedRevision);
        await orchestrator.RunActionAsync(_printerId, run, PrinterActionDanger.High, CancellationToken.None);
        Assert.True(Assert.Single(restarted.Runs).On);
    }

    [Fact]
    public async Task Choice_mapping_values_but_not_dictionary_order_affect_approval()
    {
        var session = new GcodeSession();
        var orchestrator = await Start(session);
        var action = new UserPrinterAction(Guid.NewGuid(), "Heat", "M140 S{material.bed}\nM104 S{material.nozzle}",
            PrinterActionDanger.Medium, [UniversalPrinterState.Idle])
        {
            Parameters = [new SettingField("material", "Material", SettingFieldType.Choice, Choices: ["PLA"])],
        };
        void Apply(Dictionary<string, double> values) => orchestrator.SetActionSettings(new Dictionary<Guid, PrinterActionSettings>
        {
            [_printerId] = new() { UserActions = [action with { ChoiceValues = [new UserPrinterActionChoice("material", "PLA", values)] }] },
        });
        Apply(new() { ["bed"] = 60, ["nozzle"] = 200 });
        var run = await ConfirmAsync(new PrinterActionRun(UserPrinterActionRules.ActionIdOf(action.Id),
            new Dictionary<string, string> { ["material"] = "PLA" }));

        Apply(new() { ["nozzle"] = 200, ["bed"] = 60 });
        Assert.Equal(run.ConfirmedRevision, (await ConfirmAsync(run)).ConfirmedRevision);
        Apply(new() { ["nozzle"] = 210, ["bed"] = 60 });
        await Assert.ThrowsAsync<ActionChangedException>(
            () => orchestrator.RunActionAsync(_printerId, run, PrinterActionDanger.High, CancellationToken.None));
        Assert.Empty(session.Gcode);
    }

    [Theory]
    [InlineData("host", SettingFieldType.Text, true)]
    [InlineData("privateUrl", SettingFieldType.Url, true)]
    [InlineData("label", SettingFieldType.Text, false)]
    public async Task Secrets_and_unrelated_settings_do_not_change_the_confirmation(string key, SettingFieldType type, bool secret)
    {
        var replacement = new ActionSession([Light]);
        var orchestrator = await Start(_session, replacement: replacement, address: new SettingField(key, "Setting", type, Secret: secret));
        var run = await ConfirmAsync(new PrinterActionRun("light", NoValues, true));
        await orchestrator.ApplyProfilesAsync([new PrinterProfile(_printerId, ConnectorId, new Dictionary<string, string> { [key] = "changed" })]);
        await replacement.Started;
        replacement.Report(_printerId, UniversalPrinterState.Idle);

        await orchestrator.RunActionAsync(_printerId, run, PrinterActionDanger.Low, CancellationToken.None);

        Assert.Single(replacement.Runs);
    }

    [Theory]
    [InlineData("host", SettingFieldType.Text)]
    [InlineData("endpoint", SettingFieldType.Url)]
    public async Task A_changed_connector_address_invalidates_an_existing_confirmation(string key, SettingFieldType type)
    {
        var replacement = new ActionSession([Light]);
        var orchestrator = await Start(_session, replacement: replacement, address: new SettingField(key, "Address", type));
        var run = await ConfirmAsync(new PrinterActionRun("light", NoValues, true));
        var settings = new Dictionary<string, string> { [key] = "http://printer-b.test" };
        await orchestrator.ApplyProfilesAsync([new PrinterProfile(_printerId, ConnectorId, settings)]);
        await replacement.Started;
        replacement.Report(_printerId, UniversalPrinterState.Idle);

        var error = await Record.ExceptionAsync(() => orchestrator.RunActionAsync(_printerId, run, PrinterActionDanger.High, CancellationToken.None));

        Assert.Empty(_session.Runs);
        Assert.Empty(replacement.Runs);
        Assert.IsType<ActionChangedException>(error);
    }

    [Theory]
    [InlineData("url", true)]
    [InlineData("serialNumber", true)]
    [InlineData("apiKey", false)]
    public async Task A_confirmation_belongs_to_the_execution_target(string setting, bool invalidates)
    {
        var replacement = new ActionSession([Light]);
        var orchestrator = await Start(_session, replacement: replacement);
        var run = await ConfirmAsync(new PrinterActionRun("light", NoValues, true));
        await orchestrator.ApplyProfilesAsync([new PrinterProfile(_printerId, ConnectorId, new Dictionary<string, string> { [setting] = "other" })]);
        await replacement.Started;
        replacement.Report(_printerId, UniversalPrinterState.Idle);

        var failure = await Record.ExceptionAsync(() => orchestrator.RunActionAsync(_printerId, run, PrinterActionDanger.High, CancellationToken.None));

        Assert.Empty(_session.Runs);
        if (invalidates)
        {
            Assert.IsType<ActionChangedException>(failure);
            Assert.Empty(replacement.Runs);
        }
        else
        {
            Assert.Null(failure);
            Assert.Single(replacement.Runs);
        }
    }

    [Theory]
    [InlineData("connector")]
    [InlineData("settings")]
    [InlineData("session")]
    public async Task An_edit_during_a_connector_lookup_prevents_dispatch(string change)
    {
        var replacement = new ActionSession([Light]);
        var orchestrator = await Start(_session, replacement: replacement);
        var run = await ConfirmAsync(new PrinterActionRun("light", NoValues, true));
        var lookup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _session.AfterLookup = () =>
        {
            lookup.TrySetResult();
            return resume.Task;
        };

        var running = orchestrator.RunActionAsync(_printerId, run, PrinterActionDanger.High, CancellationToken.None);
        await lookup.Task.WaitAsync(TestContext.Current.CancellationToken);
        switch (change)
        {
            case "connector":
                _session.ChangeActions([Light with { Revision = "new" }]);
                break;
            case "settings":
                orchestrator.SetActionSettings(new Dictionary<Guid, PrinterActionSettings>
                {
                    [_printerId] = new() { Overrides = [new PrinterActionOverride(Light.Id) { Name = "Lamp" }] },
                });
                break;
            case "session":
                await orchestrator.ApplyProfilesAsync([new PrinterProfile(_printerId, ConnectorId, new Dictionary<string, string> { ["url"] = "other" })]);
                break;
        }

        resume.SetResult();
        await Assert.ThrowsAsync<ActionChangedException>(() => running);
        Assert.Empty(_session.Runs);
        Assert.Empty(replacement.Runs);
    }

    [Fact]
    public async Task A_connector_lookup_cannot_substitute_a_later_input()
    {
        var orchestrator = await Start(_session);
        var arguments = new Dictionary<string, string> { ["length"] = "30" };
        var run = await ConfirmAsync(new PrinterActionRun("purge", arguments));
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _session.AfterLookup = () => resume.Task;

        var running = orchestrator.RunActionAsync(_printerId, run, PrinterActionDanger.High, CancellationToken.None);
        arguments["length"] = "90";
        resume.SetResult();
        await running;

        Assert.Equal("30", Assert.Single(_session.Runs).Arguments["length"]);
    }

    [Fact]
    public async Task A_reentrant_settings_edit_at_handoff_prevents_submission()
    {
        var orchestrator = await Start(_session);
        var run = await ConfirmAsync(new PrinterActionRun("light", NoValues, true));
        void Edit(PrinterActionDescriptor _) => orchestrator.SetActionSettings(new Dictionary<Guid, PrinterActionSettings>
        {
            [_printerId] = new() { Overrides = [new PrinterActionOverride(Light.Id) { Name = "Lamp" }] },
        });

        await Assert.ThrowsAsync<ActionChangedException>(
            () => orchestrator.RunActionAsync(_printerId, run, PrinterActionDanger.High, CancellationToken.None, Edit));

        Assert.Empty(_session.Runs);
    }

    [Fact]
    public async Task An_edit_after_connector_acceptance_does_not_replay_or_relabel_a_successful_run()
    {
        var orchestrator = await Start(_session);
        var run = await ConfirmAsync(new PrinterActionRun("light", NoValues, true));
        var accepted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _session.AfterAcceptance = () =>
        {
            accepted.SetResult();
            return resume.Task;
        };

        var running = orchestrator.RunActionAsync(_printerId, run, PrinterActionDanger.High, CancellationToken.None);
        await accepted.Task.WaitAsync(TestContext.Current.CancellationToken);
        _session.ChangeActions([Light with { Name = "Changed" }]);
        resume.SetResult();

        Assert.Equal(Light.Name, (await running).Name);
        AssertDispatched(run);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_deleted_user_action_cannot_be_replaced_by_another_with_the_same_name(bool recreate)
    {
        var session = new GcodeSession();
        var orchestrator = await Start(session);
        var action = new UserPrinterAction(Guid.NewGuid(), "Home", "G28", PrinterActionDanger.Medium, [UniversalPrinterState.Idle]);
        orchestrator.SetActionSettings(new Dictionary<Guid, PrinterActionSettings> { [_printerId] = new() { UserActions = [action] } });
        var run = await ConfirmAsync(new PrinterActionRun(UserPrinterActionRules.ActionIdOf(action.Id), NoValues));
        orchestrator.SetActionSettings(new Dictionary<Guid, PrinterActionSettings>());
        if (recreate)
        {
            orchestrator.SetActionSettings(new Dictionary<Guid, PrinterActionSettings>
            {
                [_printerId] = new() { UserActions = [action with { Id = Guid.NewGuid() }] },
            });
        }

        await Assert.ThrowsAsync<ActionChangedException>(
            () => orchestrator.RunActionAsync(_printerId, run, PrinterActionDanger.High, CancellationToken.None));
        Assert.Empty(session.Gcode);
        Assert.Empty(session.Runs);
    }

    [Fact]
    public async Task A_discovered_action_requires_a_connector_that_verifies_the_definition_on_submission()
    {
        var macro = Macro with { Source = PrinterActionSource.Discovered, AvailableStates = [UniversalPrinterState.Idle], Revision = "code" };
        var session = new ActionSession([macro]);
        var orchestrator = await Start(session);
        var listed = Assert.Single(await orchestrator.GetActionsAsync(_printerId, CancellationToken.None));

        Assert.Null(listed.ConfirmationRevision);
        await Assert.ThrowsAsync<ActionChangedException>(() => orchestrator.RunActionAsync(
            _printerId, new PrinterActionRun(macro.Id, NoValues), PrinterActionDanger.High, CancellationToken.None));
        Assert.Empty(session.Runs);
    }

    [Fact]
    public async Task A_discovered_action_uses_the_guarded_path_with_the_original_connector_definition()
    {
        var macro = Macro with { Source = PrinterActionSource.Discovered, Revision = "original" };
        var session = new VerifiedSession(macro);
        var orchestrator = await Start(session);
        orchestrator.SetActionSettings(new Dictionary<Guid, PrinterActionSettings>
        {
            [_printerId] = new()
            {
                Overrides =
                [
                    new PrinterActionOverride(macro.Id) { Name = "Home", Revision = macro.Revision, AvailableStates = [UniversalPrinterState.Idle] },
                ],
            },
        });
        var run = await ConfirmAsync(new PrinterActionRun(macro.Id, NoValues));
        await orchestrator.RunActionAsync(_printerId, run, PrinterActionDanger.High, CancellationToken.None);
        session.ChangeActions([macro with { Revision = "new" }]);

        await Assert.ThrowsAsync<ActionChangedException>(
            () => orchestrator.RunActionAsync(_printerId, run, PrinterActionDanger.High, CancellationToken.None));

        Assert.Empty(session.Runs);
        Assert.Equal(macro, Assert.Single(session.GuardedRuns));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("other", false)]
    [InlineData("other", true)]
    public async Task A_resolved_target_must_remain_verifiable_through_submission(string? replacement, bool atSubmission)
    {
        var session = new TargetSession();
        var orchestrator = await Start(session);
        var run = await ConfirmAsync(new PrinterActionRun("light", NoValues, true));
        if (atSubmission)
        {
            session.BeforeSubmission = () => session.Serial = replacement;
        }
        else
        {
            session.Serial = replacement;
        }

        await Assert.ThrowsAsync<ActionChangedException>(
            () => orchestrator.RunActionAsync(_printerId, run, PrinterActionDanger.High, CancellationToken.None));
        Assert.Empty(session.Runs);
        var listed = Assert.Single(await orchestrator.GetActionsAsync(_printerId, CancellationToken.None));
        Assert.NotEqual(run.ConfirmedRevision, listed.ConfirmationRevision);
        Assert.Equal(replacement is null, listed.ConfirmationRevision is null);
    }

    [Theory]
    [InlineData("stable", 2)]
    [InlineData("toggle", 2)]
    [InlineData("settings", 1)]
    [InlineData("target", 1)]
    [InlineData("state", 1)]
    public async Task A_connector_must_recheck_before_its_second_physical_command(string change, int expectedCount)
    {
        var light = Light with { AvailableStates = [UniversalPrinterState.Idle] };
        var session = new TwoCommandSession();
        session.ChangeActions([light]);
        var orchestrator = await Start(session);
        var run = await ConfirmAsync(new PrinterActionRun(light.Id, NoValues, true));
        var running = orchestrator.RunActionAsync(_printerId, run, PrinterActionDanger.High, CancellationToken.None);
        Assert.Same(session.FirstSent.Task, await Task.WhenAny(session.FirstSent.Task, running));
        switch (change)
        {
            case "toggle":
                session.ChangeActions([light with { IsOn = true }]);
                break;
            case "settings":
                orchestrator.SetActionSettings(new Dictionary<Guid, PrinterActionSettings>
                {
                    [_printerId] = new() { Overrides = [new PrinterActionOverride(light.Id) { Name = "Lamp" }] },
                });
                break;
            case "target":
                session.Serial = "replacement";
                break;
            case "state":
                session.Report(_printerId, UniversalPrinterState.Printing);
                break;
        }

        session.Reply.SetResult();
        var error = await Record.ExceptionAsync(() => running);

        Assert.Equal(expectedCount, session.Sent);
        if (expectedCount == 1)
        {
            Assert.IsType<UnconfirmedCommandException>(error);
        }
        else
        {
            Assert.Null(error);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task A_state_change_inside_the_target_guard_stops_submission(int alreadySent)
    {
        var session = new TwoCommandSession();
        session.ChangeActions([Light with { AvailableStates = [UniversalPrinterState.Idle] }]);
        var orchestrator = await Start(session);
        var run = await ConfirmAsync(new PrinterActionRun(Light.Id, NoValues, true));
        session.Reply.SetResult();
        session.BeforeSubmission = () =>
        {
            if (session.Sent == alreadySent)
            {
                session.Report(_printerId, UniversalPrinterState.Printing);
            }
        };

        var error = await Record.ExceptionAsync(() => orchestrator.RunActionAsync(_printerId, run, PrinterActionDanger.High, CancellationToken.None));

        Assert.Equal(alreadySent, session.Sent);
        if (alreadySent == 0)
        {
            Assert.IsType<ActionUnavailableException>(error);
        }
        else
        {
            Assert.IsType<UnconfirmedCommandException>(error);
        }
    }

    [Fact]
    public async Task A_state_change_during_command_preparation_prevents_the_first_submission()
    {
        var session = new TwoCommandSession();
        session.ChangeActions([Light with { AvailableStates = [UniversalPrinterState.Idle] }]);
        var orchestrator = await Start(session);
        var run = await ConfirmAsync(new PrinterActionRun(Light.Id, NoValues, true));
        session.Reply.SetResult();
        session.DuringPreparation = () => session.Report(_printerId, UniversalPrinterState.Printing);

        var error = await Record.ExceptionAsync(() => orchestrator.RunActionAsync(_printerId, run, PrinterActionDanger.High, CancellationToken.None));

        Assert.Equal(0, session.Sent);
        Assert.IsType<ActionUnavailableException>(error);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task A_failed_command_logs_what_failed_but_not_the_message(int failingCommand)
    {
        var session = new TwoCommandSession { FailingCommand = failingCommand };
        session.ChangeActions([Light with { AvailableStates = [UniversalPrinterState.Idle] }]);
        session.Reply.SetResult();
        using var logs = new CapturingLoggerFactory();
        var orchestrator = await Start(session, loggers: logs);
        var run = await ConfirmAsync(new PrinterActionRun(Light.Id, NoValues, true));

        await Assert.ThrowsAsync<UnconfirmedCommandException>(
            () => orchestrator.RunActionAsync(_printerId, run, PrinterActionDanger.High, CancellationToken.None));

        var line = Assert.Single(logs.Messages, m => m.Contains(typeof(InvalidOperationException).FullName!, StringComparison.Ordinal));
        Assert.Contains(_printerId.ToString(), line, StringComparison.Ordinal);
        Assert.Contains(nameof(TwoCommandSession), line, StringComparison.Ordinal);
        Assert.DoesNotContain(logs.Messages, m => m.Contains("hunter2", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_later_command_the_connector_reported_as_unconfirmed_is_not_logged_again()
    {
        var session = new TwoCommandSession { FailingCommand = 2, Failure = new UnconfirmedCommandException("The printer did not answer.") };
        session.ChangeActions([Light with { AvailableStates = [UniversalPrinterState.Idle] }]);
        session.Reply.SetResult();
        using var logs = new CapturingLoggerFactory();
        var orchestrator = await Start(session, loggers: logs);
        var run = await ConfirmAsync(new PrinterActionRun(Light.Id, NoValues, true));

        await Assert.ThrowsAsync<UnconfirmedCommandException>(
            () => orchestrator.RunActionAsync(_printerId, run, PrinterActionDanger.High, CancellationToken.None));

        Assert.Equal(2, session.Sent);
        Assert.DoesNotContain(logs.Messages, m => m.Contains(nameof(UnconfirmedCommandException), StringComparison.Ordinal));
    }

    private sealed class TwoCommandSession : TargetSession, IMultiCommandPrinterActions
    {
        public TaskCompletionSource FirstSent { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Sent { get; private set; }

        public int? FailingCommand { get; init; }

        public Exception Failure { get; init; } = new InvalidOperationException("M587 P\"hunter2\" was refused");

        public Action? DuringPreparation { get; set; }

        public IReadOnlyList<Func<CancellationToken, Task>> PrepareCommands(PrinterActionRun run)
        {
            DuringPreparation?.Invoke();
            return [PublishAsync, PublishAsync];
        }

        async Task IPrinterActions.RunActionAsync(PrinterActionRun run, CancellationToken cancellationToken)
        {
            foreach (var publish in PrepareCommands(run))
            {
                await publish(cancellationToken);
            }
        }

        private Task PublishAsync(CancellationToken cancellationToken)
        {
            Sent++;
            FirstSent.TrySetResult();
            if (Sent == FailingCommand)
            {
                return FailAsync();
            }

            return Reply.Task.WaitAsync(cancellationToken);
        }

        private async Task FailAsync()
        {
            await Reply.Task;
            throw Failure;
        }
    }

    private class TargetSession : ActionSession, IPrinterActionTarget
    {
        public TargetSession()
            : base([Light])
        {
        }

        public string? Serial { get; set; } = "original";

        public Action? BeforeSubmission { get; set; }

        public string? GetActionTarget(string actionId) => Serial;

        public Task DispatchAsync(string actionId, string target, Func<Task> submit)
        {
            BeforeSubmission?.Invoke();
            return target == Serial ? submit() : throw new ActionChangedException("Printer changed.");
        }
    }

    [Fact]
    public async Task A_builtin_action_list_cannot_report_missing_actions_until_discovery_is_complete()
    {
        var session = new ActionSession([Light]);
        var offered = new List<PrinterActionsOffered>();
        await Start(session, offered: offered);
        Assert.Equal([Light.Id], Assert.Single(offered).ActionIds);

        session.IsActionListComplete = false;
        session.ChangeActions([]);
        Assert.Single(offered);

        session.IsActionListComplete = true;
        session.ChangeActions([]);
        Assert.Equal(2, offered.Count);
        Assert.Empty(offered[1].ActionIds);
    }

    [Fact]
    public async Task Only_a_complete_rediscovery_can_report_an_empty_action_list_for_expiry()
    {
        var session = new VerifiedSession(Macro with { Source = PrinterActionSource.Discovered, Revision = "code" });
        var offered = new List<PrinterActionsOffered>();
        await Start(session, offered: offered);
        Assert.Equal([Macro.Id], Assert.Single(offered).ActionIds);

        session.IsActionListComplete = false;
        session.ChangeActions([]);
        Assert.Single(offered);

        session.IsActionListComplete = true;
        session.ChangeActions([]);
        Assert.Equal(2, offered.Count);
        Assert.Empty(offered[1].ActionIds);
    }

    private sealed class VerifiedSession : ActionSession, IVerifiedPrinterActions
    {
        public VerifiedSession(PrinterActionDescriptor macro)
            : base([macro])
        {
        }

        public List<PrinterActionDescriptor> GuardedRuns { get; } = [];

        public Task RunVerifiedActionAsync(PrinterActionDescriptor expected, PrinterActionRun run, CancellationToken cancellationToken)
        {
            GuardedRuns.Add(expected);
            return Task.CompletedTask;
        }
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

        public bool IsActionListComplete { get; set; } = true;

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

        public Func<Task> AfterLookup { get; set; } = () => Task.CompletedTask;

        public Func<Task> AfterAcceptance { get; set; } = () => Task.CompletedTask;

        public async Task<IReadOnlyList<PrinterActionDescriptor>> GetActionsAsync(CancellationToken cancellationToken)
        {
            var snapshot = _actions;
            await AfterLookup();
            return snapshot;
        }

        public Task RunActionAsync(PrinterActionRun run, CancellationToken cancellationToken)
        {
            Runs.Add(run);
            return AfterAcceptance();
        }

        public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken cancellationToken) =>
            Task.FromResult(ConnectionTestResult.Ok());

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
