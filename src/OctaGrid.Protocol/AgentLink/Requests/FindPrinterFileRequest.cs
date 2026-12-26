using OctaGrid.Protocol.AgentLink.Replies;

namespace OctaGrid.Protocol.AgentLink.Requests;

/// <summary>
/// Asks for the file on a printer that an upload would overwrite, with its size, without sending the whole file list. Asked before an upload, so the
/// user can be asked before a file is overwritten, and after one, because a printer may rewrite a file it receives.
/// </summary>
/// <param name="PrinterId">The printer.</param>
/// <param name="FileName">The name an upload gives the file.</param>
public sealed record FindPrinterFileRequest(Guid PrinterId, string FileName) : AgentRequest<PrinterFileReply>;
