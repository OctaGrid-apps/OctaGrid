using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Application.Agents;
using OctaGrid.Protocol;
using OctaGrid.Protocol.AgentLink.Requests;

namespace OctaGrid.Application.Services;

/// <summary>
/// Gives an agent its printers. The agent never reads the database: the backend sends it the complete set when
/// it starts or connects, and again after a saved change that makes the set differ from the one it confirmed last.
/// This is the one place that knows what is sent.
/// </summary>
public sealed class AgentProfilesService
{
    private readonly AgentPushGate _gate;
    private readonly IAgentLink _link;
    private readonly ILogger<AgentProfilesService> _logger;
    private readonly PrinterProfiles _profiles;

    public AgentProfilesService(PrinterProfiles profiles, IAgentLink link, AgentPushGate gate, ILogger<AgentProfilesService>? logger = null)
    {
        _gate = gate;
        _profiles = profiles;
        _link = link;
        _logger = logger ?? NullLogger<AgentProfilesService>.Instance;
    }

    /// <summary>
    /// Sends the agent the printers assigned to it, whatever it was sent before. For an agent that connects, which may
    /// have restarted and lost its set. Done by the backend itself, not on behalf of a user, so there is no user to
    /// authorize.
    /// </summary>
    public Task Push(Guid agentId, CancellationToken cancellationToken) => Send(agentId, always: true, cancellationToken);

    /// <summary>
    /// Sends the agent the printers assigned to it, unless they equal the set it confirmed last. Most saved changes, such
    /// as a new name, do not concern the agent, and the set carries secrets. Like <see cref="Push"/>, not on behalf of a
    /// user.
    /// </summary>
    public Task PushIfChanged(Guid agentId, CancellationToken cancellationToken) => Send(agentId, always: false, cancellationToken);

    private async Task Send(Guid agentId, bool always, CancellationToken cancellationToken)
    {
        using var turn = await _gate.EnterAsync(agentId, cancellationToken);
        var profiles = await _profiles.ForAgent(agentId, cancellationToken);
        // The rest of its printers, not those read as disabled: one that is enabled between the two reads would be in
        // neither list, and the agent would delete its data.
        var enabled = profiles.Select(p => p.PrinterId).ToHashSet();
        var disabled = (await _profiles.IdsForAgent(agentId, cancellationToken)).Where(id => !enabled.Contains(id)).ToList();
        var actionSettings = await _profiles.ActionSettingsForAgent(agentId, cancellationToken);

        var request = new ApplyPrinterProfilesRequest(profiles) { DisabledPrinterIds = disabled, ActionSettings = actionSettings };

        var fingerprint = Fingerprint(request);
        if (!always && turn.LastTaken == fingerprint)
        {
            _logger.LogDebug("The printers of agent {AgentId} are unchanged; nothing is sent", agentId);
            return;
        }

        // Only the count: the profiles carry the printers' secrets.
        _logger.LogDebug("Sending {ProfileCount} printer profile(s) to agent {AgentId}", profiles.Count, agentId);

        // Forgotten until the agent confirms: after a failed send it may have either set.
        turn.LastTaken = null;
        await _link.SendAsync(agentId, request, cancellationToken);
        turn.LastTaken = fingerprint;
    }

    // Made from secrets, so it is kept in memory only and never logged.
    private static string Fingerprint(ApplyPrinterProfilesRequest request) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request, ProtocolJson.Options)));
}
