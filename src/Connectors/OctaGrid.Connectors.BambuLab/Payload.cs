using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Connectors.BambuLab;

internal static class Payload
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    // Bambu Studio and the printer's own screen send commands too, numbered from low values; starting high keeps
    // a reply to theirs from being taken for a reply to ours.
    private static int _sequence = Random.Shared.Next(100_000, 1_000_000);

    /// <summary>Load filament from a tray (target = global tray id, 255 = unload/external depending on model).</summary>
    public static BambuCommand AmsChangeFilament(int target, int currentTemp, int targetTemp) =>
        Build("print", "ams_change_filament", b =>
        {
            b["target"] = target;
            b["curr_temp"] = currentTemp;
            b["tar_temp"] = targetTemp;
        });

    public static BambuCommand AmsControlCommand(AmsControl action) =>
        Build("print", "ams_control", b => b["param"] = action switch
        {
            AmsControl.Pause => "pause",
            AmsControl.Resume => "resume",
            AmsControl.Reset => "reset",
            _ => throw new ArgumentOutOfRangeException(nameof(action)),
        });

    /// <summary>Send raw gcode. Multiple lines are separated by '\n'.</summary>
    public static BambuCommand GcodeLine(string gcode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gcode);
        var text = gcode.TrimEnd('\r', '\n') + "\n";
        return Build("print", "gcode_line", b => b["param"] = text);
    }

    // ───────────────────────── G-code ─────────────────────────
    public static BambuCommand GcodeLines(IEnumerable<string> lines) =>
        GcodeLine(string.Join("\n", lines)) with { RequiresReply = true };

    /// <summary>Request firmware/hardware module versions.</summary>
    public static BambuCommand GetVersion() => Build("info", "get_version");

    public static BambuCommand Home() => GcodeLine("G28");

    /// <summary>
    /// A relative move with the G-code of Bambu Studio's axis buttons: the firmware's end stops on (M211) and the
    /// positioning mode saved around it (M1002), in one message. The end stops need a homed axis, which the caller checks.
    /// </summary>
    public static BambuCommand Move(MotionAxis axis, double distanceMm) => GcodeLines(
    [
        "M211 S",
        "M211 X1 Y1 Z1",
        "M1002 push_ref_mode",
        "G91",
        string.Create(CultureInfo.InvariantCulture, $"G1 {axis}{distanceMm:0.###} F{(axis == MotionAxis.Z ? 600 : 3000)}"),
        "M1002 pop_ref_mode",
        "M211 R",
    ]);

    public static BambuCommand Pause() => Build("print", "pause");

    /// <summary>Print a gcode file stored on the printer. Takes an absolute path.</summary>
    public static BambuCommand PrintGcodeFile(string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        return Build("print", "gcode_file", b => b["param"] = fileName);
    }

    /// <summary>Print a plate from a .3mf project stored on the printer.</summary>
    public static BambuCommand PrintProjectFile(ProjectFileOptions o)
    {
        ArgumentNullException.ThrowIfNull(o);

        return Build("print", "project_file", b =>
        {
            b["param"] = o.Param;

            // Always "0" for local prints
            b["project_id"] = "0";
            b["profile_id"] = "0";
            b["task_id"] = "0";
            b["subtask_id"] = "0";
            b["subtask_name"] = o.SubtaskName;

            b["file"] = o.File;
            b["url"] = o.Url;
            b["md5"] = o.Md5;

            b["timelapse"] = o.Timelapse;
            b["bed_type"] = o.BedType;
            b["bed_levelling"] = o.BedLevelling;
            b["flow_cali"] = o.FlowCalibration;
            b["vibration_cali"] = o.VibrationCalibration;
            b["layer_inspect"] = o.LayerInspect;

            b["use_ams"] = o.UseAms;
            b["ams_mapping"] = (o.UseAms || o.NamesSpools) && o.AmsMapping is { Count: > 0 }
                ? new JsonArray(o.AmsMapping.Select(i => (JsonNode)JsonValue.Create(i)).ToArray())
                : (JsonNode)"";
            if (o is { NamesSpools: true, AmsMapping: { } mapping })
            {
                b["ams_mapping2"] = new JsonArray(mapping.Select(SpoolAddress).ToArray());
            }
        }) with
        { UnconfirmedWhenLost = true };
    }

    // A filament's spool by unit and slot. An external holder is a unit of its own, and unit 255 with slot 255 is a
    // filament the plate does not use.
    private static JsonNode SpoolAddress(int trayId)
    {
        var (unit, slot) = trayId switch
        {
            < 0 => (255, 255),
            254 or 255 => (trayId, 0),
            _ => (trayId / 4, trayId % 4),
        };
        return new JsonObject { ["ams_id"] = unit, ["slot_id"] = slot };
    }

    /// <summary>Request full status report from the printer.</summary>
    public static BambuCommand PushAll() =>
        Build("pushing", "pushall", b =>
        {
            b["version"] = 1;
            b["push_target"] = 1;
        });

    public static BambuCommand Resume() => Build("print", "resume");

    /// <summary>
    /// Sets the filament of a slot. The fields are those recorded in the answers of an H2D and an H2S. The
    /// <c>tray_id</c> of a holder is from Bambu Studio's source instead: the recorded answer for a holder had 0.
    /// </summary>
    public static BambuCommand SetFilament(BambuSlot slot, BambuFilament filament) =>
        Build("print", "ams_filament_setting", b =>
        {
            b["ams_id"] = slot.AmsId;
            b["slot_id"] = slot.SlotId;
            b["tray_id"] = slot.TrayId;
            b["tray_info_idx"] = filament.Code;
            b["tray_type"] = filament.Type;
            b["tray_color"] = filament.Color + "FF";
            b["nozzle_temp_min"] = filament.MinTemperature;
            b["nozzle_temp_max"] = filament.MaxTemperature;
        }) with
        { RequiresReply = true };

    /// <summary>Has a slot print with its filament's default calibration instead of one made for the filament before it.</summary>
    /// <param name="nozzleDiameter">The diameter as the report writes it, such as "0.4".</param>
    public static BambuCommand ResetCalibration(BambuSlot slot, string filamentCode, string nozzleDiameter) =>
        Build("print", "extrusion_cali_sel", b =>
        {
            b["ams_id"] = slot.AmsId;
            b["slot_id"] = slot.SlotId;
            b["tray_id"] = slot.CalibrationTrayId;
            b["cali_idx"] = -1;
            b["filament_id"] = filamentCode;
            b["nozzle_diameter"] = nozzleDiameter;
        }) with
        { RequiresReply = true };

    /// <param name="celsius">The target; 0 turns the bed off.</param>
    /// <param name="hasBedCommand"><see cref="BambuReportMapper.HasBedCommand"/>.</param>
    public static BambuCommand SetBedTemperature(int celsius, bool hasBedCommand)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(celsius);
        return hasBedCommand
            ? Build("print", "set_bed_temp", b => b["temp"] = celsius) with { RequiresReply = true }
            : GcodeLines([$"M140 S{celsius}"]);
    }

    /// <summary>Set fan speed in percent (0–100).</summary>
    public static BambuCommand SetFanSpeed(FanType fan, int percent)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(percent, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(percent, 100);
        var pwm = (int)Math.Round(percent * 255 / 100.0);
        return GcodeLine($"M106 P{(int)fan} S{pwm}");
    }

    /// <summary>
    /// Switches one light. The timing fields only matter for flashing, but the printer expects them, so they are sent
    /// with the values Bambu Studio sends.
    /// </summary>
    public static BambuCommand SetLed(string node, bool on) =>
        Build("system", "ledctrl", b =>
        {
            b["led_node"] = node;
            b["led_mode"] = on ? "on" : "off";
            b["led_on_time"] = 500;
            b["led_off_time"] = 500;
            b["loop_times"] = 1;
            b["interval_time"] = 1000;
        }) with
        { RequiresReply = true };

    /// <param name="celsius">The target; 0 turns the nozzle off.</param>
    /// <param name="extruder">The printer's number for the extruder; null on a printer with one.</param>
    public static BambuCommand SetNozzleTemperature(int celsius, int? extruder)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(celsius);
        return extruder is { } index
            ? Build("print", "set_nozzle_temp", b =>
            {
                b["extruder_index"] = index;
                b["target_temp"] = celsius;
            }) with { RequiresReply = true }
            : GcodeLines([$"M104 S{celsius}"]);
    }

    /// <param name="distanceMm">The length of filament; negative to retract.</param>
    /// <param name="extruder">The printer's number for the extruder; 0 on a printer with one.</param>
    public static BambuCommand Extrude(int distanceMm, int extruder) =>
        Build("print", "set_extrusion_length", b =>
        {
            b["extruder_index"] = extruder;
            b["length"] = distanceMm;
        }) with
        { RequiresReply = true };

    public static BambuCommand SetPrintSpeed(PrintSpeed speed) =>
        Build("print", "print_speed", b =>
            b["param"] = ((int)speed).ToString(CultureInfo.InvariantCulture));

    public static BambuCommand Stop() => Build("print", "stop");

    // ───────────────────────── Status / info ─────────────────────────
    // ───────────────────────── Print control ─────────────────────────
    // ───────────────────────── Lights ─────────────────────────
    // ───────────────────────── AMS / filament ─────────────────────────
    public static BambuCommand UnloadFilament() => Build("print", "unload_filament");

    private static BambuCommand Build(string category, string command, Action<JsonObject>? configure = null)
    {
        var sequenceId = NextSequenceId();
        var body = new JsonObject
        {
            ["sequence_id"] = sequenceId,
            ["command"] = command,
        };
        configure?.Invoke(body);

        return new BambuCommand(command, sequenceId, new JsonObject { [category] = body }.ToJsonString(JsonOptions));
    }

    private static string NextSequenceId() =>
        Interlocked.Increment(ref _sequence).ToString(CultureInfo.InvariantCulture);
}
