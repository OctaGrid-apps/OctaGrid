using OctaGrid.Protocol.AgentLink;

namespace OctaGrid.Protocol.Messaging;

/// <summary>Sent when the agent records a new <see cref="ConsoleLine"/> of a printer whose console a client has open, so it can show the line live.</summary>
/// <param name="PrinterId">The printer the line belongs to.</param>
/// <param name="StreamId">The log the line was added to; see <see cref="ConsolePage.StreamId"/>.</param>
/// <param name="Line">The line, with the sequence the agent gave it.</param>
public record PrinterConsoleLineRecorded(Guid PrinterId, Guid StreamId, ConsoleLine Line) : AgentNotification;
