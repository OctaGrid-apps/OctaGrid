namespace OctaGrid.Protocol.AgentLink.Replies;

/// <summary>A download the agent holds, ready to be read in pieces.</summary>
/// <param name="DownloadId">Identifies the download in the messages that follow.</param>
/// <param name="Length">The size of the file in bytes.</param>
public sealed record DownloadStartedReply(Guid DownloadId, long Length) : AgentReply;
