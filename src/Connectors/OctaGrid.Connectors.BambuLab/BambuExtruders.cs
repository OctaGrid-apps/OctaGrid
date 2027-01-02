using System.Text.Json;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Connectors.BambuLab;

/// <summary>
/// The nozzles of a Bambu printer with several (the H2D), from the report's <c>device.extruder</c> and
/// <c>device.nozzle</c>. A printer with one nozzle lists one extruder there too, and is left to the report's
/// <c>nozzle_temper</c>, which on the H2D only ever follows the right nozzle.
/// </summary>
internal sealed class BambuExtruders
{
    // Bambu Studio's names for the extruders by id: 0 is the main (right) one. Confirmed on an H2D by heating each
    // nozzle to its own target from Studio.
    private static readonly string[] Names = ["Right", "Left"];

    private readonly SortedDictionary<int, Extruder> _extruders = [];
    private int? _active;

    /// <summary>Whether the last reported <c>state</c> says that filament is being changed.</summary>
    public bool IsChangingFilament { get; private set; }

    /// <summary>Whether the printer is switching from one nozzle to another.</summary>
    public bool IsSwitching { get; private set; }

    /// <summary>Whether the printer reported more than one extruder, so its nozzles are reported as tools.</summary>
    public bool HasSeveral => _extruders.Count > 1;

    /// <summary>Applies the "print" object of a report. Returns true if anything visible changed.</summary>
    public bool Apply(JsonElement print)
    {
        if (!print.TryGetProperty("device", out var device) || device.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var changed = false;
        if (device.TryGetProperty("extruder", out var extruder) && extruder.ValueKind == JsonValueKind.Object)
        {
            changed |= ApplyTemperatures(extruder);
            changed |= ApplyActive(extruder);
        }

        if (device.TryGetProperty("nozzle", out var nozzle) && nozzle.ValueKind == JsonValueKind.Object)
        {
            changed |= ApplyDiameters(nozzle);
        }

        return changed;
    }

    public IReadOnlyList<PrinterTool> Tools() =>
        [.. _extruders.Select(e => new PrinterTool(ToolId(e.Key), e.Key)
        {
            Name = e.Key < Names.Length ? Names[e.Key] : null,
            IsActive = e.Key == _active,
            NozzleDiameter = e.Value.Diameter,
        })];

    public IReadOnlyList<TemperatureSensor> Sensors(int? maxTarget, int? minExtrude) =>
        [.. _extruders.Select(e => new TemperatureSensor(ToolId(e.Key), TemperatureRole.Nozzle, e.Value.Current)
        {
            Target = e.Value.Target,
            MaxTarget = maxTarget,
            MinExtrudeTemperature = minExtrude,
            ToolId = ToolId(e.Key),
        })];

    /// <summary>The id of the tool for an extruder, by the printer's number for it.</summary>
    public static string ToolId(int id) => $"extruder{id}";

    private static bool TryGetInt(JsonElement element, string name, out long value)
    {
        value = 0;
        return element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(name, out var property)
            && property.ValueKind == JsonValueKind.Number
            && property.TryGetInt64(out value);
    }

    // Each extruder's "temp" holds the target in its high 16 bits and the temperature now, in whole °C, in its low 16
    // bits, as the bed's does.
    private bool ApplyTemperatures(JsonElement extruder)
    {
        if (!extruder.TryGetProperty("info", out var info) || info.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var changed = false;
        foreach (var item in info.EnumerateArray())
        {
            if (!TryGetInt(item, "id", out var id) || id is < 0 or > 15 || !TryGetInt(item, "temp", out var temp) || temp < 0)
            {
                continue;
            }

            if (!_extruders.TryGetValue((int)id, out var known))
            {
                known = new Extruder();
                _extruders[(int)id] = known;
                changed = true;
            }

            double current = temp & 0xFFFF;
            double target = (temp >> 16) & 0xFFFF;
            if (known.Current != current || known.Target != target)
            {
                known.Current = current;
                known.Target = target;
                changed = true;
            }
        }

        return changed;
    }

    // "state" holds the number of extruders in bits 0-3 and the active one in bits 4-7. While the printer switches
    // between them, those bits can hold a value that is no extruder; the last one known stays active until it ends.
    // Bits 12-14 are 0 only when no switch is under way. Bit 19 is set while filament is loaded, unloaded or changed, as recorded on an H2D and an H2S.
    private bool ApplyActive(JsonElement extruder)
    {
        if (!TryGetInt(extruder, "state", out var state))
        {
            return false;
        }

        IsChangingFilament = (state & (1L << 19)) != 0;
        var isSwitching = ((state >> 12) & 0x7) != 0;
        var changed = IsSwitching != isSwitching;
        IsSwitching = isSwitching;
        var active = (int)((state >> 4) & 0xF);
        if (!_extruders.ContainsKey(active) || _active == active)
        {
            return changed;
        }

        _active = active;
        return true;
    }

    private bool ApplyDiameters(JsonElement nozzle)
    {
        if (!nozzle.TryGetProperty("info", out var info) || info.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var changed = false;
        foreach (var item in info.EnumerateArray())
        {
            if (TryGetInt(item, "id", out var id) && _extruders.TryGetValue((int)id, out var known)
                && item.TryGetProperty("diameter", out var diameter) && diameter.ValueKind == JsonValueKind.Number
                && diameter.TryGetDouble(out var value) && value > 0 && known.Diameter != value)
            {
                known.Diameter = value;
                changed = true;
            }
        }

        return changed;
    }

    private sealed class Extruder
    {
        public double? Current { get; set; }

        public double? Target { get; set; }

        public double? Diameter { get; set; }
    }
}
