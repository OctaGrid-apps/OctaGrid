using OctaGrid.Protocol.AgentLink.Replies;

namespace OctaGrid.Protocol.AgentLink.Requests;

/// <summary>
/// Asks for the picture of the print a printer is running, for its history. Unlike
/// <see cref="GetPrintThumbnailRequest"/>, the answer never comes from what the agent cached about the printer's files,
/// which may describe an older file of the same name.
/// </summary>
/// <param name="PrinterId">The printer.</param>
/// <param name="FileName">The file of the print, as the printer reported it.</param>
/// <param name="StartedAt">
/// When the print started. A picture the agent kept when OctaGrid started a print of this file counts only if it was
/// kept around this time, so a later print of a replaced file of the same name does not get it.
/// </param>
/// <remarks>
/// The reply holds the picture of the plate OctaGrid started, when it started this print; otherwise the file's picture
/// as the printer gives it now. It holds none when the printer no longer reports <paramref name="FileName"/>, because
/// the file it reports now is another print's, or when there is no picture.
/// </remarks>
public sealed record GetPrintJobPictureRequest(Guid PrinterId, string FileName, DateTimeOffset StartedAt) : AgentRequest<PrintThumbnailReply>;
