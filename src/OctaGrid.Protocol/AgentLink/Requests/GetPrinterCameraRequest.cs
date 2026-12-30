using OctaGrid.Protocol.AgentLink.Replies;

namespace OctaGrid.Protocol.AgentLink.Requests;

/// <summary>Asks whether a printer has a camera and how its pictures are turned. Does not connect to the camera.</summary>
/// <param name="PrinterId">The printer.</param>
public sealed record GetPrinterCameraRequest(Guid PrinterId) : AgentRequest<PrinterCameraReply>;
