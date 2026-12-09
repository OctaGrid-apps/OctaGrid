using OctaGrid.Protocol.AgentLink.Replies;

namespace OctaGrid.Protocol.AgentLink.Requests;

/// <summary>
/// Asks what a print job's file says about the print: planned time and filament, materials and colours, and the file
/// as it is on the printer now. For the print history; asked after the job started, also after it ended.
/// </summary>
/// <param name="PrinterId">The printer.</param>
/// <param name="FileName">
/// The job's file as the printer reported it: its name, or the job name the printer gives it (a Bambu printer reports
/// the project name without its extension).
/// </param>
/// <param name="Plate">
/// The plate that was printed, when known. Without it, the planned values of a file with several plates are not
/// answered, because they would be the sum of plates that were not printed.
/// </param>
public sealed record GetPrintJobDetailsRequest(Guid PrinterId, string FileName, int? Plate) : AgentRequest<PrintJobDetailsReply>;
