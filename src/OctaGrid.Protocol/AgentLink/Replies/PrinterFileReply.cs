using OctaGrid.Extensions.Models;

namespace OctaGrid.Protocol.AgentLink.Replies;

/// <summary>The answer to <see cref="Requests.FindPrinterFileRequest"/>.</summary>
/// <param name="File">
/// The file on the printer, under the name the printer gives it, which can differ from the one asked for; null when the
/// printer has no such file. Only the name and the size are sure to be filled in.
/// </param>
public sealed record PrinterFileReply(PrintMetadata? File) : AgentReply;
