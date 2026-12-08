namespace OctaGrid.Extensions.Models;

/// <summary>
/// One tool of a printer that has several: a head with a nozzle of its own. See <see cref="PrinterTelemetry.Tools"/>.
/// </summary>
/// <param name="Id">
/// Identifies the tool within its printer, the way <see cref="TemperatureSensor.Id"/> does a sensor: stable across
/// reconnects and restarts, compared ordinally, at most 64 characters. Sensors refer to it with
/// <see cref="TemperatureSensor.ToolId"/>.
/// </param>
/// <param name="Index">The tool's number on the printer, from 0, such as 1 for T1. Unique within the printer.</param>
public sealed record PrinterTool(string Id, int Index)
{
    /// <summary>The name to show, such as "Left"; null to let the app name it from <see cref="Index"/>.</summary>
    public string? Name { get; init; }

    /// <summary>
    /// Whether the tool is printing now, or would print next when the printer is idle. Several tools can be active at
    /// once, such as both heads of an IDEX printer in copy or mirror mode.
    /// </summary>
    public bool IsActive { get; init; }

    /// <summary>The nozzle's diameter in millimetres; null when not reported.</summary>
    public double? NozzleDiameter { get; init; }
}
