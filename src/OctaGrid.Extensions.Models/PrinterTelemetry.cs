namespace OctaGrid.Extensions.Models;

/// <summary>
/// A snapshot of one printer's current state. It is sent often, so it carries only what is true now; what
/// happened over time is a printer event. Connectors must not change a snapshot after sending it, and give each
/// snapshot lists of its own: a list that is changed after it was sent would change a snapshot already sent.
/// </summary>
/// <param name="PrinterId">The printer the snapshot is about.</param>
public record PrinterTelemetry(Guid PrinterId)
{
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

    /// <summary>
    /// The spool units and holders the printer feeds from, and what each slot holds. Empty when the connector does not
    /// know. Each snapshot holds the complete set. The host keeps the first 32 units and 16 slots of each.
    /// </summary>
    public IReadOnlyList<FilamentUnit> FilamentUnits { get; init; } = [];

    /// <summary>
    /// Whether the printer is loading, unloading or changing filament, whatever its <see cref="State"/>: a printer can
    /// do so without a job. The host does not move or home it meanwhile. False when the connector does not know.
    /// </summary>
    public bool IsChangingFilament { get; init; }

    /// <summary>
    /// The printer's tools: heads with a nozzle of their own, such as the two extruders of an IDEX printer or the heads
    /// of a toolchanger. Leave it empty for a printer with one nozzle, whatever feeds it (several spools through one
    /// nozzle are one tool). Each snapshot holds the complete set. Any number of tools can be
    /// <see cref="PrinterTool.IsActive"/>, such as both heads of an IDEX printer in copy or mirror mode. Ids and indexes
    /// are unique: the host drops a tool that repeats an id or index, and keeps the first 16 tools.
    /// </summary>
    public IReadOnlyList<PrinterTool> Tools { get; init; } = [];

    /// <summary>
    /// Every temperature the printer reports: heaters, which have a <see cref="TemperatureSensor.Target"/>, and plain
    /// sensors. Each snapshot holds the complete set, so a sensor that is left out is gone, not unchanged; a sensor
    /// whose value is not known yet is listed with a null <see cref="TemperatureSensor.Current"/>. Ids are unique; the
    /// host drops duplicates and entries it cannot use, and keeps the first 64.
    /// </summary>
    public IReadOnlyList<TemperatureSensor> Temperatures { get; init; } = [];

    /// <summary>
    /// Every spool that is loaded. Null while the connector does not know, or never reports, what is loaded; empty when
    /// nothing is. Each snapshot holds the complete set, so a spool that is left out was removed. Ids are unique; the
    /// host drops duplicates and entries it cannot use, and keeps the first 64.
    /// </summary>
    public IReadOnlyList<PrinterSpool>? Spools { get; init; }
}
