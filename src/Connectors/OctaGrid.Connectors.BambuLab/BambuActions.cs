using System.Text.Json;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Connectors.BambuLab;

/// <summary>
/// The actions a Bambu printer offers, kept from its reports: the chamber light on every model that reports one.
/// Reports arrive on the MQTT thread while the host reads the actions, so every member is safe to call from any thread.
/// </summary>
internal sealed class BambuActions
{
    public const string ChamberLight = "chamber-light";

    // The lights Bambu Studio switches together as "the chamber light". The H2 models report both; models with one
    // light report only the first and refuse the second.
    private static readonly string[] ChamberNodes = ["chamber_light", "chamber_light2"];

    // A light does no harm, so it can be switched whatever the printer is doing.
    private static readonly IReadOnlyList<UniversalPrinterState> AnyState = Enum.GetValues<UniversalPrinterState>();

    internal Lock Gate { get; } = new();

    public string LightTarget
    {
        get
        {
            lock (Gate)
            {
                return string.Join(',', _lights);
            }
        }
    }

    private string[] _lights = [];
    private bool _lightOn;
    private volatile bool _complete;

    public bool IsComplete => _complete;

    public void Reset()
    {
        lock (Gate)
        {
            _complete = false;
            _lights = [];
            _lightOn = false;
        }
    }

    /// <summary>Whether the chamber light was on in the last report that said so.</summary>
    public bool IsLightOn
    {
        get
        {
            lock (Gate)
            {
                return _lightOn;
            }
        }
    }

    /// <summary>Takes what a report's "print" object says about the chamber lights.</summary>
    /// <returns>True on the first complete report or when the list of actions changed.</returns>
    public bool ApplyReport(JsonElement print)
    {
        if (!print.TryGetProperty("lights_report", out var report) || report.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var modes = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var light in report.EnumerateArray())
        {
            if (light.ValueKind == JsonValueKind.Object
                && light.TryGetProperty("node", out var node) && node.ValueKind == JsonValueKind.String
                && node.GetString() is { } name)
            {
                modes[name] = light.TryGetProperty("mode", out var mode) && mode.ValueKind == JsonValueKind.String ? mode.GetString() : null;
            }
        }

        string[] lights = [.. ChamberNodes.Where(modes.ContainsKey)];
        lock (Gate)
        {
            var changed = !_complete || !lights.SequenceEqual(_lights);
            _lights = lights;
            _lightOn = lights.Length > 0 && modes[lights[0]] == "on";
            _complete = true;
            return changed;
        }
    }

    public IReadOnlyList<PrinterActionDescriptor> Actions()
    {
        lock (Gate)
        {
            if (_lights.Length == 0)
            {
                return [];
            }

            return
            [
                new PrinterActionDescriptor(ChamberLight, "Chamber light", PrinterActionKind.Toggle, PrinterActionDanger.Low, AnyState)
                {
                    Icon = PrinterActionIcons.Light,
                    IsOn = _lightOn,
                    IsPinnedByDefault = true,
                },
            ];
        }
    }

    /// <summary>The commands that run <paramref name="run"/>, which the host checked against <see cref="Actions"/>.</summary>
    public IReadOnlyList<BambuCommand> Commands(PrinterActionRun run)
    {
        if (run.ActionId != ChamberLight)
        {
            throw new ArgumentException($"'{run.ActionId}' is not an action of this printer.", nameof(run));
        }

        var on = run.On ?? throw new ArgumentException("A toggle is run with the state the user wants.", nameof(run));
        string[] lights;
        lock (Gate)
        {
            lights = _lights;
        }

        return [.. lights.Select(node => Payload.SetLed(node, on))];
    }
}
