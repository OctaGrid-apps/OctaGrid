using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.Models;

/// <summary>A temperature the chart can draw: the reading key, what the legend calls it, and whether it starts shown.</summary>
/// <param name="ShownByDefault">True for the nozzles and the bed; any other sensor is drawn only once the user asks for it.</param>
public sealed record ChartSensor(string Key, string Label, bool ShownByDefault)
{
    /// <summary>
    /// The sensors of a snapshot: the nozzles in tool order, then the bed, then the others in the order the printer
    /// reported them.
    /// </summary>
    public static IReadOnlyList<ChartSensor> From(PrinterTelemetry telemetry)
    {
        var toolIndex = telemetry.Tools.ToDictionary(t => t.Id, t => t.Index, StringComparer.Ordinal);
        int? IndexOf(TemperatureSensor s) => s.ToolId is { } id && toolIndex.TryGetValue(id, out var index) ? index : null;

        return telemetry.Temperatures
            .OrderBy(s => s.Role switch { TemperatureRole.Nozzle => 0, TemperatureRole.Bed => 1, _ => 2 })
            .ThenBy(s => s.Role == TemperatureRole.Nozzle ? IndexOf(s) ?? 0 : 0)
            .Select(s => new ChartSensor(
                s.Id,
                LabelFor(s, IndexOf(s)),
                s.Role is TemperatureRole.Nozzle or TemperatureRole.Bed || IsMain(s.Id)))
            .ToList();
    }

    /// <summary>A key only the history has: a sensor the printer no longer reports, or one it has not described yet.</summary>
    public static ChartSensor ForKey(string key) => new(key, KnownLabel(key) ?? key, IsMain(key));

    private static string LabelFor(TemperatureSensor sensor, int? toolIndex) =>
        KnownLabel(sensor.Id)
        ?? (sensor.Role == TemperatureRole.Nozzle && toolIndex is { } index ? $"Hotend T{index}" : null)
        ?? (string.IsNullOrWhiteSpace(sensor.Name) ? sensor.Id : sensor.Name.Trim());

    private static string? KnownLabel(string key) => key switch
    {
        TemperatureSensorIds.Nozzle => "Hotend",
        TemperatureSensorIds.Bed => "Bed",
        _ => null,
    };

    private static bool IsMain(string key) => key is TemperatureSensorIds.Nozzle or TemperatureSensorIds.Bed;
}

/// <summary>A line the chart draws: its reading key, its label in the read-out, and its place in the palette.</summary>
/// <param name="Colour">Picks the palette colour for keys the theme gives no colour of their own.</param>
public sealed record ChartLine(string Key, string Label, int Colour);
