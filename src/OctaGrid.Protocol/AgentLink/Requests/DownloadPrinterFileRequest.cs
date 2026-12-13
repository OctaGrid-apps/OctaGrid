using OctaGrid.Protocol.AgentLink.Replies;

namespace OctaGrid.Protocol.AgentLink.Requests;

/// <summary>
/// Starts a download of a file on a printer. The agent copies the whole file from the printer before it answers, then
/// hands it out in pieces (<see cref="DownloadChunkRequest"/>). It forgets the download after the last piece, after
/// <see cref="AbortDownloadRequest"/>, or when nothing is asked for a while.
/// </summary>
/// <param name="PrinterId">The printer that holds the file.</param>
/// <param name="FileName">The file, as the printer's file list names it.</param>
public sealed record DownloadPrinterFileRequest(Guid PrinterId, string FileName) : AgentRequest<DownloadStartedReply>;
