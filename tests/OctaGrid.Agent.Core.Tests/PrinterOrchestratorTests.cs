using Microsoft.Extensions.Logging;
using OctaGrid.Agent.Core.Connectors;
using OctaGrid.Agent.Core.Files;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Agent.Core.Tests;

public class PrinterOrchestratorTests
{
    private const string Id = "acme.fake";

    private static PrinterProfile Profile(Guid? id = null, string connectorId = Id, string url = "10.0.0.1",
        string? apiKey = null)
    {
        var settings = new Dictionary<string, string> { ["url"] = url };
        if (apiKey is not null)
        {
            settings["apiKey"] = apiKey;
        }

        return new PrinterProfile(id ?? Guid.NewGuid(), connectorId, settings);
    }

    private static (PrinterOrchestrator Orchestrator, FakeConnector Connector, List<FakeSession> Sessions, FakeTelemetry Telemetry)
        Create()
    {
        var sessions = new List<FakeSession>();
        var connector = new FakeConnector(Id, _ =>
        {
            var session = new FakeSession();
            sessions.Add(session);
            return session;
        });
        var telemetry = new FakeTelemetry();
        var orchestrator = new PrinterOrchestrator(
            new ConnectorRegistry().Add(connector), telemetry, dataRoot: Path.Combine(Path.GetTempPath(), "octagrid-tests"));
        return (orchestrator, connector, sessions, telemetry);
    }

    [Fact]
    public async Task A_ready_printer_is_moved_one_command_at_a_time_and_only_within_bounds()
    {
        var ct = TestContext.Current.CancellationToken;
        var (orchestrator, _, sessions, _) = Create();
        var profile = new PrinterProfile(Guid.NewGuid(), Id, new Dictionary<string, string>());
        await orchestrator.ApplyProfilesAsync([profile]);
        var session = sessions[0];
        await session.Started;

        session.Telemetry!.Send(new PrinterTelemetry(profile.PrinterId) { State = UniversalPrinterState.Printing });
        await Assert.ThrowsAsync<ActionUnavailableException>(() => orchestrator.HomePrinterAsync(profile.PrinterId, ct));
        await Assert.ThrowsAsync<ActionUnavailableException>(() => orchestrator.MovePrinterAsync(profile.PrinterId, MotionAxis.X, 1, ct));

        session.Telemetry.Send(new PrinterTelemetry(profile.PrinterId) { State = UniversalPrinterState.Idle });
        await Assert.ThrowsAsync<ValidationException>(() => orchestrator.MovePrinterAsync(profile.PrinterId, MotionAxis.Z, 50, ct));
        Assert.Empty(session.Calls);

        var homed = new TaskCompletionSource();
        session.HomeGate = homed.Task;
        var home = orchestrator.HomePrinterAsync(profile.PrinterId, ct);
        await Assert.ThrowsAsync<ActionUnavailableException>(() => orchestrator.MovePrinterAsync(profile.PrinterId, MotionAxis.X, 1, ct));
        homed.SetResult();
        await home;
        await orchestrator.MovePrinterAsync(profile.PrinterId, MotionAxis.X, 1, ct);

        Assert.Equal(["home", "move:X:1"], session.Calls);
        await orchestrator.DisposeAsync();
    }

    [Fact]
    public async Task A_ready_printer_is_not_moved_while_it_changes_filament()
    {
        var ct = TestContext.Current.CancellationToken;
        var (orchestrator, _, sessions, _) = Create();
        var profile = new PrinterProfile(Guid.NewGuid(), Id, new Dictionary<string, string>());
        await orchestrator.ApplyProfilesAsync([profile]);
        var session = sessions[0];
        await session.Started;

        session.Telemetry!.Send(new PrinterTelemetry(profile.PrinterId) { State = UniversalPrinterState.Failed, IsChangingFilament = true });
        var refused = await Assert.ThrowsAsync<ActionUnavailableException>(() => orchestrator.HomePrinterAsync(profile.PrinterId, ct));
        await Assert.ThrowsAsync<ActionUnavailableException>(() => orchestrator.MovePrinterAsync(profile.PrinterId, MotionAxis.X, 1, ct));
        Assert.Equal("The printer is changing filament.", refused.Message);
        Assert.Empty(session.Calls);

        session.Telemetry.Send(new PrinterTelemetry(profile.PrinterId) { State = UniversalPrinterState.Failed });
        await orchestrator.HomePrinterAsync(profile.PrinterId, ct);

        Assert.Equal(["home"], session.Calls);
        await orchestrator.DisposeAsync();
    }

    private static TemperatureSensor Nozzle(double? current, double? target = null, int? min = 170, string id = "nozzle", string? tool = null) =>
        new(id, TemperatureRole.Nozzle, current) { Target = target, MinExtrudeTemperature = min, ToolId = tool };

    [Theory]
    [InlineData(UniversalPrinterState.Idle, true)]
    [InlineData(UniversalPrinterState.Completed, true)]
    [InlineData(UniversalPrinterState.Cancelled, true)]
    [InlineData(UniversalPrinterState.Failed, true)]
    [InlineData(UniversalPrinterState.Paused, true)]
    [InlineData(UniversalPrinterState.Printing, false)]
    [InlineData(UniversalPrinterState.Preparing, false)]
    [InlineData(UniversalPrinterState.Error, false)]
    [InlineData(UniversalPrinterState.Offline, false)]
    [InlineData(UniversalPrinterState.Connecting, false)]
    public async Task Filament_moves_only_while_the_printer_is_ready_or_paused(UniversalPrinterState state, bool allowed)
    {
        var (calls, error) = await ExtrudeAsync(t => t with { State = state, Temperatures = [Nozzle(250)] });

        Assert.Equal(allowed ? ["extrude:nozzle:10"] : [], calls);
        Assert.Equal(allowed ? null : typeof(ActionUnavailableException), error?.GetType());
    }

    [Theory]
    [InlineData(170.0, null, 170, true)]
    [InlineData(170.0, 0.0, 170, true)]
    [InlineData(169.9, 0.0, 170, false)]
    [InlineData(240.0, 250.0, 170, true)]
    [InlineData(239.9, 250.0, 170, false)]
    [InlineData(20.0, 0.0, 0, true)]
    [InlineData(null, 250.0, 170, false)]
    [InlineData(double.NaN, 250.0, 170, false)]
    [InlineData(double.PositiveInfinity, 250.0, 170, false)]
    [InlineData(250.0, double.NaN, 170, false)]
    public async Task Filament_moves_only_through_a_hot_nozzle(double? current, double? target, int min, bool allowed)
    {
        var (calls, error) = await ExtrudeAsync(t => t with { Temperatures = [Nozzle(current, target, min)] });

        Assert.Equal(allowed ? ["extrude:nozzle:10"] : [], calls);
        Assert.Equal(allowed ? null : typeof(ActionUnavailableException), error?.GetType());
    }

    [Theory]
    [InlineData(null)]
    [InlineData(-1)]
    [InlineData(501)]
    public async Task A_nozzle_without_a_usable_lowest_temperature_moves_no_filament(int? min)
    {
        var (calls, error) = await ExtrudeAsync(t => t with { Temperatures = [Nozzle(450, min: min)] });

        Assert.Empty(calls);
        Assert.IsType<ValidationException>(error);
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    public async Task Filament_moves_only_through_the_one_active_nozzle(bool firstActive, bool secondActive, bool allowed)
    {
        var (calls, error) = await ExtrudeAsync(t => t with
        {
            Tools = [null!, new PrinterTool("t0", 0) { IsActive = firstActive }, new PrinterTool("t1", 1) { IsActive = secondActive }],
            Temperatures = [null!, Nozzle(250, tool: "t0"), Nozzle(250, id: "other", tool: "t1")],
        });

        Assert.Equal(allowed ? ["extrude:nozzle:10"] : [], calls);
        Assert.Equal(allowed ? null : typeof(ActionUnavailableException), error?.GetType());
    }

    [Fact]
    public async Task A_null_tool_does_not_hide_the_only_nozzle()
    {
        var (calls, error) = await ExtrudeAsync(t => t with { Tools = [null!], Temperatures = [Nozzle(250)] });

        Assert.Null(error);
        Assert.Equal(["extrude:nozzle:10"], calls);
    }

    [Fact]
    public async Task Filament_does_not_move_during_a_filament_change_or_by_another_length()
    {
        var (calls, error) = await ExtrudeAsync(t => t with { IsChangingFilament = true, Temperatures = [Nozzle(250)] });
        Assert.Empty(calls);
        Assert.Equal("The printer is changing filament.", Assert.IsType<ActionUnavailableException>(error).Message);

        (calls, error) = await ExtrudeAsync(t => t with { Temperatures = [Nozzle(250)] }, distanceMm: 50);
        Assert.Empty(calls);
        Assert.IsType<ValidationException>(error);
    }

    [Fact]
    public async Task Filament_and_axes_do_not_move_at_the_same_time()
    {
        var ct = TestContext.Current.CancellationToken;
        var (orchestrator, _, sessions, _) = Create();
        var profile = Profile();
        await orchestrator.ApplyProfilesAsync([profile]);
        var session = sessions[0];
        await session.Started;
        session.Telemetry!.Send(new PrinterTelemetry(profile.PrinterId) { State = UniversalPrinterState.Idle, Temperatures = [Nozzle(250)] });
        var homed = new TaskCompletionSource();
        session.HomeGate = homed.Task;

        var home = orchestrator.HomePrinterAsync(profile.PrinterId, ct);
        await Assert.ThrowsAsync<ActionUnavailableException>(() => orchestrator.ExtrudeFilamentAsync(profile.PrinterId, "nozzle", -10, ct));
        homed.SetResult();
        await home;
        await orchestrator.ExtrudeFilamentAsync(profile.PrinterId, "nozzle", -10, ct);

        Assert.Equal(["home", "extrude:nozzle:-10"], session.Calls);
        await orchestrator.DisposeAsync();
    }

    private static async Task<(List<string> Calls, Exception? Error)> ExtrudeAsync(
        Func<PrinterTelemetry, PrinterTelemetry> report, int distanceMm = 10)
    {
        var (orchestrator, _, sessions, _) = Create();
        var profile = Profile();
        await orchestrator.ApplyProfilesAsync([profile]);
        var session = sessions[0];
        await session.Started;
        session.Telemetry!.Send(report(new PrinterTelemetry(profile.PrinterId) { State = UniversalPrinterState.Idle }));

        var error = await Record.ExceptionAsync(
            () => orchestrator.ExtrudeFilamentAsync(profile.PrinterId, "nozzle", distanceMm, TestContext.Current.CancellationToken));

        await orchestrator.DisposeAsync();
        return (session.Calls, error);
    }

    [Theory]
    [InlineData(UniversalPrinterState.Idle, true)]
    [InlineData(UniversalPrinterState.Completed, true)]
    [InlineData(UniversalPrinterState.Cancelled, true)]
    [InlineData(UniversalPrinterState.Failed, true)]
    [InlineData(UniversalPrinterState.Paused, false)]
    [InlineData(UniversalPrinterState.Printing, false)]
    [InlineData(UniversalPrinterState.Preparing, false)]
    [InlineData(UniversalPrinterState.Error, false)]
    [InlineData(UniversalPrinterState.Offline, false)]
    [InlineData(UniversalPrinterState.Connecting, false)]
    public async Task Filament_is_set_only_on_a_ready_printer(UniversalPrinterState state, bool allowed)
    {
        var (calls, error) = await EditFilamentAsync(new("s1", "PETG", "00FF00", "PLA", "161616"), t => t with { State = state });

        Assert.Equal(allowed ? ["filament:s1:PETG:00FF00"] : [], calls);
        Assert.Equal(allowed ? null : typeof(ActionUnavailableException), error?.GetType());
    }

    [Fact]
    public async Task Filament_is_not_set_while_the_printer_changes_it()
    {
        var (calls, error) = await EditFilamentAsync(new("s1", "PETG", "00FF00", "PLA", "161616"), t => t with { IsChangingFilament = true });

        Assert.Empty(calls);
        Assert.Equal("The printer is changing filament.", Assert.IsType<ActionUnavailableException>(error).Message);
    }

    [Theory]
    [InlineData("s1", "PETG", "00FF00", "PLA", "161616", null)]
    [InlineData("s1", null, "00FF00", "PLA", "161616", null)]
    [InlineData("s2", null, "00FF00", "PLA Galaxy", null, null)]
    [InlineData("s3", "PLA", "00FF00", null, null, null)]
    [InlineData("s3", null, "00FF00", null, null, typeof(ValidationException))]
    [InlineData("s1", "pla", "00FF00", "PLA", "161616", typeof(ValidationException))]
    [InlineData("s1", "Wood", "00FF00", "PLA", "161616", typeof(ValidationException))]
    [InlineData("s1", "PETG", "green", "PLA", "161616", typeof(ValidationException))]
    [InlineData("s9", "PETG", "00FF00", "PLA", "161616", typeof(ValidationException))]
    [InlineData("s1", "PETG", "00FF00", "ABS", "161616", typeof(ConflictException))]
    [InlineData("s1", "PETG", "00FF00", "PLA", "FFFFFF", typeof(ConflictException))]
    [InlineData("s1", "PETG", "00FF00", null, null, typeof(ConflictException))]
    public async Task Filament_is_set_only_in_an_unchanged_slot_and_to_a_listed_type(
        string slotId, string? type, string color, string? expectedType, string? expectedColor, Type? refusal)
    {
        var (calls, error) = await EditFilamentAsync(new(slotId, type, color, expectedType, expectedColor), t => t);

        Assert.Equal(refusal is null ? [$"filament:{slotId}:{type}:{color}"] : [], calls);
        Assert.Equal(refusal, error?.GetType());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Another_filament_edit_waits_for_the_first_to_end_whether_or_not_it_succeeds(bool fails)
    {
        var (orchestrator, _, sessions, _) = Create();
        var profile = Profile();
        await orchestrator.ApplyProfilesAsync([profile]);
        var session = sessions[0];
        await session.Started;
        var ct = TestContext.Current.CancellationToken;
        var answer = new TaskCompletionSource();
        session.FilamentAnswer = answer.Task;
        Report("PLA");
        var first = orchestrator.EditFilamentAsync(profile.PrinterId, new("s1", "PETG", "161616", "PLA", "161616"), ct);

        // The printer already shows the first change, so only the unfinished edit is in the way.
        Report("PETG");
        var second = new FilamentEdit("s1", "PLA", "FFFFFF", "PETG", "161616");
        var refused = orchestrator.EditFilamentAsync(profile.PrinterId, second, ct);
        Assert.Single(session.Calls);
        await Assert.ThrowsAsync<ActionUnavailableException>(() => refused);

        if (fails)
        {
            answer.SetException(new UnconfirmedCommandException("Not confirmed."));
            await Assert.ThrowsAsync<UnconfirmedCommandException>(() => first);
        }
        else
        {
            answer.SetResult();
            await first;
        }

        session.FilamentAnswer = Task.CompletedTask;
        await orchestrator.EditFilamentAsync(profile.PrinterId, second, ct);
        Assert.Equal(["filament:s1:PETG:161616", "filament:s1:PLA:FFFFFF"], session.Calls);
        await orchestrator.DisposeAsync();

        void Report(string type) => session.Telemetry!.Send(new PrinterTelemetry(profile.PrinterId)
        {
            State = UniversalPrinterState.Idle,
            FilamentUnits = [new FilamentUnit("AMS", [new FilamentSlot(1, true) { Id = "s1", Type = type, Color = "161616" }])],
        });
    }

    private static async Task<(List<string> Calls, Exception? Error)> EditFilamentAsync(
        FilamentEdit edit, Func<PrinterTelemetry, PrinterTelemetry> report)
    {
        var (orchestrator, _, sessions, _) = Create();
        var profile = Profile();
        await orchestrator.ApplyProfilesAsync([profile]);
        var session = sessions[0];
        await session.Started;
        session.Telemetry!.Send(report(new PrinterTelemetry(profile.PrinterId)
        {
            State = UniversalPrinterState.Idle,
            FilamentUnits =
            [
                null!,
                new FilamentUnit("none", null!),
                new FilamentUnit("AMS",
                [
                    null!,
                    new FilamentSlot(1, true) { Id = "s1", Type = "PLA", Color = "161616" },
                    new FilamentSlot(2, true) { Id = "s2", Type = "PLA Galaxy" },
                    new FilamentSlot(3, true) { Id = "s3" },
                    new FilamentSlot(4, true) { Type = "PLA", Color = "161616" },
                ]),
            ],
        }));

        var error = await Record.ExceptionAsync(() => orchestrator.EditFilamentAsync(profile.PrinterId, edit, TestContext.Current.CancellationToken));

        await orchestrator.DisposeAsync();
        return (session.Calls, error);
    }

    private static TemperatureSensor Heater(string id, int? maxTarget) =>
        new(id, TemperatureRole.Nozzle, 20) { MaxTarget = maxTarget };

    [Theory]
    [InlineData(UniversalPrinterState.Idle, true, true)]
    [InlineData(UniversalPrinterState.Completed, true, true)]
    [InlineData(UniversalPrinterState.Cancelled, true, true)]
    [InlineData(UniversalPrinterState.Failed, true, true)]
    [InlineData(UniversalPrinterState.Paused, true, true)]
    [InlineData(UniversalPrinterState.Printing, true, false)]
    [InlineData(UniversalPrinterState.Preparing, false, false)]
    [InlineData(UniversalPrinterState.Error, false, false)]
    [InlineData(UniversalPrinterState.Offline, false, false)]
    [InlineData(UniversalPrinterState.Connecting, false, false)]
    public async Task The_printers_state_decides_whether_a_heater_may_be_set_or_turned_off(
        UniversalPrinterState state, bool mayHeat, bool mayTurnOff)
    {
        var ct = TestContext.Current.CancellationToken;
        var (orchestrator, _, sessions, _) = Create();
        var profile = Profile();
        await orchestrator.ApplyProfilesAsync([profile]);
        var session = sessions[0];
        await session.Started;
        session.Telemetry!.Send(new PrinterTelemetry(profile.PrinterId) { State = state, Temperatures = [Heater("nozzle", 300)] });

        foreach (var (celsius, allowed) in new[] { (60, mayHeat), (0, mayTurnOff) })
        {
            session.Calls.Clear();
            var error = await Record.ExceptionAsync(() => orchestrator.SetTemperatureAsync(profile.PrinterId, "nozzle", celsius, ct));

            if (allowed)
            {
                Assert.Null(error);
                Assert.Equal([$"temperature:nozzle:{celsius}"], session.Calls);
            }
            else
            {
                Assert.IsType<ActionUnavailableException>(error);
                Assert.Empty(session.Calls);
            }
        }

        await orchestrator.DisposeAsync();
    }

    [Theory]
    [InlineData("unknown", 60)]
    [InlineData("fixed", 60)]
    [InlineData("nozzle", -1)]
    [InlineData("nozzle", 301)]
    [InlineData("unclean", 300)]
    [InlineData("unclean", 501)]
    public async Task A_target_the_heater_cannot_take_never_reaches_the_session(string sensorId, int celsius)
    {
        var ct = TestContext.Current.CancellationToken;
        var (orchestrator, _, sessions, _) = Create();
        var profile = Profile();
        await orchestrator.ApplyProfilesAsync([profile]);
        var session = sessions[0];
        await session.Started;
        session.Telemetry!.Send(new PrinterTelemetry(profile.PrinterId)
        {
            State = UniversalPrinterState.Idle,
            Temperatures = [Heater("nozzle", 300), Heater("fixed", null), Heater("unclean", 600)],
        });

        await Assert.ThrowsAsync<ValidationException>(() => orchestrator.SetTemperatureAsync(profile.PrinterId, sensorId, celsius, ct));

        Assert.Empty(session.Calls);
        await orchestrator.DisposeAsync();
    }

    [Fact]
    public async Task A_snapshot_with_a_null_list_or_entry_does_not_break_setting_a_temperature()
    {
        var ct = TestContext.Current.CancellationToken;
        var (orchestrator, _, sessions, _) = Create();
        var profile = Profile();
        await orchestrator.ApplyProfilesAsync([profile]);
        var session = sessions[0];
        await session.Started;

        session.Telemetry!.Send(new PrinterTelemetry(profile.PrinterId) { State = UniversalPrinterState.Idle, Temperatures = null! });
        await Assert.ThrowsAsync<ValidationException>(() => orchestrator.SetTemperatureAsync(profile.PrinterId, "nozzle", 60, ct));

        session.Telemetry.Send(new PrinterTelemetry(profile.PrinterId)
        {
            State = UniversalPrinterState.Idle,
            Temperatures = [null!, Heater("nozzle", 300)],
        });
        await orchestrator.SetTemperatureAsync(profile.PrinterId, "nozzle", 300, ct);

        Assert.Equal(["temperature:nozzle:300"], session.Calls);
        await orchestrator.DisposeAsync();
    }

    [Fact]
    public async Task Temperatures_are_not_set_while_the_printer_changes_filament_and_several_may_await_an_answer()
    {
        var ct = TestContext.Current.CancellationToken;
        var (orchestrator, _, sessions, _) = Create();
        var profile = Profile();
        await orchestrator.ApplyProfilesAsync([profile]);
        var session = sessions[0];
        await session.Started;
        var idle = new PrinterTelemetry(profile.PrinterId)
        {
            State = UniversalPrinterState.Idle,
            Temperatures = [Heater("nozzle", 300), Heater("bed", 100)],
        };

        session.Telemetry!.Send(idle with { IsChangingFilament = true });
        var refused = await Assert.ThrowsAsync<ActionUnavailableException>(
            () => orchestrator.SetTemperatureAsync(profile.PrinterId, "nozzle", 60, ct));
        Assert.Equal("The printer is changing filament.", refused.Message);
        Assert.Empty(session.Calls);

        session.Telemetry.Send(idle);
        var answer = new TaskCompletionSource();
        session.TemperatureGate = answer.Task;
        var first = orchestrator.SetTemperatureAsync(profile.PrinterId, "nozzle", 200, ct);
        var second = orchestrator.SetTemperatureAsync(profile.PrinterId, "bed", 60, ct);

        Assert.Equal(["temperature:nozzle:200", "temperature:bed:60"], session.Calls);
        answer.SetResult();
        await Task.WhenAll(first, second);
        await orchestrator.DisposeAsync();
    }

    /// <summary>A session that ignores being told to stop and ends only when the test lets it.</summary>
    private sealed class LateSession : IPrinterSession, IConsoleOutput
    {
        private readonly TaskCompletionSource _disposed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IConsoleSink? Console { get; private set; }

        public Task Disposed => _disposed.Task;

        public Task Started => _started.Task;

        public ITelemetrySink? Telemetry { get; private set; }

        public void End() => _ended.SetResult();

        public void SetConsoleSink(IConsoleSink sink) => Console = sink;

        public Task RunAsync(ITelemetrySink telemetry, CancellationToken cancellationToken)
        {
            Telemetry = telemetry;
            _started.TrySetResult();
            return _ended.Task;
        }

        public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken cancellationToken) =>
            Task.FromResult(ConnectionTestResult.Ok());

        public ValueTask DisposeAsync()
        {
            _disposed.TrySetResult();
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>A session that ends when it is told to, but blocks while it is cancelled or disposed.</summary>
    private sealed class HangingCloseSession : IPrinterSession
    {
        private readonly ManualResetEventSlim _released;
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly bool _whenCancelled;

        public HangingCloseSession(ManualResetEventSlim released, bool whenCancelled)
        {
            _released = released;
            _whenCancelled = whenCancelled;
        }

        public Task Started => _started.Task;

        public async Task RunAsync(ITelemetrySink telemetry, CancellationToken cancellationToken)
        {
            var ended = Task.Delay(Timeout.Infinite, cancellationToken);
            if (_whenCancelled)
            {
                cancellationToken.Register(() => _released.Wait(CancellationToken.None));
            }

            _started.TrySetResult();
            await ended;
        }

        public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken cancellationToken) =>
            Task.FromResult(ConnectionTestResult.Ok());

        public ValueTask DisposeAsync()
        {
            if (!_whenCancelled)
            {
                _released.Wait(CancellationToken.None);
            }

            return ValueTask.CompletedTask;
        }
    }

    /// <summary>A session that never ends, whatever it is told: a connector stuck in a blocking call.</summary>
    private sealed class StuckSession : IPrinterSession
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started => _started.Task;

        public Task RunAsync(ITelemetrySink telemetry, CancellationToken cancellationToken)
        {
            _started.TrySetResult();
            return new TaskCompletionSource().Task;
        }

        public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken cancellationToken) =>
            Task.FromResult(ConnectionTestResult.Ok());

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>A session that fails while the host connects its console, before it runs.</summary>
    private sealed class FailingSetupSession : IPrinterSession, IConsoleOutput
    {
        private readonly TaskCompletionSource _disposed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Disposed => _disposed.Task;

        public void SetConsoleSink(IConsoleSink sink) => throw new InvalidOperationException("broken extension");

        public Task RunAsync(ITelemetrySink telemetry, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken cancellationToken) =>
            Task.FromResult(ConnectionTestResult.Ok());

        public ValueTask DisposeAsync()
        {
            _disposed.TrySetResult();
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>A session that reports a console and writes one line as soon as it runs.</summary>
    private sealed class ConsoleSession : IPrinterSession, IConsoleOutput
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private IConsoleSink? _sink;

        public bool SinkWasSetBeforeRun { get; private set; }

        public Task Started => _started.Task;

        public void SetConsoleSink(IConsoleSink sink) => _sink = sink;

        public async Task RunAsync(ITelemetrySink telemetry, CancellationToken cancellationToken)
        {
            SinkWasSetBeforeRun = _sink is not null;
            _sink?.WriteLine("hello from the printer");
            _started.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken cancellationToken) =>
            Task.FromResult(ConnectionTestResult.Ok());

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_session_that_reports_a_console_gets_its_sink_before_it_runs_and_its_lines_are_kept()
    {
        var session = new ConsoleSession();
        var log = new Events.PrinterConsoleLog();
        var orchestrator = new PrinterOrchestrator(
            new ConnectorRegistry().Add(new FakeConnector(Id, _ => session)), new FakeTelemetry(),
            dataRoot: Path.Combine(Path.GetTempPath(), "octagrid-tests"), console: log);
        var profile = Profile();

        await orchestrator.ApplyProfilesAsync([profile]);
        await session.Started;

        Assert.True(session.SinkWasSetBeforeRun);
        Assert.Equal(["hello from the printer"], log.Get(profile.PrinterId, null, 10).Lines.Select(l => l.Text));
        await orchestrator.DisposeAsync();
    }

    /// <summary>A session that takes commands and writes an answer to its console for each one.</summary>
    private sealed class CommandSession : IPrinterSession, IConsoleOutput, IConsoleInput
    {
        private IConsoleSink? _sink;

        public List<string> Received { get; } = [];

        public Exception? Failure { get; set; }

        public void SetConsoleSink(IConsoleSink sink) => _sink = sink;

        public Task SendCommandAsync(string command, CancellationToken cancellationToken)
        {
            if (Failure is not null)
            {
                throw Failure;
            }

            Received.Add(command);
            _sink?.WriteLine("ok");
            return Task.CompletedTask;
        }

        public Task RunAsync(ITelemetrySink telemetry, CancellationToken cancellationToken) =>
            Task.Delay(Timeout.Infinite, cancellationToken);

        public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken cancellationToken) =>
            Task.FromResult(ConnectionTestResult.Ok());

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static async Task<(PrinterOrchestrator Orchestrator, CommandSession Session, Events.PrinterConsoleLog Log, Guid PrinterId)>
        StartCommandSession()
    {
        var session = new CommandSession();
        var log = new Events.PrinterConsoleLog();
        var orchestrator = new PrinterOrchestrator(
            new ConnectorRegistry().Add(new FakeConnector(Id, _ => session)), new FakeTelemetry(),
            dataRoot: Path.Combine(Path.GetTempPath(), "octagrid-tests"), console: log);
        var profile = Profile();
        await orchestrator.ApplyProfilesAsync([profile]);
        return (orchestrator, session, log, profile.PrinterId);
    }

    [Fact]
    public async Task A_command_is_shown_in_the_console_before_it_is_sent_and_the_answer_follows()
    {
        var (orchestrator, session, log, printerId) = await StartCommandSession();

        await orchestrator.SendConsoleCommandAsync(printerId, "  M105  ", CancellationToken.None);

        Assert.Equal(["M105"], session.Received);
        Assert.Equal(["> M105", "ok"], log.Get(printerId, null, 10).Lines.Select(l => l.Text));
        await orchestrator.DisposeAsync();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("M105\nM104 S0")]
    [InlineData("M105\u0000")]
    public async Task A_command_that_is_not_one_line_of_plain_text_never_reaches_the_printer(string command)
    {
        var (orchestrator, session, log, printerId) = await StartCommandSession();

        await Assert.ThrowsAsync<OctaGrid.Extensions.Models.Exceptions.ValidationException>(
            () => orchestrator.SendConsoleCommandAsync(printerId, command, CancellationToken.None));

        Assert.Empty(session.Received);
        Assert.Empty(log.Get(printerId, null, 10).Lines);
        await orchestrator.DisposeAsync();
    }

    [Fact]
    public async Task A_command_that_is_too_long_never_reaches_the_printer()
    {
        var (orchestrator, session, _, printerId) = await StartCommandSession();

        await Assert.ThrowsAsync<OctaGrid.Extensions.Models.Exceptions.ValidationException>(() => orchestrator.SendConsoleCommandAsync(
            printerId, new string('x', OctaGrid.Extensions.Models.ConsoleCommandRules.MaxLength + 1), CancellationToken.None));

        Assert.Empty(session.Received);
        await orchestrator.DisposeAsync();
    }

    [Theory]
    [InlineData("M587 S\"home\" P\"hunter2\"", "M587")]
    [InlineData("M587S\"home\"P\"hunter2\"", "M587")]
    [InlineData("m587s\"home\"p\"hunter2\"", "m587")]
    [InlineData("M587\u00A0P\"hunter2\"", "M587")]
    [InlineData("N12 M587 S\"home\" P\"hunter2\"*71", "M587")]
    [InlineData("N12M587P\"hunter2\"", "M587")]
    [InlineData("M587.1P\"hunter2\"", "M587.1")]
    [InlineData("SET_WIFI PASSWORD=hunter2", "SET_WIFI")]
    [InlineData("set_wifi PASSWORD=hunter2", "set_wifi")]
    [InlineData("SET_WIFI\"hunter2\"", "SET_WIFI")]
    [InlineData("SET_WIFI=hunter2", "SET_WIFI")]
    [InlineData("_CONNECT2 KEY=hunter2", "_CONNECT2")]
    [InlineData("; hunter2", "(unrecognized)")]
    [InlineData("\"hunter2\"", "(unrecognized)")]
    [InlineData("AVeryLongTokenThatIsMoreLikelyToBeAKeyOrAPasswordThanACommandhunter2", "(unrecognized)")]
    public async Task The_log_names_a_command_but_never_shows_its_arguments_which_can_hold_a_secret(string command, string loggedName)
    {
        var session = new CommandSession();
        var loggerFactory = new CapturingLoggerFactory();
        var orchestrator = new PrinterOrchestrator(
            new ConnectorRegistry().Add(new FakeConnector(Id, _ => session)), new FakeTelemetry(), loggerFactory,
            dataRoot: Path.Combine(Path.GetTempPath(), "octagrid-tests"), console: new Events.PrinterConsoleLog());
        var profile = Profile();
        await orchestrator.ApplyProfilesAsync([profile]);

        await orchestrator.SendConsoleCommandAsync(profile.PrinterId, command, CancellationToken.None);

        Assert.Equal([command], session.Received);
        Assert.Contains($"Sending console command {loggedName} to printer {profile.PrinterId}", loggerFactory.Messages);
        Assert.DoesNotContain(loggerFactory.Messages, m => m.Contains("hunter2", StringComparison.Ordinal));
        await orchestrator.DisposeAsync();
    }

    [Fact]
    public async Task The_echo_of_a_command_is_shown_even_while_the_printer_floods_the_console()
    {
        var session = new CommandSession();
        var log = new Events.PrinterConsoleLog(options: new Events.PrinterConsoleLogOptions(Burst: 2, LinesPerSecond: 1));
        var orchestrator = new PrinterOrchestrator(
            new ConnectorRegistry().Add(new FakeConnector(Id, _ => session)), new FakeTelemetry(),
            dataRoot: Path.Combine(Path.GetTempPath(), "octagrid-tests"), console: log);
        var profile = Profile();
        await orchestrator.ApplyProfilesAsync([profile]);
        var sink = log.CreateSink(profile.PrinterId);
        for (var i = 0; i < 10; i++)
        {
            sink.WriteLine($"spam {i}");
        }

        await orchestrator.SendConsoleCommandAsync(profile.PrinterId, "M112", CancellationToken.None);

        Assert.Contains(log.Get(profile.PrinterId, null, 50).Lines, l => l.Text == "> M112");
        await orchestrator.DisposeAsync();
    }

    [Fact]
    public async Task A_printer_without_a_running_session_cannot_take_a_command()
    {
        var (orchestrator, _, _, _) = await StartCommandSession();

        await Assert.ThrowsAsync<OctaGrid.Extensions.Models.Exceptions.NotFoundException>(
            () => orchestrator.SendConsoleCommandAsync(Guid.NewGuid(), "M105", CancellationToken.None));
        await orchestrator.DisposeAsync();
    }

    [Fact]
    public async Task A_connector_that_cannot_take_commands_refuses_with_a_reason_the_user_can_read()
    {
        var session = new ConsoleSession();
        var log = new Events.PrinterConsoleLog();
        var orchestrator = new PrinterOrchestrator(
            new ConnectorRegistry().Add(new FakeConnector(Id, _ => session)), new FakeTelemetry(),
            dataRoot: Path.Combine(Path.GetTempPath(), "octagrid-tests"), console: log);
        var profile = Profile();
        await orchestrator.ApplyProfilesAsync([profile]);

        var error = await Assert.ThrowsAsync<OctaGrid.Extensions.Models.Exceptions.ValidationException>(
            () => orchestrator.SendConsoleCommandAsync(profile.PrinterId, "M105", CancellationToken.None));

        Assert.Equal("This printer's connector cannot send commands.", error.Message);
        Assert.DoesNotContain(log.Get(profile.PrinterId, null, 10).Lines, l => l.Text.StartsWith('>'));
        await orchestrator.DisposeAsync();
    }

    [Fact]
    public async Task A_printer_that_rejects_a_command_passes_the_reason_on()
    {
        var (orchestrator, session, _, printerId) = await StartCommandSession();
        session.Failure = new OctaGrid.Extensions.Models.Exceptions.ValidationException("command", "Unknown command \"FOO\".");

        var error = await Assert.ThrowsAsync<OctaGrid.Extensions.Models.Exceptions.ValidationException>(
            () => orchestrator.SendConsoleCommandAsync(printerId, "FOO", CancellationToken.None));

        Assert.Equal("Unknown command \"FOO\".", error.Message);
        await orchestrator.DisposeAsync();
    }

    [Fact]
    public async Task Console_output_is_dropped_when_the_host_keeps_no_console()
    {
        var session = new ConsoleSession();
        var orchestrator = new PrinterOrchestrator(
            new ConnectorRegistry().Add(new FakeConnector(Id, _ => session)), new FakeTelemetry(),
            dataRoot: Path.Combine(Path.GetTempPath(), "octagrid-tests"));

        await orchestrator.ApplyProfilesAsync([Profile()]);
        await session.Started;

        Assert.False(session.SinkWasSetBeforeRun);
        await orchestrator.DisposeAsync();
    }

    [Fact]
    public async Task A_session_that_ignores_the_stop_does_not_hold_up_the_change_of_printers()
    {
        var stuck = new StuckSession();
        var connector = new FakeConnector(Id, _ => stuck);
        var orchestrator = new PrinterOrchestrator(
            new ConnectorRegistry().Add(connector), new FakeTelemetry(),
            dataRoot: Path.Combine(Path.GetTempPath(), "octagrid-tests"), stopTimeout: TimeSpan.FromMilliseconds(50));
        await orchestrator.ApplyProfilesAsync([Profile()]);
        await stuck.Started;

        // Without the limit this never completes; the wait only fails the test instead of hanging it.
        await orchestrator.ApplyProfilesAsync([]).WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);

        Assert.Equal(0, orchestrator.ActiveSessionCount(Id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_session_that_hangs_while_it_is_closed_does_not_hold_up_the_change_of_printers(bool whenCancelled)
    {
        using var released = new ManualResetEventSlim();
        var hanging = new HangingCloseSession(released, whenCancelled);
        var orchestrator = new PrinterOrchestrator(
            new ConnectorRegistry().Add(new FakeConnector(Id, _ => hanging)), new FakeTelemetry(),
            dataRoot: Path.Combine(Path.GetTempPath(), "octagrid-tests"), stopTimeout: TimeSpan.FromMilliseconds(50));
        await orchestrator.ApplyProfilesAsync([Profile()]);
        await hanging.Started;

        try
        {
            // On its own thread, so a change that blocks fails the test instead of hanging it.
            await Task.Run(() => orchestrator.ApplyProfilesAsync([]), TestContext.Current.CancellationToken)
                .WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        }
        finally
        {
            released.Set();
        }

        Assert.Equal(0, orchestrator.ActiveSessionCount(Id));
    }

    [Fact]
    public async Task A_session_that_ends_after_it_was_abandoned_is_disposed()
    {
        var late = new LateSession();
        var (orchestrator, _, _) = CreateWithLate(late);
        await orchestrator.ApplyProfilesAsync([Profile()]);
        await late.Started;
        await orchestrator.ApplyProfilesAsync([]);
        Assert.False(late.Disposed.IsCompleted);

        late.End();

        await late.Disposed.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task What_an_abandoned_session_still_reports_is_ignored()
    {
        var late = new LateSession();
        var (orchestrator, telemetry, console) = CreateWithLate(late);
        var profile = Profile();
        await orchestrator.ApplyProfilesAsync([profile]);
        await late.Started;
        await orchestrator.ApplyProfilesAsync([]);

        late.Telemetry!.Send(new PrinterTelemetry(profile.PrinterId) { State = UniversalPrinterState.Printing });
        late.Console!.WriteLine("late");

        Assert.Equal(UniversalPrinterState.Offline, telemetry.Sent[^1].State);
        Assert.Empty(console.Get(profile.PrinterId, null, 10).Lines);
        late.End();
    }

    private static (PrinterOrchestrator Orchestrator, FakeTelemetry Telemetry, Events.PrinterConsoleLog Console) CreateWithLate(LateSession session)
    {
        var telemetry = new FakeTelemetry();
        var console = new Events.PrinterConsoleLog();
        var orchestrator = new PrinterOrchestrator(
            new ConnectorRegistry().Add(new FakeConnector(Id, _ => session)), telemetry,
            dataRoot: Path.Combine(Path.GetTempPath(), "octagrid-tests"), stopTimeout: TimeSpan.FromMilliseconds(50), console: console);
        return (orchestrator, telemetry, console);
    }

    [Fact]
    public async Task Starts_a_session_with_the_profile_and_passes_on_what_it_reports()
    {
        var (orchestrator, connector, sessions, telemetry) = Create();
        var profile = Profile(apiKey: "secret");

        await orchestrator.ApplyProfilesAsync([profile]);
        await sessions.Single().Started;
        var reported = new PrinterTelemetry(profile.PrinterId) { State = UniversalPrinterState.Printing };
        sessions.Single().Telemetry!.Send(reported);

        Assert.Same(profile, Assert.Single(connector.Created));
        Assert.Same(reported, telemetry.Sent.Last());
        await orchestrator.DisposeAsync();
    }

    [Fact]
    public async Task Does_not_restart_when_an_equal_profile_arrives_with_new_dictionary_instances()
    {
        var (orchestrator, connector, sessions, _) = Create();
        var id = Guid.NewGuid();

        await orchestrator.ApplyProfilesAsync([Profile(id, apiKey: "k")]);
        await orchestrator.ApplyProfilesAsync([Profile(id, apiKey: "k")]);

        Assert.Single(connector.Created);
        Assert.False(sessions.Single().Disposed);
        await orchestrator.DisposeAsync();
    }

    [Fact]
    public async Task Restarts_when_the_endpoint_or_settings_change()
    {
        var (orchestrator, connector, sessions, _) = Create();
        var id = Guid.NewGuid();

        await orchestrator.ApplyProfilesAsync([Profile(id, url: "10.0.0.1")]);
        await orchestrator.ApplyProfilesAsync([Profile(id, url: "10.0.0.2")]);
        await orchestrator.ApplyProfilesAsync([Profile(id, url: "10.0.0.2", apiKey: "new")]);

        Assert.Equal(3, connector.Created.Count);
        Assert.True(sessions[0].Disposed);
        Assert.True(sessions[1].Disposed);
        Assert.False(sessions[2].Disposed);
        await orchestrator.DisposeAsync();
    }

    [Fact]
    public async Task Stops_sessions_for_printers_that_are_no_longer_wanted()
    {
        var (orchestrator, _, sessions, _) = Create();

        await orchestrator.ApplyProfilesAsync([Profile()]);
        await orchestrator.ApplyProfilesAsync([]);

        Assert.True(sessions.Single().Disposed);
    }

    [Fact]
    public async Task Disposing_stops_all_sessions()
    {
        var (orchestrator, _, sessions, _) = Create();
        await orchestrator.ApplyProfilesAsync([Profile(), Profile()]);

        await orchestrator.DisposeAsync();

        Assert.All(sessions, s => Assert.True(s.Disposed));
    }

    [Fact]
    public async Task A_printer_with_a_missing_connector_does_not_stop_the_others()
    {
        var (orchestrator, connector, _, _) = Create();
        var good = Profile();

        await orchestrator.ApplyProfilesAsync([Profile(connectorId: "acme.missing"), good]);

        Assert.Same(good, Assert.Single(connector.Created));
        await orchestrator.DisposeAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_connector_that_creates_no_session_does_not_stop_the_others(bool returnsNull)
    {
        var broken = new FakeConnector("acme.broken",
            _ => returnsNull ? null! : throw new InvalidOperationException("broken extension"));
        var session = new FakeSession();
        var telemetry = new FakeTelemetry();
        var orchestrator = new PrinterOrchestrator(
            new ConnectorRegistry().Add(broken).Add(new FakeConnector(Id, _ => session)), telemetry,
            dataRoot: Path.Combine(Path.GetTempPath(), "octagrid-tests"));
        var bad = Profile(connectorId: "acme.broken");

        await orchestrator.ApplyProfilesAsync([bad, Profile()]);

        await session.Started.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(0, orchestrator.ActiveSessionCount("acme.broken"));
        Assert.Equal(UniversalPrinterState.Offline, telemetry.Sent.Last(t => t.PrinterId == bad.PrinterId).State);
        await orchestrator.DisposeAsync();
    }

    [Fact]
    public async Task A_printer_whose_session_cannot_be_created_again_is_shown_offline_until_it_can()
    {
        var fails = false;
        var connector = new FakeConnector(Id, _ => fails ? throw new InvalidOperationException("broken extension") : new FakeSession());
        var telemetry = new FakeTelemetry();
        var orchestrator = new PrinterOrchestrator(
            new ConnectorRegistry().Add(connector), telemetry, dataRoot: Path.Combine(Path.GetTempPath(), "octagrid-tests"));
        var id = Guid.NewGuid();
        await orchestrator.ApplyProfilesAsync([Profile(id, url: "10.0.0.1")]);

        fails = true;
        await orchestrator.ApplyProfilesAsync([Profile(id, url: "10.0.0.2")]);

        Assert.Equal(UniversalPrinterState.Offline, telemetry.Sent[^1].State);
        Assert.Equal(0, orchestrator.ActiveSessionCount(Id));

        fails = false;
        await orchestrator.ApplyProfilesAsync([Profile(id, url: "10.0.0.2")]);

        Assert.Equal(UniversalPrinterState.Connecting, telemetry.Sent[^1].State);
        Assert.Equal(1, orchestrator.ActiveSessionCount(Id));
        await orchestrator.DisposeAsync();
    }

    [Fact]
    public async Task A_session_that_fails_before_it_runs_is_disposed_and_does_not_stop_the_others()
    {
        var failing = new FailingSetupSession();
        var session = new FakeSession();
        var orchestrator = new PrinterOrchestrator(
            new ConnectorRegistry().Add(new FakeConnector("acme.broken", _ => failing)).Add(new FakeConnector(Id, _ => session)),
            new FakeTelemetry(), dataRoot: Path.Combine(Path.GetTempPath(), "octagrid-tests"), console: new Events.PrinterConsoleLog());

        await orchestrator.ApplyProfilesAsync([Profile(connectorId: "acme.broken"), Profile()]);

        await session.Started.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await failing.Disposed.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(0, orchestrator.ActiveSessionCount("acme.broken"));
        await orchestrator.DisposeAsync();
    }

    [Fact]
    public async Task Routes_operations_to_the_session_capabilities()
    {
        var (orchestrator, _, sessions, _) = Create();
        var profile = Profile();
        var ct = CancellationToken.None;
        await orchestrator.ApplyProfilesAsync([profile]);

        await orchestrator.StartPrintJobAsync(profile.PrinterId, "a.gcode", null, ct);
        await orchestrator.PausePrintJobAsync(profile.PrinterId, ct);
        await orchestrator.ResumePrintJobAsync(profile.PrinterId, ct);
        await orchestrator.StopPrintJobAsync(profile.PrinterId, ct);
        await orchestrator.UploadFileAsync(profile.PrinterId, new MemoryStream(), "b.gcode", overwrite: true, ct);
        await orchestrator.DeleteFileAsync(profile.PrinterId, "c.gcode", ct);
        var files = await orchestrator.GetPrinterFilesAsync(profile.PrinterId, ct);
        var thumbnail = await orchestrator.GetThumbnailAsync(profile.PrinterId, "a.gcode", ct);

        Assert.Equal(
            ["start:a.gcode", "pause", "resume", "stop", "upload:b.gcode", "delete:c.gcode", "list", "thumb:a.gcode"],
            sessions.Single().Calls);
        Assert.Single(files);
        Assert.Equal("image/png", thumbnail?.ContentType);
        await orchestrator.DisposeAsync();
    }

    private sealed class PlanningSession : IPrinterSession, IPrintControl, IPrintStartOptions, IFileStorage
    {
        public Task<IReadOnlyList<PrintMetadata>> ListFilesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PrintMetadata>>([]);

        public Task UploadFileAsync(Stream content, string fileName, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DeleteFileAsync(string fileName, CancellationToken cancellationToken) => Task.CompletedTask;

        public List<string> Calls { get; } = [];

        public PrintStartChoices? Choices { get; private set; }

        public Task RunAsync(ITelemetrySink telemetry, CancellationToken cancellationToken) =>
            Task.Delay(Timeout.Infinite, cancellationToken);

        public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken cancellationToken) =>
            Task.FromResult(ConnectionTestResult.Ok());

        public Task<PrintStartPlan> GetStartPlanAsync(string fileName, CancellationToken cancellationToken)
        {
            Calls.Add($"plan:{fileName}");
            return Task.FromResult(new PrintStartPlan(
                fileName,
                [new PrintPlate(1, Thumbnail: new PrintThumbnail("image/png", [1])), new PrintPlate(2, Thumbnail: new PrintThumbnail("image/png", [2]))],
                []));
        }

        public Task StartPrintAsync(string fileName, PrintStartChoices choices, CancellationToken cancellationToken)
        {
            Calls.Add($"start-with-choices:{fileName}");
            Choices = choices;
            return Task.CompletedTask;
        }

        public Task StartPrintAsync(string fileName, CancellationToken cancellationToken)
        {
            Calls.Add($"start:{fileName}");
            return Task.CompletedTask;
        }

        public Task PausePrintAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task ResumePrintAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopPrintAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_connector_with_start_choices_gets_asked_for_the_plan_and_given_the_choices()
    {
        var session = new PlanningSession();
        var orchestrator = new PrinterOrchestrator(
            new ConnectorRegistry().Add(new FakeConnector(Id, _ => session)), new FakeTelemetry(),
            dataRoot: Path.Combine(Path.GetTempPath(), "octagrid-tests"));
        var profile = Profile();
        var choices = new PrintStartChoices(2);
        var ct = CancellationToken.None;
        await orchestrator.ApplyProfilesAsync([profile]);

        var plan = await orchestrator.GetPrintStartPlanAsync(profile.PrinterId, "a.gcode.3mf", ct);
        await orchestrator.StartPrintJobAsync(profile.PrinterId, "a.gcode.3mf", choices, ct);

        Assert.Equal(2, plan?.Plates.Count);
        Assert.Equal(["plan:a.gcode.3mf", "start-with-choices:a.gcode.3mf"], session.Calls);
        Assert.Same(choices, session.Choices);
        await orchestrator.DisposeAsync();
    }

    [Fact]
    public async Task A_connector_without_start_choices_has_no_plan_and_starts_as_before()
    {
        var (orchestrator, _, sessions, _) = Create();
        var profile = Profile();
        var ct = CancellationToken.None;
        await orchestrator.ApplyProfilesAsync([profile]);

        Assert.Null(await orchestrator.GetPrintStartPlanAsync(profile.PrinterId, "a.gcode", ct));
        await orchestrator.StartPrintJobAsync(profile.PrinterId, "a.gcode", new PrintStartChoices(), ct);

        Assert.Equal(["start:a.gcode"], sessions.Single().Calls);
        await orchestrator.DisposeAsync();
    }

    [Fact]
    public async Task Chosen_spools_a_session_cannot_apply_start_nothing()
    {
        var (orchestrator, _, sessions, _) = Create();
        var profile = Profile();
        await orchestrator.ApplyProfilesAsync([profile]);
        var choices = new PrintStartChoices { Spools = new Dictionary<int, SpoolChoice> { [1] = new("ams:0", "PLA") } };

        await Assert.ThrowsAsync<ValidationException>(() => orchestrator.StartPrintJobAsync(profile.PrinterId, "a.gcode", choices, CancellationToken.None));

        Assert.Empty(sessions.Single().Calls);
        await orchestrator.DisposeAsync();
    }

    [Fact]
    public async Task A_started_print_keeps_the_picture_of_the_plate_the_user_chose()
    {
        var root = Path.Combine(Path.GetTempPath(), "octagrid-file-cache-tests", Guid.NewGuid().ToString("N"));
        var orchestrator = new PrinterOrchestrator(
            new ConnectorRegistry().Add(new FakeConnector(Id, _ => new PlanningSession())), new FakeTelemetry(),
            dataRoot: Path.Combine(Path.GetTempPath(), "octagrid-tests"),
            fileCache: new PrinterFileCache(root));
        var profile = Profile();
        var ct = CancellationToken.None;
        try
        {
            await orchestrator.ApplyProfilesAsync([profile]);

            await orchestrator.GetPrintStartPlanAsync(profile.PrinterId, "a.gcode.3mf", ct);
            await orchestrator.StartPrintJobAsync(profile.PrinterId, "a.gcode.3mf", new PrintStartChoices(2), ct);

            // The printer reports the job by the file's name without its extension.
            Assert.Equal([2], (await orchestrator.GetJobPictureAsync(profile.PrinterId, "a", ct))?.Data);
        }
        finally
        {
            await orchestrator.DisposeAsync();
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task A_print_of_a_replaced_file_does_not_keep_the_picture_of_the_old_plan()
    {
        var root = Path.Combine(Path.GetTempPath(), "octagrid-file-cache-tests", Guid.NewGuid().ToString("N"));
        var orchestrator = new PrinterOrchestrator(
            new ConnectorRegistry().Add(new FakeConnector(Id, _ => new PlanningSession())), new FakeTelemetry(),
            dataRoot: Path.Combine(Path.GetTempPath(), "octagrid-tests"),
            fileCache: new PrinterFileCache(root));
        var profile = Profile();
        var ct = CancellationToken.None;
        try
        {
            await orchestrator.ApplyProfilesAsync([profile]);
            await orchestrator.GetPrintStartPlanAsync(profile.PrinterId, "a.gcode.3mf", ct);

            await orchestrator.UploadFileAsync(profile.PrinterId, new MemoryStream(), "A.gcode.3mf", overwrite: true, ct);
            await orchestrator.StartPrintJobAsync(profile.PrinterId, "a.gcode.3mf", new PrintStartChoices(2), ct);

            Assert.Null(await orchestrator.GetJobPictureAsync(profile.PrinterId, "a", ct));
        }
        finally
        {
            await orchestrator.DisposeAsync();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task A_print_started_without_a_plan_keeps_the_files_thumbnail()
    {
        var root = Path.Combine(Path.GetTempPath(), "octagrid-file-cache-tests", Guid.NewGuid().ToString("N"));
        var session = new FakeSession();
        var orchestrator = new PrinterOrchestrator(
            new ConnectorRegistry().Add(new FakeConnector(Id, _ => session)), new FakeTelemetry(),
            dataRoot: Path.Combine(Path.GetTempPath(), "octagrid-tests"),
            fileCache: new PrinterFileCache(root));
        var profile = Profile();
        var ct = CancellationToken.None;
        try
        {
            await orchestrator.ApplyProfilesAsync([profile]);

            await orchestrator.StartPrintJobAsync(profile.PrinterId, "a.gcode", null, ct);

            Assert.Equal(["start:a.gcode", "thumb:a.gcode"], session.Calls);
            Assert.Equal([9], (await orchestrator.GetJobPictureAsync(profile.PrinterId, "a", ct))?.Data);
        }
        finally
        {
            await orchestrator.DisposeAsync();
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task A_thumbnail_kept_in_the_file_cache_is_not_asked_of_the_printer_again()
    {
        var root = Path.Combine(Path.GetTempPath(), "octagrid-file-cache-tests", Guid.NewGuid().ToString("N"));
        var sessions = new List<FakeSession>();
        var connector = new FakeConnector(Id, _ =>
        {
            var session = new FakeSession();
            sessions.Add(session);
            return session;
        });
        var orchestrator = new PrinterOrchestrator(
            new ConnectorRegistry().Add(connector), new FakeTelemetry(),
            dataRoot: Path.Combine(Path.GetTempPath(), "octagrid-tests"),
            fileCache: new PrinterFileCache(root));
        var profile = Profile();
        var ct = CancellationToken.None;
        try
        {
            await orchestrator.ApplyProfilesAsync([profile]);
            await orchestrator.GetPrinterFilesAsync(profile.PrinterId, ct);

            var first = await orchestrator.GetThumbnailAsync(profile.PrinterId, "a.gcode", ct);
            var second = await orchestrator.GetThumbnailAsync(profile.PrinterId, "a.gcode", ct);

            Assert.Equal(["list", "thumb:a.gcode"], sessions.Single().Calls);
            Assert.Equal(first!.Data, second!.Data);
        }
        finally
        {
            await orchestrator.DisposeAsync();
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_print_of_a_replaced_file_does_not_keep_the_old_files_thumbnail(bool uploadFails)
    {
        var root = Path.Combine(Path.GetTempPath(), "octagrid-file-cache-tests", Guid.NewGuid().ToString("N"));
        var session = new FakeSession();
        var orchestrator = new PrinterOrchestrator(
            new ConnectorRegistry().Add(new FakeConnector(Id, _ => session)), new FakeTelemetry(),
            dataRoot: Path.Combine(Path.GetTempPath(), "octagrid-tests"),
            fileCache: new PrinterFileCache(root));
        var profile = Profile();
        var ct = CancellationToken.None;
        try
        {
            await orchestrator.ApplyProfilesAsync([profile]);
            await orchestrator.GetPrinterFilesAsync(profile.PrinterId, ct);
            await orchestrator.GetThumbnailAsync(profile.PrinterId, "a.gcode", ct);
            session.Thumbnail = [7];
            session.UploadFailure = uploadFails ? new IOException("The connection was closed.") : null;

            var upload = await Record.ExceptionAsync(
                () => orchestrator.UploadFileAsync(profile.PrinterId, new MemoryStream(), "a.gcode", overwrite: true, ct));
            Assert.Same(session.UploadFailure, upload);
            await orchestrator.StartPrintJobAsync(profile.PrinterId, "a.gcode", null, ct);

            Assert.Equal([7], (await orchestrator.GetJobPictureAsync(profile.PrinterId, "a", ct))?.Data);
        }
        finally
        {
            await orchestrator.DisposeAsync();
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Reads_for_an_unknown_printer_return_nothing()
    {
        var (orchestrator, _, _, _) = Create();
        var unknown = Guid.NewGuid();
        var ct = CancellationToken.None;

        Assert.Empty(await orchestrator.GetPrinterFilesAsync(unknown, ct));
        Assert.Null(await orchestrator.GetThumbnailAsync(unknown, "a.gcode", ct));
    }

    public static TheoryData<string> PrinterCommands => ["pause", "resume", "stop", "delete", "download", "home", "move", "temperature", "extrude", "filament"];

    private static Task Command(PrinterOrchestrator orchestrator, string command, Guid printerId, CancellationToken ct) =>
        command switch
        {
            "pause" => orchestrator.PausePrintJobAsync(printerId, ct),
            "home" => orchestrator.HomePrinterAsync(printerId, ct),
            "move" => orchestrator.MovePrinterAsync(printerId, MotionAxis.X, 1, ct),
            "temperature" => orchestrator.SetTemperatureAsync(printerId, "nozzle", 60, ct),
            "filament" => orchestrator.EditFilamentAsync(printerId, new FilamentEdit("ams:0", "PLA", "FFFFFF", null, null), ct),
            "extrude" => orchestrator.ExtrudeFilamentAsync(printerId, "nozzle", 10, ct),
            "resume" => orchestrator.ResumePrintJobAsync(printerId, ct),
            "stop" => orchestrator.StopPrintJobAsync(printerId, ct),
            "delete" => orchestrator.DeleteFileAsync(printerId, "a.gcode", ct),
            "download" => orchestrator.DownloadFileAsync(printerId, "a.gcode", Stream.Null, ct),
            _ => throw new ArgumentOutOfRangeException(nameof(command), command, null),
        };

    [Theory]
    [MemberData(nameof(PrinterCommands))]
    public async Task A_command_for_a_printer_without_a_session_fails_instead_of_doing_nothing(string command)
    {
        var (orchestrator, _, _, _) = Create();

        await Assert.ThrowsAsync<NotFoundException>(() => Command(orchestrator, command, Guid.NewGuid(), CancellationToken.None));
        await orchestrator.DisposeAsync();
    }

    [Theory]
    [MemberData(nameof(PrinterCommands))]
    public async Task A_command_the_connector_cannot_do_fails_instead_of_doing_nothing(string command)
    {
        var orchestrator = new PrinterOrchestrator(
            new ConnectorRegistry().Add(new FakeConnector(Id, _ => new MinimalSession())), new FakeTelemetry(),
            dataRoot: Path.Combine(Path.GetTempPath(), "octagrid-tests"));
        var profile = Profile();
        await orchestrator.ApplyProfilesAsync([profile]);

        await Assert.ThrowsAsync<ValidationException>(() => Command(orchestrator, command, profile.PrinterId, CancellationToken.None));
        await orchestrator.DisposeAsync();
    }

    [Fact]
    public async Task Starting_on_a_printer_without_a_session_fails_instead_of_doing_nothing()
    {
        var (orchestrator, _, _, _) = Create();
        var unknown = Guid.NewGuid();
        var ct = CancellationToken.None;

        await Assert.ThrowsAsync<NotFoundException>(() => orchestrator.GetPrintStartPlanAsync(unknown, "a.gcode.3mf", ct));
        await Assert.ThrowsAsync<NotFoundException>(() => orchestrator.StartPrintJobAsync(unknown, "a.gcode.3mf", new PrintStartChoices(), ct));
        await Assert.ThrowsAsync<NotFoundException>(() => orchestrator.StartPrintJobAsync(unknown, "a.gcode.3mf", null, ct));
    }

    [Fact]
    public async Task Uploading_to_a_printer_that_cannot_take_the_file_fails_instead_of_doing_nothing()
    {
        var connector = new FakeConnector(Id, _ => new MinimalSession());
        var orchestrator = new PrinterOrchestrator(
            new ConnectorRegistry().Add(connector), new FakeTelemetry(),
            dataRoot: Path.Combine(Path.GetTempPath(), "octagrid-tests"));
        var withoutFiles = Profile();
        var ct = CancellationToken.None;
        await orchestrator.ApplyProfilesAsync([withoutFiles]);

        await Assert.ThrowsAsync<NotFoundException>(() => orchestrator.UploadFileAsync(Guid.NewGuid(), new MemoryStream([1]), "a.gcode", overwrite: false, ct));
        await Assert.ThrowsAsync<ValidationException>(() => orchestrator.UploadFileAsync(withoutFiles.PrinterId, new MemoryStream([1]), "a.gcode", overwrite: false, ct));
        await orchestrator.DisposeAsync();
    }

    [Fact]
    public async Task A_connector_without_a_capability_reads_as_empty_and_refuses_to_start()
    {
        var connector = new FakeConnector(Id, _ => new MinimalSession());
        var orchestrator = new PrinterOrchestrator(
            new ConnectorRegistry().Add(connector), new FakeTelemetry(),
            dataRoot: Path.Combine(Path.GetTempPath(), "octagrid-tests"));
        var profile = Profile();
        var ct = CancellationToken.None;
        await orchestrator.ApplyProfilesAsync([profile]);

        Assert.Empty(await orchestrator.GetPrinterFilesAsync(profile.PrinterId, ct));
        Assert.Null(await orchestrator.GetThumbnailAsync(profile.PrinterId, "a.gcode", ct));

        // A start the user confirmed must not vanish: it says the printer cannot print.
        await Assert.ThrowsAsync<ValidationException>(() => orchestrator.StartPrintJobAsync(profile.PrinterId, "a.gcode", null, ct));
        await Assert.ThrowsAsync<ValidationException>(() => orchestrator.GetPrintStartPlanAsync(profile.PrinterId, "a.gcode", ct));
        await orchestrator.DisposeAsync();
    }

    [Fact]
    public async Task Tells_clients_a_printer_is_offline_when_its_session_is_removed()
    {
        var (orchestrator, _, _, telemetry) = Create();
        var profile = Profile();
        await orchestrator.ApplyProfilesAsync([profile]);

        await orchestrator.ApplyProfilesAsync([]);

        var offline = telemetry.Sent[^1];
        Assert.Equal(profile.PrinterId, offline.PrinterId);
        Assert.Equal(OctaGrid.Extensions.Models.UniversalPrinterState.Offline, offline.State);
    }

    [Fact]
    public async Task Reports_connecting_when_a_session_starts_or_restarts_but_not_offline()
    {
        var (orchestrator, _, _, telemetry) = Create();
        var id = Guid.NewGuid();
        await orchestrator.ApplyProfilesAsync([Profile(id, url: "10.0.0.1")]);

        await orchestrator.ApplyProfilesAsync([Profile(id, url: "10.0.0.2")]);
        await orchestrator.DisposeAsync();

        Assert.Equal(2, telemetry.Sent.Count);
        Assert.All(telemetry.Sent, t =>
        {
            Assert.Equal(id, t.PrinterId);
            Assert.Equal(OctaGrid.Extensions.Models.UniversalPrinterState.Connecting, t.State);
        });
    }

    [Fact]
    public async Task Counts_the_active_sessions_per_connector()
    {
        var (orchestrator, _, _, _) = Create();
        await orchestrator.ApplyProfilesAsync([Profile(), Profile(), Profile(connectorId: "acme.missing")]);

        Assert.Equal(2, orchestrator.ActiveSessionCount(Id));
        Assert.Equal(2, orchestrator.ActiveSessionCount("ACME.FAKE"));
        Assert.Equal(0, orchestrator.ActiveSessionCount("acme.missing"));
        await orchestrator.DisposeAsync();
    }
}
