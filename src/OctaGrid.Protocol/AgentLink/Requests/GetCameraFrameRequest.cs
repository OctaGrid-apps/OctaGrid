using OctaGrid.Protocol.AgentLink.Replies;

namespace OctaGrid.Protocol.AgentLink.Requests;

/// <summary>
/// Asks for the newest picture of a printer's camera, waiting for one when the newest is the one already seen. The agent
/// connects to the camera for the first request and disconnects shortly after the last, so whoever shows the camera asks
/// again after each picture, and pictures nobody asked for in time are skipped.
/// </summary>
/// <param name="PrinterId">The printer.</param>
/// <param name="SeenSequence">The <see cref="CameraFrameReply.Sequence"/> of the last picture received, or null for any picture.</param>
public sealed record GetCameraFrameRequest(Guid PrinterId, long? SeenSequence) : AgentRequest<CameraFrameReply>;
