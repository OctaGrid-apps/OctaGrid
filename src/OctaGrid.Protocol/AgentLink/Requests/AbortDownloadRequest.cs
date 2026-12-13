using OctaGrid.Protocol.AgentLink.Replies;

namespace OctaGrid.Protocol.AgentLink.Requests;

/// <summary>Discards a download that will not be read to the end.</summary>
/// <param name="DownloadId">The download.</param>
public sealed record AbortDownloadRequest(Guid DownloadId) : AgentRequest<AgentAck>;
