using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.Models;

/// <summary>Which of a printer's sensors the compact views show.</summary>
public static class MainTemperatures
{
    /// <summary>
    /// The nozzles worth watching: those of active tools first, then those heating (a target above 0), each group in tool
    /// order. Several are listed when several heads print at once, or one prints while the next one preheats. When no
    /// nozzle is active or heating, the printer's one nozzle (<see cref="TemperatureSensorIds.Nozzle"/>), or else its
    /// first, so an idle printer still shows one. Empty when the printer reports no nozzle.
    /// </summary>
    public static IReadOnlyList<TemperatureSensor> Nozzles(PrinterTelemetry telemetry)
    {
        ArgumentNullException.ThrowIfNull(telemetry);

        var tools = telemetry.Tools.ToDictionary(t => t.Id, StringComparer.Ordinal);
        var nozzles = telemetry.Temperatures.Where(s => s.Role == TemperatureRole.Nozzle).ToList();

        bool IsActive(TemperatureSensor sensor) => sensor.ToolId is { } id && tools.TryGetValue(id, out var tool) && tool.IsActive;
        int ToolIndex(TemperatureSensor sensor) =>
            sensor.ToolId is { } id && tools.TryGetValue(id, out var tool) ? tool.Index : int.MaxValue;

        var watched = nozzles
            .Where(s => IsActive(s) || s.Target > 0)
            .OrderByDescending(IsActive)
            .ThenBy(ToolIndex)
            .ToList();
        if (watched.Count > 0)
        {
            return watched;
        }

        var fallback = nozzles.FirstOrDefault(s => s.Id == TemperatureSensorIds.Nozzle) ?? nozzles.FirstOrDefault();
        return fallback is null ? [] : [fallback];
    }

    /// <summary>The bed, or null when the printer reports none.</summary>
    public static TemperatureSensor? Bed(PrinterTelemetry telemetry)
    {
        ArgumentNullException.ThrowIfNull(telemetry);

        return telemetry.Temperatures.FirstOrDefault(s => s.Id == TemperatureSensorIds.Bed)
            ?? telemetry.Temperatures.FirstOrDefault(s => s.Role == TemperatureRole.Bed);
    }
}
