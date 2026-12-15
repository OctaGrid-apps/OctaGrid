using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.AgentLink.Replies;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Protocol.AgentLink.Requests;

/// <summary>
/// Tells the agent which printers it runs. This is the complete set: the agent connects to the ones that are
/// new, reconnects the ones whose settings changed and drops the ones that are no longer listed.
/// The profiles carry the printers' secrets, so this message must never be logged.
/// </summary>
/// <param name="Profiles">Every printer the agent has to run.</param>
public sealed record ApplyPrinterProfilesRequest(IReadOnlyList<PrinterProfile> Profiles) : AgentRequest<AgentAck>
{
    /// <summary>
    /// The agent's disabled printers. The agent does not run them but keeps their stored data, such as cached
    /// files. A printer in neither list is no longer the agent's. Empty when sent by an older backend.
    /// </summary>
    public IReadOnlyList<Guid> DisabledPrinterIds { get; init; } = [];

    /// <summary>
    /// What users set about the printers' actions, by printer id: the actions they wrote, which the agent offers next to
    /// the connector's actions of a printer whose connector takes console commands, what they changed about the
    /// connector's actions, and their order. The agent checks each with <see cref="UserPrinterActionRules"/> or
    /// <see cref="PrinterActionOverrideRules"/> again and skips what breaks them. A printer that is not listed has
    /// nothing set. Empty when sent by an older backend.
    /// </summary>
    public IReadOnlyDictionary<Guid, PrinterActionSettings> ActionSettings { get; init; } =
        new Dictionary<Guid, PrinterActionSettings>();
}
