using OctaGrid.Protocol.Permissions;

namespace OctaGrid.Application.Agents;

/// <summary>The agent a printer is assigned to and everything the user may do in the printer's workspace.</summary>
public sealed record PrinterAccess(Guid AgentId, IReadOnlySet<Permission> Permissions);
