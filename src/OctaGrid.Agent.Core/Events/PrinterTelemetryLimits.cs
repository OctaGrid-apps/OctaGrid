namespace OctaGrid.Agent.Core.Events;

/// <summary>What a connector may put into a snapshot, whatever an extension sends. See <see cref="PrinterTelemetrySanitizer"/>.</summary>
/// <param name="MaxConditions">Most conditions a snapshot may carry; the most serious are kept.</param>
/// <param name="MaxCodeLength">Longest condition code; longer ones are cut.</param>
/// <param name="MaxMessageLength">Longest condition message; longer ones are cut and end with an ellipsis.</param>
/// <param name="MaxTools">Most tools a snapshot may carry; the first are kept.</param>
/// <param name="MaxTemperatures">Most temperature sensors a snapshot may carry; the first are kept.</param>
/// <param name="MaxIdLength">Longest tool or sensor id. Longer ones are dropped, not cut, so two ids never become one.</param>
/// <param name="MaxNameLength">Longest tool or sensor name; longer ones are cut and end with an ellipsis.</param>
public sealed record PrinterTelemetryLimits(
    int MaxConditions = 10,
    int MaxCodeLength = 64,
    int MaxMessageLength = 256,
    int MaxTools = 16,
    int MaxTemperatures = 64,
    int MaxIdLength = 64,
    int MaxNameLength = 64);
