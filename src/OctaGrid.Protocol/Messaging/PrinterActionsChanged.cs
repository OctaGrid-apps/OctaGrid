using OctaGrid.Protocol.AgentLink;

namespace OctaGrid.Protocol.Messaging;

/// <summary>
/// Sent to clients when a printer's actions changed: its connector says that the list or the state of a toggle did, or the
/// agent received other settings that users made for them. A client that shows the printer's actions reads them again.
/// </summary>
/// <param name="PrinterId">The printer.</param>
public sealed record PrinterActionsChanged(Guid PrinterId) : AgentNotification;
