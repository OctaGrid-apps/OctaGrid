namespace OctaGrid.Protocol.AgentLink.Replies;

/// <summary>A download the agent holds, ready to be read in pieces.</summary>
/// <param name="DownloadId">Identifies the download in the messages that follow.</param>
/// <param name="Length">The size of the file in bytes.</param>
/// <param name="ChunkSize">The bytes in every piece but the last, which tells how many there are. 0 when not known.</param>
/// <param name="ChunksInFlight">
/// How many pieces may be asked for at once, counted from the first that was not handed out yet. 1 from
/// an agent that hands them out one by one.
/// </param>
public sealed record DownloadStartedReply(Guid DownloadId, long Length, int ChunkSize = 0, int ChunksInFlight = 1) : AgentReply;
