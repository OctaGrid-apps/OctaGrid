namespace OctaGrid.Extensions.Models;

/// <summary>
/// A snapshot of one printer's current state. It is sent often, so it carries only what is true now; what
/// happened over time is a printer event. Connectors must not change a snapshot after sending it.
/// </summary>
/// <param name="PrinterId">The printer the snapshot is about.</param>
public record PrinterTelemetry(Guid PrinterId)
{
    /// <summary>The nozzle's temperature now, in °C; null when not reported.</summary>
    public double? NozzleTemperature { get; set; }

    /// <summary>The temperature the nozzle is heating to, in °C; null when not reported.</summary>
    public double? NozzleTargetTemperature { get; set; }

    /// <summary>The bed's temperature now, in °C; null when not reported.</summary>
    public double? BedTemperature { get; set; }

    /// <summary>The temperature the bed is heating to, in °C; null when not reported.</summary>
    public double? BedTargetTemperature { get; set; }

    /// <summary>What the printer is doing. <see cref="UniversalPrinterState.Offline"/> until the connector reports otherwise.</summary>
    public UniversalPrinterState State { get; set; } = UniversalPrinterState.Offline;

    /// <summary>
    /// Everything that is wrong with the printer right now. Each snapshot holds the complete set, so a
    /// resolved problem disappears by being left out. Keep it to a handful of entries. While <see cref="State"/> is
    /// <see cref="UniversalPrinterState.Offline"/> or <see cref="UniversalPrinterState.Connecting"/> the host treats a missing condition as unknown rather than resolved,
    /// because a connector that cannot reach the printer cannot know that the problem went away.
    /// </summary>
    public IReadOnlyList<PrinterCondition> Conditions { get; set; } = [];

    /// <summary>The current or last print job.</summary>
    public PrintStatus PrintStatus { get; set; } = new PrintStatus();
}
