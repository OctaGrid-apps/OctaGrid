using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.Models;

/// <summary>A temperature the card and the printer page show as a tile.</summary>
/// <param name="IsActive">
/// True for the nozzle of an active tool (<see cref="PrinterTool.IsActive" />): one that prints, or prints next while the
/// printer is idle.
/// </param>
public sealed record MainTemperature(TemperatureSensor Sensor, string Label, bool IsActive);

/// <summary>Which of a printer's sensors the card and the printer page show as tiles.</summary>
public static class MainTemperatures
{
    /// <summary>
    /// Every nozzle in tool order, then the bed. Empty when the printer reports neither, as a snapshot sent while it is
    /// offline does.
    /// </summary>
    public static IReadOnlyList<MainTemperature> Of(PrinterTelemetry telemetry)
    {
        ArgumentNullException.ThrowIfNull(telemetry);

        var tools = telemetry.Tools.ToDictionary(t => t.Id, StringComparer.Ordinal);
        PrinterTool? ToolOf(TemperatureSensor sensor) =>
            sensor.ToolId is { } id && tools.TryGetValue(id, out var tool) ? tool : null;

        var nozzles = telemetry.Temperatures
            .Where(s => s.Role == TemperatureRole.Nozzle)
            .OrderBy(s => ToolOf(s)?.Index ?? int.MaxValue)
            .Select(s => new MainTemperature(s, SensorLabels.For(s, ToolOf(s)), ToolOf(s)?.IsActive == true));

        var bed = telemetry.Temperatures.FirstOrDefault(s => s.Id == TemperatureSensorIds.Bed)
            ?? telemetry.Temperatures.FirstOrDefault(s => s.Role == TemperatureRole.Bed);

        return [.. nozzles, .. bed is null ? [] : new[] { new MainTemperature(bed, SensorLabels.For(bed, tool: null), false) }];
    }

    /// <summary>Finds the <see cref="ExtrusionRules.ActiveNozzle" /> in the <paramref name="temperatures" /> that <see cref="Of" /> returned.</summary>
    public static MainTemperature? ActiveNozzle(PrinterTelemetry telemetry, IReadOnlyList<MainTemperature> temperatures) =>
        ExtrusionRules.ActiveNozzle(telemetry) is { } nozzle ? temperatures.FirstOrDefault(t => t.Sensor.Id == nozzle.Id) : null;
}

/// <summary>What the app calls a sensor, the same in the chart and on the tiles.</summary>
public static class SensorLabels
{
    /// <summary>
    /// "Hotend" and "Bed" for the nozzle and bed of a one-tool printer, "Hotend T0", "Hotend T1", ... for the nozzle of a
    /// tool, otherwise the name the printer gives the sensor, or its id.
    /// </summary>
    public static string For(TemperatureSensor sensor, PrinterTool? tool) =>
        For(sensor.Id)
        ?? (sensor.Role == TemperatureRole.Nozzle && tool is not null ? $"Hotend T{tool.Index}" : null)
        ?? (sensor.Role == TemperatureRole.Bed ? "Bed" : null)
        ?? (string.IsNullOrWhiteSpace(sensor.Name) ? sensor.Id : sensor.Name.Trim());

    /// <summary>The label of a key every printer uses, or null.</summary>
    public static string? For(string key) => key switch
    {
        TemperatureSensorIds.Nozzle => "Hotend",
        TemperatureSensorIds.Bed => "Bed",
        _ => null,
    };
}
