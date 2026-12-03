using OctaGrid.Protocol.Workspaces;

namespace OctaGrid.Client.Contracts;

public interface IWorkspacesClient
{
    Task<WorkspaceResponse> CreateWorkspaceAsync(string name, CancellationToken cancellationToken);

    Task<IReadOnlyList<WorkspaceResponse>> GetWorkspaceListAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<WorkspaceSummaryResponse>> GetWorkspacesSummaryAsync(CancellationToken cancellationToken);

    Task<WorkspaceResponse> UpdateWorkspaceAsync(Guid workspaceId, string name, CancellationToken cancellationToken);
}
