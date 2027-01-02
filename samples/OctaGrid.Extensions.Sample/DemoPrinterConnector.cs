using System.Globalization;
using Microsoft.Extensions.Logging;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Extensions.Sample;

/// <summary>
/// A sample connector for trying the extension system. It needs no printer: every printer you add with it is
/// simulated. It heats up, "prints" a file, can be paused, resumed and stopped, keeps a few fake files and offers
/// three actions: a light to switch, a greeting and a fan speed to set. Its axes can be homed and moved, its heaters
/// set, its filament extruded and retracted, and the filament in its slots changed. It is also a small, complete example
/// of what a connector looks like.
/// <para>
/// It shows how a connector reports problems: near the end of a print it publishes a "filament is running low"
/// condition, and leaves it out of later snapshots once the print is over. A connector never writes events itself.
/// The host compares snapshots and records an event when the state changes or a condition appears or goes away, so
/// the printer's history fills up without the connector keeping a log.
/// </para>
/// </summary>
public sealed class DemoPrinterConnector : IConnector
{
    /// <summary>The id from <c>octagrid-extension.json</c>; the two must be the same.</summary>
    public const string Id = "octagrid-samples.demo-printer";

    public ConnectorDescriptor Descriptor { get; } = new(
        Id,
        "Demo printer (simulated)",
        "1.1.0",
        "OctaGrid Samples",
        ConnectorCapabilities.PrintControl | ConnectorCapabilities.Files | ConnectorCapabilities.Actions
            | ConnectorCapabilities.Console | ConnectorCapabilities.ConsoleCommands
            | ConnectorCapabilities.Motion | ConnectorCapabilities.TemperatureControl | ConnectorCapabilities.Extrusion
            | ConnectorCapabilities.FilamentEditing,
        [
            new SettingField(
                DemoSession.SpeedKey, "Simulation speed", SettingFieldType.Choice,
                Required: false, DefaultValue: DemoSession.NormalSpeed,
                Help: "Fast makes a print take seconds instead of minutes.",
                Choices: [DemoSession.NormalSpeed, DemoSession.FastSpeed]),
        ])
    {
        // The host refuses any other type before the session sees it.
        FilamentTypes = ["PLA", "PETG", "ABS", "TPU"],
    };

    public IPrinterSession CreateSession(PrinterProfile profile, IConnectorContext context) =>
        new DemoSession(profile, context);
}

/// <summary>The simulated printer behind <see cref="DemoPrinterConnector"/>.</summary>
public sealed class DemoSession : IPrinterSession, IPrintControl, IFileStorage, IPrinterActions, IConsoleOutput, IConsoleInput,
    IMotionControl, ITemperatureControl, IExtrusionControl, IFilamentEditor
{
    public const string SpeedKey = "speed";
    public const string NormalSpeed = "Normal";
    public const string FastSpeed = "Fast";
    public const string FanAction = "fan";
    public const string HelloAction = "hello";
    public const string LightAction = "light";

    /// <summary>The code of the condition published near the end of a print. Stays the same while the problem lasts.</summary>
    public const string FilamentLowCode = "filament.low";

    /// <summary>What the "filament is running low" condition tells the user.</summary>
    public const string FilamentLowMessage = "Filament is running low.";

    private const double Ambient = 24;
    private const double NozzleTarget = 210;
    private const double BedTarget = 60;
    private const int NozzleLimit = 300;
    private const int BedLimit = 120;
    private const int MinExtrudeTemperature = 170;

    private readonly Lock _gate = new();
    private readonly PrinterProfile _profile;
    private readonly IConnectorContext _context;
    private readonly TimeSpan _tick;
    private readonly int _heatingTicks;
    private readonly int _printingTicks;
    private readonly List<PrintMetadata> _files =
    [
        new("benchy.gcode", 1_200_000, "PLA", 0.4, 5400),
        new("calibration-cube.gcode", 300_000, "PLA", 0.4, 1200),
    ];

    private readonly Dictionary<MotionAxis, double> _positions = [];
    private readonly Dictionary<MotionAxis, double> _axisLengths = new()
    {
        [MotionAxis.X] = 220,
        [MotionAxis.Y] = 220,
        [MotionAxis.Z] = 250,
    };

    // A slot has an id only while its filament can be set, so the empty one has none. The last spool's type is not set yet.
    private readonly FilamentSlot[] _slots =
    [
        new(1, HasSpool: true) { Id = "slot1", Type = "PLA", Color = "161616", IsLoaded = true },
        new(2, HasSpool: true) { Id = "slot2", Type = "PETG", Color = "F4C430" },
        new(3, HasSpool: false),
        new(4, HasSpool: true) { Id = "slot4" },
    ];

    private IConsoleSink? _console;
    private ITelemetrySink? _sink;
    private UniversalPrinterState _state = UniversalPrinterState.Idle;
    private bool _lightOn;
    private string? _fileName;
    private int _ticksInState;
    private int _printTicks;
    private double _nozzle = Ambient;
    private double _nozzleTarget;
    private double _bed = Ambient;
    private double _bedTarget;

    public DemoSession(PrinterProfile profile, IConnectorContext context)
    {
        _profile = profile;
        _context = context;

        var fast = string.Equals(profile.Get(SpeedKey), FastSpeed, StringComparison.OrdinalIgnoreCase);
        _tick = fast ? TimeSpan.FromMilliseconds(50) : TimeSpan.FromSeconds(1);
        _heatingTicks = 10;
        _printingTicks = fast ? 40 : 120;
    }

    /// <summary>The host calls this once, before <see cref="RunAsync"/>. Everything written to the sink shows in the printer's console.</summary>
    public void SetConsoleSink(IConsoleSink sink) => _console = sink;

    public async Task RunAsync(ITelemetrySink telemetry, CancellationToken cancellationToken)
    {
        _sink = telemetry;
        _context.Logger.LogInformation("Demo printer {PrinterId} started", _profile.PrinterId);
        _console?.WriteLine("// Demo printer ready");

        using var timer = new PeriodicTimer(_tick);
        Publish();
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                Advance();
                Publish();
            }
        }
        catch (OperationCanceledException)
        {
            // The host stopped the session.
        }
    }

    public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken cancellationToken) =>
        Task.FromResult(ConnectionTestResult.Ok());

    // ---- Print control ----

    public Task StartPrintAsync(string fileName, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_state is UniversalPrinterState.Preparing or UniversalPrinterState.Printing or UniversalPrinterState.Paused)
            {
                throw new InvalidOperationException("The printer is already printing.");
            }

            _fileName = fileName;
            _printTicks = 0;
            Enter(UniversalPrinterState.Preparing);
        }

        Publish();
        return Task.CompletedTask;
    }

    public Task PausePrintAsync(CancellationToken cancellationToken)
    {
        Change(UniversalPrinterState.Printing, UniversalPrinterState.Paused);
        return Task.CompletedTask;
    }

    public Task ResumePrintAsync(CancellationToken cancellationToken)
    {
        Change(UniversalPrinterState.Paused, UniversalPrinterState.Printing);
        return Task.CompletedTask;
    }

    public Task StopPrintAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_state is UniversalPrinterState.Preparing or UniversalPrinterState.Printing or UniversalPrinterState.Paused)
            {
                Enter(UniversalPrinterState.Cancelled);
            }
        }

        Publish();
        return Task.CompletedTask;
    }

    // ---- Files ----

    public Task<IReadOnlyList<PrintMetadata>> ListFilesAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<PrintMetadata>>(_files.ToList());
        }
    }

    public async Task UploadFileAsync(Stream content, string fileName, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);

        lock (_gate)
        {
            _files.RemoveAll(f => f.FileName == fileName);
            _files.Add(new PrintMetadata(fileName, (int)buffer.Length, "PLA", 0.4, 600));
        }
    }

    public Task DeleteFileAsync(string fileName, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _files.RemoveAll(f => f.FileName == fileName);
        }

        return Task.CompletedTask;
    }

    // ---- Console commands ----

    /// <summary>
    /// Answers a few commands the way a real printer does, and refuses the rest: a printer that does not know a command
    /// rejects it, and the host shows that reason to the user.
    /// </summary>
    public Task SendCommandAsync(string command, CancellationToken cancellationToken)
    {
        var name = command.Split(' ', 2)[0].ToUpperInvariant();
        switch (name)
        {
            case "M105":
                lock (_gate)
                {
                    _console?.WriteLine($"ok T:{_nozzle:F1} /{_nozzleTarget:F1} B:{_bed:F1} /{_bedTarget:F1}");
                }

                break;

            case "M115":
                _console?.WriteLine("FIRMWARE_NAME:Demo printer 1.0 (simulated)\nok");
                break;

            case "G28":
                return HomeAsync(cancellationToken);

            case "G1" or "M117":
                _console?.WriteLine("ok");
                break;

            default:
                throw new ValidationException("command", $"Unknown command \"{name}\". Try M105, M115 or G28.");
        }

        return Task.CompletedTask;
    }

    // ---- Motion, temperatures, extrusion and filament ----
    //
    // The host has checked the printer's state and the values against its shared rules. What is left is what only the
    // printer knows. The host may hold a lock during these calls that it also takes for telemetry, so they only change the
    // state, and the next regular report shows it.

    public Task HomeAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            foreach (var axis in _axisLengths.Keys)
            {
                _positions[axis] = 0;
            }
        }

        _console?.WriteLine("// Homed\nok");
        return Task.CompletedTask;
    }

    public Task MoveAsync(MotionAxis axis, double distanceMm, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (!_positions.TryGetValue(axis, out var position))
            {
                throw new ValidationException("axis", "Home the printer first.");
            }

            // Steps of 0.1 mm do not add up exactly.
            position = Math.Round(position + distanceMm, 1);
            if (position < 0 || position > _axisLengths[axis])
            {
                throw new ValidationException("distanceMm", $"{axis} can only move between 0 and {_axisLengths[axis]} mm.");
            }

            _positions[axis] = position;
            _console?.WriteLine(string.Create(CultureInfo.InvariantCulture, $"// {axis} at {position:0.0} mm\nok"));
        }

        return Task.CompletedTask;
    }

    /// <summary>Returns once the target is set. The heater gets there during the following ticks.</summary>
    public Task SetTemperatureAsync(string sensorId, int celsius, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            switch (sensorId)
            {
                case TemperatureSensorIds.Nozzle when TemperatureRules.IsAllowed(celsius, NozzleLimit):
                    _nozzleTarget = celsius;
                    _console?.WriteLine($"M104 S{celsius}\nok");
                    break;
                case TemperatureSensorIds.Bed when TemperatureRules.IsAllowed(celsius, BedLimit):
                    _bedTarget = celsius;
                    _console?.WriteLine($"M140 S{celsius}\nok");
                    break;
                default:
                    throw new ValidationException("celsius", "This temperature cannot be set.");
            }
        }

        return Task.CompletedTask;
    }

    public Task ExtrudeAsync(string sensorId, int distanceMm, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (sensorId != TemperatureSensorIds.Nozzle)
            {
                throw new ActionUnavailableException("This nozzle is not active.");
            }

            // The nozzle may have cooled since the report the host checked.
            if (_nozzle < MinExtrudeTemperature)
            {
                throw new ValidationException("distanceMm", $"Heat the nozzle to at least {MinExtrudeTemperature} °C first.");
            }
        }

        _console?.WriteLine(distanceMm > 0 ? $"// Extruded {distanceMm} mm\nok" : $"// Retracted {-distanceMm} mm\nok");
        return Task.CompletedTask;
    }

    public Task EditFilamentAsync(FilamentEdit edit, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            var index = Array.FindIndex(_slots, s => s.Id == edit.SlotId);
            if (index < 0)
            {
                throw new ValidationException("slotId", "The filament in this slot cannot be changed.");
            }

            var slot = _slots[index];
            if (!edit.IsFor(slot.Type, slot.Color))
            {
                throw new ConflictException();
            }

            _slots[index] = slot with { Type = edit.Type ?? slot.Type, Color = edit.Color };
            _console?.WriteLine($"// Slot {slot.Number}: {_slots[index].Type} #{edit.Color}\nok");
        }

        return Task.CompletedTask;
    }

    // ---- Actions ----

    public event EventHandler? ActionsChanged;

    public Task<IReadOnlyList<PrinterActionDescriptor>> GetActionsAsync(CancellationToken cancellationToken)
    {
        bool lightOn;
        lock (_gate)
        {
            lightOn = _lightOn;
        }

        IReadOnlyList<PrinterActionDescriptor> actions =
        [
            // A light does no harm, so it can be switched whatever the printer is doing.
            new(LightAction, "Light", PrinterActionKind.Toggle, PrinterActionDanger.Low, Enum.GetValues<UniversalPrinterState>())
            {
                Icon = PrinterActionIcons.Light,
                IsOn = lightOn,
            },
            new(HelloAction, "Say hello", PrinterActionKind.Button, PrinterActionDanger.Low, [UniversalPrinterState.Idle])
            {
                Description = "Writes a greeting to the console, to show that actions work.",
                Icon = "hand-wave",
            },

            // A value sent to a printer is bounded: the host refuses a speed outside 0 to 100 before this sees it.
            new(FanAction, "Set fan", PrinterActionKind.Button, PrinterActionDanger.Low, Enum.GetValues<UniversalPrinterState>())
            {
                Description = "Sets the part cooling fan's speed.",
                Icon = "weather-snowflake",
                Parameters = [new SettingField("speed", "Speed (%)", SettingFieldType.Number, DefaultValue: "50") { Minimum = 0, Maximum = 100 }],
            },
        ];
        return Task.FromResult(actions);
    }

    /// <summary>The host has checked the run against <see cref="GetActionsAsync"/>, so only the action itself is left to do.</summary>
    public Task RunActionAsync(PrinterActionRun run, CancellationToken cancellationToken)
    {
        switch (run.ActionId)
        {
            case LightAction:
                lock (_gate)
                {
                    _lightOn = run.On == true;
                }

                _console?.WriteLine(_lightOn ? "// Light on" : "// Light off");
                ActionsChanged?.Invoke(this, EventArgs.Empty);
                break;
            case HelloAction:
                _console?.WriteLine("Hello from the sample extension!");
                break;
            case FanAction:
                var speed = run.Arguments.TryGetValue("speed", out var value) ? value : "50";
                _console?.WriteLine($"// Fan at {speed}%");
                break;
            default:
                throw new ValidationException("actionId", $"Unknown action \"{run.ActionId}\".");
        }

        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    // ---- Simulation ----

    private void Change(UniversalPrinterState from, UniversalPrinterState to)
    {
        lock (_gate)
        {
            if (_state != from)
            {
                return;
            }

            Enter(to);
        }

        Publish();
    }

    // Callers hold the lock.
    private void Enter(UniversalPrinterState state)
    {
        _state = state;
        _ticksInState = 0;

        // Targets the user set by hand stay until a print starts or ends.
        if (state is UniversalPrinterState.Preparing)
        {
            (_nozzleTarget, _bedTarget) = (NozzleTarget, BedTarget);
        }
        else if (state is UniversalPrinterState.Completed or UniversalPrinterState.Cancelled)
        {
            (_nozzleTarget, _bedTarget) = (0, 0);
        }

        // A real printer answers G-code with lines like these; the host cleans them up and keeps them for the console.
        _console?.WriteLine(state switch
        {
            UniversalPrinterState.Preparing => $"// Heating up for {_fileName}\nM104 S{NozzleTarget}\nM140 S{BedTarget}\nok",
            UniversalPrinterState.Printing => "// Printing\nok",
            UniversalPrinterState.Completed => "// Print finished\nok",
            UniversalPrinterState.Cancelled => "// Print cancelled\nM104 S0\nM140 S0\nok",
            UniversalPrinterState.Paused => "// Print paused\nok",
            _ => "ok",
        });
    }

    private void Advance()
    {
        lock (_gate)
        {
            _ticksInState++;
            _nozzle = Approach(_nozzle, Math.Max(_nozzleTarget, Ambient), (NozzleTarget - Ambient) / _heatingTicks);
            _bed = Approach(_bed, Math.Max(_bedTarget, Ambient), (BedTarget - Ambient) / _heatingTicks);

            // Like a printer that reports its temperatures every few seconds while it is busy.
            if (_state is not UniversalPrinterState.Idle && _ticksInState % 5 == 0)
            {
                _console?.WriteLine($"T:{_nozzle:F1} /{_nozzleTarget:F1} B:{_bed:F1} /{_bedTarget:F1}");
            }

            switch (_state)
            {
                case UniversalPrinterState.Preparing:
                    if (_ticksInState >= _heatingTicks)
                    {
                        Enter(UniversalPrinterState.Printing);
                    }

                    break;

                case UniversalPrinterState.Printing:
                    _printTicks++;
                    if (_printTicks >= _printingTicks)
                    {
                        Enter(UniversalPrinterState.Completed);
                    }

                    break;

                case UniversalPrinterState.Completed:
                case UniversalPrinterState.Cancelled:
                    // Show the result for a moment before going back to idle.
                    if (_ticksInState >= 5)
                    {
                        _fileName = null;
                        Enter(UniversalPrinterState.Idle);
                    }

                    break;
            }
        }
    }

    private static double Approach(double value, double target, double step) =>
        value < target ? Math.Min(target, value + step) : Math.Max(target, value - step);

    private void Publish()
    {
        PrinterTelemetry telemetry;
        lock (_gate)
        {
            var elapsed = TimeSpan.FromTicks(_tick.Ticks * _printTicks);
            var total = TimeSpan.FromTicks(_tick.Ticks * _printingTicks);

            // The last quarter of a print runs short of filament. The condition is part of every snapshot while it
            // is true and simply missing afterwards; nothing has to be "cleared".
            var filamentLow = _state is UniversalPrinterState.Printing or UniversalPrinterState.Paused
                && _printTicks * 4 >= _printingTicks * 3;

            telemetry = new PrinterTelemetry(_profile.PrinterId)
            {
                State = _state,
                Conditions = filamentLow
                    ? [new PrinterCondition(FilamentLowCode, PrinterSeverity.Warning, FilamentLowMessage)]
                    : [],
                Temperatures =
                [
                    new TemperatureSensor(TemperatureSensorIds.Nozzle, TemperatureRole.Nozzle, Math.Round(_nozzle, 1))
                    {
                        Target = _nozzleTarget,
                        MaxTarget = NozzleLimit,
                        MinExtrudeTemperature = MinExtrudeTemperature,
                    },
                    new TemperatureSensor(TemperatureSensorIds.Bed, TemperatureRole.Bed, Math.Round(_bed, 1))
                    {
                        Target = _bedTarget,
                        MaxTarget = BedLimit,
                    }
                ],

                // A copy: the report must not change when a slot does.
                FilamentUnits = [new FilamentUnit("Demo feeder", [.. _slots])],
                PrintStatus = new PrintStatus
                {
                    FileName = _fileName,
                    Progress = _printingTicks == 0 ? 0 : (double)_printTicks / _printingTicks,
                    PrintDuration = elapsed,
                    TotalDuration = total,
                },
            };
        }

        _sink?.Send(telemetry);
    }
}
