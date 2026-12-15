using OctaGrid.Protocol.AgentLink.Replies;

namespace OctaGrid.Protocol.AgentLink.Requests;

/// <summary>Asks which actions a printer offers now, with the current state of its toggles.</summary>
/// <param name="PrinterId">The printer.</param>
public sealed record GetPrinterActionsRequest(Guid PrinterId) : AgentRequest<PrinterActionsReply>;
