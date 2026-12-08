namespace OctaGrid.Extensions.Models;

/// <summary>
/// One temperature a printer reports in a <see cref="PrinterTelemetry"/> snapshot: a heater, which has a
/// <see cref="Target"/>, or a plain sensor, which does not.
/// </summary>
/// <param name="Id">
/// Identifies the sensor within its printer. Saved choices (which sensors a chart shows) and the history are kept under
/// it, so it must stay the same across reconnects and restarts, and is compared ordinally. Use
/// <see cref="TemperatureSensorIds.Nozzle"/> and <see cref="TemperatureSensorIds.Bed"/> for the nozzle and bed of a
/// printer with one tool. For other sensors use the name the printer itself gives the heater or sensor, so the same id
/// can later be used to set its temperature. At most 64 characters; longer ids are dropped.
/// </param>
/// <param name="Role">What the sensor measures, which decides where and whether the app shows it by default.</param>
/// <param name="Current">The temperature now, in °C; null while the sensor exists but its value is not known.</param>
public sealed record TemperatureSensor(string Id, TemperatureRole Role, double? Current)
{
    /// <summary>
    /// The name to show, such as "MCU" or "Chamber (top)"; null to let the app name it from <see cref="Role"/> and
    /// <see cref="ToolId"/>. Longer names are cut to 64 characters.
    /// </summary>
    public string? Name { get; init; }

    /// <summary>
    /// The temperature a heater is driving towards, in °C, with 0 for a heater that is off; null for a sensor that is not
    /// a heater, or when the printer did not report it.
    /// </summary>
    public double? Target { get; init; }

    /// <summary>
    /// The <see cref="PrinterTool.Id"/> of the tool the sensor belongs to, such as the nozzle heater of one head; null when
    /// it belongs to the printer as a whole, and always null when <see cref="PrinterTelemetry.Tools"/> is empty. The host
    /// clears an id that matches no tool of the snapshot.
    /// </summary>
    public string? ToolId { get; init; }
}
