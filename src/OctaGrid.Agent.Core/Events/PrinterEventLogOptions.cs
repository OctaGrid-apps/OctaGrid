namespace OctaGrid.Agent.Core.Events;

/// <summary>
/// Limits that keep a printer's event history bounded no matter how an extension behaves. How long codes and messages
/// may be, and how many conditions are kept, are <see cref="PrinterTelemetryLimits"/>, shared with the snapshots the
/// events are made from.
/// </summary>
/// <param name="Capacity">How many events are kept per printer. The oldest are dropped first.</param>
/// <param name="Burst">How many events a printer may record at once before the rate limit applies.</param>
/// <param name="RefillInterval">How long it takes to earn back the right to record one more event.</param>
public sealed record PrinterEventLogOptions(
    int Capacity = 200,
    int Burst = 20,
    TimeSpan? RefillInterval = null)
{
    /// <summary>The time between earned events once the burst is used up. Defaults to five seconds.</summary>
    public TimeSpan EffectiveRefillInterval => RefillInterval ?? TimeSpan.FromSeconds(5);
}
