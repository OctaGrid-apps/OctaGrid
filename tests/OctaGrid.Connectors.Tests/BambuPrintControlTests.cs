using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using MQTTnet.Exceptions;
using OctaGrid.Connectors.BambuLab;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.PrintFiles;
using OctaGrid.Testing;
using IMqttClient = MQTTnet.IMqttClient;

namespace OctaGrid.Connectors.Tests;

/// <summary>
/// Starting, pausing, resuming and stopping Bambu prints: the commands sent, the printer's answers, and how a plate's
/// filaments are matched to the loaded spools.
/// </summary>
public class BambuPrintControlTests
{
    // A full report's AMS part: one AMS with white PLA, an empty slot, black PETG and red PLA; white PLA outside.
    private const string FullReport = """
        {
          "ams": {
            "ams_exist_bits": "1",
            "tray_exist_bits": "d",
            "ams": [
              {
                "id": "0",
                "tray": [
                  { "id": "0", "tray_type": "PLA", "tray_color": "FFFFFFFF" },
                  { "id": "1" },
                  { "id": "2", "tray_type": "PETG", "tray_color": "000000FF" },
                  { "id": "3", "tray_type": "PLA", "tray_color": "FF0000FF" }
                ]
              }
            ]
          },
          "vt_tray": { "id": "254", "tray_type": "PLA", "tray_color": "FFFFFFFF" }
        }
        """;

    private static BambuLoadedFilaments Loaded(params string[] reports)
    {
        var tracker = new BambuAmsTracker();
        foreach (var report in reports)
        {
            tracker.Apply(JsonElement.Parse(report));
        }

        return tracker.Loaded;
    }

    private static BambuPlate Plate(params BambuPlateFilament[] filaments) => new(1, filaments);

    private static JsonElement Print(string json) => JsonElement.Parse(json);

    // The type comes from the file, and a printer that reports no spool can start any type.
    [Fact]
    public void A_filament_type_too_long_to_come_back_with_the_start_is_shown_shortened()
    {
        var longest = new string('a', PlateFilament.MaxTextLength);
        var loaded = Loaded("{}");

        foreach (var (type, shown) in new[] { (longest, longest), (longest + "a", longest), (longest[1..] + "\U0001F600", longest[1..]) })
        {
            var plate = Plate(new BambuPlateFilament(1, type, "FFFFFF"));

            Assert.True(BambuFilamentMatcher.TryMatch(plate, loaded, out var mapping, out _));
            Assert.Equal(shown, Assert.Single(BambuFilamentMatcher.Describe(plate, loaded, mapping)).Type);
        }
    }

    [Fact]
    public void A_move_is_relative_with_end_stops_on_and_restores_the_mode_in_one_message()
    {
        var command = Payload.Move(MotionAxis.Y, -10);

        using var json = JsonDocument.Parse(command.Json);
        Assert.Equal(
            "M211 S\nM211 X1 Y1 Z1\nM1002 push_ref_mode\nG91\nG1 Y-10 F3000\nM1002 pop_ref_mode\nM211 R\n",
            json.RootElement.GetProperty("print").GetProperty("param").GetString());
        Assert.True(command.RequiresReply);
    }

    [Theory]
    [InlineData("{}", false)]
    [InlineData("""{ "home_flag": 0 }""", false)]
    [InlineData("""{ "home_flag": 3 }""", false)]
    [InlineData("""{ "home_flag": 4 }""", true)]
    public void Z_counts_as_homed_only_when_the_report_says_so(string print, bool homed)
    {
        var mapper = new BambuReportMapper(Guid.NewGuid());

        mapper.Apply(JsonElement.Parse(print));

        Assert.Equal(homed, BambuReportMapper.IsHomed(mapper.HomeFlag, MotionAxis.Z));
    }

    // ───────────────────────── Commands and answers ─────────────────────────

    [Fact]
    public async Task The_printers_answer_with_the_commands_sequence_id_completes_it()
    {
        var replies = new BambuCommandReplies();
        var command = Payload.Pause();
        var reply = replies.Expect(command);

        replies.TryComplete(Print($$"""{ "command": "pause", "sequence_id": "{{command.SequenceId}}", "result": "SUCCESS" }"""));

        Assert.True((await reply).Succeeded);
    }

    [Fact]
    public async Task A_refusal_carries_the_printers_reason()
    {
        var replies = new BambuCommandReplies();
        var command = Payload.Resume();
        var reply = replies.Expect(command);

        replies.TryComplete(Print($$"""{ "command": "resume", "sequence_id": {{command.SequenceId}}, "result": "fail", "reason": "busy" }"""));

        var answer = await reply;
        Assert.False(answer.Succeeded);
        Assert.Equal("busy", answer.Reason);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_command_without_an_answer_fails_only_when_it_needs_one(bool required)
    {
        var time = new ManualTimeProvider();
        var waiting = BambuCommandReplies.WaitAsync(
            new BambuCommandReplies().Expect(Payload.Home()), TimeSpan.FromSeconds(10), required, time, TestContext.Current.CancellationToken);

        time.Advance(TimeSpan.FromSeconds(9));
        Assert.False(waiting.IsCompleted);
        time.Advance(TimeSpan.FromSeconds(1));

        if (required)
        {
            var failure = await Assert.ThrowsAsync<UnconfirmedCommandException>(() => waiting);
            Assert.Contains("within 10 seconds", failure.Message);
        }
        else
        {
            Assert.Null(await waiting);
        }
    }

    [Fact]
    public async Task A_connection_lost_before_a_required_answer_leaves_the_command_unconfirmed()
    {
        var replies = new BambuCommandReplies();
        var waiting = BambuCommandReplies.WaitAsync(
            replies.Expect(Payload.Home()), TimeSpan.FromSeconds(10), required: true, new ManualTimeProvider(), TestContext.Current.CancellationToken);

        replies.FailAll(new NotFoundException("The printer is not connected."));

        await Assert.ThrowsAsync<UnconfirmedCommandException>(() => waiting);
    }

    [Fact]
    public async Task A_start_is_unconfirmed_when_the_connection_is_lost_but_not_when_only_the_answer_is_missing()
    {
        var replies = new BambuCommandReplies();
        var time = new ManualTimeProvider();
        var command = Payload.PrintProjectFile(
            ProjectFileOptions.ForFile("Bambu Lab X1-Carbon", "a.gcode.3mf", 1, new BambuFilamentMapping(true, [0])));
        Task<BambuCommandReply?> Send() => BambuCommandReplies.WaitAsync(
            replies.Expect(command), TimeSpan.FromSeconds(10), command.RequiresReply, time, TestContext.Current.CancellationToken, command.UnconfirmedWhenLost);

        var lost = Send();
        replies.FailAll(new NotFoundException("The printer is not connected."));
        await Assert.ThrowsAsync<UnconfirmedCommandException>(() => lost);

        var silent = Send();
        time.Advance(TimeSpan.FromSeconds(10));
        Assert.Null(await silent);
    }

    [Fact]
    public async Task A_connection_lost_while_asking_for_the_model_is_not_a_printer_that_does_not_say_it()
    {
        var replies = new BambuCommandReplies();
        var time = new ManualTimeProvider();
        var model = new TaskCompletionSource<string>();
        Task<bool> Ask() => BambuCommandReplies.WaitForAsync(
            model.Task, replies.Expect(Payload.GetVersion()), TimeSpan.FromSeconds(5), time, TestContext.Current.CancellationToken);

        var silent = Ask();
        time.Advance(TimeSpan.FromSeconds(5));
        Assert.False(await silent);

        var lost = Ask();
        replies.FailAll(new NotFoundException("The printer is not connected."));
        await Assert.ThrowsAsync<NotFoundException>(() => lost);

        var answered = Ask();
        model.SetResult("Bambu Lab H2D");
        Assert.True(await answered);
    }

    [Fact]
    public void A_send_that_breaks_is_unconfirmed_only_when_the_outcome_matters_and_something_may_have_been_sent()
    {
        var broken = new MqttCommunicationException("The connection was reset.");

        Assert.IsType<UnconfirmedCommandException>(BambuCommandReplies.SendFailure(broken, required: true));
        Assert.IsType<NotFoundException>(BambuCommandReplies.SendFailure(broken, required: false));
        Assert.IsType<NotFoundException>(BambuCommandReplies.SendFailure(new MqttClientNotConnectedException(), required: true));
    }

    [Fact]
    public void A_send_cancelled_by_the_connection_is_a_failure_and_one_cancelled_by_the_caller_is_not()
    {
        var aborted = new OperationCanceledException();

        Assert.True(BambuCommandReplies.IsSendFailure(aborted, CancellationToken.None));
        Assert.False(BambuCommandReplies.IsSendFailure(aborted, new CancellationToken(canceled: true)));
        Assert.IsType<UnconfirmedCommandException>(BambuCommandReplies.SendFailure(aborted, required: true));
        Assert.IsType<NotFoundException>(BambuCommandReplies.SendFailure(aborted, required: false));
    }

    [Fact]
    public async Task A_failed_send_logs_what_failed_but_not_the_message_or_the_command()
    {
        using var logs = new RecordingLoggers();
        await using var client = new MqttClient(
            new PrinterProfile(Guid.NewGuid(), BambuLabConnector.Id, new Dictionary<string, string>()), logs.CreateLogger<MqttClient>());

        await Assert.ThrowsAsync<UnconfirmedCommandException>(() => client.SubmitAsync(
            DispatchProxy.Create<IMqttClient, BrokenMqttClient>(), "serial", Payload.GcodeLines(["M587 P\"hunter2\""]), TestContext.Current.CancellationToken));

        var line = Assert.Single(logs.Lines);
        Assert.Contains(typeof(MqttCommunicationException).FullName!, line, StringComparison.Ordinal);
        Assert.Contains(nameof(BrokenMqttClient), line, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", line, StringComparison.Ordinal);
    }

    public class BrokenMqttClient : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            throw new MqttCommunicationException("Could not send M587 P\"hunter2\"");
    }

    [Fact]
    public void The_lines_of_an_action_go_to_the_printer_in_one_command()
    {
        var print = JsonElement.Parse(Payload.GcodeLines(["G28", "M140 S60"]).Json).GetProperty("print");

        Assert.Equal("gcode_line", print.GetProperty("command").GetString());
        Assert.Equal("G28\nM140 S60\n", print.GetProperty("param").GetString());
    }

    [Theory]
    [InlineData("failed", "mqtt message verify failed", "Developer Mode")]
    [InlineData("fail", "busy", "The printer refused to start the print: busy.")]
    [InlineData("fail", "fail", "The printer refused to start the print.")]
    [InlineData("fail", null, "The printer refused to start the print.")]
    public void A_refusal_tells_the_user_why(string result, string? reason, string expected) =>
        Assert.Contains(expected, new BambuCommandReply(result, reason).RefusalMessage("start the print"));

    [Theory]
    [InlineData(83902466, "The printer refused to start the print: it has an unresolved error (0500-4002). Clear it on the printer, then try again.")]
    [InlineData(0, "The printer refused to start the print: it has an unresolved error. Clear it on the printer, then try again.")]
    public void A_refusal_in_error_state_names_the_error_the_printer_holds(long printError, string expected) =>
        Assert.Equal(expected, new BambuCommandReply("FAIL", "ERROR STATE").RefusalMessage("start the print", printError));

    [Fact]
    public void An_answer_to_another_clients_command_is_not_taken_for_ours()
    {
        var replies = new BambuCommandReplies();
        var command = Payload.Stop();
        var reply = replies.Expect(command);

        Assert.False(replies.TryComplete(Print("""{ "command": "stop", "sequence_id": "0", "result": "success" }""")));
        Assert.False(replies.TryComplete(Print($$"""{ "command": "pause", "sequence_id": "{{command.SequenceId}}", "result": "success" }""")));
        Assert.False(reply.IsCompleted);
    }

    [Fact]
    public async Task Waiting_commands_fail_when_the_connection_drops()
    {
        var replies = new BambuCommandReplies();
        var reply = replies.Expect(Payload.Pause());

        replies.FailAll(new NotFoundException("The printer is not connected."));

        await Assert.ThrowsAsync<NotFoundException>(() => reply);
    }

    [Fact]
    public void The_start_command_prints_the_plate_with_the_matched_trays()
    {
        var options = ProjectFileOptions.ForFile("Bambu Lab X1-Carbon", "Benchy_PLA_1h.gcode.3mf", 2, new BambuFilamentMapping(true, [3, -1, 0]));

        var print = JsonElement.Parse(Payload.PrintProjectFile(options).Json).GetProperty("print");

        Assert.Equal("project_file", print.GetProperty("command").GetString());
        Assert.Equal("Metadata/plate_2.gcode", print.GetProperty("param").GetString());
        Assert.Equal("file:///sdcard/Benchy_PLA_1h.gcode.3mf", print.GetProperty("url").GetString());
        Assert.Equal("Benchy_PLA_1h", print.GetProperty("subtask_name").GetString());
        Assert.True(print.GetProperty("use_ams").GetBoolean());
        Assert.Equal([3, -1, 0], print.GetProperty("ams_mapping").EnumerateArray().Select(e => e.GetInt32()));
        Assert.False(print.GetProperty("timelapse").GetBoolean());
        Assert.True(print.GetProperty("bed_levelling").GetBoolean());
    }

    [Theory]
    [InlineData("pause")]
    [InlineData("resume")]
    [InlineData("stop")]
    public void Print_control_commands_go_out_under_the_print_category(string name)
    {
        var command = name switch
        {
            "pause" => Payload.Pause(),
            "resume" => Payload.Resume(),
            _ => Payload.Stop(),
        };

        var print = JsonElement.Parse(command.Json).GetProperty("print");

        Assert.Equal(name, command.Name);
        Assert.Equal(name, print.GetProperty("command").GetString());
        Assert.Equal(command.SequenceId, print.GetProperty("sequence_id").GetString());
    }

    [Theory]
    [InlineData("Benchy.gcode.3mf", "Benchy")]
    [InlineData("Benchy_PLA_1h2m.gcode.3mf", "Benchy_PLA_1h2m")]
    [InlineData("Project.3MF", "Project")]
    [InlineData(".3mf", ".3mf")]
    public void The_job_is_named_after_the_file_without_its_extension(string fileName, string jobName) =>
        Assert.Equal(jobName, ProjectFileOptions.JobName(fileName));

    // ───────────────────────── Job state ─────────────────────────

    [Theory]
    [InlineData("""{ "bed_temper": 30.0 }""")]
    [InlineData("""{ "ams_status": 258 }""")]
    [InlineData("""{ "print_error": 50348044 }""")]
    [InlineData("""{ "command": "gcode_line", "result": "success" }""")]
    public void A_printer_is_not_ready_before_it_says_what_it_does(string first)
    {
        var mapper = new BambuReportMapper(Guid.NewGuid());

        Assert.True(mapper.Apply(Print(first)));
        Assert.Equal(UniversalPrinterState.Connecting, mapper.Snapshot().State);

        mapper.Apply(Print("""{ "gcode_state": "RUNNING" }"""));
        Assert.Equal(UniversalPrinterState.Printing, mapper.Snapshot().State);
    }

    [Fact]
    public void A_stopped_job_is_cancelled_not_failed()
    {
        // Bambu reports a stopped job as FAILED, with the "task was cancelled" error 0x0300400C.
        var mapper = new BambuReportMapper(Guid.NewGuid());
        mapper.Apply(Print("""{ "gcode_state": "RUNNING", "print_error": 0 }"""));

        mapper.Apply(Print("""{ "gcode_state": "FAILED", "print_error": 50348044 }"""));

        Assert.Equal(UniversalPrinterState.Cancelled, mapper.Snapshot().State);
    }

    [Fact]
    public void The_cancel_code_counts_when_it_arrives_in_a_later_report()
    {
        var mapper = new BambuReportMapper(Guid.NewGuid());
        mapper.Apply(Print("""{ "gcode_state": "FAILED" }"""));

        Assert.True(mapper.Apply(Print("""{ "print_error": 50348044 }""")));

        Assert.Equal(UniversalPrinterState.Cancelled, mapper.Snapshot().State);
    }

    [Fact]
    public void A_cancelled_job_stays_cancelled_when_the_printer_clears_the_error()
    {
        var mapper = new BambuReportMapper(Guid.NewGuid());
        mapper.Apply(Print("""{ "gcode_state": "FAILED", "print_error": 50348044 }"""));

        mapper.Apply(Print("""{ "print_error": 0 }"""));
        mapper.Apply(Print("""{ "gcode_state": "FAILED", "print_error": 0 }"""));

        Assert.Equal(UniversalPrinterState.Cancelled, mapper.Snapshot().State);
    }

    [Fact]
    public void The_next_job_failing_after_a_cancelled_one_is_failed()
    {
        var mapper = new BambuReportMapper(Guid.NewGuid());
        mapper.Apply(Print("""{ "gcode_state": "FAILED", "print_error": 50348044 }"""));
        mapper.Apply(Print("""{ "gcode_state": "RUNNING", "print_error": 0 }"""));

        mapper.Apply(Print("""{ "gcode_state": "FAILED" }"""));

        Assert.Equal(UniversalPrinterState.Failed, mapper.Snapshot().State);
    }

    [Fact]
    public void A_job_that_fails_for_another_reason_stays_failed()
    {
        var mapper = new BambuReportMapper(Guid.NewGuid());

        mapper.Apply(Print("""{ "gcode_state": "FAILED", "print_error": 50364437 }"""));

        Assert.Equal(UniversalPrinterState.Failed, mapper.Snapshot().State);
    }

    [Fact]
    public void A_new_job_after_a_cancelled_one_is_printing()
    {
        var mapper = new BambuReportMapper(Guid.NewGuid());
        mapper.Apply(Print("""{ "gcode_state": "FAILED", "print_error": 50348044 }"""));

        mapper.Apply(Print("""{ "gcode_state": "RUNNING" }"""));

        Assert.Equal(UniversalPrinterState.Printing, mapper.Snapshot().State);
    }

    // ───────────────────────── Loaded spools ─────────────────────────

    [Fact]
    public void A_full_report_lists_the_loaded_trays_by_tray_id()
    {
        var loaded = Loaded(FullReport);

        Assert.True(loaded.Known);
        Assert.True(loaded.HasAms);
        Assert.Equal(
            [new BambuTray(0, "PLA", "FFFFFF"), new BambuTray(2, "PETG", "000000"), new BambuTray(3, "PLA", "FF0000")],
            loaded.AmsTrays);
        Assert.Equal(new BambuTray(254, "PLA", "FFFFFF"), loaded.ExternalSpool);
    }

    [Fact]
    public void A_report_of_one_tray_keeps_the_others()
    {
        var loaded = Loaded(FullReport, """{ "ams": { "ams": [ { "id": "0", "tray": [ { "id": "0", "remain": 80 } ] } ] } }""");

        Assert.Equal(3, loaded.AmsTrays.Count);
    }

    [Fact]
    public void An_unloaded_tray_is_no_longer_offered()
    {
        var emptied = Loaded(FullReport, """{ "ams": { "ams": [ { "id": "0", "tray": [ { "id": "3", "tray_type": "" } ] } ] } }""");
        var removed = Loaded(FullReport, """{ "ams": { "tray_exist_bits": "5" } }""");

        Assert.DoesNotContain(emptied.AmsTrays, t => t.TrayId == 3);
        Assert.DoesNotContain(removed.AmsTrays, t => t.TrayId == 3);
    }

    [Fact]
    public void A_detached_AMS_takes_its_trays_with_it()
    {
        var loaded = Loaded(FullReport, """{ "ams": { "ams_exist_bits": "0" } }""");

        Assert.False(loaded.HasAms);
        Assert.Empty(loaded.AmsTrays);
    }

    [Fact]
    public void Until_a_report_describes_the_AMS_the_spools_are_unknown()
    {
        Assert.False(Loaded("""{ "nozzle_temper": 210 }""").Known);
        Assert.True(Loaded("""{ "ams": { "ams": [] } }""").Known);
    }

    [Fact]
    public void Existence_bits_of_no_unit_describe_the_AMS()
    {
        var none = Loaded("""{ "ams": { "ams_exist_bits": "0" } }""");

        Assert.True(none.Known);
        Assert.False(none.HasAms);
    }

    [Fact]
    public void Existence_bits_of_a_unit_wait_for_its_trays()
    {
        // Known with no trays yet would read as no AMS, and the start would turn the AMS off.
        Assert.False(Loaded("""{ "ams": { "ams_exist_bits": "1" } }""").Known);
    }

    [Fact]
    public void An_AMS_HT_counts_as_an_AMS_without_offering_its_spool()
    {
        var loaded = Loaded("""
            { "ams": { "ams": [ { "id": "128", "tray": [ { "id": "0", "tray_type": "PLA", "tray_color": "FFFFFFFF" } ] } ] } }
            """);

        Assert.True(loaded.Known);
        Assert.True(loaded.HasAms);
        Assert.True(loaded.HasAmsHt);
        Assert.Empty(loaded.AmsTrays);
    }

    [Fact]
    public void A_filament_only_in_an_AMS_HT_stops_the_start()
    {
        var loaded = Loaded("""
            { "ams": { "ams": [ { "id": "128", "tray": [ { "id": "0", "tray_type": "PLA", "tray_color": "FFFFFFFF" } ] } ] } }
            """);

        Assert.False(BambuFilamentMatcher.TryMatch(Plate(new BambuPlateFilament(1, "PLA", "FFFFFF")), loaded, out _, out var problem));
        Assert.Contains("AMS HT", problem);
    }

    [Theory]
    [InlineData("Bambu Lab X1-Carbon", "file:///sdcard/a.gcode.3mf")]
    [InlineData("Bambu Lab P2S", "ftp:///a.gcode.3mf")]
    [InlineData("Bambu Lab H2S", "ftp:///a.gcode.3mf")]
    [InlineData("Bambu Lab H2D", "ftp:///a.gcode.3mf")]
    [InlineData("", "file:///sdcard/a.gcode.3mf")]
    public void The_start_command_names_the_file_the_way_the_model_takes_it(string productName, string url) =>
        Assert.Equal(url, ProjectFileOptions.ForFile(productName, "a.gcode.3mf", 1, new BambuFilamentMapping(false, [])).Url);

    [Fact]
    public void A_version_answer_that_does_not_name_the_model_leaves_it_empty()
    {
        var info = Print("""{ "command": "get_version", "module": [ { "name": "ota", "sw_ver": "01.02.00.00" } ] }""");

        Assert.True(BambuModel.TryReadProductName(info, out var productName));
        Assert.Empty(productName);
    }

    [Fact]
    public void The_model_is_read_from_the_version_answer()
    {
        // Recorded from an H2S, shortened.
        var info = Print("""
            {
              "command": "get_version",
              "module": [
                { "name": "ota", "product_name": "Bambu Lab H2S", "sn": "SERIAL", "sw_ver": "01.02.00.00" },
                { "name": "n3f/0", "product_name": "AMS 2 Pro (1)", "sw_ver": "04.00.21.87" }
              ]
            }
            """);

        Assert.True(BambuModel.TryReadProductName(info, out var productName));
        Assert.Equal("Bambu Lab H2S", productName);
    }

    // ───────────────────────── Matching ─────────────────────────

    [Fact]
    public void Each_filament_goes_to_the_tray_with_its_type_and_colour()
    {
        var plate = Plate(new BambuPlateFilament(1, "PLA", "FF0000"), new BambuPlateFilament(3, "PETG", "000000"));

        Assert.True(BambuFilamentMatcher.TryMatch(plate, Loaded(FullReport), out var mapping, out _));

        Assert.True(mapping.UseAms);
        Assert.Equal([3, -1, 2], mapping.AmsMapping);
    }

    [Fact]
    public void Of_several_identical_spools_the_lowest_tray_is_used()
    {
        var twoWhite = FullReport.Replace("FF0000FF", "FFFFFFFF");

        Assert.True(BambuFilamentMatcher.TryMatch(Plate(new BambuPlateFilament(1, "PLA", "FFFFFF")), Loaded(twoWhite), out var mapping, out _));

        Assert.Equal([0], mapping.AmsMapping);
    }

    [Fact]
    public void A_filament_without_a_spool_of_its_type_stops_the_start()
    {
        var plate = Plate(new BambuPlateFilament(1, "PLA", "FFFFFF"), new BambuPlateFilament(2, "ABS", "FFFFFF"));

        Assert.False(BambuFilamentMatcher.TryMatch(plate, Loaded(FullReport), out _, out var problem));

        Assert.Equal("No loaded spool is set to ABS. Load one in the AMS and set its type on the printer.", problem);
    }

    // Recorded from an H2S: Bambu's PETG Basic black in A2 reports 161616, and the external holder, in vir_slot only,
    // has PETG with no colour set.
    private const string H2SReport = """
        {
          "ams": {
            "ams_exist_bits": "1",
            "tray_exist_bits": "2",
            "ams": [
              {
                "id": "0",
                "tray": [
                  { "id": "0", "state": 0 },
                  { "id": "1", "tray_type": "PETG", "tray_color": "161616FF", "tray_info_idx": "GFG00", "state": 11 },
                  { "id": "2", "state": 0 },
                  { "id": "3", "state": 0 }
                ]
              }
            ]
          },
          "vir_slot": [{ "id": "255", "tray_type": "PETG", "tray_color": "00000000", "tray_info_idx": "GFG00" }]
        }
        """;

    [Fact]
    public void A_spool_of_the_right_type_in_a_near_colour_prints_and_its_colour_is_told()
    {
        var plate = Plate(new BambuPlateFilament(1, "PETG", "000000"));
        var loaded = Loaded(H2SReport);

        Assert.True(BambuFilamentMatcher.TryMatch(plate, loaded, out var mapping, out _));

        Assert.Equal([1], mapping.AmsMapping);
        Assert.Equal(
            [new PlateFilament("PETG", "000000", "AMS A2") { Number = 1, SpoolId = "ams:1", SpoolColor = "161616" }],
            BambuFilamentMatcher.Describe(plate, loaded, mapping));
    }

    [Fact]
    public void Of_spools_of_the_right_type_the_nearest_colour_is_used()
    {
        var twoReds = FullReport.Replace("FFFFFFFF", "FF3333FF");

        Assert.True(BambuFilamentMatcher.TryMatch(Plate(new BambuPlateFilament(1, "PLA", "EE0000")), Loaded(twoReds), out var mapping, out _));

        Assert.Equal([3], mapping.AmsMapping);
    }

    [Fact]
    public void The_external_spool_in_the_exact_colour_is_used_before_an_AMS_tray_in_another()
    {
        var loaded = Loaded("""
            {
              "ams": { "ams": [ { "id": "0", "tray": [ { "id": "0", "tray_type": "PLA", "tray_color": "000000FF" } ] } ] },
              "vt_tray": { "id": "254", "tray_type": "PLA", "tray_color": "FFFFFFFF" }
            }
            """);

        Assert.True(BambuFilamentMatcher.TryMatch(Plate(new BambuPlateFilament(1, "PLA", "FFFFFF")), loaded, out var mapping, out _));

        Assert.False(mapping.UseAms);
    }

    [Fact]
    public void An_AMS_tray_is_used_before_an_external_spool_that_is_only_nearer_in_colour()
    {
        var loaded = Loaded("""
            {
              "ams": { "ams": [ { "id": "0", "tray": [ { "id": "0", "tray_type": "PLA", "tray_color": "000000FF" } ] } ] },
              "vt_tray": { "id": "254", "tray_type": "PLA", "tray_color": "FF3300FF" }
            }
            """);

        Assert.True(BambuFilamentMatcher.TryMatch(Plate(new BambuPlateFilament(1, "PLA", "FF0000")), loaded, out var mapping, out _));

        Assert.Equal([0], mapping.AmsMapping);
    }

    [Fact]
    public void Without_an_AMS_a_printer_with_two_nozzles_prints_from_the_holder_of_the_filaments_nozzle()
    {
        // The holders as recorded from an H2D; the second report lists one holder only.
        var loaded = Loaded(
            """{ "ams": { "ams": [] }, "vir_slot": [{ "id": "254", "tray_type": "PLA", "tray_color": "FFFFFFFF" }, { "id": "255", "tray_type": "PLA", "tray_color": "00000000" }] }""",
            """{ "vir_slot": [{ "id": "254", "tray_type": "PLA", "tray_color": "FFFFFFFF" }] }""");

        Assert.Null(loaded.ExternalSpool);
        Assert.True(BambuFilamentMatcher.TryMatch(Plate(OnNozzle(1, 1, "PLA", "FFFFFF")), loaded, out var mapping, out _));
        Assert.False(mapping.UseAms);
        Assert.Equal([254], mapping.AmsMapping);
    }

    [Fact]
    public void The_filaments_shown_differ_once_another_spool_would_be_used()
    {
        var plate = Plate(new BambuPlateFilament(1, "PLA", "FFFFFF"));
        IReadOnlyList<PlateFilament> Shown(string report)
        {
            var loaded = Loaded(report);
            Assert.True(BambuFilamentMatcher.TryMatch(plate, loaded, out var mapping, out _));
            return BambuFilamentMatcher.Describe(plate, loaded, mapping);
        }

        var before = Shown(FullReport);

        Assert.Equal(before, Shown(FullReport));
        Assert.NotEqual(before, Shown(FullReport.Replace("FFFFFFFF", "112233FF")));
    }

    [Fact]
    public void An_external_spool_reported_only_in_vir_slot_is_seen_and_an_unset_colour_is_no_colour()
    {
        Assert.Equal(new BambuTray(254, "PETG", ""), Loaded(H2SReport).ExternalSpool);
    }

    [Fact]
    public void A_printer_with_an_external_holder_per_nozzle_offers_neither()
    {
        // Recorded from an H2D.
        var loaded = Loaded("""
            { "vir_slot": [{ "id": "254", "tray_type": "PLA", "tray_color": "FFFFFFFF" }, { "id": "255", "tray_type": "PLA", "tray_color": "00000000" }] }
            """);

        Assert.Null(loaded.ExternalSpool);
    }

    // Recorded from an H2D that printed filament 1 with the right nozzle from AMS slot 1, and filament 2 with the left
    // nozzle from the external holder.
    private const string H2DReport = """
        {
          "ams": { "ams_exist_bits": "1", "tray_exist_bits": "3", "ams": [ { "id": "0", "info": "1003", "tray": [
            { "id": "0", "tray_type": "PLA", "tray_color": "161616FF" }, { "id": "1", "tray_type": "PETG", "tray_color": "161616FF" } ] } ] },
          "vir_slot": [{ "id": "254", "tray_type": "PLA", "tray_color": "FFFFFFFF" }, { "id": "255", "tray_type": "PLA", "tray_color": "00000000" }]
        }
        """;

    private static BambuPlateFilament OnNozzle(int? nozzle, int id, string type, string color) => new(id, type, color) { Nozzle = nozzle };

    [Fact]
    public void With_two_nozzles_each_filament_prints_from_a_spool_of_its_own_nozzle()
    {
        var loaded = Loaded(H2DReport);
        var plate = Plate(OnNozzle(0, 1, "PLA", "000000"), OnNozzle(1, 2, "PLA", "FFFFFF"));

        Assert.True(BambuFilamentMatcher.TryMatch(plate, loaded, out var mapping, out _));

        Assert.True(mapping.UseAms);
        Assert.Equal([0, 254], mapping.AmsMapping);
        Assert.Equal(["AMS A1", "External spool (left)"], BambuFilamentMatcher.Describe(plate, loaded, mapping).Select(f => f.Source));
    }

    [Fact]
    public void With_two_nozzles_the_start_command_names_each_spool_as_the_printer_does()
    {
        var mapping = new BambuFilamentMapping(true, [0, 254]) { PerNozzle = true };

        var print = JsonElement.Parse(Payload.PrintProjectFile(ProjectFileOptions.ForFile("Bambu Lab H2D", "a.gcode.3mf", 1, mapping)).Json)
            .GetProperty("print");

        // Recorded from the command Bambu Studio sent an H2D.
        Assert.Equal("[0,254]", print.GetProperty("ams_mapping").GetRawText());
        Assert.Equal("""[{"ams_id":0,"slot_id":0},{"ams_id":254,"slot_id":0}]""", print.GetProperty("ams_mapping2").GetRawText());
        Assert.True(print.GetProperty("use_ams").GetBoolean());
        Assert.Equal("ftp:///a.gcode.3mf", print.GetProperty("url").GetString());
    }

    [Fact]
    public void With_two_nozzles_a_filament_the_plate_does_not_use_has_no_spool()
    {
        var plate = Plate(OnNozzle(0, 2, "PETG", "161616"));
        Assert.True(BambuFilamentMatcher.TryMatch(plate, Loaded(H2DReport), out var mapping, out _));

        var print = JsonElement.Parse(Payload.PrintProjectFile(ProjectFileOptions.ForFile("Bambu Lab H2D", "a.gcode.3mf", 1, mapping)).Json)
            .GetProperty("print");

        Assert.Equal("[-1,1]", print.GetProperty("ams_mapping").GetRawText());
        Assert.Equal("""[{"ams_id":255,"slot_id":255},{"ams_id":0,"slot_id":1}]""", print.GetProperty("ams_mapping2").GetRawText());
    }

    [Fact]
    public void With_two_nozzles_a_spool_of_the_other_nozzle_is_never_used()
    {
        // The only PETG is in the AMS, which feeds the right nozzle.
        Assert.False(BambuFilamentMatcher.TryMatch(Plate(OnNozzle(1, 1, "PETG", "161616")), Loaded(H2DReport), out _, out var problem));

        Assert.Contains("left nozzle", problem);
    }

    [Fact]
    public void With_two_nozzles_one_holder_does_not_feed_two_filaments()
    {
        var plate = Plate(OnNozzle(1, 1, "PLA", "000000"), OnNozzle(1, 2, "PLA", "FFFFFF"));

        Assert.False(BambuFilamentMatcher.TryMatch(plate, Loaded(H2DReport), out _, out var problem));
        Assert.Contains("2 filaments with the left nozzle", problem);
    }

    [Fact]
    public void With_two_nozzles_a_file_that_does_not_name_them_cannot_start()
    {
        Assert.False(BambuFilamentMatcher.TryMatch(Plate(OnNozzle(null, 1, "PLA", "000000")), Loaded(H2DReport), out _, out var problem));

        Assert.Contains("which nozzle", problem);
    }

    [Fact]
    public void An_AMS_connected_to_no_nozzle_feeds_none()
    {
        var loaded = Loaded(H2DReport, """{ "ams": { "ams": [ { "id": "0", "info": "1E03" } ] } }""");

        Assert.False(BambuFilamentMatcher.TryMatch(Plate(OnNozzle(0, 1, "PETG", "161616")), loaded, out _, out var problem));
        Assert.Contains("right nozzle", problem);
    }

    [Fact]
    public void An_AMS_that_was_detached_feeds_no_nozzle_until_it_reports_one()
    {
        var loaded = Loaded(
            H2DReport,
            """{ "ams": { "ams_exist_bits": "0" } }""",
            """{ "ams": { "ams": [ { "id": "0", "tray": [ { "id": "0", "tray_type": "PLA", "tray_color": "161616FF" } ] } ] } }""");

        Assert.Null(Assert.Single(loaded.AmsTrays).Nozzle);
    }

    [Theory]
    [InlineData("Bambu Lab H2D", true)]
    [InlineData("Bambu Lab H2C", false)]
    [InlineData("", false)]
    public void Of_the_printers_with_two_nozzles_only_the_H2D_starts(string productName, bool starts)
    {
        var plate = Plate(OnNozzle(0, 1, "PLA", "000000"), OnNozzle(1, 2, "PLA", "FFFFFF"));

        Assert.Equal(starts, BambuFilamentMatcher.TryMatch(productName, plate, Loaded(H2DReport), out _, out _));
    }

    [Fact]
    public void A_printer_with_one_nozzle_starts_whatever_its_model()
    {
        Assert.True(BambuFilamentMatcher.TryMatch("", Plate(new BambuPlateFilament(1, "PLA", "FFFFFF")), Loaded(FullReport), out _, out _));
    }

    [Theory]
    [InlineData("Bambu Lab H2D")]
    [InlineData("Bambu Lab H2C")]
    public void A_newer_printer_does_not_start_before_it_reported_its_external_holders(string productName)
    {
        // Until then a printer with two nozzles looks like one with a single nozzle.
        var loaded = Loaded("""{ "ams": { "ams": [ { "id": "0", "info": "1003", "tray": [ { "id": "0", "tray_type": "PLA", "tray_color": "161616FF" } ] } ] } }""");

        Assert.False(BambuFilamentMatcher.TryMatch(productName, Plate(OnNozzle(1, 1, "PLA", "161616")), loaded, out _, out var problem));
        Assert.Equal("The printer has not reported its spools yet. Try again in a moment.", problem);
    }

    [Fact]
    public void An_H2D_does_not_start_while_it_reported_only_one_holder()
    {
        var loaded = Loaded("""
            {
              "ams": { "ams": [ { "id": "0", "info": "1003", "tray": [ { "id": "0", "tray_type": "PLA", "tray_color": "161616FF" } ] } ] },
              "vir_slot": [{ "id": "254", "tray_type": "PLA", "tray_color": "FFFFFFFF" }]
            }
            """);

        Assert.False(BambuFilamentMatcher.TryMatch("Bambu Lab H2D", Plate(OnNozzle(1, 1, "PLA", "161616")), loaded, out _, out _));
        Assert.True(BambuFilamentMatcher.TryMatch("Bambu Lab H2S", Plate(OnNozzle(null, 1, "PLA", "161616")), loaded, out _, out _));
    }

    [Fact]
    public void A_long_filament_list_is_not_read_again_for_each_filament()
    {
        // The list comes from the file, which can repeat a filament as often as it fits.
        var filaments = new CountingList<BambuPlateFilament>(
            [.. Enumerable.Range(0, 500).Select(i => OnNozzle(i % 2, 1, "PLA", "161616"))]);
        var plate = Plate() with { Filaments = filaments };
        var loaded = Loaded(H2DReport.Replace("PETG", "PLA"));

        BambuFilamentMatcher.TryMatch(plate, loaded, out _, out _);
        BambuFilamentMatcher.Describe(plate, loaded, mapping: null);

        Assert.InRange(filaments.Enumerations, 1, 20);
    }

    private sealed class CountingList<T> : IReadOnlyList<T>
    {
        private readonly IReadOnlyList<T> _items;

        public CountingList(IReadOnlyList<T> items) => _items = items;

        public int Enumerations { get; private set; }

        public int Count => _items.Count;

        public T this[int index] => _items[index];

        public IEnumerator<T> GetEnumerator()
        {
            Enumerations++;
            return _items.GetEnumerator();
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void A_report_of_one_holder_keeps_the_other()
    {
        var loaded = Loaded(H2DReport, """{ "vir_slot": [{ "id": "254", "tray_type": "PETG", "tray_color": "FF0000FF" }] }""");

        Assert.Equal(
            [new BambuTray(254, "PETG", "FF0000") { Nozzle = 1 }, new BambuTray(255, "PLA", "") { Nozzle = 0 }],
            loaded.NozzleSpools);
    }

    [Fact]
    public void One_filament_found_only_on_the_external_spool_prints_from_it()
    {
        var loaded = Loaded("""
            {
              "ams": { "ams": [ { "id": "0", "tray": [ { "id": "0", "tray_type": "PETG", "tray_color": "FFFFFFFF" } ] } ] },
              "vt_tray": { "id": "254", "tray_type": "PLA", "tray_color": "FFFFFFFF" }
            }
            """);

        Assert.True(BambuFilamentMatcher.TryMatch(Plate(new BambuPlateFilament(1, "PLA", "FFFFFF")), loaded, out var mapping, out _));

        Assert.False(mapping.UseAms);
        Assert.Empty(mapping.AmsMapping);
    }

    private static JsonElement StartFromExternalSpool(string productName, int filamentId)
    {
        var plate = Plate(new BambuPlateFilament(filamentId, "PETG", "161616"));
        var loaded = Loaded("""{ "ams": { "ams": [] }, "vir_slot": [{ "id": "255", "tray_type": "PETG", "tray_color": "161616FF" }] }""");
        Assert.True(BambuFilamentMatcher.TryMatch(plate, loaded, out var mapping, out _));
        return JsonElement.Parse(Payload.PrintProjectFile(ProjectFileOptions.ForFile(productName, "a.gcode.3mf", 1, mapping)).Json)
            .GetProperty("print");
    }

    [Theory]
    [InlineData("Bambu Lab H2S")]
    [InlineData("Bambu Lab P2S")]
    [InlineData("Bambu Lab X1-Carbon")]
    public void A_start_from_the_external_spool_names_it_as_the_printer_does(string productName)
    {
        var print = StartFromExternalSpool(productName, 1);

        // Recorded from each printer's answer to a start from its own screen.
        Assert.Equal("[255]", print.GetProperty("ams_mapping").GetRawText());
        Assert.Equal("""[{"ams_id":255,"slot_id":0}]""", print.GetProperty("ams_mapping2").GetRawText());
        Assert.False(print.GetProperty("use_ams").GetBoolean());
    }

    [Fact]
    public void A_start_from_the_external_spool_keeps_the_filaments_place_in_the_project()
    {
        var print = StartFromExternalSpool("Bambu Lab H2S", 2);

        Assert.Equal("[-1,255]", print.GetProperty("ams_mapping").GetRawText());
        Assert.Equal("""[{"ams_id":255,"slot_id":255},{"ams_id":255,"slot_id":0}]""", print.GetProperty("ams_mapping2").GetRawText());
    }

    [Theory]
    [InlineData("Bambu Lab P1S")]
    [InlineData("")]
    public void Other_models_start_from_the_external_spool_without_naming_it(string productName)
    {
        var print = StartFromExternalSpool(productName, 1);

        Assert.Equal("", print.GetProperty("ams_mapping").GetString());
        Assert.False(print.TryGetProperty("ams_mapping2", out _));
    }

    [Fact]
    public void A_filament_number_no_slicer_writes_stops_the_start()
    {
        Assert.False(BambuFilamentMatcher.TryMatch(Plate(new BambuPlateFilament(int.MaxValue, "PLA", "FFFFFF")), Loaded(FullReport), out _, out var problem));

        Assert.Contains("damaged", problem);
    }

    [Fact]
    public void Without_an_AMS_one_filament_prints_from_the_external_spool()
    {
        var loaded = Loaded("""{ "ams": { "ams": [] }, "vt_tray": { "id": "254", "tray_type": "" } }""");

        Assert.True(BambuFilamentMatcher.TryMatch(Plate(new BambuPlateFilament(1, "PETG", "123456")), loaded, out var mapping, out _));
        Assert.False(mapping.UseAms);
    }

    [Fact]
    public void Without_an_AMS_a_spool_set_to_another_type_stops_the_start()
    {
        var loaded = Loaded("""{ "ams": { "ams": [] }, "vt_tray": { "id": "254", "tray_type": "TPU", "tray_color": "000000FF" } }""");

        Assert.False(BambuFilamentMatcher.TryMatch(Plate(new BambuPlateFilament(1, "PLA", "FFFFFF")), loaded, out _, out var problem));
        Assert.Contains("TPU", problem);
    }

    [Fact]
    public void Without_an_AMS_several_filaments_cannot_print()
    {
        var loaded = Loaded("""{ "ams": { "ams": [] } }""");
        var plate = Plate(new BambuPlateFilament(1, "PLA", "FFFFFF"), new BambuPlateFilament(2, "PLA", "000000"));

        Assert.False(BambuFilamentMatcher.TryMatch(plate, loaded, out _, out var problem));
        Assert.Contains("no AMS", problem);
    }

    [Fact]
    public void The_start_dialog_shows_each_filament_with_the_tray_it_prints_from()
    {
        var plate = Plate(new BambuPlateFilament(1, "PLA", "FF0000"), new BambuPlateFilament(3, "PETG", "000000"));
        var loaded = Loaded(FullReport);
        BambuFilamentMatcher.TryMatch(plate, loaded, out var mapping, out _);

        var filaments = BambuFilamentMatcher.Describe(plate, loaded, mapping);

        Assert.Equal([new PlateFilament("PLA", "FF0000", "AMS A4") { Number = 1, SpoolId = "ams:3", SpoolColor = "FF0000" }, new PlateFilament("PETG", "000000", "AMS A3") { Number = 3, SpoolId = "ams:2", SpoolColor = "000000" }], filaments);
    }

    [Fact]
    public void A_plate_that_cannot_start_still_shows_the_trays_that_match()
    {
        var plate = Plate(new BambuPlateFilament(1, "PLA", "FFFFFF"), new BambuPlateFilament(2, "ABS", "123456"));

        var filaments = BambuFilamentMatcher.Describe(plate, Loaded(FullReport), mapping: null);

        Assert.Equal(["AMS A1", null], filaments.Select(f => f.Source));
    }

    [Theory]
    [InlineData(0, "AMS A1")]
    [InlineData(5, "AMS B2")]
    [InlineData(15, "AMS D4")]
    public void Trays_are_named_as_in_Bambus_apps(int trayId, string label) =>
        Assert.Equal(label, BambuFilamentMatcher.TrayLabel(trayId));

    // ───────────────────────── Start options ─────────────────────────

    private static ProjectFileOptions Defaults() =>
        ProjectFileOptions.ForFile("Bambu Lab X1-Carbon", "a.gcode.3mf", 1, new BambuFilamentMapping(false, []));

    [Fact]
    public void The_offered_options_default_to_what_the_start_command_sends()
    {
        var defaults = Defaults();

        var values = BambuStartOptions.Fields.ToDictionary(f => f.Key, f => f.DefaultValue!);
        Assert.True(BambuStartOptions.TryApply(defaults, values, out var applied, out _));

        Assert.Equal(defaults, applied);
    }

    [Fact]
    public void The_users_options_change_the_start_command()
    {
        var values = new Dictionary<string, string>
        {
            [BambuStartOptions.Timelapse] = "true",
            [BambuStartOptions.BedLevelling] = "false",
            [BambuStartOptions.FlowCalibration] = "False",
            [BambuStartOptions.VibrationCalibration] = "false",
        };

        Assert.True(BambuStartOptions.TryApply(Defaults(), values, out var applied, out _));

        var print = JsonElement.Parse(Payload.PrintProjectFile(applied).Json).GetProperty("print");
        Assert.True(print.GetProperty("timelapse").GetBoolean());
        Assert.False(print.GetProperty("bed_levelling").GetBoolean());
        Assert.False(print.GetProperty("flow_cali").GetBoolean());
        Assert.False(print.GetProperty("vibration_cali").GetBoolean());
    }

    [Theory]
    [InlineData("timelapse", "yes")]
    [InlineData("nozzle_temp", "true")]
    public void An_unknown_option_or_value_is_refused(string key, string value)
    {
        Assert.False(BambuStartOptions.TryApply(Defaults(), new Dictionary<string, string> { [key] = value }, out _, out var problem));
        Assert.Contains(key, problem);
    }

    // ───────────────────────── Without a connection ─────────────────────────

    public static TheoryData<string> Operations => ["start", "start-with-choices", "plan", "pause", "resume", "stop"];

    [Theory]
    [MemberData(nameof(Operations))]
    public async Task A_command_without_a_connection_is_refused_as_not_connected(string operation)
    {
        var profile = new PrinterProfile(Guid.NewGuid(), BambuLabConnector.Id,
            new Dictionary<string, string> { ["url"] = "10.0.0.5", ["apiKey"] = "12345678" });
        await using var client = new MqttClient(profile);
        var ct = TestContext.Current.CancellationToken;

        var action = operation switch
        {
            "start" => client.StartPrintAsync("benchy.gcode.3mf", ct),
            "start-with-choices" => client.StartPrintAsync("benchy.gcode.3mf", new PrintStartChoices(2), ct),
            "plan" => client.GetStartPlanAsync("benchy.gcode.3mf", ct),
            "pause" => client.PausePrintAsync(ct),
            "resume" => client.ResumePrintAsync(ct),
            _ => client.StopPrintAsync(ct),
        };

        var ex = await Assert.ThrowsAsync<NotFoundException>(() => action);
        Assert.Equal("The printer is not connected.", ex.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("folder/benchy.gcode.3mf")]
    [InlineData("benchy.gcode")]
    public async Task Only_a_3mf_in_the_cards_root_can_be_started(string fileName)
    {
        var profile = new PrinterProfile(Guid.NewGuid(), BambuLabConnector.Id, new Dictionary<string, string> { ["url"] = "10.0.0.5" });
        await using var client = new MqttClient(profile);

        await Assert.ThrowsAsync<ValidationException>(() => client.StartPrintAsync(fileName, TestContext.Current.CancellationToken));
    }
}
