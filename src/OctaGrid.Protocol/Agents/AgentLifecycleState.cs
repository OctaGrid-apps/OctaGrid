using System.Text.Json.Serialization;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Protocol.Agents;

/// <summary>
/// Where an agent is in its lifecycle, whether or not it is connected (see <see cref="AgentConnectionState"/> for that).
/// Sent as its name. New values go at the end.
/// </summary>
[JsonConverter(typeof(WireEnumConverter<AgentLifecycleState>))]
public enum AgentLifecycleState
{
    /// <summary>The backend has no lifecycle state recorded for the agent.</summary>
    [WireFallback]
    Unknown,

    /// <summary>The agent was created but has not enrolled yet.</summary>
    PendingEnrollment,

    /// <summary>The agent is enrolled and may run printers.</summary>
    Active,

    /// <summary>The agent is enrolled but temporarily not allowed to run printers.</summary>
    Suspended,

    /// <summary>The agent's access was withdrawn for good.</summary>
    Revoked,
}
