using OctaGrid.Application.Agents;
using OctaGrid.Application.Authorization;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Permissions;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Application.Secrets;

/// <summary>
/// Checks that entered secrets are ones the connector declares, as the printer's agent describes it. A secret wins over
/// a setting with the same key and only its key is ever shown, so an undeclared one could hide the address that a secret
/// entered later by someone else is sent to. It also checks the reverse: that no declared secret is among the settings,
/// which are saved as plain text and shown to everyone who may view the printer.
/// </summary>
public sealed class DeclaredSecrets
{
    private readonly WorkspaceAccess _access;
    private readonly AgentConnectors _connectors;

    public DeclaredSecrets(WorkspaceAccess access, AgentConnectors connectors)
    {
        _access = access;
        _connectors = connectors;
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

        var connectors = await _connectors.GetAsync(id, cancellationToken);
        var connector = Find(connectors, connectorId)
            ?? throw Refused($"The connector '{connectorId}' is not installed on the agent, so its credentials cannot be checked.");

        var declared = connector.Settings.Where(f => f.Secret).Select(f => f.Key).ToHashSet(StringComparer.Ordinal);
        if (entered.FirstOrDefault(key => !declared.Contains(key)) is { } undeclared)
        {
            throw Refused($"{connector.DisplayName} has no secret '{undeclared}'.");
        }
    }

    /// <summary>
    /// Refuses settings that the connector declares as secrets, whoever sends them. Uses what the agent described last,
    /// also while it is offline. When the connector is not known, the settings are accepted unchecked, because printers
    /// can be changed while their agent is offline.
    /// </summary>
    /// <param name="settings">What is saved as plain settings; empty values are ignored.</param>
    /// <param name="agentId">The agent of the printer, or null when it has none.</param>
    /// <exception cref="ValidationException">A setting is a secret. The message names its key, never the value.</exception>
    public async Task RequireNoneIn(
        IReadOnlyDictionary<string, string> settings, Guid? agentId, string connectorId, CancellationToken cancellationToken)
    {
        if (agentId is not { } id
            || settings.Values.All(string.IsNullOrWhiteSpace)
            || await _connectors.FindAsync(id, cancellationToken) is not { } connectors
            || Find(connectors, connectorId) is not { } connector)
        {
            return;
        }

        var misplaced = connector.Settings.FirstOrDefault(f => f.Secret && !string.IsNullOrWhiteSpace(settings.GetValueOrDefault(f.Key)));
        if (misplaced is not null)
        {
            throw new ValidationException(
                nameof(UpdatePrinterRequest.Settings),
                $"'{misplaced.Key}' is a secret of {connector.DisplayName}. Send it with the secrets, not with the settings.");
        }
    }

    private static ConnectorDescriptor? Find(IReadOnlyList<ConnectorDescriptor> connectors, string connectorId) =>
        connectors.FirstOrDefault(c => string.Equals(c.Id, connectorId, StringComparison.OrdinalIgnoreCase));

    private static ValidationException Refused(string message) => new(nameof(UpdatePrinterRequest.Secrets), message);
}
