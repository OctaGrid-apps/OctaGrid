using System.IO.Pipelines;
using System.Text.Json;
using OctaGrid.Connectors.Moonraker;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using StreamJsonRpc;

namespace OctaGrid.Connectors.Tests;

/// <summary>
/// A Klipper printer offers its macros as actions. The payload was recorded from a Voron (Klipper v0.14, Moonraker
/// v0.11) with Mainsail's client macros, Stealthburner LED macros and a filament sensor; the configfile answer is cut
/// down to the macro sections, without their G-code, and the printer section.
/// </summary>
public class MoonrakerMacroTests
{
    private const string Config = """
        {"eventtime":423.102056826,"status":{"configfile":{"config":{
            "gcode_macro _CLIENT_VARIABLE":{},
            "gcode_macro CANCEL_PRINT":{"description":"Cancel the actual running print","rename_existing":"CANCEL_PRINT_BASE"},
            "gcode_macro PAUSE":{"description":"Pause the actual running print","rename_existing":"PAUSE_BASE"},
            "gcode_macro RESUME":{"description":"Resume the actual running print","rename_existing":"RESUME_BASE"},
            "gcode_macro SET_PAUSE_NEXT_LAYER":{"description":"Enable a pause if the next layer is reached"},
            "gcode_macro SET_PAUSE_AT_LAYER":{"description":"Enable/disable a pause if a given layer number is reached"},
            "gcode_macro SET_PRINT_STATS_INFO":{"rename_existing":"SET_PRINT_STATS_INFO_BASE","description":"Overwrite, to get pause_next_layer and pause_at_layer feature"},
            "gcode_macro _TOOLHEAD_PARK_PAUSE_CANCEL":{"description":"Helper: park toolhead used in PAUSE and CANCEL_PRINT"},
            "gcode_macro _CLIENT_EXTRUDE":{"description":"Extrudes, if the extruder is hot enough"},
            "gcode_macro _CLIENT_RETRACT":{"description":"Retracts, if the extruder is hot enough"},
            "gcode_macro _CLIENT_LINEAR_MOVE":{"description":"Linear move with save and restore of the gcode state"},
            "gcode_macro _sb_vars":{},
            "gcode_macro _set_sb_leds":{},
            "gcode_macro _set_sb_leds_by_name":{},
            "gcode_macro _set_logo_leds":{},
            "gcode_macro _set_nozzle_leds":{},
            "gcode_macro set_logo_leds_off":{},
            "gcode_macro set_nozzle_leds_on":{},
            "gcode_macro set_nozzle_leds_off":{},
            "gcode_macro status_off":{},
            "gcode_macro status_ready":{},
            "gcode_macro status_busy":{},
            "gcode_macro status_heating":{},
            "gcode_macro status_leveling":{},
            "gcode_macro status_homing":{},
            "gcode_macro status_cleaning":{},
            "gcode_macro status_meshing":{},
            "gcode_macro status_calibrating_z":{},
            "gcode_macro status_printing":{},
            "gcode_macro _KNOMI_STATUS":{},
            "gcode_macro M109":{"rename_existing":"M109.1"},
            "gcode_macro M190":{"rename_existing":"M190.1"},
            "gcode_macro BED_MESH_CALIBRATE":{"rename_existing":"BTT_BED_MESH_CALIBRATE"},
            "gcode_macro QUAD_GANTRY_LEVEL":{"rename_existing":"BTT_QUAD_GANTRY_LEVEL"},
            "gcode_macro TEST_RESONANCES_X":{"description":"Run resonance test on X axis"},
            "gcode_macro TEST_RESONANCES_Y":{"description":"Run resonance test on Y axis"},
            "gcode_macro CHECK_AXES_CONFIG":{"description":"Quick check of all stepper configurations"},
            "gcode_macro LOAD_FILAMENT":{"description":"Loads filament into the extruder"},
            "gcode_macro UNLOAD_FILAMENT":{"description":"Unloads filament from the extruder"},
            "gcode_macro _SFS_ENABLE":{"description":"Enable Smart Filament Sensor and FilamATrix"},
            "gcode_macro _SFS_DISABLE":{"description":"Disable Smart Filament Sensor and FilamATrix"},
            "gcode_macro _SFS_PAUSE":{"description":"Pause with SFS reason"},
            "gcode_macro PRINT_START":{},
            "gcode_macro PRINT_END":{},
            "gcode_macro HOME_LAZY":{"description":"Homes only unhomed axes, but always re-homes Z for safety."},
            "gcode_macro PID_TUNE_EXTRUDER":{},
            "gcode_macro PID_TUNE_BED":{},
            "gcode_macro CUT_FILAMENT":{"description":"Manual filament cut procedure for FilamATrix"},
            "gcode_macro ADXL_TUNE":{"description":"Runs resonance testing for both axes"},
            "printer":{"kinematics":"corexy","max_velocity":"400","max_accel":"10000","max_z_velocity":"30","max_z_accel":"500","square_corner_velocity":"8.0"},
            "gcode_macro T0":{}}}}}
        """;

    // Recorded from the same printer with each macro's G-code; PRINT_START is cut down to the lines that read its
    // parameters.
    private const string Templates = """
        {"status":{"configfile":{"config":{
            "gcode_macro LOAD_FILAMENT":{"description":"Loads filament into the extruder","gcode":"\n{% set temp = params.TEMP|default(230)|int %}\n\n{% if printer[\"filament_switch_sensor toolhead_sensor\"].filament_detected %}\n{action_respond_info(\"Filament already loaded in the toolhead. Aborting load.\")}\nM117 Filament already loaded\n{% else %}\n_SFS_DISABLE\nSAVE_GCODE_STATE NAME=load_state\nM117 Loading Filament...\nM109 S{temp}\n\nSTATUS_BUSY\nG91\nG92 E0\nG1 E50 F300\nG1 E50 F150\nG1 E-2.0 F2400\nG92 E0\nM400\n\nM117 Filament Loaded\nSTATUS_READY\nRESTORE_GCODE_STATE NAME=load_state\n{% endif %}"},
            "gcode_macro PID_TUNE_EXTRUDER":{"gcode":"\nPID_CALIBRATE HEATER=extruder TARGET={params.TARGET|default(220)}"},
            "gcode_macro SET_PAUSE_AT_LAYER":{"description":"Enable/disable a pause if a given layer number is reached","gcode":"\n{% set pause_at_layer = printer['gcode_macro SET_PRINT_STATS_INFO'].pause_at_layer %}\n{% set ENABLE = params.ENABLE|int != 0 if params.ENABLE is defined\nelse params.LAYER is defined %}\n{% set LAYER = params.LAYER|default(pause_at_layer.layer)|int %}\n{% set MACRO = params.MACRO|default(pause_at_layer.call, True) %}\nSET_GCODE_VARIABLE MACRO=SET_PRINT_STATS_INFO VARIABLE=pause_at_layer VALUE=\"{{ 'enable': ENABLE, 'layer': LAYER, 'call': MACRO }}\""},
            "gcode_macro PRINT_START":{"gcode":"\n\n{% set BED = params.BED|default(60)|float %}\n{% set EXTRUDER = params.EXTRUDER|default(200)|float %}\n\n\n{% set print_min = params.PRINT_MIN|default(\"20,20\") %}\n{% set print_max = params.PRINT_MAX|default(\"280,280\") %}\n\n\n{% set mesh_method = params.METHOD|default(\"scan\") %}\n{% set mesh_path = params.PATH|default(\"snake\") %}\n{% set mesh_speed = params.SPEED|default(300.0)|float %}\n{% set mesh_height = params.HEIGHT|default(4.0)|float %}\n{% set mesh_adaptive = params.ADAPTIVE|default(1)|int %}\n"},
            "gcode_macro M109":{"rename_existing":"M109.1","gcode":"\nM109.1 {rawparams}"}}}}}
        """;

    private static PrinterActionDescriptor WithTemplate(string macro) =>
        KlipperMacros.Discover(JsonElement.Parse(Templates)).Single(a => a.Name == macro);

    private sealed class AbortingPrinter
    {
        public List<string> Received { get; } = [];

        public int Queries { get; private set; }

        [JsonRpcMethod("printer.objects.query")]
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Style", "IDE0060:Remove unused parameter", Justification = "StreamJsonRpc binds the request's named argument to this parameter.")]
        public void Query(JsonElement objects)
        {
            Queries++;
            throw new InvalidOperationException("Klipper is not ready.");
        }

        [JsonRpcMethod("printer.gcode.script")]
        public void Run(string script)
        {
            Received.Add(script);
            throw new InvalidOperationException("Macro aborted.");
        }
    }

    private static async Task WithRpcAsync(object target, Func<JsonRpc, Task> test)
    {
        var toServer = new Pipe();
        var toClient = new Pipe();
        using var server = new JsonRpc(new HeaderDelimitedMessageHandler(
            toClient.Writer.AsStream(), toServer.Reader.AsStream(), new SystemTextJsonFormatter()), target);
        server.StartListening();
        using var client = new JsonRpc(new HeaderDelimitedMessageHandler(
            toServer.Writer.AsStream(), toClient.Reader.AsStream(), new SystemTextJsonFormatter()));
        client.StartListening();
        await test(client);
    }

    [Fact]
    public async Task A_user_sequence_survives_discovery_but_cannot_cross_a_firmware_restart()
    {
        var catalog = new MacroCatalog();
        var generation = catalog.Invalidate();
        var sent = new List<string>();
        var send = catalog.BindSender((line, _) =>
        {
            sent.Add(line);
            return Task.CompletedTask;
        });

        var ct = TestContext.Current.CancellationToken;
        await send("G28", ct);
        Assert.True(catalog.Publish(generation, []));
        await send("G90", ct);
        catalog.Invalidate();
        await Assert.ThrowsAsync<ActionChangedException>(() => send("G91", ct));
        Assert.Equal(["G28", "G90"], sent);
    }

    [Fact]
    public async Task An_aborted_macro_is_reported_as_unconfirmed_and_never_replayed()
    {
        var printer = new AbortingPrinter();
        await using var client = Client();
        await WithRpcAsync(printer, async rpc =>
        {
            await Assert.ThrowsAsync<UnconfirmedCommandException>(() =>
                client.SubmitActionAsync(rpc, "LOAD_FILAMENT", TestContext.Current.CancellationToken));
        });

        Assert.Equal("LOAD_FILAMENT", Assert.Single(printer.Received));
    }

    [Theory]
    [InlineData(false, nameof(RemoteInvocationException))]
    [InlineData(true, nameof(ObjectDisposedException))]
    public async Task A_failed_macro_logs_what_failed_but_not_the_message_or_the_command(bool connectionClosed, string errorType)
    {
        using var logs = new RecordingLoggers();
        await using var client = Client(logs);
        await WithRpcAsync(new AbortingPrinter(), async rpc =>
        {
            if (connectionClosed)
            {
                rpc.Dispose();
            }

            await Assert.ThrowsAsync<UnconfirmedCommandException>(() =>
                client.SubmitActionAsync(rpc, "SET_WIFI PASSWORD=hunter2", TestContext.Current.CancellationToken));
        });

        var line = Assert.Single(logs.Lines, l => l.Contains(errorType, StringComparison.Ordinal));
        Assert.Contains(nameof(MoonrakerClient.SubmitActionAsync), line, StringComparison.Ordinal);
        Assert.DoesNotContain(logs.Lines, l => l.Contains("hunter2", StringComparison.Ordinal) || l.Contains("Macro aborted", StringComparison.Ordinal));
    }

    private static MoonrakerClient Client(RecordingLoggers? logs = null) => new(
        new PrinterProfile(Guid.NewGuid(), "moonraker", new Dictionary<string, string> { ["url"] = "10.0.0.5" }), logs);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_failed_query_leaves_discovery_incomplete_until_a_successful_result_even_if_empty(bool methodMissing)
    {
        await using var client = new MoonrakerClient(new PrinterProfile(
            Guid.NewGuid(), "moonraker", new Dictionary<string, string> { ["url"] = "10.0.0.5" }));
        var catalog = new MacroCatalog();
        Assert.True(catalog.Publish(catalog.Invalidate(), [WithTemplate("LOAD_FILAMENT")]));
        Assert.True(catalog.IsComplete);
        var generation = catalog.Invalidate();
        Assert.False(catalog.IsComplete);

        var printer = new AbortingPrinter();
        await WithRpcAsync(methodMissing ? new object() : printer, rpc =>
            client.DiscoverMacrosAsync(rpc, catalog, generation, TestContext.Current.CancellationToken));

        Assert.Equal(methodMissing ? 0 : 1, printer.Queries);
        Assert.False(catalog.IsComplete);
        Assert.Empty(catalog.Actions);
        Assert.True(catalog.Publish(catalog.Invalidate(), []));
        Assert.True(catalog.IsComplete);
        Assert.Empty(catalog.Actions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_old_discovery_cannot_restore_macros_after_a_firmware_change(bool currentAnswered)
    {
        var catalog = new MacroCatalog();
        var previous = catalog.Invalidate();
        var current = catalog.Invalidate();
        var action = WithTemplate("PRINT_START");
        if (currentAnswered)
        {
            Assert.True(catalog.Publish(current, [action]));
        }

        Assert.False(catalog.Publish(previous, [WithTemplate("LOAD_FILAMENT")]));
        if (currentAnswered)
        {
            Assert.Same(action, Assert.Single(catalog.Actions));
        }
        else
        {
            Assert.Empty(catalog.Actions);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_failed_or_replaced_discovery_blocks_the_previous_lookup_before_submission(bool? codeChanged)
    {
        var catalog = new MacroCatalog();
        var previous = WithTemplate("LOAD_FILAMENT");
        Assert.True(catalog.Publish(catalog.Invalidate(), [previous]));
        var next = catalog.Invalidate();
        if (codeChanged is { } changed)
        {
            var replacement = previous with { Revision = changed ? KlipperMacros.RevisionOf("G28") : previous.Revision };
            Assert.True(catalog.Publish(next, [replacement]));
        }

        var submissions = 0;
        await Assert.ThrowsAsync<ActionChangedException>(() => catalog.DispatchAsync(previous, () =>
        {
            submissions++;
            return Task.CompletedTask;
        }));
        Assert.Equal(0, submissions);
    }

    [Fact]
    public async Task A_firmware_change_after_submission_does_not_replay_or_refuse_an_accepted_macro()
    {
        var catalog = new MacroCatalog();
        var previous = WithTemplate("LOAD_FILAMENT");
        Assert.True(catalog.Publish(catalog.Invalidate(), [previous]));
        var submitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var submissions = 0;
        var dispatch = catalog.DispatchAsync(previous, () =>
        {
            submissions++;
            submitted.TrySetResult();
            return reply.Task;
        });

        await submitted.Task.WaitAsync(TestContext.Current.CancellationToken);
        Assert.False(dispatch.IsCompleted);
        catalog.Invalidate();
        reply.SetResult();
        await dispatch;
        Assert.Equal(1, submissions);
    }

    [Fact]
    public void The_parameters_a_template_reads_become_optional_fields_filled_in_with_their_written_out_default()
    {
        var start = WithTemplate("PRINT_START");

        Assert.Equal(
            ["BED", "EXTRUDER", "PRINT_MIN", "PRINT_MAX", "METHOD", "PATH", "SPEED", "HEIGHT", "ADAPTIVE"],
            start.Parameters.Select(p => p.Key));
        Assert.All(start.Parameters, p => Assert.Equal((SettingFieldType.Text, false), (p.Type, p.Required)));
        Assert.Equal(
            ["60", "200", "20,20", "280,280", "scan", "snake", "300.0", "4.0", "1"],
            start.Parameters.Select(p => p.DefaultValue));
        Assert.Equal("230", Assert.Single(WithTemplate("LOAD_FILAMENT").Parameters).DefaultValue);
        Assert.Equal("TARGET", Assert.Single(WithTemplate("PID_TUNE_EXTRUDER").Parameters).Key);
    }

    [Fact]
    public void A_parameter_read_several_ways_is_listed_once_and_a_default_from_a_variable_is_not_filled_in()
    {
        var pause = WithTemplate("SET_PAUSE_AT_LAYER");

        Assert.Equal(["ENABLE", "LAYER", "MACRO"], pause.Parameters.Select(p => p.Key));
        Assert.All(pause.Parameters, p => Assert.Null(p.DefaultValue));
    }

    [Theory]
    [InlineData("""{% set x = params['SPEED'] %}""", "SPEED")]
    [InlineData("""{% if 'RESTORE' not in params %}""", "RESTORE")]
    [InlineData("""{% set t = params.temp|default(200) %}""", "TEMP")]
    [InlineData("""{% set s = params._HIDDEN|default(1) %}""", null)]
    [InlineData("""M109.1 {rawparams}""", null)]
    public void Every_way_a_template_names_a_parameter_is_found_and_rawparams_names_none(string gcode, string? expected)
    {
        var answer = JsonElement.Parse(JsonSerializer.Serialize(new
        {
            status = new { configfile = new { config = new Dictionary<string, object> { ["gcode_macro TEST"] = new { gcode } } } },
        }));

        Assert.Equal(expected is null ? [] : [expected], Assert.Single(KlipperMacros.Discover(answer)).Parameters.Select(p => p.Key));
    }

    [Theory]
    [InlineData("""{% set c = params.COLOR|default("#FF0000") %}""", null)]
    [InlineData("""{% set m = params.MIN|default("20, 20") %}""", null)]
    [InlineData("""{% set m = params.MIN|default('20,20') %}""", "20,20")]
    public void A_written_out_default_is_filled_in_only_when_it_can_be_sent_as_it_is(string gcode, string? expected)
    {
        var answer = JsonElement.Parse(JsonSerializer.Serialize(new
        {
            status = new { configfile = new { config = new Dictionary<string, object> { ["gcode_macro TEST"] = new { gcode } } } },
        }));

        Assert.Equal(expected, Assert.Single(Assert.Single(KlipperMacros.Discover(answer)).Parameters).DefaultValue);
    }

    [Fact]
    public void A_macro_runs_with_the_values_given_in_the_order_it_reads_them_and_empty_ones_left_out()
    {
        var start = WithTemplate("PRINT_START");
        var values = new Dictionary<string, string> { ["SPEED"] = "200", ["BED"] = "110", ["PRINT_MIN"] = "20,20", ["METHOD"] = "" };

        Assert.Equal("PRINT_START BED=110 PRINT_MIN=20,20 SPEED=200", KlipperMacros.CommandOf("PRINT_START", start.Parameters, values));
        Assert.Equal("PRINT_START", KlipperMacros.CommandOf("PRINT_START", start.Parameters, new Dictionary<string, string>()));
    }

    [Theory]
    [InlineData("240 EXTRUDER=300")]
    [InlineData("240;M112")]
    [InlineData("240#")]
    [InlineData("\"240\"")]
    [InlineData("'240'")]
    [InlineData("240\tX")]
    public void A_value_that_could_add_a_parameter_a_command_or_a_comment_is_refused(string value)
    {
        var load = WithTemplate("LOAD_FILAMENT");

        var refused = Assert.Throws<ValidationException>(() =>
            KlipperMacros.CommandOf("LOAD_FILAMENT", load.Parameters, new Dictionary<string, string> { ["TEMP"] = value }));
        Assert.Contains("TEMP", refused.Failures.Keys);
    }

    private static IReadOnlyList<PrinterActionDescriptor> Discovered() =>
        KlipperMacros.Discover(JsonElement.Parse(Config));

    [Fact]
    public async Task A_macro_without_a_template_cannot_be_verified_or_submitted()
    {
        var catalog = new MacroCatalog();
        var load = Discovered().Single(a => a.Name == "LOAD_FILAMENT");
        Assert.True(catalog.Publish(catalog.Invalidate(), [load]));
        var submitted = false;
        await Assert.ThrowsAsync<ActionChangedException>(() => catalog.DispatchAsync(load, () =>
        {
            submitted = true;
            return Task.CompletedTask;
        }));
        Assert.False(submitted);
    }

    [Fact]
    public void Macros_meant_to_be_run_by_hand_are_offered_by_their_name()
    {
        Assert.Equal(
        [
            "SET_PAUSE_NEXT_LAYER", "SET_PAUSE_AT_LAYER", "set_logo_leds_off", "set_nozzle_leds_on", "set_nozzle_leds_off",
            "status_off", "status_ready", "status_busy", "status_heating", "status_leveling", "status_homing", "status_cleaning",
            "status_meshing", "status_calibrating_z", "status_printing", "TEST_RESONANCES_X", "TEST_RESONANCES_Y",
            "CHECK_AXES_CONFIG", "LOAD_FILAMENT", "UNLOAD_FILAMENT", "PRINT_START", "PRINT_END", "HOME_LAZY",
            "PID_TUNE_EXTRUDER", "PID_TUNE_BED", "CUT_FILAMENT", "ADXL_TUNE", "T0",
        ],
            Discovered().Select(a => a.Name));
    }

    [Theory]
    [InlineData("_CLIENT_EXTRUDE")]
    [InlineData("_sb_vars")]
    [InlineData("CANCEL_PRINT")]
    [InlineData("PAUSE")]
    [InlineData("M109")]
    [InlineData("BED_MESH_CALIBRATE")]
    public void Helpers_and_macros_that_replace_a_klipper_command_are_left_out(string macro)
    {
        Assert.DoesNotContain(Discovered(), a => a.Name == macro);
    }

    [Fact]
    public void A_macros_revision_follows_its_code_but_not_its_layout()
    {
        var revision = KlipperMacros.RevisionOf("G28\nG1 Z10 F600");

        Assert.Equal(revision, KlipperMacros.RevisionOf("  G28\n\n   G1 Z10 F600  \n"));
        Assert.NotEqual(revision, KlipperMacros.RevisionOf("G28\nG1 Z20 F600"));
        Assert.Equal(revision, KlipperMacros.Discover(JsonElement.Parse(Macros("G28\nG1 Z10 F600"))).Single().Revision);
    }

    private static string Macros(string gcode) =>
        JsonSerializer.Serialize(new { status = new { configfile = new { config = new Dictionary<string, object> { ["gcode_macro PARK"] = new { gcode } } } } });

    [Fact]
    public void A_macro_is_a_button_of_medium_danger_that_needs_setup_before_it_runs()
    {
        var load = Discovered().Single(a => a.Name == "LOAD_FILAMENT");

        Assert.Equal("macro:LOAD_FILAMENT", load.Id);
        Assert.Equal("Loads filament into the extruder", load.Description);
        Assert.Equal(PrinterActionKind.Button, load.Kind);
        Assert.Equal(PrinterActionDanger.Medium, load.Danger);
        Assert.Empty(load.AvailableStates);
        Assert.Equal(PrinterActionSource.Discovered, load.Source);
        Assert.Equal("code", load.Icon);
    }

    [Fact]
    public void Klippers_placeholder_description_is_not_shown()
    {
        Assert.Null(Discovered().Single(a => a.Name == "PRINT_START").Description);
    }

    [Theory]
    [InlineData("macro:LOAD_FILAMENT", "LOAD_FILAMENT")]
    [InlineData("macro:LOAD_FILAMENT M112", null)]
    [InlineData("macro:LOAD_FILAMENT\nM112", null)]
    [InlineData("LOAD_FILAMENT", null)]
    [InlineData("macro:", null)]
    public void Only_a_plain_command_word_is_ever_sent_as_a_macro(string actionId, string? expected)
    {
        Assert.Equal(expected, KlipperMacros.MacroOf(actionId));
    }

    [Fact]
    public void A_name_that_is_not_a_plain_command_word_is_not_offered()
    {
        var answer = JsonElement.Parse("""{"status":{"configfile":{"config":{"gcode_macro HOME; M112":{},"gcode_macro OK":{}}}}}""");

        Assert.Equal(["OK"], KlipperMacros.Discover(answer).Select(a => a.Name));
    }

    [Fact]
    public void An_answer_without_a_configfile_offers_nothing()
    {
        Assert.Empty(KlipperMacros.Discover(JsonElement.Parse("""{"status":{}}""")));
    }
}
