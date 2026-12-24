using System.Text.Json.Serialization;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink.Replies;

namespace OctaGrid.Protocol.AgentLink.Requests;

/// <summary>
/// Runs one of a printer's actions. The agent runs it only when the printer's connector lists it, the run passes
/// <see cref="PrinterActionRules"/>, the printer is in one of the action's states (otherwise
/// <see cref="ActionUnavailableException"/>), and the action is no more dangerous than <paramref name="MaxDanger"/>
/// (otherwise <see cref="ForbiddenException"/>).
/// </summary>
/// <param name="PrinterId">The printer.</param>
/// <param name="Run">The action and its values.</param>
/// <param name="MaxDanger">
/// The most dangerous action the user who asked may run, decided by the backend from the user's permissions. The agent
/// checks it against the action as it is when the run starts, so a list that changed since the user saw it cannot let a
/// more dangerous action through.
/// </param>
public sealed record RunPrinterActionRequest(
    Guid PrinterId,
    PrinterActionRun Run,
    [property: JsonConverter(typeof(GrantedDangerConverter))] PrinterActionDanger MaxDanger) : AgentRequest<AgentAck>
{
    /// <summary>
    /// The name of the user who asked, recorded with the printer's events when the action runs; null when not known.
    /// </summary>
    public string? RequestedBy { get; init; }
}

/// <summary>
/// Requires enforcement of <see cref="PrinterActionRun.ConfirmedRevision"/>. Older agents cannot dispatch this message. The agent runs it only when the printer's connector lists it, the run passes
/// <see cref="PrinterActionRules"/>, the printer is in one of the action's states (otherwise
/// <see cref="ActionUnavailableException"/>), and the action is no more dangerous than <paramref name="MaxDanger"/>
/// (otherwise <see cref="ForbiddenException"/>).
/// </summary>
/// <param name="PrinterId">The printer.</param>
/// <param name="Run">The action and its values.</param>
/// <param name="MaxDanger">
/// The most dangerous action the user who asked may run, decided by the backend from the user's permissions. The agent
/// checks it against the action as it is when the run starts, so a list that changed since the user saw it cannot let a
/// more dangerous action through.
/// </param>
public sealed record RunConfirmedPrinterActionRequest(
    Guid PrinterId,
    PrinterActionRun Run,
    [property: JsonConverter(typeof(GrantedDangerConverter))] PrinterActionDanger MaxDanger) : AgentRequest<AgentAck>
{
    /// <summary>
    /// The name of the user who asked, recorded with the printer's events when the action runs; null when not known.
    /// </summary>
    public string? RequestedBy { get; init; }
}
