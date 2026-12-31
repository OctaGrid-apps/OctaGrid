using OctaGrid.Client.Contracts;
using OctaGrid.Protocol;
using OctaGrid.Protocol.Agents;
using OctaGrid.Protocol.Places;
using OctaGrid.Protocol.Printers;
using OctaGrid.Protocol.Workspaces;

namespace OctaGrid.Client.DesignTime;

/// <summary>
/// One in-memory client that backs every client interface with sample data.
/// Used by the XAML designer (through <see cref="DesignData"/>) and by tests; never by the running app.
/// </summary>
internal sealed class DesignOctaGridClient : IUsersClient, IWorkspacesClient, IPrintersClient, IAgentsClient, IPlacesClient
{
    public static readonly Guid DefaultWorkspaceId = Guid.Parse("00000000-0000-0000-0000-000000000001");
    public static readonly Guid DesignAgentId = Guid.Parse("00000000-0000-0000-0000-0000000000b1");
    public static readonly Guid VoronPrinterId = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    public static readonly Guid BambuPrinterId = Guid.Parse("00000000-0000-0000-0000-0000000000a2");

    private static readonly PlaceRowResponse TopShelf = new(Guid.Parse("00000000-0000-0000-0000-0000000000c1"), 3);
    private static readonly PlaceRowResponse BottomShelf = new(Guid.Parse("00000000-0000-0000-0000-0000000000c2"), 3);

    private static readonly PlaceResponse Rack = new(
        Guid.Parse("00000000-0000-0000-0000-000000000003"),
        "Rack A",
        PlaceKind.Rack,
        [TopShelf, BottomShelf],
        [new PlacedPrinterResponse(VoronPrinterId, TopShelf.Id, 1)],
        1);

    private static readonly IReadOnlyList<string> NoSecretKeys = [];
    private static readonly IReadOnlyDictionary<string, string> NoSettings = new Dictionary<string, string>();
    private static readonly IReadOnlyDictionary<string, string> VoronSettings = new Dictionary<string, string> { ["url"] = "192.168.1.50:7125" };

    /// <summary>False for a workspace without printers, as a new user sees it.</summary>
    public bool HasPrinters { get; init; } = true;

    public Task AssignPrinterAsync(Guid agentId, Guid printerId, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task<AgentResponse> CreateAgentAsync(Guid workspaceId, string name, CancellationToken cancellationToken) =>
        Task.FromResult(new AgentResponse(Guid.NewGuid(), name, AgentLifecycleState.Active, "octa_dev_token", 1) { Connection = AgentConnectionState.Online });

    public Task<PrinterResponse> CreatePrinterAsync(Guid workspaceId, CreatePrinterRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(new PrinterResponse(Guid.NewGuid(), request.Name, request.ConnectorId, request.Settings, [.. request.Secrets.Keys], request.Enabled, 1));

    public Task<WorkspaceResponse> CreateWorkspaceAsync(string name, CancellationToken cancellationToken) =>
        Task.FromResult(new WorkspaceResponse(DefaultWorkspaceId, name, 1));

    public Task DeletePrinterAsync(Guid printerId, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task ExportPrinterProfilesAsync(Guid workspaceId, ExportPrinterProfilesRequest request, Stream destination, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task<IReadOnlyList<PrinterResponse>> ImportPrinterProfilesAsync(Guid workspaceId, ImportPrinterProfilesRequest request, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<PrinterResponse>>([]);

    public Task<PrinterProfilesFile> ReadPrinterProfilesAsync(Guid workspaceId, Stream content, CancellationToken cancellationToken) =>
        Task.FromResult(new PrinterProfilesFile(PrinterProfilesFile.FormatName, PrinterProfilesFile.CurrentVersion, DateTimeOffset.UnixEpoch, []));

    public Task<IReadOnlyList<AgentResponse>> GetAgentListAsync(Guid workspaceId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<AgentResponse>>([
            new AgentResponse(DesignAgentId, "Local Agent", AgentLifecycleState.Active, "octa_local_token", 1) { Connection = AgentConnectionState.Online }
        ]);

    public Task<IReadOnlyList<PlaceResponse>> GetPlaceListAsync(Guid workspaceId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<PlaceResponse>>(HasPrinters ? [Rack] : []);

    public Task<PrinterResponse> GetPrinterAsync(Guid workspaceId, Guid printerId, CancellationToken cancellationToken) =>
        Task.FromResult(new PrinterResponse(printerId, "Voron 2.4", "octagrid.moonraker", VoronSettings, NoSecretKeys, true, 1));

    public Task<IReadOnlyList<PrinterResponse>> GetPrintersListAsync(Guid workspaceId, GetPrintersQuery query, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<PrinterResponse>>(!HasPrinters ? [] : [
            new PrinterResponse(VoronPrinterId, "Voron 2.4", "octagrid.moonraker", VoronSettings, NoSecretKeys, true, 1),
            new PrinterResponse(BambuPrinterId, "Bambu Lab X1C", "octagrid.bambu-mqtt", new Dictionary<string, string> { ["url"] = "192.168.1.51" }, NoSecretKeys, true, 1)
        ]);

    public Task<IReadOnlyList<WorkspaceResponse>> GetWorkspaceListAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<WorkspaceResponse>>([
            new WorkspaceResponse(DefaultWorkspaceId, "Default Workspace", 1)
        ]);

    public Task<IReadOnlyList<WorkspaceSummaryResponse>> GetWorkspacesSummaryAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<WorkspaceSummaryResponse>>([
            new WorkspaceSummaryResponse(DefaultWorkspaceId, "Default Workspace", "Owner", 1, 1, 2)
        ]);

    public Task<UserResponse> GetCurrentUserAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new UserResponse(Guid.NewGuid(), "Design User", "design@octagrid.local"));

    public Task SetPrinterEnabledAsync(Guid printerId, bool state, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task<AgentResponse> UpdateAgentAsync(Guid agentId, string name, CancellationToken cancellationToken) =>
        Task.FromResult(new AgentResponse(agentId, name, AgentLifecycleState.Active, "octa_local_token", 1) { Connection = AgentConnectionState.Online });

    public Task<PlaceResponse> CreatePlaceAsync(Guid workspaceId, CreatePlaceRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(new PlaceResponse(
            Guid.NewGuid(), request.Name, request.Kind, [.. request.RowPositions.Select(p => new PlaceRowResponse(Guid.NewGuid(), p))], [], 1));

    public Task DeletePlaceAsync(Guid placeId, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task PlacePrinterAsync(Guid printerId, PlacePrinterRequest request, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task UnplacePrinterAsync(Guid printerId, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task<PlaceResponse> UpdatePlaceAsync(Guid placeId, UpdatePlaceRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(Rack with { Name = request.Name, Rows = [.. request.Rows.Select(r => new PlaceRowResponse(r.Id ?? Guid.NewGuid(), r.Positions))] });

    public Task<PrinterResponse> UpdateIdentityAsync(Guid printerId, UpdatePrinterIdentityRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(new PrinterResponse(printerId, "Voron 2.4", "octagrid.moonraker", VoronSettings, NoSecretKeys, true, 1));

    public Task<PrinterResponse> UpdatePrinterAsync(Guid printerId, UpdatePrinterRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(new PrinterResponse(printerId, request.Name ?? string.Empty, request.ConnectorId ?? string.Empty, request.Settings ?? NoSettings, [.. (request.Secrets ?? NoSettings).Keys], request.Enabled, 1));

    public Task<WorkspaceResponse> UpdateWorkspaceAsync(Guid workspaceId, string name, CancellationToken cancellationToken) =>
        Task.FromResult(new WorkspaceResponse(workspaceId, name, 1));
}
