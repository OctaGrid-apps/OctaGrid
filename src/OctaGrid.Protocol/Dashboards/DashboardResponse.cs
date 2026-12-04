namespace OctaGrid.Protocol.Dashboards;

/// <summary>A dashboard of a workspace.</summary>
/// <param name="Id">The dashboard's id.</param>
/// <param name="Name">The name shown for the dashboard.</param>
/// <param name="Type">What the dashboard shows.</param>
/// <param name="IsDefault">Whether the workspace opens with this dashboard. A workspace has one default dashboard.</param>
/// <param name="Version">
/// The version of the dashboard as read; it changes with every saved change, so a client can tell an old copy from a
/// newer one.
/// </param>
public record DashboardResponse(Guid Id, string Name, DashboardType Type, bool IsDefault, long Version);
