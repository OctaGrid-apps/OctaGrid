using OctaGrid.Protocol.AgentLink.Replies;

namespace OctaGrid.Protocol.AgentLink.Requests;

/// <summary>Asks for the next piece of a download.</summary>
/// <param name="DownloadId">The download, from <see cref="DownloadStartedReply"/>.</param>
/// <param name="Sequence">The position of the piece, starting at 0. Pieces are asked for in order.</param>
public sealed record DownloadChunkRequest(Guid DownloadId, int Sequence) : AgentRequest<DownloadChunkReply>;
