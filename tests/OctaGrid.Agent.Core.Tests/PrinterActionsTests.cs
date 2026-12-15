using OctaGrid.Agent.Core.Connectors;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;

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

    private readonly ActionSession _session = new([Light, Purge, PowerOff]);
    private readonly Guid _printerId = Guid.NewGuid();
    private PrinterOrchestrator? _orchestrator;

    public async ValueTask DisposeAsync()
    {
        if (_orchestrator is not null)
        {
            await _orchestrator.DisposeAsync();
        }
    }

    private async Task<PrinterOrchestrator> Start(IPrinterSession session, UniversalPrinterState state = UniversalPrinterState.Idle)
    {
        _orchestrator = new PrinterOrchestrator(
            new ConnectorRegistry().Add(new FakeConnector(ConnectorId, _ => session)),
            new FakeTelemetry(),
            dataRoot: Path.Combine(Path.GetTempPath(), "octagrid-tests"));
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

    [Fact]
    public async Task A_users_action_is_not_offered_by_a_printer_whose_connector_takes_no_commands()
    {
        var orchestrator = await Start(_session);
        var action = new UserPrinterAction(Guid.NewGuid(), "Home", "G28", PrinterActionDanger.Medium, [UniversalPrinterState.Idle]);
        orchestrator.SetUserActions(new Dictionary<Guid, IReadOnlyList<UserPrinterAction>> { [_printerId] = [action] });

        var offered = await orchestrator.GetActionsAsync(_printerId, CancellationToken.None);

        Assert.DoesNotContain(offered, a => a.Source == PrinterActionSource.UserDefined);
        await Assert.ThrowsAsync<NotFoundException>(() => orchestrator.RunActionAsync(
            _printerId, new PrinterActionRun(UserPrinterActionRules.ActionIdOf(action.Id), NoValues), PrinterActionDanger.High, CancellationToken.None));
    }

    private sealed class ActionSession : IPrinterSession, IPrinterActions
    {
        private readonly IReadOnlyList<PrinterActionDescriptor> _actions;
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
