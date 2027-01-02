using System.Text.Json;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Connectors.Moonraker;

/// <summary>A Klipper object that reports a temperature, and the sensor it is reported as.</summary>
internal sealed record KlipperSensor(string ObjectName, string Id, TemperatureRole Role, string? Name = null, string? ToolId = null, int? MaxTarget = null,
    int? MinExtrude = null);

/// <summary>A Klipper extruder on a printer that has several, reported as a tool.</summary>
internal sealed record KlipperTool(string ObjectName, int Index, double? NozzleDiameter);

/// <summary>The temperatures a Klipper printer reports, found from its <c>heaters</c> and <c>configfile</c> objects.</summary>
internal sealed class KlipperSensors
{
    private const string Extruder = "extruder";
    private const string HeaterBed = "heater_bed";

    // What every printer has. Used until Klipper can say what it has, for example while it is still starting.
    public static readonly KlipperSensors Default = new(
        [
            new KlipperSensor(Extruder, TemperatureSensorIds.Nozzle, TemperatureRole.Nozzle),
            new KlipperSensor(HeaterBed, TemperatureSensorIds.Bed, TemperatureRole.Bed),
        ],
        []);

    // Names users give an enclosure sensor; Klipper itself has no notion of a chamber.
    private static readonly string[] ChamberWords = ["chamber", "cabinet", "enclosure"];

    private KlipperSensors(IReadOnlyList<KlipperSensor> sensors, IReadOnlyList<KlipperTool> tools)
    {
        Sensors = sensors;
        Tools = tools;
    }

    public IReadOnlyList<KlipperSensor> Sensors { get; }

    /// <summary>Empty for a printer with one extruder.</summary>
    public IReadOnlyList<KlipperTool> Tools { get; }

    /// <summary>The objects to query to call <see cref="Discover" />.</summary>
    public static object DiscoveryQuery { get; } = new
    {
        objects = new Dictionary<string, string[]?> { ["heaters"] = null, ["configfile"] = ["settings"] }
    };

    /// <summary>
    /// Reads the answer to <see cref="DiscoveryQuery" />. Falls back to <see cref="Default" /> when it holds no
    /// <c>heaters</c> object.
    /// </summary>
    public static KlipperSensors Discover(JsonElement answer)
    {
        var status = answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("status", out var inner) ? inner : answer;
        if (status.ValueKind != JsonValueKind.Object ||
            !status.TryGetProperty("heaters", out var heaters) ||
            heaters.ValueKind != JsonValueKind.Object)
        {
            return Default;
        }

        var settings = status.TryGetProperty("configfile", out var config) &&
                       config.ValueKind == JsonValueKind.Object &&
                       config.TryGetProperty("settings", out var s) &&
                       s.ValueKind == JsonValueKind.Object
            ? s
            : default;

        // available_sensors lists the heaters too; available_monitors the drivers that measure their own temperature.
        var objectNames = Names(heaters, "available_sensors")
            .Concat(Names(heaters, "available_heaters"))
            .Concat(Names(heaters, "available_monitors"))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var extruders = objectNames
            .Select(name => (Name: name, Index: ExtruderIndex(name)))
            .Where(e => e.Index is not null)
            .OrderBy(e => e.Index)
            .ToList();
        var severalTools = extruders.Count > 1;

        var tools = severalTools
            ? extruders.Select(e => new KlipperTool(e.Name, e.Index!.Value, NozzleDiameter(settings, e.Name))).ToList()
            : [];

        List<KlipperSensor> sensors = [];
        // Printers with several tools do not support extrusion by hand: G1 E uses the tool that is active when the script
        // runs, and a tool change queued before it would move filament through a different nozzle.
        foreach (var (name, _) in extruders)
        {
            sensors.Add(severalTools
                ? new KlipperSensor(name, name, TemperatureRole.Nozzle, ToolId: name, MaxTarget: MaxTarget(settings, name))
                : new KlipperSensor(name, TemperatureSensorIds.Nozzle, TemperatureRole.Nozzle, MaxTarget: MaxTarget(settings, name), MinExtrude: MinExtrude(settings, name)));
        }

        if (objectNames.Contains(HeaterBed))
        {
            sensors.Add(new KlipperSensor(HeaterBed, TemperatureSensorIds.Bed, TemperatureRole.Bed, MaxTarget: MaxTarget(settings, HeaterBed)));
        }

        foreach (var name in objectNames.Where(n => n != HeaterBed && ExtruderIndex(n) is null))
        {
            sensors.Add(new KlipperSensor(name, name, RoleOf(name, SensorType(settings, name)), DisplayName(name)));
        }

        return new KlipperSensors(sensors, tools);
    }

    /// <summary>The <c>printer.objects.subscribe</c> parameters: <paramref name="always" /> plus every sensor.</summary>
    public object SubscribeParams(IReadOnlyDictionary<string, string[]> always)
    {
        var objects = new Dictionary<string, string[]>(always);
        foreach (var sensor in Sensors)
        {
            // Klipper leaves out a field an object does not have, so a plain sensor is asked for a target as well.
            objects[sensor.ObjectName] = ["temperature", "target"];
        }

        if (Tools.Count > 0)
        {
            objects["toolhead"] = [Extruder];
        }

        return new { objects };
    }

    private static IEnumerable<string> Names(JsonElement heaters, string property) =>
        heaters.TryGetProperty(property, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray()
                .Where(e => e.ValueKind == JsonValueKind.String)
                .Select(e => e.GetString()!)
                .Where(name => !string.IsNullOrWhiteSpace(name))
            : [];

    // Klipper names its extruders extruder, extruder1, extruder2, ...
    private static int? ExtruderIndex(string objectName)
    {
        if (!objectName.StartsWith(Extruder, StringComparison.Ordinal))
        {
            return null;
        }

        var suffix = objectName.AsSpan(Extruder.Length);
        if (suffix.IsEmpty)
        {
            return 0;
        }

        return int.TryParse(suffix, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var index) && index > 0
            ? index
            : null;
    }

    private static TemperatureRole RoleOf(string objectName, string? sensorType)
    {
        var kind = objectName.Split(' ', 2)[0];
        if (kind.StartsWith("tmc", StringComparison.Ordinal))
        {
            return TemperatureRole.Driver;
        }

        if (kind == "temperature_host" || sensorType == "temperature_host")
        {
            return TemperatureRole.Host;
        }

        if (sensorType == "temperature_mcu")
        {
            return TemperatureRole.Board;
        }

        return ChamberWords.Any(word => objectName.Contains(word, StringComparison.OrdinalIgnoreCase))
            ? TemperatureRole.Chamber
            : TemperatureRole.Other;
    }

    // "temperature_sensor STM32_MCU" is shown as "STM32_MCU": the user chose that part.
    private static string? DisplayName(string objectName)
    {
        var space = objectName.IndexOf(' ');
        return space > 0 && space < objectName.Length - 1 ? objectName[(space + 1)..].Trim() : null;
    }

    // configfile.settings names its sections in lower case.
    private static JsonElement Section(JsonElement settings, string objectName) =>
        settings.ValueKind == JsonValueKind.Object &&
        settings.TryGetProperty(objectName.ToLowerInvariant(), out var section) &&
        section.ValueKind == JsonValueKind.Object
            ? section
            : default;

    private static string? SensorType(JsonElement settings, string objectName) =>
        Section(settings, objectName) is { ValueKind: JsonValueKind.Object } section &&
        section.TryGetProperty("sensor_type", out var type) &&
        type.ValueKind == JsonValueKind.String
            ? type.GetString()
            : null;

    private static double? NozzleDiameter(JsonElement settings, string objectName) =>
        PositiveNumber(settings, objectName, "nozzle_diameter");

    private static int? MaxTarget(JsonElement settings, string objectName) =>
        PositiveNumber(settings, objectName, "max_temp") is >= 1 and var max
            ? (int)Math.Min(max, TemperatureRules.MaxCelsius)
            : null;

    // 0 is a valid setting: it allows cold extrusion.
    private static int? MinExtrude(JsonElement settings, string objectName) =>
        Number(settings, objectName, "min_extrude_temp") is >= 0 and <= TemperatureRules.MaxCelsius and var min ? (int)Math.Ceiling(min) : null;

    private static double? PositiveNumber(JsonElement settings, string objectName, string option) =>
        Number(settings, objectName, option) is > 0 and var value ? value : null;

    private static double? Number(JsonElement settings, string objectName, string option) =>
        Section(settings, objectName) is { ValueKind: JsonValueKind.Object } section &&
        section.TryGetProperty(option, out var number) &&
        number.ValueKind == JsonValueKind.Number &&
        number.TryGetDouble(out var value) && double.IsFinite(value)
            ? value
            : null;
}
