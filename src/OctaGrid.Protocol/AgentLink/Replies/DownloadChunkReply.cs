namespace OctaGrid.Protocol.AgentLink.Replies;

/// <summary>One piece of a download.</summary>
/// <param name="Data">The bytes of the piece; empty once the whole file was read, after which the download is gone.</param>
public sealed record DownloadChunkReply(byte[] Data) : AgentReply;
