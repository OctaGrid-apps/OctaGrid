using System.Text.Json;
using System.Threading.Channels;
using OctaGrid.Connectors.Moonraker;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Connectors.Tests;

/// <summary>
/// A Moonraker printer that cannot be reached says so at once, and a command it refuses or does not answer fails with a
/// message for the user.
/// </summary>
public class MoonrakerConnectionLossTests
{
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> PrintCommands => ["start", "pause", "resume", "stop"];

    public static TheoryData<string> FileCommands => ["list", "find", "delete"];

    private sealed class Session : ITelemetrySink, IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        private readonly Channel<PrinterTelemetry> _sent = Channel.CreateUnbounded<PrinterTelemetry>();
        private readonly ManualResetEventSlim? _release;
        private readonly Task _running;

        /// <param name="release">Holds up the sink until it is set.</param>
        public Session(FakeMoonrakerServer server, RecordingLoggers? loggers = null, TimeProvider? time = null, ManualResetEventSlim? release = null)
            : this(server.Address, loggers, time, release: release)
        {
        }

        public Session(string address, RecordingLoggers? loggers, TimeProvider? time, HttpMessageInvoker? webSockets = null, ManualResetEventSlim? release = null)
        {
            _release = release;
            Client = new MoonrakerClient(
                new PrinterProfile(Guid.NewGuid(), MoonrakerConnector.Id, new Dictionary<string, string> { ["url"] = address }),
                loggers,
                webSockets,
                time);
            _running = Client.RunAsync(this, _stop.Token);
        }

        public MoonrakerClient Client { get; }

        public void Send(PrinterTelemetry telemetry)
        {
            _sent.Writer.TryWrite(telemetry);
            _release?.Wait(TimeSpan.FromSeconds(60));
        }

        public async Task<PrinterTelemetry> NextAsync() => await _sent.Reader.ReadAsync(Ct).AsTask().WaitAsync(Guard, Ct);

        public bool HasMore => _sent.Reader.TryPeek(out _);

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            await _running;
            await Client.DisposeAsync();
            _stop.Dispose();
        }
    }

    private sealed class UnreachableHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("No route to host.");
    }

    private sealed class CountingSink : ITelemetrySink
    {
        public int Count { get; private set; }

        public void Send(PrinterTelemetry telemetry) => Count++;
    }

    [Fact]
    public async Task A_move_is_one_script_that_restores_the_positioning_mode()
    {
        await using var server = new FakeMoonrakerServer();
        await using var session = new Session(server);
        await session.NextAsync();

        await session.Client.MoveAsync(MotionAxis.Z, -0.1, Ct);

        Assert.Equal(
            "SAVE_GCODE_STATE NAME=octagrid_move\nG91\nG1 Z-0.1 F600\nM400\nRESTORE_GCODE_STATE NAME=octagrid_move",
            Assert.Single(server.Scripts));
    }

    [Fact]
    public async Task A_refused_move_still_restores_the_positioning_mode()
    {
        await using var server = new FakeMoonrakerServer { CommandRefusal = "Must home axis first", OnlyFirstCommandFails = true };
        await using var session = new Session(server);
        await session.NextAsync();

        var refused = await Assert.ThrowsAsync<ValidationException>(() => session.Client.MoveAsync(MotionAxis.X, 10, Ct));

        Assert.Contains("Must home axis first", refused.Message, StringComparison.Ordinal);
        Assert.Equal("RESTORE_GCODE_STATE NAME=octagrid_move", server.Scripts[^1]);
    }

    [Fact]
    public async Task A_positioning_mode_that_could_not_be_restored_is_reported()
    {
        await using var server = new FakeMoonrakerServer { CommandRefusal = "Must home axis first" };
        await using var session = new Session(server);
        await session.NextAsync();

        var failed = await Assert.ThrowsAsync<UnconfirmedCommandException>(() => session.Client.MoveAsync(MotionAxis.X, 10, Ct));

        Assert.Contains("Must home axis first", failed.Message, StringComparison.Ordinal);
        Assert.Contains("relative positioning", failed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_move_given_up_after_it_was_sent_still_restores_the_positioning_mode()
    {
        await using var server = new FakeMoonrakerServer { HoldCommands = true, OnlyFirstCommandFails = true };
        await using var session = new Session(server);
        await session.NextAsync();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var move = session.Client.MoveAsync(MotionAxis.X, 10, cancel.Token);
        await server.CommandArrivedAsync(Ct);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => move.WaitAsync(Guard, Ct));
        Assert.Equal("RESTORE_GCODE_STATE NAME=octagrid_move", server.Scripts[^1]);
    }

    [Fact]
    public async Task A_move_without_an_answer_reports_that_the_mode_may_not_be_restored()
    {
        var clock = new TimeoutClock();
        await using var server = new FakeMoonrakerServer { HoldCommands = true };
        await using var session = new Session(server, time: clock);
        await session.NextAsync();

        var move = session.Client.MoveAsync(MotionAxis.X, 10, Ct);
        await server.CommandArrivedAsync(Ct);

        var failed = await Assert.ThrowsAsync<UnconfirmedCommandException>(() => clock.TimeOutUntilAsync(move).WaitAsync(Guard, Ct));
        Assert.Contains("relative positioning", failed.Message, StringComparison.Ordinal);
        // The restore, which the clock can give up on before the server has read it.
        await server.CommandArrivedAsync(Ct);
        Assert.Equal(2, server.Scripts.Count);
    }

    [Fact]
    public async Task A_move_Klipper_never_got_is_not_followed_by_a_restore()
    {
        await using var server = new FakeMoonrakerServer { CommandRefusal = "Klippy Host not connected", CommandRefusalCode = 503 };
        await using var session = new Session(server);
        await session.NextAsync();

        await Assert.ThrowsAsync<ValidationException>(() => session.Client.MoveAsync(MotionAxis.X, 10, Ct));

        Assert.Single(server.Scripts);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(-10)]
    public async Task Filament_is_moved_by_one_script_that_restores_the_extrusion_mode(int distanceMm)
    {
        await using var server = new FakeMoonrakerServer();
        await using var session = new Session(server);
        await session.NextAsync();

        await session.Client.ExtrudeAsync("nozzle", distanceMm, Ct);

        Assert.Equal(
            $"SAVE_GCODE_STATE NAME=octagrid_move\nM83\nG1 E{distanceMm} F300\nM400\nRESTORE_GCODE_STATE NAME=octagrid_move",
            Assert.Single(server.Scripts));
    }

    [Fact]
    public async Task A_refused_extrusion_restores_the_extrusion_mode_or_says_that_it_could_not()
    {
        await using var server = new FakeMoonrakerServer { CommandRefusal = "Extrude below minimum temp", OnlyFirstCommandFails = true };
        await using var session = new Session(server);
        await session.NextAsync();
        var refused = await Assert.ThrowsAsync<ValidationException>(() => session.Client.ExtrudeAsync("nozzle", 10, Ct));
        Assert.Contains("Extrude below minimum temp", refused.Message, StringComparison.Ordinal);
        Assert.Equal("RESTORE_GCODE_STATE NAME=octagrid_move", server.Scripts[^1]);

        await using var broken = new FakeMoonrakerServer { CommandRefusal = "Extrude below minimum temp" };
        await using var second = new Session(broken);
        await second.NextAsync();
        var failed = await Assert.ThrowsAsync<UnconfirmedCommandException>(() => second.Client.ExtrudeAsync("nozzle", 10, Ct));
        Assert.Contains("relative extrusion", failed.Message, StringComparison.Ordinal);
    }

    private static FakeMoonrakerServer HeaterServer(string? refusal = null) => new()
    {
        QueryStatus = MoonrakerSensorTests.DiscoveryWithLimits("300.0").GetProperty("status"),
        CommandRefusal = refusal,
    };

    [Theory]
    [InlineData("nozzle", 210, "SET_HEATER_TEMPERATURE HEATER=extruder TARGET=210")]
    [InlineData("bed", 0, "SET_HEATER_TEMPERATURE HEATER=heater_bed TARGET=0")]
    public async Task A_temperature_is_set_by_the_heaters_klipper_name(string sensorId, int celsius, string script)
    {
        await using var server = HeaterServer();
        await using var session = new Session(server);
        await session.NextAsync();

        await session.Client.SetTemperatureAsync(sensorId, celsius, Ct);

        Assert.Equal([script], server.Scripts);
    }

    [Theory]
    [InlineData("nozzle", 301)]
    [InlineData("bed", -1)]
    [InlineData("temperature_sensor cartographer", 50)]
    [InlineData("unknown", 50)]
    public async Task A_target_the_heater_cannot_take_is_not_sent(string sensorId, int celsius)
    {
        await using var server = HeaterServer();
        await using var session = new Session(server);
        await session.NextAsync();

        await Assert.ThrowsAsync<ValidationException>(() => session.Client.SetTemperatureAsync(sensorId, celsius, Ct));

        await server.SettleAsync(Ct);
        Assert.Empty(server.Scripts);
    }

    // The agent calls the connector with a lock held that its telemetry sink takes as well.
    [Fact]
    public async Task A_temperature_is_sent_while_the_sink_still_handles_a_report()
    {
        using var release = new ManualResetEventSlim();
        await using var server = HeaterServer();
        await using var session = new Session(server, release: release);
        try
        {
            await session.NextAsync();

            var set = Task.Run(() => session.Client.SetTemperatureAsync("nozzle", 210, Ct), Ct);

            await server.CommandArrivedAsync(Ct).WaitAsync(Guard, Ct);
            release.Set();
            await set;
        }
        finally
        {
            release.Set();
        }
    }

    [Fact]
    public async Task A_refused_temperature_passes_on_the_reason()
    {
        await using var server = HeaterServer("Extrude below minimum temp");
        await using var session = new Session(server);
        await session.NextAsync();

        var error = await Assert.ThrowsAsync<ValidationException>(() => session.Client.SetTemperatureAsync("nozzle", 200, Ct));

        Assert.Contains("Extrude below minimum temp", error.Message, StringComparison.Ordinal);
    }

    private static object PrintingStatus => new { webhooks = new { state = "ready" }, print_stats = new { state = "printing" } };

    private static Task RunAsync(MoonrakerClient client, string command, CancellationToken cancellationToken) => command switch
    {
        "start" => client.StartPrintAsync("part.gcode", cancellationToken),
        "pause" => client.PausePrintAsync(cancellationToken),
        "resume" => client.ResumePrintAsync(cancellationToken),
        "stop" => client.StopPrintAsync(cancellationToken),
        "list" => client.ListFilesAsync(cancellationToken),
        "find" => client.FindFileAsync("part.gcode", cancellationToken),
        "delete" => client.DeleteFileAsync("part.gcode", cancellationToken),
        _ => client.SendCommandAsync("G28", cancellationToken),
    };

    private static void AssertUnreachable(PrinterTelemetry telemetry)
    {
        Assert.Equal(UniversalPrinterState.Offline, telemetry.State);
        var condition = Assert.Single(telemetry.Conditions);
        Assert.Equal("connection.failed", condition.Code);
        Assert.Equal(PrinterSeverity.Error, condition.Severity);
        Assert.NotEmpty(condition.Message);
    }

    // Moonraker trims names, unpacks a .ufp into a .gcode, and keeps files its G-code listing leaves out.
    [Theory]
    [InlineData("part.gcode", "part.gcode", 2048L)]
    [InlineData(" part.gcode ", "part.gcode", 2048L)]
    [InlineData("part.ufp", "part.gcode", 2048L)]
    [InlineData("part.UFP", "part.gcode", 2048L)]
    [InlineData("notes.txt", "notes.txt", 12L)]
    [InlineData("Part.gcode", null, null)]
    [InlineData("new.gcode", null, null)]
    public async Task The_file_an_upload_would_replace_is_found_under_its_name_on_the_printer(string fileName, string? expected, long? size)
    {
        await using var server = new FakeMoonrakerServer { Status = PrintingStatus };
        await using var session = new Session(server);
        await session.NextAsync();

        var found = await session.Client.FindFileAsync(fileName, Ct);

        Assert.Equal(expected, found?.FileName);
        Assert.Equal(size, found?.FileSize);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"files":null}""")]
    public void An_answer_without_files_is_not_taken_for_a_free_name(string answer) =>
        Assert.Throws<StorageUnavailableException>(() => MoonrakerClient.FindIn(JsonDocument.Parse(answer).RootElement, "part.gcode"));

    [Fact]
    public async Task A_printer_whose_connection_drops_while_printing_is_offline_before_the_next_attempt()
    {
        await using var server = new FakeMoonrakerServer { Status = PrintingStatus };
        await using var session = new Session(server, time: new TimeoutClock());
        Assert.Equal(UniversalPrinterState.Printing, (await session.NextAsync()).State);

        server.DropConnections();

        AssertUnreachable(await session.NextAsync());
    }

    [Fact]
    public async Task A_reconnect_that_reports_a_state_and_drops_before_it_is_subscribed_is_offline_again()
    {
        var clock = new TimeoutClock(only: TimeSpan.FromSeconds(5));
        await using var server = new FakeMoonrakerServer(holdSubscribes: true);
        await using var session = new Session(server, time: clock);
        await server.SubscribeArrivedAsync(Ct);
        server.AnswerSubscribe();
        await session.NextAsync();
        server.DropConnections();
        AssertUnreachable(await session.NextAsync());

        await clock.TimeOutUntilAsync(server.SubscribeArrivedAsync(Ct)).WaitAsync(Guard, Ct);
        await server.NotifyStatusAsync(PrintingStatus, Ct);
        Assert.Equal(UniversalPrinterState.Printing, (await session.NextAsync()).State);
        server.DropConnections();

        AssertUnreachable(await session.NextAsync());
    }

    [Fact]
    public async Task A_printer_that_refuses_every_subscribe_is_offline_with_the_reason_and_asked_less_and_less_often()
    {
        var loggers = new RecordingLoggers();
        var clock = new TimeoutClock();
        await using var server = new FakeMoonrakerServer { SubscribeRefusal = "Klippy Host not connected" };
        await using var session = new Session(server, loggers, clock);

        var offline = await session.NextAsync();
        AssertUnreachable(offline);
        Assert.Contains("Klippy Host not connected", offline.Conditions[0].Message);

        await loggers.WaitForAsync("in 10s", Ct).WaitAsync(Guard, Ct);
        await clock.TimeOutUntilAsync(loggers.WaitForAsync("in 20s", Ct)).WaitAsync(Guard, Ct);
    }

    [Fact]
    public void An_answer_that_arrives_after_the_connection_ended_does_not_put_the_old_state_back()
    {
        var sink = new CountingSink();
        var listener = new MoonrakerListener(Guid.NewGuid(), sink);
        listener.OnStatusQueried(JsonSerializer.SerializeToElement(new { print_stats = new { state = "printing", filename = "part.gcode" } }));
        Assert.Equal(1, sink.Count);

        listener.Close();
        listener.OnFileMetadata("part.gcode", 60, new LayerMetadata(LayerCount: 10));
        listener.OnStatusUpdate(JsonSerializer.SerializeToElement(new { print_stats = new { state = "paused" } }), 0);
        listener.OnStatusQueried(JsonSerializer.SerializeToElement(new { print_stats = new { state = "paused" } }));

        Assert.Equal(1, sink.Count);
    }

    [Fact]
    public async Task A_printer_that_stays_off_is_reported_once_however_often_it_is_tried()
    {
        var loggers = new RecordingLoggers();
        var clock = new TimeoutClock();
        using var unreachable = new HttpMessageInvoker(new UnreachableHandler());
        await using var session = new Session("192.0.2.1", loggers, clock, unreachable);

        AssertUnreachable(await session.NextAsync());

        await clock.TimeOutUntilAsync(loggers.WaitForAsync("in 60s", Ct)).WaitAsync(Guard, Ct);
        Assert.False(session.HasMore);
    }

    [Theory]
    [MemberData(nameof(PrintCommands))]
    public async Task A_refused_print_command_passes_on_the_reason(string command)
    {
        await using var server = new FakeMoonrakerServer { CommandRefusal = "Must home axis first" };
        await using var session = new Session(server);
        await session.NextAsync();

        var error = await Assert.ThrowsAsync<ValidationException>(() => RunAsync(session.Client, command, Ct));

        Assert.Contains("Must home axis first", error.Message);
    }

    [Theory]
    [MemberData(nameof(PrintCommands))]
    public async Task A_print_command_that_Klipper_dropped_is_unconfirmed(string command)
    {
        await using var server = new FakeMoonrakerServer { CommandRefusal = "Klippy Disconnected", CommandRefusalCode = 503 };
        await using var session = new Session(server);
        await session.NextAsync();

        await Assert.ThrowsAsync<UnconfirmedCommandException>(() => RunAsync(session.Client, command, Ct));
    }

    [Theory]
    [MemberData(nameof(FileCommands))]
    public async Task A_refused_file_command_passes_on_the_reason(string command)
    {
        await using var server = new FakeMoonrakerServer { CommandRefusal = "File is in use" };
        await using var session = new Session(server);
        await session.NextAsync();

        var error = await Assert.ThrowsAsync<StorageUnavailableException>(() => RunAsync(session.Client, command, Ct));

        Assert.Contains("File is in use", error.Message);
    }

    [Theory]
    [MemberData(nameof(PrintCommands))]
    public async Task A_print_command_without_an_answer_is_unconfirmed_and_sent_once(string command)
    {
        var clock = new TimeoutClock();
        await using var server = new FakeMoonrakerServer { HoldCommands = true };
        await using var session = new Session(server, time: clock);
        await session.NextAsync();

        var running = RunAsync(session.Client, command, Ct);
        await server.CommandArrivedAsync(Ct);

        await Assert.ThrowsAsync<UnconfirmedCommandException>(() => clock.TimeOutUntilAsync(running).WaitAsync(Guard, Ct));
        Assert.Single(server.Commands);
    }

    [Theory]
    [MemberData(nameof(FileCommands))]
    public async Task A_file_command_without_an_answer_fails_in_time(string command)
    {
        var clock = new TimeoutClock();
        await using var server = new FakeMoonrakerServer { HoldCommands = true };
        await using var session = new Session(server, time: clock);
        await session.NextAsync();

        var running = RunAsync(session.Client, command, Ct);
        await server.CommandArrivedAsync(Ct);

        await Assert.ThrowsAsync<StorageUnavailableException>(() => clock.TimeOutUntilAsync(running).WaitAsync(Guard, Ct));
    }

    [Theory]
    [MemberData(nameof(PrintCommands))]
    [InlineData("command")]
    public async Task A_command_cut_off_by_a_dropped_connection_is_unconfirmed(string command)
    {
        await using var server = new FakeMoonrakerServer { HoldCommands = true };
        await using var session = new Session(server);
        await session.NextAsync();

        var running = RunAsync(session.Client, command, Ct);
        await server.CommandArrivedAsync(Ct);
        server.DropConnections();

        await Assert.ThrowsAsync<UnconfirmedCommandException>(() => running.WaitAsync(Guard, Ct));
    }

    [Theory]
    [MemberData(nameof(FileCommands))]
    public async Task A_file_command_cut_off_by_a_dropped_connection_says_so(string command)
    {
        await using var server = new FakeMoonrakerServer { HoldCommands = true };
        await using var session = new Session(server);
        await session.NextAsync();

        var running = RunAsync(session.Client, command, Ct);
        await server.CommandArrivedAsync(Ct);
        server.DropConnections();

        await Assert.ThrowsAsync<StorageUnavailableException>(() => running.WaitAsync(Guard, Ct));
    }

    [Theory]
    [MemberData(nameof(PrintCommands))]
    [MemberData(nameof(FileCommands))]
    [InlineData("command")]
    public async Task A_cancelled_command_stops_waiting_for_the_printer(string command)
    {
        await using var server = new FakeMoonrakerServer { HoldCommands = true };
        await using var session = new Session(server);
        await session.NextAsync();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var running = RunAsync(session.Client, command, cancel.Token);
        await server.CommandArrivedAsync(Ct);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(Guard, Ct));
    }

    [Theory]
    [MemberData(nameof(PrintCommands))]
    [MemberData(nameof(FileCommands))]
    [InlineData("command")]
    public async Task A_command_cancelled_before_it_is_sent_never_reaches_the_printer(string command)
    {
        await using var server = new FakeMoonrakerServer();
        await using var session = new Session(server);
        await session.NextAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(session.Client, command, new CancellationToken(canceled: true)));

        await server.SettleAsync(Ct);
        Assert.Empty(server.Commands);
    }

    [Theory]
    [MemberData(nameof(PrintCommands))]
    [MemberData(nameof(FileCommands))]
    [InlineData("command")]
    public async Task A_command_the_printer_takes_succeeds(string command)
    {
        await using var server = new FakeMoonrakerServer();
        await using var session = new Session(server);
        await session.NextAsync();

        await RunAsync(session.Client, command, Ct);

        Assert.Single(server.Commands);
    }
}
