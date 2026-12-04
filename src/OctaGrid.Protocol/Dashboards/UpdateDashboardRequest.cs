namespace OctaGrid.Protocol.Dashboards;

/// <summary>Renames a dashboard.</summary>
/// <param name="Name">The new name shown for the dashboard.</param>
public record UpdateDashboardRequest(string Name);
