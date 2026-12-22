using OctaGrid.Application.Services;
using OctaGrid.Client.Contracts;
using OctaGrid.Protocol;
using OctaGrid.Protocol.Agents;
using OctaGrid.Protocol.Dashboards;
using OctaGrid.Protocol.Printers;
using OctaGrid.Protocol.Workspaces;

namespace OctaGrid.Client.Local;

// A singleton, while the application services and their DbContext are scoped: every call runs in its own scope (LocalCalls).
internal sealed class OctaGridClientLocal : IUsersClient, IWorkspacesClient, IPrintersClient, IAgentsClient, IDashboardsClient
{
    private readonly LocalCalls _calls;

    public OctaGridClientLocal(LocalCalls calls)
    {
        _calls = calls;
    }

    public Task AssignPrinterAsync(Guid agentId, Guid printerId, CancellationToken cancellationToken) =>
        Run<AgentsService>((agents, userId) => agents.AssignPrinter(userId, agentId, printerId, cancellationToken), cancellationToken);

    public Task<AgentResponse> CreateAgentAsync(Guid workspaceId, string name, CancellationToken cancellationToken) =>
        Run<AgentsService, AgentResponse>((agents, userId) => agents.Create(userId, workspaceId, new CreateAgentRequest(name), cancellationToken), cancellationToken);

    public Task<DashboardResponse> CreateDashboardAsync(Guid workspaceId, CreateDashboardRequest request, CancellationToken cancellationToken) =>
        Run<DashboardsService, DashboardResponse>((dashboards, userId) => dashboards.Create(userId, workspaceId, request, cancellationToken), cancellationToken);

    public Task<PrinterResponse> CreatePrinterAsync(Guid workspaceId, CreatePrinterRequest request, CancellationToken cancellationToken) =>
        Run<PrintersService, PrinterResponse>((printers, userId) => printers.Create(userId, workspaceId, request, cancellationToken), cancellationToken);

    public Task<WorkspaceResponse> CreateWorkspaceAsync(string name, CancellationToken cancellationToken) =>
        Run<WorkspacesService, WorkspaceResponse>((workspaces, userId) => workspaces.Create(userId, new CreateWorkspaceRequest(name), cancellationToken), cancellationToken);

    public Task DeleteDashboardAsync(Guid dashboardId, CancellationToken cancellationToken) =>
        Run<DashboardsService>((dashboards, userId) => dashboards.Delete(userId, dashboardId, cancellationToken), cancellationToken);

    public Task DeletePrinterAsync(Guid printerId, CancellationToken cancellationToken) =>
        Run<PrintersService>((printers, userId) => printers.Delete(userId, printerId, cancellationToken), cancellationToken);

    public Task ExportPrinterProfilesAsync(Guid workspaceId, ExportPrinterProfilesRequest request, Stream destination, CancellationToken cancellationToken) =>
        Run<PrinterProfileFilesService>((files, userId) => files.Export(userId, workspaceId, request, destination, cancellationToken), cancellationToken);

    public Task<IReadOnlyList<AgentResponse>> GetAgentListAsync(Guid workspaceId, CancellationToken cancellationToken) =>
        Run<AgentsService, IReadOnlyList<AgentResponse>>((agents, userId) => agents.GetList(userId, workspaceId, cancellationToken), cancellationToken);

    public Task<IReadOnlyList<DashboardResponse>> GetDashboardListAsync(Guid workspaceId, CancellationToken cancellationToken) =>
        Run<DashboardsService, IReadOnlyList<DashboardResponse>>((dashboards, userId) => dashboards.GetList(userId, workspaceId, cancellationToken), cancellationToken);

    public Task<PrinterResponse> GetPrinterAsync(Guid workspaceId, Guid printerId, CancellationToken cancellationToken) =>
        Run<PrintersService, PrinterResponse>((printers, userId) => printers.GetPrinter(userId, workspaceId, printerId, cancellationToken), cancellationToken);

    public Task<IReadOnlyList<PrinterResponse>> GetPrintersListAsync(Guid workspaceId, GetPrintersQuery query, CancellationToken cancellationToken) =>
        Run<PrintersService, IReadOnlyList<PrinterResponse>>((printers, userId) => printers.GetPrintersList(userId, workspaceId, query, cancellationToken), cancellationToken);

    public Task<IReadOnlyList<PrinterResponse>> ImportPrinterProfilesAsync(Guid workspaceId, ImportPrinterProfilesRequest request, CancellationToken cancellationToken) =>
        Run<PrinterProfileFilesService, IReadOnlyList<PrinterResponse>>((files, userId) => files.Import(userId, workspaceId, request, cancellationToken), cancellationToken);

    public Task<PrinterProfilesFile> ReadPrinterProfilesAsync(Guid workspaceId, Stream content, CancellationToken cancellationToken) =>
        Run<PrinterProfileFilesService, PrinterProfilesFile>((files, userId) => files.ReadFile(userId, workspaceId, content, cancellationToken), cancellationToken);

    public Task<IReadOnlyList<WorkspaceResponse>> GetWorkspaceListAsync(CancellationToken cancellationToken) =>
        Run<WorkspacesService, IReadOnlyList<WorkspaceResponse>>((workspaces, userId) => workspaces.GetList(userId, cancellationToken), cancellationToken);

    public Task<IReadOnlyList<WorkspaceSummaryResponse>> GetWorkspacesSummaryAsync(CancellationToken cancellationToken) =>
        Run<WorkspacesService, IReadOnlyList<WorkspaceSummaryResponse>>((workspaces, userId) => workspaces.GetSummary(userId, cancellationToken), cancellationToken);

    public Task<UserResponse> GetCurrentUserAsync(CancellationToken cancellationToken) =>
        _calls.GetOrCreateUserAsync(cancellationToken);

    public Task<DashboardResponse> SetDefaultDashboardAsync(Guid dashboardId, CancellationToken cancellationToken) =>
        Run<DashboardsService, DashboardResponse>((dashboards, userId) => dashboards.SetDefault(userId, dashboardId, cancellationToken), cancellationToken);

    // Microsoft.Data.Sqlite runs its async methods synchronously, so the save moves off the caller's (UI) thread.
    public Task SetPrinterEnabledAsync(Guid printerId, bool state, CancellationToken cancellationToken) =>
        Task.Run(
            () => Run<PrintersService>((printers, userId) => printers.SetEnabled(userId, printerId, state, cancellationToken), cancellationToken),
            cancellationToken);

    public Task<AgentResponse> UpdateAgentAsync(Guid agentId, string name, CancellationToken cancellationToken) =>
        Run<AgentsService, AgentResponse>((agents, userId) => agents.Update(userId, agentId, new UpdateAgentRequest(name), cancellationToken), cancellationToken);

    public Task<DashboardResponse> UpdateDashboardAsync(Guid dashboardId, UpdateDashboardRequest request, CancellationToken cancellationToken) =>
        Run<DashboardsService, DashboardResponse>((dashboards, userId) => dashboards.Update(userId, dashboardId, request, cancellationToken), cancellationToken);

    public Task<PrinterResponse> UpdateIdentityAsync(Guid printerId, UpdatePrinterIdentityRequest request, CancellationToken cancellationToken) =>
        Run<PrintersService, PrinterResponse>((printers, userId) => printers.UpdateIdentity(userId, printerId, request, cancellationToken), cancellationToken);

    public Task<PrinterResponse> UpdatePrinterAsync(Guid printerId, UpdatePrinterRequest request, CancellationToken cancellationToken) =>
        Run<PrintersService, PrinterResponse>((printers, userId) => printers.Update(userId, printerId, request, cancellationToken), cancellationToken);

    public Task<WorkspaceResponse> UpdateWorkspaceAsync(Guid workspaceId, string name, CancellationToken cancellationToken) =>
        Run<WorkspacesService, WorkspaceResponse>((workspaces, userId) => workspaces.Update(userId, workspaceId, new UpdateWorkspaceRequest(name), cancellationToken), cancellationToken);

    private Task<TResult> Run<TService, TResult>(Func<TService, Guid, Task<TResult>> call, CancellationToken cancellationToken)
        where TService : notnull =>
        _calls.Run(call, cancellationToken);

    private Task Run<TService>(Func<TService, Guid, Task> call, CancellationToken cancellationToken)
        where TService : notnull =>
        _calls.Run(call, cancellationToken);
}
