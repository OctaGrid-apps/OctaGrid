using OctaGrid.Protocol.Dashboards;

namespace OctaGrid.Client.Contracts;

public interface IDashboardsClient
{
    Task<DashboardResponse> CreateDashboardAsync(Guid workspaceId, CreateDashboardRequest request, CancellationToken cancellationToken);

    /// <summary>Deletes a dashboard. The last dashboard of a workspace cannot be deleted.</summary>
    Task DeleteDashboardAsync(Guid dashboardId, CancellationToken cancellationToken);

    Task<IReadOnlyList<DashboardResponse>> GetDashboardListAsync(Guid workspaceId, CancellationToken cancellationToken);

    /// <summary>Makes the dashboard the one the workspace opens first.</summary>
    Task<DashboardResponse> SetDefaultDashboardAsync(Guid dashboardId, CancellationToken cancellationToken);

    Task<DashboardResponse> UpdateDashboardAsync(Guid dashboardId, UpdateDashboardRequest request, CancellationToken cancellationToken);
}
