namespace OctaGrid.Protocol.AgentLink.Notifications;

/// <summary>
/// The ids of the actions a printer's connector offers. Sent when the printer comes online and when its connector says
/// the list changed, only when the ids differ from the ones the agent sent last for the printer, and once more after
/// the first push of the printers' settings and on every new connection, so a printer whose actions stay the same costs
/// almost nothing. The backend forgets what users changed about an action the printer has left out on <c>30</c> days
/// on which it was online (a renamed or removed macro).
/// </summary>
/// <param name="PrinterId">The printer.</param>
/// <param name="ActionIds">
/// The ids of the connector's actions, without the actions users wrote, which the backend knows; at most
/// <see cref="Printers.PrinterActionOverrideRules.MaxOrder"/>.
/// </param>
public sealed record PrinterActionsOffered(Guid PrinterId, IReadOnlyList<string> ActionIds) : AgentNotification;
