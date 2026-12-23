using OctaGrid.Application.Agents;
using OctaGrid.Application.Authorization;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink.Requests;
using OctaGrid.Protocol.Permissions;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Application.Secrets;

/// <summary>
/// Checks that entered secrets are ones the connector declares, as the printer's agent describes it. A secret wins over
/// a setting with the same key and only its key is ever shown, so an undeclared one could hide the address that a secret
/// entered later by someone else is sent to.
/// </summary>
public sealed class DeclaredSecrets
{
    private readonly WorkspaceAccess _access;
    private readonly IAgentLink _link;

    public DeclaredSecrets(WorkspaceAccess access, IAgentLink link)
    {
        _access = access;
        _link = link;
    }

    /// <summary>
    /// Refuses entered secrets that the connector does not declare or that cannot be checked. Removing a secret needs no
    /// check, and neither does a user who may read the secrets anyway (<see cref="Permission.ExportPrinterSecrets"/>), so
    /// such a user can work while the agent is offline. The caller has checked that the user may manage the printer and
    /// that the agent is in <paramref name="workspaceId"/>.
    /// </summary>
    /// <param name="agentId">The agent of the printer, or null when it has none.</param>
    /// <param name="secrets">What the user entered, by key; an empty value removes a secret.</param>
    /// <exception cref="ValidationException">A secret is not declared, the agent does not have the connector, or the
    /// printer has no agent.</exception>
    /// <exception cref="AgentUnavailableException">The agent cannot be reached to describe its connectors.</exception>
    public async Task Require(
        Guid userId,
        Guid workspaceId,
        Guid? agentId,
        string connectorId,
        IReadOnlyDictionary<string, string>? secrets,
        CancellationToken cancellationToken)
    {
        var entered = (secrets ?? new Dictionary<string, string>()).Where(s => !string.IsNullOrEmpty(s.Value)).Select(s => s.Key).ToList();
        if (entered.Count == 0
            || (await _access.GetPermissions(userId, workspaceId, cancellationToken)).Contains(Permission.ExportPrinterSecrets))
        {
            return;
        }

        if (agentId is not { } id)
        {
            throw Refused("The printer has no agent to check its credentials with. Choose its agent first, or leave the credentials out.");
        }

        var connectors = (await _link.SendAsync(id, new GetConnectorsRequest(), cancellationToken)).Connectors;
        var connector = connectors.FirstOrDefault(c => string.Equals(c.Id, connectorId, StringComparison.OrdinalIgnoreCase))
            ?? throw Refused($"The connector '{connectorId}' is not installed on the agent, so its credentials cannot be checked.");

        var declared = connector.Settings.Where(f => f.Secret).Select(f => f.Key).ToHashSet(StringComparer.Ordinal);
        if (entered.FirstOrDefault(key => !declared.Contains(key)) is { } undeclared)
        {
            throw Refused($"{connector.DisplayName} has no secret '{undeclared}'.");
        }
    }

    private static ValidationException Refused(string message) => new(nameof(UpdatePrinterRequest.Secrets), message);
}
