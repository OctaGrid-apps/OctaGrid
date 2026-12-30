using OctaGrid.Extensions.Models;

namespace OctaGrid.Protocol.AgentLink.Replies;

/// <summary>The camera of a printer.</summary>
/// <param name="Camera">The camera, or null when the printer has none that can be shown.</param>
public sealed record PrinterCameraReply(PrinterCamera? Camera) : AgentReply;
