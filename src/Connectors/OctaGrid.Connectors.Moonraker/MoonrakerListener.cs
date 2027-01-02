using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;
using StreamJsonRpc;

namespace OctaGrid.Connectors.Moonraker;

public class MoonrakerListener
{
    private readonly IConsoleSink? _console;
    private readonly Guid _printerId;
    private readonly ILogger<MoonrakerListener> _logger;
    private readonly PrinterTelemetry _printerTelemetry;
    private readonly ITelemetrySink _telemetry;
    private readonly Action<string>? _fileChanged;
    private readonly Action? _klippyReady;
    private readonly Action? _klippyStopped;

    // Status notifications and file metadata answers arrive on different threads.
    private readonly Lock _gate = new();
    private volatile KlipperSensors _layout = KlipperSensors.Default;
    private Dictionary<string, Heater> _heaters = Heaters(KlipperSensors.Default);
    private string? _activeExtruder;
    private LayerMetadata _fileLayers;
    private double? _slicerEstimateSeconds;
    private double? _printDurationSeconds;
    private bool _infoReportsLayers;
    private bool _closed;
    private double? _z;
    private string? _printMessage;
    private string? _printState;
    private string? _webhooksMessage;
    private string? _webhooksState;

    /// <param name="fileChanged">
    /// Called with the new file name when the printer reports another print file, so the caller can ask for its metadata
    /// and pass it to <see cref="OnFileMetadata" />. Called on the notification thread; it must not block.
    /// </param>
    /// <param name="klippyReady">
    /// Called when Klipper is ready after a start or restart, so the caller can find its sensors again and subscribe to
    /// them. Called on the notification thread; it must not block.
    /// </param>
    /// <param name="klippyStopped">Invalidates executable macros on shutdown or disconnect.</param>
    public MoonrakerListener(
        Guid printerId,
        ITelemetrySink telemetry,
        ILogger<MoonrakerListener>? logger = null,
        IConsoleSink? console = null,
        Action<string>? fileChanged = null,
        Action? klippyReady = null,
        Action? klippyStopped = null)
    {
        _printerId = printerId;
        _telemetry = telemetry;
        _console = console;
        _fileChanged = fileChanged;
        _klippyReady = klippyReady;
        _klippyStopped = klippyStopped;
        _logger = logger ?? NullLogger<MoonrakerListener>.Instance;
        _printerTelemetry = new PrinterTelemetry(_printerId);
    }

    // The file/thumbnail flow (MoonrakerFileClient) asks for this instead of duplicating the
    // print_stats tracking that already happens below.
    public string? CurrentFileName => _printerTelemetry.PrintStatus.FileName;

    /// <summary>
    /// Sends nothing from now on. The connection ended, and an answer that is still on its way would otherwise put the
    /// printer's last state back after it was reported offline.
    /// </summary>
    internal void Close()
    {
        lock (_gate)
        {
            _closed = true;
        }
    }

    // Called with the gate held.
    private void Send()
    {
        if (!_closed)
        {
            _telemetry.Send(Snapshot());
        }
    }

    /// <summary>
    /// Reports the sensors in <paramref name="sensors" /> from now on. Their values come with the next status, so
    /// nothing is sent until then.
    /// </summary>
    internal void UseSensors(KlipperSensors sensors)
    {
        lock (_gate)
        {
            _layout = sensors;
            _heaters = Heaters(sensors);
        }
    }

    /// <summary>The Klipper object reported as the sensor with this id, or null.</summary>
    // Without the gate: the agent holds a lock here that sending telemetry, which holds the gate, waits for.
    internal KlipperSensor? FindSensor(string id) => _layout.Sensors.FirstOrDefault(s => s.Id == id);

    private static Dictionary<string, Heater> Heaters(KlipperSensors sensors) =>
        sensors.Sensors.ToDictionary(s => s.ObjectName, s => new Heater(s), StringComparer.Ordinal);

    /// <summary>
    /// Folds server.files.metadata's estimated time and layer details into telemetry. Called by MoonrakerClient after a
    /// metadata query, so the file client itself stays free of telemetry concerns.
    /// </summary>
    public void OnFileMetadata(string fileName, double? estimatedTimeSeconds, LayerMetadata layers = default)
    {
        lock (_gate)
        {
            OnFileMetadataLocked(fileName, estimatedTimeSeconds, layers);
        }
    }

    private void OnFileMetadataLocked(string fileName, double? estimatedTimeSeconds, LayerMetadata layers)
    {
        // The answer can arrive after the next print started; it describes another file then.
        if (fileName != CurrentFileName)
        {
            return;
        }

        _slicerEstimateSeconds = estimatedTimeSeconds is > 0 ? estimatedTimeSeconds : null;
        _fileLayers = layers;
        var changed = ApplyFallbackLayers();
        changed |= ApplyRemainingTime();

        if (changed)
        {
            Send();
        }
    }

    // Klipper reports only elapsed time. The slicer's estimate is right before the job starts but drifts (speed
    // factor, pauses, a slow first layer); the pace so far (elapsed / progress) is noisy at the start and good near the
    // end. So the time left blends the two, weighting the pace by the progress, and uses whichever exists alone.
    private bool ApplyRemainingTime()
    {
        var p = _printerTelemetry.PrintStatus;
        TimeSpan? remaining = null;

        if (IsJobRunning() && _printDurationSeconds is { } elapsed)
        {
            var progress = Math.Clamp(p.Progress ?? 0, 0, 1);
            double? bySlicer = _slicerEstimateSeconds is { } estimate ? Math.Max(0, estimate - elapsed) : null;
            double? byPace = progress > 0 ? elapsed / progress - elapsed : null;

            var seconds = (bySlicer, byPace) switch
            {
                ({ } slicer, { } pace) => (1 - progress) * slicer + progress * pace,
                ({ } slicer, null) => slicer,
                (null, { } pace) => pace,
                _ => (double?)null,
            };

            remaining = seconds is { } s && MoonrakerJson.FitsTimeSpan(s) ? TimeSpan.FromSeconds(Math.Round(s)) : null;
        }

        if (p.RemainingTime == remaining)
        {
            return false;
        }

        p.RemainingTime = remaining;
        return true;
    }

    private bool IsJobRunning() =>
        string.Equals(_printState, "printing", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(_printState, "paused", StringComparison.OrdinalIgnoreCase);

    private bool ApplyFallbackLayers()
    {
        var p = _printerTelemetry.PrintStatus;
        if (_infoReportsLayers)
        {
            return false;
        }

        var total = _fileLayers.LayerCount is > 0
            ? _fileLayers.LayerCount
            : _fileLayers is { ObjectHeight: > 0, LayerHeight: > 0 }
                ? (int)Math.Round((_fileLayers.ObjectHeight.Value - (_fileLayers.FirstLayerHeight ?? _fileLayers.LayerHeight.Value))
                                  / _fileLayers.LayerHeight.Value) + 1
                : null;

        int? current = null;
        if (total is { } count)
        {
            if (string.Equals(_printState, "complete", StringComparison.OrdinalIgnoreCase))
            {
                current = count;
            }
            else if (_z is > 0 && _fileLayers.LayerHeight is > 0 && IsJobRunning())
            {
                var first = _fileLayers.FirstLayerHeight ?? _fileLayers.LayerHeight.Value;
                current = Math.Clamp((int)Math.Round((_z.Value - first) / _fileLayers.LayerHeight.Value) + 1, 1, count);
            }
        }

        if (p.LayersCount == total && p.CurrentLayer == current)
        {
            return false;
        }

        p.LayersCount = total;
        p.CurrentLayer = current;
        return true;
    }

    [JsonRpcMethod("notify_gcode_response")]
    public void OnGcodeResponse(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.String)
        {
            return;
        }

        // The G-code console (every "ok" and temperature echo) is a log, not printer state, so it goes to the console
        // and never into telemetry. The host cleans it up and rate limits it.
        if (payload.GetString() is { } text)
        {
            _console?.WriteLine(text);
        }
    }

    [JsonRpcMethod("notify_klippy_disconnected")]
    public void OnKlippyDisconnected()
    {
        _klippyStopped?.Invoke();
        _logger.LogWarning("Klippy disconnected from Moonraker on printer {PrinterId}", _printerId);
    }

    [JsonRpcMethod("notify_klippy_ready")]
    public void OnKlippyReady()
    {
        _logger.LogInformation("Klippy is ready on Moonraker printer {PrinterId}", _printerId);

        try
        {
            _klippyReady?.Invoke();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to subscribe again to Moonraker printer {PrinterId} after Klippy became ready", _printerId);
        }
    }

    [JsonRpcMethod("notify_klippy_shutdown")]
    public void OnKlippyShutdown()
    {
        _klippyStopped?.Invoke();
        _logger.LogWarning("Klippy has entered shutdown state on Moonraker printer {PrinterId}", _printerId);
    }

    [JsonRpcMethod("notify_proc_stat_update")]
    public void OnProcStatusUpdate(JsonElement status)
    {
    }

    /// <summary>A change reported by Moonraker. Sent on only when something is different from what was last sent.</summary>
    [JsonRpcMethod("notify_status_update")]
    public void OnStatusUpdate(JsonElement payload, double eventTime)
    {
        string? newFile;
        lock (_gate)
        {
            if (TryApply(payload, out var changed, out newFile) && changed)
            {
                Send();
            }
        }

        NotifyFileChanged(newFile);
    }

    /// <summary>
    /// The full status Moonraker answered a subscribe or query with. Always sent on, even when nothing changed: the
    /// caller asked for the state, so a client that has not seen it yet must get it.
    /// </summary>
    public void OnStatusQueried(JsonElement payload)
    {
        string? newFile;
        lock (_gate)
        {
            if (TryApply(payload, out _, out newFile))
            {
                Send();
            }
        }

        NotifyFileChanged(newFile);
    }

    // Outside the lock: the callback starts a query whose answer comes back through OnFileMetadata.
    private void NotifyFileChanged(string? fileName)
    {
        if (string.IsNullOrEmpty(fileName))
        {
            return;
        }

        try
        {
            _fileChanged?.Invoke(fileName);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to request metadata for file '{FileName}' on Moonraker printer {PrinterId}", fileName, _printerId);
        }
    }

    // Returns false when the payload is not a status object at all.
    private bool TryApply(JsonElement payload, out bool changed, out string? newFile)
    {
        changed = false;
        newFile = null;
        var status = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("status", out var inner) ? inner : payload;
        if (status.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var t = _printerTelemetry;
        var stateChanged = false;
        var reasonsReported = false;

        if (status.TryGetProperty("webhooks", out var webhooks))
        {
            stateChanged |= webhooks.Update("state", _webhooksState, v => _webhooksState = v);
            webhooks.Update("state_message", _webhooksMessage, v => _webhooksMessage = v);
            reasonsReported = true;
        }

        foreach (var (objectName, heater) in _heaters)
        {
            if (status.TryGetProperty(objectName, out var reported))
            {
                changed |= heater.Apply(reported);
            }
        }

        if (status.TryGetProperty("toolhead", out var toolhead))
        {
            changed |= toolhead.Update("extruder", _activeExtruder, v => _activeExtruder = v);
        }

        if (status.TryGetProperty("display_status", out var display))
        {
            changed |= display.Update("progress", t.PrintStatus.Progress, v => t.PrintStatus.Progress = v, digits: 3);
        }

        if (status.TryGetProperty("print_stats", out var print))
        {
            if (print.Update("filename", t.PrintStatus.FileName, v => t.PrintStatus.FileName = v))
            {
                changed = true;
                _fileLayers = default;
                _slicerEstimateSeconds = null;
                newFile = t.PrintStatus.FileName;
            }

            if (print.TryGetDouble("print_duration", out var printDuration))
            {
                _printDurationSeconds = printDuration;
            }

            changed |= print.Update("print_duration", t.PrintStatus.PrintDuration, v => t.PrintStatus.PrintDuration = v);
            changed |= print.Update("total_duration", t.PrintStatus.TotalDuration, v => t.PrintStatus.TotalDuration = v);
            changed |= print.Update("filament_used", t.PrintStatus.FilamentUsedMm, v => t.PrintStatus.FilamentUsedMm = v, digits: 0);
            stateChanged |= print.Update("state", _printState, v => _printState = v);

            // Klipper clears it with an empty string, but a null must not leave an old reason behind.
            if (print.TryGetProperty("message", out var message))
            {
                _printMessage = message.ValueKind == JsonValueKind.String ? message.GetString() : null;
            }

            reasonsReported = true;

            if (print.TryGetProperty("info", out var info))
            {
                changed |= info.Update("total_layer", t.PrintStatus.LayersCount, v => t.PrintStatus.LayersCount = v);
                changed |= info.Update("current_layer", t.PrintStatus.CurrentLayer, v => t.PrintStatus.CurrentLayer = v);
                _infoReportsLayers = info.TryGetDouble("total_layer", out var infoTotal) && infoTotal > 0;
            }
        }

        if (status.TryGetProperty("gcode_move", out var move) &&
            move.TryGetProperty("gcode_position", out var position) &&
            position.ValueKind == JsonValueKind.Array && position.GetArrayLength() > 2 &&
            position[2].ValueKind == JsonValueKind.Number)
        {
            _z = position[2].GetDouble();
        }

        changed |= ApplyFallbackLayers();
        changed |= ApplyRemainingTime();

        // Both objects feed the conditions, so they are worked out once after both were read, and only when one of them
        // was part of this update: most updates carry temperatures only.
        if (reasonsReported)
        {
            var conditions = ToConditions(_webhooksState, _webhooksMessage, _printState, _printMessage);
            if (!conditions.SequenceEqual(t.Conditions))
            {
                t.Conditions = conditions;
                changed = true;
            }
        }

        if (stateChanged)
        {
            // Named: both are plain strings, so a swapped call would compile and silently misreport.
            var printerState = MoonrakerJson.ToPrinterState(printStatsState: _printState, klippyState: _webhooksState);
            if (t.State != printerState)
            {
                _logger.LogInformation("Moonraker printer {PrinterId} state changed: {OldState} -> {NewState}", _printerId, t.State, printerState);
                t.State = printerState;
                changed = true;
            }
        }

        return true;
    }

    // Two separate reasons. webhooks.state_message explains Klipper itself; Klippy reports "Printer is ready" while healthy,
    // so only a not-ready state with a message is something the user has to act on. print_stats.message explains a
    // print that failed (state "error") while Klipper is fine, for example "Must home axis first".
    private static List<PrinterCondition> ToConditions(
        string? klippyState, string? klippyMessage, string? printState, string? printMessage)
    {
        List<PrinterCondition> conditions = [];

        if (!string.IsNullOrWhiteSpace(klippyMessage) && !string.Equals(klippyState, "ready", StringComparison.OrdinalIgnoreCase))
        {
            var severity = string.Equals(klippyState, "startup", StringComparison.OrdinalIgnoreCase)
                ? PrinterSeverity.Warning
                : PrinterSeverity.Error;
            conditions.Add(new PrinterCondition("klippy.state", severity, klippyMessage.Trim()));
        }

        if (string.Equals(printState, "error", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(printMessage))
        {
            conditions.Add(new PrinterCondition("print.failed", PrinterSeverity.Warning, printMessage.Trim()));
        }

        return conditions;
    }

    // Subscribers get a copy: this listener keeps updating its own instance from another thread.
    private PrinterTelemetry Snapshot() =>
        _printerTelemetry with
        {
            PrintStatus = _printerTelemetry.PrintStatus with { },
            Tools = [.. _layout.Tools.Select(t => new PrinterTool(t.ObjectName, t.Index)
            {
                IsActive = t.ObjectName == _activeExtruder,
                NozzleDiameter = t.NozzleDiameter,
            })],
            Temperatures = [.. _layout.Sensors
                .Select(s => _heaters[s.ObjectName])
                .Where(h => h.Reported)
                .Select(h => h.ToSensor())]
        };

    // A Klipper object with a temperature. It is part of the snapshot once Klipper reported it, even before it has a value.
    private sealed class Heater
    {
        private readonly KlipperSensor _sensor;
        private double? _current;
        private double? _target;

        public Heater(KlipperSensor sensor)
        {
            _sensor = sensor;
        }

        public bool Reported { get; private set; }

        public bool Apply(JsonElement reported)
        {
            var changed = !Reported;
            Reported = true;
            changed |= Update(reported, "temperature", ref _current);
            changed |= Update(reported, "target", ref _target);
            return changed;
        }

        public TemperatureSensor ToSensor() =>
            new(_sensor.Id, _sensor.Role, _current) { Name = _sensor.Name, Target = _target, MaxTarget = _sensor.MaxTarget, MinExtrudeTemperature = _sensor.MinExtrude, ToolId = _sensor.ToolId };

        // A driver reports null while its motor is off, so null clears the value; a missing field leaves it as it was.
        private static bool Update(JsonElement reported, string name, ref double? value)
        {
            if (reported.ValueKind != JsonValueKind.Object || !reported.TryGetProperty(name, out var field))
            {
                return false;
            }

            double? next = field.ValueKind == JsonValueKind.Number && field.TryGetDouble(out var number) && double.IsFinite(number)
                ? Math.Round(number, 1)
                : null;
            if (next == value)
            {
                return false;
            }

            value = next;
            return true;
        }
    }
}

/// <summary>What a G-code file's metadata says about its layers. Any value can be missing.</summary>
public readonly record struct LayerMetadata(int? LayerCount = null, double? LayerHeight = null, double? FirstLayerHeight = null, double? ObjectHeight = null);
