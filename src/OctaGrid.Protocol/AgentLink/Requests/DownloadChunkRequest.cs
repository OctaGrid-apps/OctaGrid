using OctaGrid.Protocol.AgentLink.Replies;

namespace OctaGrid.Protocol.AgentLink.Requests;

/// <summary>Asks for the next piece of a download.</summary>
/// <param name="DownloadId">The download, from <see cref="DownloadStartedReply"/>.</param>
/// <param name="Sequence">The position of the piece, starting at 0. Pieces are asked for in order, but up to
/// <see cref="DownloadStartedReply.ChunksInFlight"/> of them may be under way and arrive in any order.
/// They are counted from the first piece that was not handed out yet, so one that is late holds back those that follow the
/// window. The empty piece that ends the download is asked for only after all others have arrived.</param>
public sealed record DownloadChunkRequest(Guid DownloadId, int Sequence) : AgentRequest<DownloadChunkReply>;
