using OctaGrid.Extensions.Models;

namespace OctaGrid.Protocol.AgentLink.Notifications;

/// <summary>
/// A printer's <see cref="UniversalPrinterState"/> changed. Sent for every printer the agent runs, whether or not
/// anyone watches its telemetry, so the backend can follow print jobs without the telemetry stream. Each printer's last
/// change is sent again on every new connection, because the ones reported meanwhile are lost.
/// </summary>
/// <param name="PrinterId">The printer whose state changed.</param>
/// <param name="Previous">
/// The state the agent saw before, or null when the backend may have missed changes before this one: for the first state
/// the agent saw since it started or since it got the printer, and for a change sent again on a new connection.
/// </param>
/// <param name="Current">The state the printer is in now.</param>
/// <param name="FileName">The file the printer reported as its current print, if any.</param>
/// <param name="OccurredAt">When the agent saw the change, also when it is sent again later.</param>
public sealed record PrinterStateChanged(
    Guid PrinterId,
    UniversalPrinterState? Previous,
    UniversalPrinterState Current,
    string? FileName,
    DateTimeOffset OccurredAt) : AgentNotification
{
    /// <summary>
    /// What the printer reported about its current or last print when the state changed, or null when it reported
    /// nothing about it.
    /// </summary>
    public PrintSummary? Print { get; init; }
}
