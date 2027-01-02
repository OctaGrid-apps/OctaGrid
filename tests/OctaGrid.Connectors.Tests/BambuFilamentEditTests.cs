using System.Text.Json;
using Microsoft.Extensions.Logging;
using OctaGrid.Connectors.BambuLab;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Connectors.Tests;

/// <summary>Setting the filament in a Bambu printer's slots: which can be set, and the commands a printer gets.</summary>
public class BambuFilamentEditTests
{
    private const string NoTag = "\"tag_uid\":\"0000000000000000\",\"tray_uuid\":\"00000000000000000000000000000000\"";

    // An idle H2D as recorded: PETG and PLA in the AMS, generic PLA on the left holder, the right one without a colour.
    private const string H2D = $$"""
        {"gcode_state":"IDLE","cali_version":0,"nozzle_diameter":"0.4",
         "ams":{"ams":[{"id":"0","info":"1003","tray":[
           {"id":"0","state":0},
           {"id":"1","state":11,"tray_type":"PETG","tray_color":"161616FF","tray_info_idx":"GFG00","nozzle_temp_min":"230","nozzle_temp_max":"270",{{NoTag}}},
           {"id":"2","state":11,"tray_type":"PLA","tray_color":"161616FF","tray_info_idx":"GFL99","nozzle_temp_min":"190","nozzle_temp_max":"240",{{NoTag}}},
           {"id":"3","state":0}]}],"ams_exist_bits":"1","tray_exist_bits":"6"},
         "vir_slot":[
           {"id":"254","tray_type":"PLA","tray_color":"FFFFFFFF","tray_info_idx":"GFL99","nozzle_temp_min":"190","nozzle_temp_max":"240",{{NoTag}}},
           {"id":"255","tray_type":"PLA","tray_color":"00000000","tray_info_idx":"GFL99","nozzle_temp_min":"190","nozzle_temp_max":"240",{{NoTag}}}]}
        """;

    // An H2S as recorded, after the type of its first spool was cleared.
    private const string H2S = $$"""
        {"gcode_state":"FINISH","cali_version":0,"nozzle_diameter":"0.4",
         "ams":{"ams":[{"id":"0","info":"10001003","tray":[
           {"id":"0","state":27,"tray_type":"","tray_color":"FFFFFF00","tray_info_idx":"","nozzle_temp_min":"0","nozzle_temp_max":"0",{{NoTag}}},
           {"id":"1","state":0},{"id":"2","state":0},{"id":"3","state":0}]}],"ams_exist_bits":"1","tray_exist_bits":"1"},
         "vir_slot":[{"id":"255","tray_type":"PETG","tray_color":"161616FF","tray_info_idx":"GFG99","nozzle_temp_min":"220","nozzle_temp_max":"270",{{NoTag}}}]}
        """;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IEnumerable<string?> SlotIds(params string[] reports)
    {
        var mapper = new BambuReportMapper(Guid.NewGuid());
        foreach (var report in reports)
        {
            mapper.Apply(JsonElement.Parse(report));
        }

        return mapper.Snapshot().FilamentUnits.SelectMany(u => u.Slots).Select(s => s.Id);
    }

    private static string Tray(string fields) =>
        $$$"""{"ams":{"ams":[{"id":"0","tray":[{"id":"0","tray_type":"PLA","tray_color":"161616FF"{{{fields}}} }]}],"ams_exist_bits":"1","tray_exist_bits":"1"}}""";

    [Fact]
    public void Spools_and_every_holder_can_be_set_but_not_empty_slots()
    {
        Assert.Equal([null, "ams:1", "ams:2", null, "holder:254", "holder:255"], SlotIds(H2D));
        Assert.Equal(["ams:0", null, null, null, "holder:254"], SlotIds(H2S));
        Assert.Equal(["holder:254"], SlotIds("""{"vt_tray":{"id":"254","tray_type":""}}"""));
    }

    [Theory]
    [InlineData(",\"tag_uid\":\"84BC1F0A00000100\",\"tray_uuid\":\"00000000000000000000000000000000\"")]
    [InlineData(",\"tag_uid\":\"0000000000000000\",\"tray_uuid\":\"A1B2C3D4E5F60718293A4B5C6D7E8F90\"")]
    [InlineData(",\"tag_uid\":\"84BC1F0A00000100\"")]
    public void A_spool_with_an_RFID_tag_cannot_be_set_also_after_a_report_that_leaves_the_tag_out(string tag)
    {
        Assert.Null(SlotIds(Tray(tag)).First());
        Assert.Null(SlotIds(Tray(tag), Tray(string.Empty)).First());
        Assert.Equal("ams:0", SlotIds(Tray(tag), Tray("," + NoTag)).First());
    }

    [Fact]
    public void An_AMS_HT_and_a_spool_whose_filament_is_still_being_read_cannot_be_set()
    {
        Assert.Equal([null], SlotIds("""{"ams":{"ams":[{"id":"128","tray":[{"id":"0","tray_type":"PA-CF","tray_color":"112233FF","state":11}]}]}}"""));
        Assert.All(SlotIds("""{"ams":{"ams":[{"id":"0","tray":[{"id":"0","state":9}]}],"ams_exist_bits":"1","tray_exist_bits":"1"}}"""), Assert.Null);
    }

    // The answer to another client's calibration query names the diameter that client asked about.
    [Theory]
    [InlineData("extrusion_cali_get")]
    [InlineData("extrusion_cali_sel")]
    public void The_calibration_diameter_comes_only_from_status_reports(string command)
    {
        var mapper = new BambuReportMapper(Guid.NewGuid());
        mapper.Apply(JsonElement.Parse(H2D));

        mapper.Apply(JsonElement.Parse($$"""{"command":"{{command}}","nozzle_diameter":"0.6","cali_idx":-1,"result":"success"}"""));
        Assert.Equal("0.4", mapper.CalibrationDiameter);

        mapper.Apply(JsonElement.Parse("""{"command":"push_status","nozzle_diameter":"0.8"}"""));
        Assert.Equal("0.8", mapper.CalibrationDiameter);
    }

    // The ids of the AMS slots, and the calibration ids of the left holder, are as recorded from an H2D and an H2S. The
    // other ids of the holders are the ones Bambu Studio's source sends; the recorded answer for the left one had tray_id 0.
    [Theory]
    [InlineData(H2D, "ams:2", "PETG", "F72323", "PLA", "161616",
        """{"ams_id":0,"slot_id":2,"tray_id":2,"tray_info_idx":"GFG99","tray_type":"PETG","tray_color":"F72323FF","nozzle_temp_min":220,"nozzle_temp_max":270}""",
        """{"ams_id":0,"slot_id":2,"tray_id":2,"cali_idx":-1,"filament_id":"GFG99","nozzle_diameter":"0.4"}""")]
    [InlineData(H2D, "holder:254", "PETG", "FFFFFF", "PLA", "FFFFFF",
        """{"ams_id":254,"slot_id":0,"tray_id":254,"tray_info_idx":"GFG99","tray_type":"PETG","tray_color":"FFFFFFFF","nozzle_temp_min":220,"nozzle_temp_max":270}""",
        """{"ams_id":254,"slot_id":0,"tray_id":254,"cali_idx":-1,"filament_id":"GFG99","nozzle_diameter":"0.4"}""")]
    [InlineData(H2D, "holder:255", "TPU", "00ff00", "PLA", null,
        """{"ams_id":255,"slot_id":0,"tray_id":254,"tray_info_idx":"GFU99","tray_type":"TPU","tray_color":"00FF00FF","nozzle_temp_min":200,"nozzle_temp_max":250}""",
        """{"ams_id":255,"slot_id":0,"tray_id":255,"cali_idx":-1,"filament_id":"GFU99","nozzle_diameter":"0.4"}""")]
    [InlineData(H2S, "ams:0", "TPU-AMS", "161616", null, null,
        """{"ams_id":0,"slot_id":0,"tray_id":0,"tray_info_idx":"GFU98","tray_type":"TPU-AMS","tray_color":"161616FF","nozzle_temp_min":200,"nozzle_temp_max":250}""",
        """{"ams_id":0,"slot_id":0,"tray_id":0,"cali_idx":-1,"filament_id":"GFU98","nozzle_diameter":"0.4"}""")]
    [InlineData(H2S, "holder:254", "PLA", "161616", "PETG", "161616",
        """{"ams_id":255,"slot_id":0,"tray_id":254,"tray_info_idx":"GFL99","tray_type":"PLA","tray_color":"161616FF","nozzle_temp_min":190,"nozzle_temp_max":240}""",
        """{"ams_id":255,"slot_id":0,"tray_id":255,"cali_idx":-1,"filament_id":"GFL99","nozzle_diameter":"0.4"}""")]
    public async Task A_new_type_is_sent_with_its_profile_and_then_resets_the_calibration(
        string report, string slotId, string type, string color, string? oldType, string? oldColor, string setting, string calibration)
    {
        await using var printer = Printer(report);
        await using var session = await Session.StartAsync(printer);

        await session.Client.EditFilamentAsync(new FilamentEdit(slotId, type, color, oldType, oldColor), Ct);

        await AssertSentAsync(printer, session, "ams_filament_setting", setting);
        await AssertSentAsync(printer, session, "extrusion_cali_sel", calibration);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("PETG")]
    public async Task A_new_colour_alone_keeps_the_brand_profile_and_the_calibration(string? type)
    {
        await using var printer = Printer(H2D);
        await using var session = await Session.StartAsync(printer);

        await session.Client.EditFilamentAsync(new FilamentEdit("ams:1", type, "F72323", "PETG", "161616"), Ct);
        await session.Client.PausePrintAsync(Ct);

        await AssertSentAsync(printer, session, "ams_filament_setting",
            """{"ams_id":0,"slot_id":1,"tray_id":1,"tray_info_idx":"GFG00","tray_type":"PETG","tray_color":"F72323FF","nozzle_temp_min":230,"nozzle_temp_max":270}""");
        await AssertSentAsync(printer, session, "pause", "{}");
    }

    [Theory]
    [InlineData("\"tray_info_idx\":\"GFG00\",")]
    [InlineData("\"nozzle_temp_min\":\"230\",")]
    [InlineData("\"nozzle_temp_max\":\"270\",")]
    public async Task A_new_colour_alone_is_not_sent_while_part_of_the_profile_is_unknown(string missing)
    {
        await using var printer = Printer(H2D.Replace(missing, string.Empty, StringComparison.Ordinal));
        await using var session = await Session.StartAsync(printer);

        var error = await Record.ExceptionAsync(() => session.Client.EditFilamentAsync(new FilamentEdit("ams:1", null, "F72323", "PETG", "161616"), Ct));
        await session.Client.EditFilamentAsync(new FilamentEdit("ams:1", "PLA", "F72323", "PETG", "161616"), Ct);

        Assert.IsType<ActionUnavailableException>(error);
        await AssertSentAsync(printer, session, "ams_filament_setting", """{"tray_info_idx":"GFL99","tray_type":"PLA","nozzle_temp_min":190,"nozzle_temp_max":240}""");
    }

    [Fact]
    public async Task A_filament_that_is_not_in_the_list_can_be_recoloured()
    {
        await using var printer = Printer(H2D.Replace("\"PETG\"", "\"PLA-AERO\"", StringComparison.Ordinal).Replace("GFG00", "P1a2b3c4", StringComparison.Ordinal));
        await using var session = await Session.StartAsync(printer);

        await session.Client.EditFilamentAsync(new FilamentEdit("ams:1", null, "F72323", "PLA-AERO", "161616"), Ct);

        await AssertSentAsync(printer, session, "ams_filament_setting", """{"tray_info_idx":"P1a2b3c4","tray_type":"PLA-AERO","tray_color":"F72323FF"}""");
    }

    [Theory]
    [InlineData("ams:0", "PLA", null, null, typeof(ValidationException))]
    [InlineData("ams:9", "PLA", null, null, typeof(ValidationException))]
    [InlineData("ams:2", "TPU", "PLA", "161616", typeof(ValidationException))]
    [InlineData("ams:2", "Wood", "PLA", "161616", typeof(ValidationException))]
    [InlineData("ams:2", "PETG", "PLA", "F72323", typeof(ConflictException))]
    [InlineData("ams:2", "PETG", "ABS", "161616", typeof(ConflictException))]
    public async Task A_change_the_slot_cannot_take_is_not_sent(string slotId, string type, string? oldType, string? oldColor, Type refusal)
    {
        await using var printer = Printer(H2D);
        await using var session = await Session.StartAsync(printer);

        var error = await Record.ExceptionAsync(() => session.Client.EditFilamentAsync(new FilamentEdit(slotId, type, "00FF00", oldType, oldColor), Ct));
        await session.Client.PausePrintAsync(Ct);

        Assert.Equal(refusal, error?.GetType());
        await AssertSentAsync(printer, session, "pause", "{}");
    }

    [Fact]
    public async Task A_refused_filament_leaves_the_calibration_alone()
    {
        await using var printer = Printer(H2D, refuses: "ams_filament_setting");
        await using var session = await Session.StartAsync(printer);

        await Assert.ThrowsAsync<ValidationException>(() => session.Client.EditFilamentAsync(new FilamentEdit("ams:2", "PETG", "00FF00", "PLA", "161616"), Ct));
        await session.Client.PausePrintAsync(Ct);

        await AssertSentAsync(printer, session, "ams_filament_setting", "{}");
        await AssertSentAsync(printer, session, "pause", "{}");
    }

    [Fact]
    public async Task A_refused_calibration_says_that_the_filament_was_saved()
    {
        await using var printer = Printer(H2D, refuses: "extrusion_cali_sel");
        await using var session = await Session.StartAsync(printer);

        var error = await Assert.ThrowsAsync<UnconfirmedCommandException>(
            () => session.Client.EditFilamentAsync(new FilamentEdit("ams:2", "PETG", "00FF00", "PLA", "161616"), Ct));

        Assert.Equal("The filament was saved, but its calibration may not have been reset. Check it on the printer.", error.Message);
    }

    [Fact]
    public async Task A_connection_that_ends_before_the_calibration_is_reset_says_that_the_filament_was_saved()
    {
        await using var printer = Printer(H2D);
        var logger = new AcceptedLogger();
        await using var session = await Session.StartAsync(printer, logger);
        logger.Accepted = () => session.StopAsync().Wait(TimeSpan.FromSeconds(30), Ct);

        var error = await Assert.ThrowsAsync<UnconfirmedCommandException>(
            () => session.Client.EditFilamentAsync(new FilamentEdit("ams:2", "PETG", "00FF00", "PLA", "161616"), Ct));

        Assert.StartsWith("The filament was saved", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_printer_that_keeps_no_calibrations_gets_only_the_filament()
    {
        await using var printer = Printer(H2D.Replace("\"cali_version\":0,", string.Empty, StringComparison.Ordinal));
        await using var session = await Session.StartAsync(printer);

        await session.Client.EditFilamentAsync(new FilamentEdit("ams:2", "PETG", "00FF00", "PLA", "161616"), Ct);
        await session.Client.PausePrintAsync(Ct);

        await AssertSentAsync(printer, session, "ams_filament_setting", "{}");
        await AssertSentAsync(printer, session, "pause", "{}");
    }

    [Fact]
    public async Task A_printer_that_is_not_connected_takes_no_filament()
    {
        await using var client = new MqttClient(new PrinterProfile(Guid.NewGuid(), BambuLabConnector.Id, new Dictionary<string, string>()));

        await Assert.ThrowsAsync<NotFoundException>(() => client.EditFilamentAsync(new FilamentEdit("ams:0", "PLA", "FFFFFF", null, null), Ct));
    }

    [Fact]
    public void Both_commands_need_an_answer()
    {
        var slot = new BambuSlot(0, 0, null);

        Assert.True(Payload.SetFilament(slot, new BambuFilament("PLA", "FFFFFF")).RequiresReply);
        Assert.True(Payload.ResetCalibration(slot, "GFL99", "0.4").RequiresReply);
    }

    private static FakeBambuPrinter Printer(string report, string? refuses = null) =>
        new(FakeBambuPrinter.CreateCertificate()) { FirstReport = report.ReplaceLineEndings(" "), RefusedCommand = refuses };

    private static async Task AssertSentAsync(FakeBambuPrinter printer, Session session, string command, string expected)
    {
        var sent = await printer.Commands.ReadAsync(session.Token);
        Assert.Equal(command, sent.GetProperty("command").GetString());
        Assert.All(
            JsonElement.Parse(expected).EnumerateObject(),
            p => Assert.True(JsonElement.DeepEquals(p.Value, sent.GetProperty(p.Name)), $"{p.Name} was sent as {sent.GetProperty(p.Name).GetRawText()}"));
    }

    /// <summary>Holds the client up between the printer's answer to a command and whatever the client does next.</summary>
    private sealed class AcceptedLogger : ILogger<MqttClient>
    {
        public Action? Accepted { get; set; }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (formatter(state, exception).Contains("accepted the ams_filament_setting command", StringComparison.Ordinal))
            {
                (Accepted ?? throw new InvalidOperationException("Nothing to do.")).Invoke();
            }
        }
    }

    private sealed class Session : ITelemetrySink, IAsyncDisposable
    {
        private readonly CancellationTokenSource _cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        private readonly TaskCompletionSource _filamentsKnown = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Task _run;

        private Session(FakeBambuPrinter printer, ILogger<MqttClient>? logger)
        {
            _cts.CancelAfter(TimeSpan.FromSeconds(30));
            var settings = new Dictionary<string, string> { ["url"] = printer.Address, ["apiKey"] = FakeBambuPrinter.AccessCode };
            Client = new MqttClient(new PrinterProfile(Guid.NewGuid(), BambuLabConnector.Id, settings), logger);
            _run = Client.RunAsync(this, _cts.Token);
        }

        public MqttClient Client { get; }

        public CancellationToken Token => _cts.Token;

        public static async Task<Session> StartAsync(FakeBambuPrinter printer, ILogger<MqttClient>? logger = null)
        {
            var session = new Session(printer, logger);
            await session._filamentsKnown.Task.WaitAsync(session.Token);
            return session;
        }

        public void Send(PrinterTelemetry telemetry)
        {
            if (telemetry.FilamentUnits.Count > 0)
            {
                _filamentsKnown.TrySetResult();
            }
        }

        public async Task StopAsync()
        {
            await _cts.CancelAsync();
            await _run;
        }

        public async ValueTask DisposeAsync()
        {
            await StopAsync();
            await Client.DisposeAsync();
            _cts.Dispose();
        }
    }
}
