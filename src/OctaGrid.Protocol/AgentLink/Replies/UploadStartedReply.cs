namespace OctaGrid.Protocol.AgentLink.Replies;

/// <summary>An upload the agent is ready to receive.</summary>
/// <param name="UploadId">Identifies the upload in the messages that follow.</param>
/// <param name="MaxChunkSize">The most bytes the agent accepts in one piece.</param>
/// <param name="ChunksInFlight">
/// How many pieces may be under way at once, counted from the first that is still missing, and never more than was
/// asked for. 1 from an agent that takes them one by one.
/// </param>
public sealed record UploadStartedReply(Guid UploadId, int MaxChunkSize, int ChunksInFlight = 1) : AgentReply;
