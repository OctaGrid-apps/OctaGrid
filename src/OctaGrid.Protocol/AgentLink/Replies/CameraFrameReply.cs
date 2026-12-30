using OctaGrid.Extensions.Models;

namespace OctaGrid.Protocol.AgentLink.Replies;

/// <summary>One picture of a printer's camera.</summary>
/// <param name="Sequence">Tells the pictures of a printer apart. It starts over when the agent connects to the printer anew.</param>
/// <param name="Jpeg">The picture, a JPEG within the limits of <see cref="CameraFrameRules"/>.</param>
public sealed record CameraFrameReply(long Sequence, byte[] Jpeg) : AgentReply;
