using System.Text.Json;
using OctaGrid.Connectors.Moonraker;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;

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

    private static IReadOnlyList<PrinterActionDescriptor> Discovered() =>
        KlipperMacros.Discover(JsonDocument.Parse(Config).RootElement);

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
    public void A_macro_is_an_idle_only_button_of_medium_danger_that_takes_no_values()
    {
        var load = Discovered().Single(a => a.Name == "LOAD_FILAMENT");

        Assert.Equal("macro:LOAD_FILAMENT", load.Id);
        Assert.Equal("Loads filament into the extruder", load.Description);
        Assert.Equal(PrinterActionKind.Button, load.Kind);
        Assert.Equal(PrinterActionDanger.Medium, load.Danger);
        Assert.Equal([UniversalPrinterState.Idle], load.AvailableStates);
        Assert.Equal(PrinterActionSource.Discovered, load.Source);
        Assert.Equal(PrinterActionIcons.Macro, load.Icon);
        Assert.Empty(load.Parameters);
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
        var answer = JsonDocument.Parse("""{"status":{"configfile":{"config":{"gcode_macro HOME; M112":{},"gcode_macro OK":{}}}}}""").RootElement;

        Assert.Equal(["OK"], KlipperMacros.Discover(answer).Select(a => a.Name));
    }

    [Fact]
    public void An_answer_without_a_configfile_offers_nothing()
    {
        Assert.Empty(KlipperMacros.Discover(JsonDocument.Parse("""{"status":{}}""").RootElement));
    }
}
