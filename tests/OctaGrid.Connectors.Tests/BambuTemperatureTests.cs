using System.Text.Json;
using System.Threading.Channels;
using OctaGrid.Connectors.BambuLab;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Connectors.Tests;

/// <summary>Setting a Bambu printer's temperatures: the limits by model, the commands, and which of them a printer takes.</summary>
public class BambuTemperatureTests
{
    // An idle H2D: the heaters as recorded from it (see BambuNozzleTests), with its recorded "fun".
    private const string H2d = """
        {
          "command": "push_status", "gcode_state": "IDLE", "fun": "4023FF18FFF9CB7",
          "nozzle_temper": 28.0, "nozzle_target_temper": 70.0, "bed_temper": 26.0, "bed_target_temper": 0.0,
          "device": { "extruder": {
            "info": [
              { "id": 0, "temp": 4587548, "hnow": 0, "info": 9, "stat": 0 },
              { "id": 1, "temp": 3932193, "hnow": 1, "info": 30, "stat": 393984 }
            ],
            "state": 274
          } }
        }
        """;

    private const string OneNozzle = """
        {"gcode_state":"IDLE","nozzle_temper":28.0,"nozzle_target_temper":0.0,"bed_temper":26.0,"bed_target_temper":0.0}
        """;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("Bambu Lab X1-Carbon", 300, 110)]
    [InlineData("Bambu Lab X1", 300, 110)]
    [InlineData("Bambu Lab X1E", 320, 110)]
    [InlineData("Bambu Lab P1P", 300, 100)]
    [InlineData("Bambu Lab P1S", 300, 100)]
    [InlineData("Bambu Lab A1 mini", 300, 80)]
    [InlineData("Bambu Lab A1", 300, 100)]
    [InlineData("Bambu Lab A2L", 300, 80)]
    [InlineData("Bambu Lab P2S", 300, 110)]
    [InlineData("Bambu Lab P3C", 300, 110)]
    [InlineData("Bambu Lab X2D", 300, 120)]
    [InlineData("Bambu Lab H2S", 350, 120)]
    [InlineData("Bambu Lab H2D", 350, 120)]
    [InlineData("Bambu Lab H2D Pro", 350, 120)]
    [InlineData("Bambu Lab H2C", 350, 120)]
    [InlineData("Bambu Lab H3C", 350, 120)]
    [InlineData("Bambu Lab Z9", null, null)]
    [InlineData(null, null, null)]
    public void The_model_limits_the_nozzle_and_bed(string? model, int? nozzle, int? bed)
    {
        var mapper = new BambuReportMapper(Guid.NewGuid()) { ProductName = model };

        mapper.Apply(JsonElement.Parse(OneNozzle));

        Assert.Equal([nozzle, bed], mapper.Snapshot().Temperatures.Select(t => t.MaxTarget));
    }

    [Theory]
    [InlineData("""{ "fun": "4023FF18FFF9CB7" }""", true)]
    [InlineData("""{ "fun": "7FFFFFFFFF" }""", false)]
    [InlineData("""{ "fun": "8000000000" }""", true)]
    [InlineData("""{ "fun": "not hex" }""", false)]
    [InlineData("{}", false)]
    public void Bit_39_of_fun_says_the_printer_takes_set_bed_temp(string print, bool expected)
    {
        var mapper = new BambuReportMapper(Guid.NewGuid());

        mapper.Apply(JsonElement.Parse(print));

        Assert.Equal(expected, mapper.HasBedCommand);
    }

    [Fact]
    public void Every_temperature_command_needs_an_answer()
    {
        Assert.All(
            [
                Payload.SetNozzleTemperature(200, null), Payload.SetNozzleTemperature(200, 1),
                Payload.SetBedTemperature(60, false), Payload.SetBedTemperature(60, true),
            ],
            command => Assert.True(command.RequiresReply));
    }

    [Theory]
    [InlineData("Bambu Lab H2D", H2d, "extruder0", 350, """{"command":"set_nozzle_temp","extruder_index":0,"target_temp":350}""")]
    [InlineData("Bambu Lab H2D", H2d, "extruder1", 0, """{"command":"set_nozzle_temp","extruder_index":1,"target_temp":0}""")]
    [InlineData("Bambu Lab H2D", H2d, "bed", 120, """{"command":"set_bed_temp","temp":120}""")]
    [InlineData("Bambu Lab P2S", OneNozzle, "nozzle", 300, """{"command":"gcode_line","param":"M104 S300\n"}""")]
    [InlineData("Bambu Lab P2S", OneNozzle, "bed", 0, """{"command":"gcode_line","param":"M140 S0\n"}""")]
    public async Task A_target_goes_to_the_printer_as_the_command_it_takes(
        string model, string report, string sensorId, int celsius, string expected)
    {
        await using var printer = Printer(model, report);
        await using var session = new Session(printer);
        await session.UntilAsync(t => t.Temperatures.Any(s => s.MaxTarget is not null));

        await session.Client.SetTemperatureAsync(sensorId, celsius, Ct);

        var sent = await printer.Commands.ReadAsync(session.Token);
        var wanted = JsonElement.Parse(expected);
        Assert.All(wanted.EnumerateObject(), p => Assert.True(JsonElement.DeepEquals(p.Value, sent.GetProperty(p.Name)), $"{p.Name} was sent as {sent.GetProperty(p.Name).GetRawText()}"));
    }

    [Theory]
    [InlineData("nozzle", 200)]
    [InlineData("bed", 121)]
    [InlineData("extruder0", 351)]
    [InlineData("extruder0", -1)]
    public async Task A_target_the_heater_cannot_take_is_not_sent(string sensorId, int celsius)
    {
        await using var printer = Printer("Bambu Lab H2D", H2d);
        await using var session = new Session(printer);
        await session.UntilAsync(t => t.Temperatures.Any(s => s.MaxTarget is not null));

        await Assert.ThrowsAsync<ValidationException>(() => session.Client.SetTemperatureAsync(sensorId, celsius, Ct));

        // The next command is the first the printer sees.
        await session.Client.SetTemperatureAsync("bed", 40, Ct);
        Assert.Equal(40, (await printer.Commands.ReadAsync(session.Token)).GetProperty("temp").GetInt32());
    }

    [Fact]
    public async Task A_model_named_after_the_first_report_sends_the_telemetry_again_with_the_limits()
    {
        await using var printer = new FakeBambuPrinter(FakeBambuPrinter.CreateCertificate())
        {
            ProductName = "Bambu Lab P2S",
            FirstReport = OneNozzle.Trim(),
            NamesModelLate = true,
        };
        await using var session = new Session(printer);

        var first = await session.UntilAsync(t => t.Temperatures.Count > 0);
        var second = await session.UntilAsync(_ => true);

        Assert.All(first.Temperatures, t => Assert.Null(t.MaxTarget));
        Assert.Equal([300, 110], second.Temperatures.Select(t => t.MaxTarget));
    }

    // The agent calls the connector with a lock held that its telemetry sink takes as well.
    [Fact]
    public async Task A_target_is_sent_while_the_sink_still_handles_a_report()
    {
        using var release = new ManualResetEventSlim();
        await using var printer = Printer("Bambu Lab H2D", H2d);
        await using var session = new Session(printer, release);
        try
        {
            await session.UntilAsync(t => t.Temperatures.Any(s => s.MaxTarget is not null));

            var set = Task.Run(() => session.Client.SetTemperatureAsync("bed", 40, Ct), Ct);

            Assert.Equal(40, (await printer.Commands.ReadAsync(session.Token)).GetProperty("temp").GetInt32());
            release.Set();
            await set;
        }
        finally
        {
            release.Set();
        }
    }

    [Fact]
    public async Task A_printer_that_is_not_connected_takes_no_target()
    {
        await using var client = new MqttClient(new PrinterProfile(Guid.NewGuid(), BambuLabConnector.Id, new Dictionary<string, string>()));

        await Assert.ThrowsAsync<NotFoundException>(() => client.SetTemperatureAsync("bed", 60, Ct));
    }

    // What Bambu Studio looks for before it sends set_extrusion_length; the values are as recorded from an H2S.
    private static string WithNewFormat(string report) =>
        report.Replace("\"gcode_state\"", "\"cfg\":\"C01857DA90\",\"aux\":\"2000004\",\"stat\":\"1640208070\",\"gcode_state\"", StringComparison.Ordinal)
            .Replace("{\"cfg\"", "{\"fun\":\"35FF18FFF9CB7\",\"cfg\"", StringComparison.Ordinal);

    [Theory]
    [InlineData("Bambu Lab H2D", H2d, "extruder1", 10, 1)]
    [InlineData("Bambu Lab H2D", H2d, "extruder0", -10, 0)]
    [InlineData("Bambu Lab H2S", OneNozzle, "nozzle", -10, 0)]
    public async Task Filament_is_moved_through_the_nozzle_by_its_number(string model, string report, string sensorId, int distanceMm, int extruder)
    {
        var active = report.Replace("\"state\": 274", extruder == 0 ? "\"state\": 2" : "\"state\": 274", StringComparison.Ordinal);
        await using var printer = Printer(model, WithNewFormat(active));
        await using var session = new Session(printer);
        await session.UntilAsync(t => t.Temperatures.Any(s => s.MinExtrudeTemperature == 170));

        await session.Client.ExtrudeAsync(sensorId, distanceMm, Ct);

        var sent = await printer.Commands.ReadAsync(session.Token);
        Assert.Equal("set_extrusion_length", sent.GetProperty("command").GetString());
        Assert.Equal(extruder, sent.GetProperty("extruder_index").GetInt32());
        Assert.Equal(distanceMm, sent.GetProperty("length").GetInt32());
        Assert.True(Payload.Extrude(distanceMm, extruder).RequiresReply);
    }

    // The agent may have checked an older report than the connector holds.
    [Fact]
    public async Task Filament_is_not_moved_through_a_nozzle_that_is_no_longer_active()
    {
        await using var printer = Printer("Bambu Lab H2D", WithNewFormat(H2d));
        await using var session = new Session(printer);
        await session.UntilAsync(t => t.Temperatures.Any(s => s.MinExtrudeTemperature == 170));

        await Assert.ThrowsAsync<ActionUnavailableException>(() => session.Client.ExtrudeAsync("extruder0", 10, Ct));

        // The next command is the first the printer sees.
        await session.Client.ExtrudeAsync("extruder1", 10, Ct);
        Assert.Equal(1, (await printer.Commands.ReadAsync(session.Token)).GetProperty("extruder_index").GetInt32());
    }

    [Fact]
    public async Task A_printer_without_the_newer_report_moves_no_filament()
    {
        await using var printer = Printer("Bambu Lab P1S", OneNozzle);
        await using var session = new Session(printer);
        var report = await session.UntilAsync(t => t.Temperatures.Any(s => s.MaxTarget is not null));

        Assert.All(report.Temperatures, t => Assert.Null(t.MinExtrudeTemperature));
        await Assert.ThrowsAsync<ValidationException>(() => session.Client.ExtrudeAsync("nozzle", 10, Ct));
    }

    [Fact]
    public void Only_the_nozzles_get_a_lowest_extrusion_temperature_and_a_partial_report_keeps_it()
    {
        var mapper = new BambuReportMapper(Guid.NewGuid());

        Assert.True(mapper.Apply(JsonElement.Parse(WithNewFormat(H2d))));
        mapper.Apply(JsonElement.Parse("{\"bed_temper\":30.0}"));

        Assert.Equal([170, 170, null], mapper.Snapshot().Temperatures.Select(t => t.MinExtrudeTemperature));
    }

    // As for a target: the agent calls the connector with a lock held that its telemetry sink takes as well.
    [Fact]
    public async Task Filament_is_moved_while_the_sink_still_handles_a_report()
    {
        using var release = new ManualResetEventSlim();
        await using var printer = Printer("Bambu Lab H2D", WithNewFormat(H2d));
        await using var session = new Session(printer, release);
        try
        {
            await session.UntilAsync(t => t.Temperatures.Any(s => s.MaxTarget is not null));

            var extrude = Task.Run(() => session.Client.ExtrudeAsync("extruder1", 10, Ct), Ct);

            Assert.Equal(10, (await printer.Commands.ReadAsync(session.Token)).GetProperty("length").GetInt32());
            release.Set();
            await extrude;
        }
        finally
        {
            release.Set();
        }
    }

    private static FakeBambuPrinter Printer(string model, string report) =>
        new(FakeBambuPrinter.CreateCertificate()) { ProductName = model, FirstReport = report.ReplaceLineEndings(" ") };

    private sealed class Session : ITelemetrySink, IAsyncDisposable
    {
        private readonly CancellationTokenSource _cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        private readonly Channel<PrinterTelemetry> _reports = Channel.CreateUnbounded<PrinterTelemetry>();
        private readonly ManualResetEventSlim? _release;
        private readonly Task _run;

        /// <param name="release">Holds up the sink, from the first report with a limit until it is set.</param>
        public Session(FakeBambuPrinter printer, ManualResetEventSlim? release = null)
        {
            _release = release;
            _cts.CancelAfter(TimeSpan.FromSeconds(30));
            var settings = new Dictionary<string, string> { ["url"] = printer.Address, ["apiKey"] = FakeBambuPrinter.AccessCode };
            Client = new MqttClient(new PrinterProfile(Guid.NewGuid(), BambuLabConnector.Id, settings));
            _run = Client.RunAsync(this, _cts.Token);
        }

        public MqttClient Client { get; }

        public CancellationToken Token => _cts.Token;

        public void Send(PrinterTelemetry telemetry)
        {
            _reports.Writer.TryWrite(telemetry);
            if (telemetry.Temperatures.Any(t => t.MaxTarget is not null))
            {
                _release?.Wait(TimeSpan.FromSeconds(30));
            }
        }

        public async Task<PrinterTelemetry> UntilAsync(Func<PrinterTelemetry, bool> matches)
        {
            while (true)
            {
                var report = await _reports.Reader.ReadAsync(_cts.Token);
                if (matches(report))
                {
                    return report;
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _cts.CancelAsync();
            await _run;
            await Client.DisposeAsync();
            _cts.Dispose();
        }
    }
}
