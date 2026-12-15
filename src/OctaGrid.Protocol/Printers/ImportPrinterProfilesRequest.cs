namespace OctaGrid.Protocol.Printers;

/// <summary>
/// Creates printers from profiles, all of them or none. Each name must be new in the workspace, and each profile must
/// suit its connector as the agent describes it.
/// </summary>
/// <param name="Printers">The printers to create; at least one.</param>
/// <param name="AgentId">
/// The agent that connects to the printers; it must be in the same workspace, and the profiles are checked against its
/// connectors. May be null only when the workspace has one agent, which is then used, or none, and then the printers have
/// no agent until one is assigned.
/// </param>
public sealed record ImportPrinterProfilesRequest(IReadOnlyList<PrinterProfileEntry> Printers, Guid? AgentId = null);
