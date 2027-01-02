using System.Globalization;
using System.Text.Json;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Connectors.BambuLab;

/// <summary>
/// Folds Bambu "report" messages into one running <see cref="PrinterTelemetry"/>. Kept apart from
/// MqttClient so that class stays about the connection lifecycle only (the same split as
/// MoonrakerClient / MoonrakerListener).
/// <para>
/// A full report arrives in answer to "pushall"; after that the printer only sends the fields that
/// changed, so every field here is optional and absent ones keep their previous value.
/// </para>
/// </summary>
internal sealed class BambuReportMapper
{
    // The threshold Bambu Studio applies before it moves filament by hand.
    private const int MinExtrudeTemperature = 170;

    private readonly BambuAmsTracker _ams = new();
    private readonly BambuExtruders _extruders = new();
    private readonly Heater _bed = new(TemperatureSensorIds.Bed, TemperatureRole.Bed, "bed_temper", "bed_target_temper");
    private readonly Heater _nozzle = new(TemperatureSensorIds.Nozzle, TemperatureRole.Nozzle, "nozzle_temper", "nozzle_target_temper");
    private readonly BambuConditions _conditions = new();
    private readonly PrinterTelemetry _telemetry;
    private int _amsStatus;
    private bool _cancelled;

    private IReadOnlyList<FilamentUnit> _filamentUnits = [];
    private string? _gcodeFile;
    private string? _gcodeState;
    private bool _hasExtrusionCommand;
    private bool _isChangingFilament;
    private bool _keepsCalibrations;
    private int? _layer;
    private string? _nozzleDiameter;
    private int? _remainingMinutes;
    private bool _reported;
    private string? _subtaskName;
    private int? _totalLayers;

    public BambuReportMapper(Guid printerId)
    {
        _telemetry = new PrinterTelemetry(printerId);
    }

    /// <summary>The error the printer holds, as its report's print_error: 0 when none.</summary>
    public long PrintError => _conditions.PrintError;

    /// <summary>Whether a report said what the printer does; until then the state is Connecting.</summary>
    public bool IsStateKnown => _gcodeState is not null;

    /// <summary>The report's <c>home_flag</c> bits; null until a report includes it.</summary>
    public long? HomeFlag { get; private set; }

    /// <summary>
    /// Whether <c>home_flag</c> reports the axis as homed. Bits 0 to 2 are X, Y and Z, as Bambu Studio reads them. Unlike
    /// Studio, which takes 0 for homed, a flag that is 0 or missing counts as not homed, so that no axis is moved from an
    /// unknown position.
    /// </summary>
    public static bool IsHomed(long? homeFlag, MotionAxis axis) => homeFlag is { } flag && (flag & (1L << (int)axis)) != 0;

    /// <summary>
    /// Whether the printer takes <c>set_bed_temp</c>: bit 39 of the report's <c>fun</c>, as Bambu Studio reads it. Others
    /// take G-code.
    /// </summary>
    public bool HasBedCommand { get; private set; }

    /// <summary>The slots whose filament can be set, by <see cref="FilamentSlot.Id"/>.</summary>
    public IReadOnlyDictionary<string, BambuSlot> EditableSlots => _ams.Editable();

    /// <summary>
    /// The nozzle's diameter as the printer writes it. Null on a printer that does not keep calibrations by filament
    /// (<c>cali_version</c>), and until known.
    /// </summary>
    public string? CalibrationDiameter => _keepsCalibrations ? _nozzleDiameter : null;

    /// <summary>The printer's model, which limits its temperatures; null until known.</summary>
    public string? ProductName { get; set; }

    /// <summary>The report's <c>sdcard</c> flag; null until a report includes it.</summary>
    public bool? HasSdCard { get; private set; }

    /// <summary>
    /// The report's <c>gcode_file</c>: on some models the job's .3mf on the card, on others a path inside the printer
    /// such as <c>/data/Metadata/plate_1.gcode</c>. Not part of the telemetry; it helps find the job's file.
    /// </summary>
    public string? JobFile => string.IsNullOrWhiteSpace(_gcodeFile) ? null : _gcodeFile;

    /// <summary>How far the printer's clock is off, as the last upload showed. Reported from the next report on.</summary>
    public TimeSpan ClockOffset
    {
        get => _conditions.ClockOffset;
        set => _conditions.ClockOffset = value;
    }

    /// <summary>The spools loaded in the AMS and on the external holder.</summary>
    public BambuLoadedFilaments LoadedFilaments => _ams.Loaded;

    /// <summary>Applies the "print" object of a report. Returns true if anything visible changed.</summary>
    public bool Apply(JsonElement print)
    {
        var t = _telemetry;
        var p = t.PrintStatus;
        var changed = _ams.Apply(print);
        var units = _ams.Units();
        if (!units.SequenceEqual(_filamentUnits))
        {
            _filamentUnits = units;
            changed = true;
        }

        if (print.TryGetProperty("sdcard", out var sdCard) && sdCard.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            HasSdCard = sdCard.GetBoolean();
        }

        // Any report proves the printer is reachable, but only gcode_state (below) says what it does, and a partial
        // report may not include it. Until one does the printer is not ready: it may be printing.
        if (!_reported)
        {
            _reported = true;
            t.State = UniversalPrinterState.Connecting;
            changed = true;
        }

        changed |= _nozzle.Apply(print);
        changed |= _extruders.Apply(print);
        changed |= _bed.Apply(print);

        if (TryGetNumber(print, "ams_status", out var amsStatus))
        {
            _amsStatus = (int)amsStatus;
        }

        // The high byte of ams_status is 1 during a change. Neither signal covers all of it: the extruder's starts
        // earlier, this one can end later. gcode_state does not tell, as it describes only the job.
        var isChangingFilament = _extruders.IsChangingFilament || ((_amsStatus >> 8) & 0xFF) == 1;
        if (_isChangingFilament != isChangingFilament)
        {
            _isChangingFilament = isChangingFilament;
            changed = true;
        }

        // mc_percent is 0..100; the telemetry contract (and the progress bar) is 0..1.
        if (TryGetNumber(print, "mc_percent", out var percent))
        {
            var progress = Math.Round(percent / 100d, 3);
            if (p.Progress != progress)
            {
                p.Progress = progress;
                changed = true;
            }
        }

        if (TryGetNumber(print, "layer_num", out var layer))
        {
            _layer = (int)layer;
        }

        if (TryGetNumber(print, "total_layer_num", out var totalLayers))
        {
            _totalLayers = (int)totalLayers;
        }

        // Bambu reports 0/0 when idle; the card shows "---" for null, which is what that means.
        var layersCount = _totalLayers is > 0 ? _totalLayers : null;
        var currentLayer = layersCount is null ? null : _layer;
        if (p.LayersCount != layersCount || p.CurrentLayer != currentLayer)
        {
            p.LayersCount = layersCount;
            p.CurrentLayer = currentLayer;
            changed = true;
        }

        if (TryGetString(print, "subtask_name", out var subtask))
        {
            _subtaskName = subtask;
        }

        if (TryGetString(print, "gcode_file", out var gcodeFile))
        {
            _gcodeFile = gcodeFile;
        }

        // subtask_name is the project name the user recognises; gcode_file is often an internal
        // path like /data/Metadata/plate_1.gcode, so it's only the fallback.
        var fileName = !string.IsNullOrWhiteSpace(_subtaskName) ? _subtaskName
            : !string.IsNullOrWhiteSpace(_gcodeFile) ? _gcodeFile
            : null;
        if (p.FileName != fileName)
        {
            p.FileName = fileName;
            changed = true;
        }

        if (TryGetNumber(print, "home_flag", out var homeFlag))
        {
            HomeFlag = (long)homeFlag & 0xFFFFFFFF;
        }

        // The answer to any client's calibration query has a nozzle_diameter too: the one that client asked about.
        if (!TryGetString(print, "command", out var command) || command == "push_status")
        {
            _keepsCalibrations |= TryGetNumber(print, "cali_version", out var calibration) && calibration >= 0;
            if (TryGetString(print, "nozzle_diameter", out var diameter))
            {
                _nozzleDiameter = diameter;
            }
        }

        if (TryGetString(print, "fun", out var functions)
            && ulong.TryParse(functions, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var bits))
        {
            HasBedCommand = (bits & (1UL << 39)) != 0;
        }

        // Bambu Studio sends set_extrusion_length only to printers that report these four fields and G-code to the others.
        // No recording of that G-code exists, so extrusion stays unavailable there.
        if (!_hasExtrusionCommand && print.TryGetProperty("cfg", out _) && print.TryGetProperty("fun", out _)
            && print.TryGetProperty("aux", out _) && print.TryGetProperty("stat", out _))
        {
            _hasExtrusionCommand = true;
            changed = true;
        }

        var stateReported = false;
        if (TryGetString(print, "gcode_state", out var gcodeState))
        {
            _gcodeState = gcodeState;
            stateReported = true;

            // A job that is no longer FAILED was not cancelled: the printer went on to the next one.
            if (!IsFailed(gcodeState))
            {
                _cancelled = false;
            }
        }

        // The printer clears print_error to 0 a moment after a cancel while the job stays FAILED, so 0 keeps what
        // the last real error said. Known limit: the flag lives only as long as this mapper, one MQTT session. A
        // session that starts after the error was cleared sees FAILED with print_error 0 and reports Failed, even
        // though the job was cancelled.
        if (TryGetNumber(print, "print_error", out var printError) && printError != 0)
        {
            _cancelled = (long)printError == BambuConditions.CancelledPrintError;
            stateReported |= _gcodeState is not null;
        }

        var printingResumed = false;
        if (stateReported)
        {
            var state = ToPrinterState(_gcodeState, _cancelled);
            if (t.State != state)
            {
                printingResumed = IsPrinting(state) && !IsPrinting(t.State);
                t.State = state;
                changed = true;
            }
        }

        _conditions.Apply(print, printingResumed);
        var conditions = _conditions.For(t.State);
        if (!conditions.SequenceEqual(t.Conditions))
        {
            t.Conditions = conditions;
            changed = true;
        }

        // mc_remaining_time is in whole minutes. The printer keeps the last job's value after it ends, so it counts only
        // while a job runs.
        if (TryGetNumber(print, "mc_remaining_time", out var remaining))
        {
            _remainingMinutes = remaining >= 0 ? (int)remaining : null;
        }

        var remainingTime = _remainingMinutes is { } minutes && IsJobRunning(t.State) ? TimeSpan.FromMinutes(minutes) : (TimeSpan?)null;
        if (p.RemainingTime != remainingTime)
        {
            p.RemainingTime = remainingTime;
            changed = true;
        }

        return changed;
    }

    /// <summary>A copy that is safe to hand to another thread while this mapper keeps updating.</summary>
    public PrinterTelemetry Snapshot()
    {
        var max = ProductName is null ? null : BambuModel.MaxTemperatures(ProductName);
        int? minExtrude = _hasExtrusionCommand && !_extruders.IsSwitching ? MinExtrudeTemperature : null;
        return _telemetry with
        {
            PrintStatus = _telemetry.PrintStatus with { },
            Spools = _ams.Loaded.ToSpools(),
            FilamentUnits = _filamentUnits,
            IsChangingFilament = _isChangingFilament,
            Tools = _extruders.HasSeveral ? _extruders.Tools() : [],
            Temperatures = _extruders.HasSeveral
                ? [.. _extruders.Sensors(max?.Nozzle, minExtrude), .. _bed.Sensors(max?.Bed)]
                : [.. _nozzle.Sensors(max?.Nozzle, minExtrude), .. _bed.Sensors(max?.Bed)]
        };
    }

    // gcode_state describes the JOB (IDLE | PREPARE | RUNNING | PAUSE | FINISH | FAILED), so — as
    // with Moonraker's print_stats — a failed job is Failed, never the printer-level Error: the
    // printer is fine and can take the next print. A stopped job is reported as FAILED too; its
    // print_error says it was cancelled.
    private static UniversalPrinterState ToPrinterState(string? gcodeState, bool cancelled) =>
        gcodeState?.ToUpperInvariant() switch
        {
            "RUNNING" => UniversalPrinterState.Printing,
            "PAUSE" => UniversalPrinterState.Paused,
            "PREPARE" or "SLICING" => UniversalPrinterState.Preparing,
            "FINISH" => UniversalPrinterState.Completed,
            "FAILED" when cancelled => UniversalPrinterState.Cancelled,
            "FAILED" => UniversalPrinterState.Failed,
            _ => UniversalPrinterState.Idle // "IDLE", or a value this version doesn't know about
        };

    private static bool IsPrinting(UniversalPrinterState state) =>
        state is UniversalPrinterState.Preparing or UniversalPrinterState.Printing;

    private static bool IsJobRunning(UniversalPrinterState state) =>
        state is UniversalPrinterState.Preparing or UniversalPrinterState.Printing or UniversalPrinterState.Paused;

    private static bool IsFailed(string? gcodeState) => string.Equals(gcodeState, "FAILED", StringComparison.OrdinalIgnoreCase);

    private static bool TryGetNumber(JsonElement element, string name, out double value)
    {
        if (element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(name, out var property)
            && property.ValueKind == JsonValueKind.Number
            && property.TryGetDouble(out value))
        {
            return true;
        }

        value = default;
        return false;
    }

    private static bool TryGetString(JsonElement element, string name, out string? value)
    {
        if (element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(name, out var property)
            && property.ValueKind == JsonValueKind.String)
        {
            value = property.GetString();
            return true;
        }

        value = null;
        return false;
    }

    private static bool Update(JsonElement element, string name, ref double? current)
    {
        if (!TryGetNumber(element, name, out var raw))
        {
            return false;
        }

        // One decimal, like the Moonraker side, so sensor jitter doesn't produce a message per tick.
        var value = Math.Round(raw, 1);
        if (current == value)
        {
            return false;
        }

        current = value;
        return true;
    }

    // A heater the report has fields for. It is part of the snapshot once a report included either field.
    private sealed class Heater
    {
        private readonly string _currentField;
        private readonly string _id;
        private readonly TemperatureRole _role;
        private readonly string _targetField;
        private double? _current;
        private bool _reported;
        private double? _target;

        public Heater(string id, TemperatureRole role, string currentField, string targetField)
        {
            _id = id;
            _role = role;
            _currentField = currentField;
            _targetField = targetField;
        }

        public bool Apply(JsonElement print)
        {
            var changed = Update(print, _currentField, ref _current);
            changed |= Update(print, _targetField, ref _target);
            _reported |= changed;
            return changed;
        }

        /// <summary>Empty until the printer reported the heater.</summary>
        public IReadOnlyList<TemperatureSensor> Sensors(int? maxTarget, int? minExtrude = null) =>
            _reported
                ? [new TemperatureSensor(_id, _role, _current) { Target = _target, MaxTarget = maxTarget, MinExtrudeTemperature = minExtrude }]
                : [];
    }
}
