namespace OctaGrid.Agent.Core.Events;

/// <summary>
/// What a connector may put into a snapshot, whatever an extension sends (see <see cref="PrinterTelemetrySanitizer"/>), and
/// what the event history keeps of conditions. Set once, on the <see cref="PrinterEventLog"/>, so the events recorded and
/// the live snapshot use the same codes.
/// </summary>
/// <param name="MaxConditions">
/// Most conditions a snapshot may carry, the most serious kept; also how many the event log remembers while the printer
/// cannot be seen.
/// </param>
/// <param name="MaxCodeLength">Longest condition or event code; longer ones are cut.</param>
/// <param name="MaxMessageLength">Longest condition or event message; longer ones are cut and end with an ellipsis.</param>
/// <param name="MaxTools">Most tools a snapshot may carry; the first are kept.</param>
/// <param name="MaxTemperatures">Most temperature sensors a snapshot may carry; the first are kept.</param>
/// <param name="MaxSpools">Most spools a snapshot may carry; the first are kept.</param>
/// <param name="MaxFilamentUnits">Most filament units a snapshot may carry; the first are kept.</param>
/// <param name="MaxSlotsPerUnit">Most slots a filament unit may have; the first are kept.</param>
/// <param name="MaxIdLength">Longest tool, sensor or spool id, and longest spool type. Longer ones are dropped, not cut, so two ids never become one.</param>
/// <param name="MaxNameLength">Longest tool, sensor or filament unit name, spool label or slot type; longer ones are cut and end with an ellipsis.</param>
/// <param name="MaxIdentityLength">Longest identity to trust. A longer one is dropped, not cut: a part of it cannot be trusted.</param>
public sealed record PrinterTelemetryLimits(
    int MaxConditions = 10,
    int MaxCodeLength = 64,
    int MaxMessageLength = 256,
    int MaxTools = 16,
    int MaxTemperatures = 64,
    int MaxSpools = 64,
    int MaxFilamentUnits = 32,
    int MaxSlotsPerUnit = 16,
    int MaxIdLength = 64,
    int MaxNameLength = 64,
    int MaxIdentityLength = 128);
