namespace OctaGrid.Protocol.Dashboards;

/// <summary>Adds a dashboard to a workspace.</summary>
/// <param name="Name">The name shown for the dashboard.</param>
/// <param name="Type">What the dashboard shows.</param>
public record CreateDashboardRequest(string Name, DashboardType Type);
