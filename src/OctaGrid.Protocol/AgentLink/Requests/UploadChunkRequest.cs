using OctaGrid.Protocol.AgentLink.Replies;

namespace OctaGrid.Protocol.AgentLink.Requests;

/// <summary>One piece of an upload.</summary>
/// <param name="UploadId">The upload, from <see cref="UploadStartedReply"/>.</param>
/// <param name="Sequence">The position of this piece, starting at 0. Pieces are sent in order, but up to
/// <see cref="UploadStartedReply.ChunksInFlight"/> of them may be under way and arrive in any order.</param>
/// <param name="Data">The bytes of this piece.</param>
public sealed record UploadChunkRequest(Guid UploadId, int Sequence, byte[] Data) : AgentRequest<AgentAck>;
