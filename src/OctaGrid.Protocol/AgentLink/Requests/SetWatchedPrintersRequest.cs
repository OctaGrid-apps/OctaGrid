using OctaGrid.Protocol.AgentLink.Replies;

namespace OctaGrid.Protocol.AgentLink.Requests;

/// <summary>
/// Tells the agent which of its printers some client is showing, so it sends telemetry for those only, and of which a
/// client has the console open, so it sends console lines for those only. Each request replaces both previous sets;
/// empty sets stop both. The agent keeps recording the history and the console of every printer either way, and starts
/// with empty sets.
/// </summary>
/// <param name="PrinterIds">Every printer at least one client is showing.</param>
public sealed record SetWatchedPrintersRequest(IReadOnlyList<Guid> PrinterIds) : AgentRequest<AgentAck>
{
    /// <summary>
    /// Every printer whose console at least one client has open. Empty when sent by an older backend, which then gets no
    /// console lines on their own; they can still be read with <see cref="GetPrinterConsoleRequest"/>.
    /// </summary>
    public IReadOnlyList<Guid> ConsolePrinterIds { get; init; } = [];
}
