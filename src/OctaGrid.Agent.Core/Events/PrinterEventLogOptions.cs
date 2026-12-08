namespace OctaGrid.Agent.Core.Events;

/// <summary>
/// Limits that keep a printer's event history bounded no matter how an extension behaves. What a snapshot may carry is
/// limited before it reaches the log, by <see cref="PrinterTelemetrySanitizer"/>.
/// </summary>
/// <param name="Capacity">How many events are kept per printer. The oldest are dropped first.</param>
/// <param name="MaxMessageLength">Longest event message; longer ones are cut and end with an ellipsis.</param>
/// <param name="MaxCodeLength">Longest event code; longer ones are cut.</param>
/// <param name="MaxConditions">
/// Most conditions remembered while the printer cannot be seen, when each snapshot adds to them; those the last snapshot
/// reported are kept first, then the most serious.
/// </param>
/// <param name="Burst">How many events a printer may record at once before the rate limit applies.</param>
/// <param name="RefillInterval">How long it takes to earn back the right to record one more event.</param>
public sealed record PrinterEventLogOptions(
    int Capacity = 200,
    int MaxMessageLength = 256,
    int MaxCodeLength = 64,
    int MaxConditions = 10,
    int Burst = 20,
    TimeSpan? RefillInterval = null)
{
    /// <summary>The time between earned events once the burst is used up. Defaults to five seconds.</summary>
    public TimeSpan EffectiveRefillInterval => RefillInterval ?? TimeSpan.FromSeconds(5);
}
