namespace OctaGrid.Extensions.Models;

/// <summary>
/// One temperature a printer reports in a <see cref="PrinterTelemetry"/> snapshot: a heater, which has a
/// <see cref="Target"/>, or a plain sensor, which does not.
/// </summary>
/// <param name="Id">
/// Identifies the sensor within its printer. Saved choices (which sensors a chart shows) and the history are kept under
/// it, so it must stay the same across reconnects and restarts, and is compared ordinally. Use
/// <see cref="TemperatureSensorIds.Nozzle"/> and <see cref="TemperatureSensorIds.Bed"/> for the nozzle and bed of a
/// printer with one tool, and the name the printer itself gives any other heater or sensor. At most 64 characters;
/// longer ids are dropped.
/// </param>
/// <param name="Role">What the sensor measures, such as a nozzle or the bed.</param>
/// <param name="Current">The temperature now, in °C; null while the sensor exists but its value is not known.</param>
public sealed record TemperatureSensor(string Id, TemperatureRole Role, double? Current)
{
    /// <summary>
    /// The name to show, such as "MCU" or "Chamber (top)"; null when the printer gives none. Longer names are cut to 64
    /// characters.
    /// </summary>
    public string? Name { get; init; }

    /// <summary>
    /// The temperature a heater is driving towards, in °C, with 0 for a heater that is off; null for a sensor that is not
    /// a heater, or when the printer did not report it.
    /// </summary>
    public double? Target { get; init; }

    /// <summary>
    /// The highest <see cref="Target"/> the user may set, in whole °C, as the printer or its model allows; null for a sensor
    /// whose target cannot be set, or when the limit is not known. The host clears a value outside 1 to
    /// <see cref="TemperatureRules.MaxCelsius"/>.
    /// </summary>
    public int? MaxTarget { get; init; }

    /// <summary>
    /// The lowest temperature, in whole °C, at which the printer moves filament through this nozzle; null for any other
    /// sensor, and for a nozzle whose filament the user cannot move by hand. The host clears a value outside 0 to
    /// <see cref="TemperatureRules.MaxCelsius"/>.
    /// </summary>
    public int? MinExtrudeTemperature { get; init; }

    /// <summary>
    /// The <see cref="PrinterTool.Id"/> of the tool the sensor belongs to, such as the nozzle heater of one head; null when
    /// it belongs to the printer as a whole, and always null when <see cref="PrinterTelemetry.Tools"/> is empty. The host
    /// clears an id that matches no tool of the snapshot.
    /// </summary>
    public string? ToolId { get; init; }
}
