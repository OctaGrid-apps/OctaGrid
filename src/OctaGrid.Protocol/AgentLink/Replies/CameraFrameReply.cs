using OctaGrid.Extensions.Models;

namespace OctaGrid.Protocol.AgentLink.Replies;

/// <summary>One picture of a printer's camera.</summary>
/// <param name="Sequence">Identifies the picture among those of the printer. It starts over when the agent reconnects to the printer.</param>
/// <param name="Jpeg">The picture, a JPEG within the limits of <see cref="CameraFrameRules"/>.</param>
public sealed record CameraFrameReply(long Sequence, byte[] Jpeg) : AgentReply;
