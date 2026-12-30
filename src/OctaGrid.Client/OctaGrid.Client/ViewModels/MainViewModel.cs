using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Protocol.Dashboards;
using OctaGrid.Protocol.Permissions;

namespace OctaGrid.Client.ViewModels;

public partial class MainViewModel : ViewModelBase, IDialogParticipant
{
    private readonly IAppSettingsStore _appSettings;
    private readonly IDashboardsClient _dashboardsClient;
    private readonly ILibraryClient _libraryClient;
    private bool _isLibraryAvailable;
    private readonly ILogger<MainViewModel> _logger;
    private readonly INotificationService _notifications;
    private readonly IWorkspacesClient _workspacesClient;

    public MainViewModel(
        IWorkspacesClient workspacesClient,
        IDashboardsClient dashboardsClient,
        ILibraryClient libraryClient,
        IAppSettingsStore appSettings,
        ApplicationState appState,
        INotificationService notifications,
        DashboardsViewModel dashboardsPage,
        PrinterListViewModel printersPage,
        LibraryViewModel libraryPage,
        PrintHistoryViewModel historyPage,
        AgentListViewModel agentsPage,
        WorkspaceListViewModel workspacesPage,
        SettingsViewModel settingsPage,
        ILogger<MainViewModel>? logger = null,
        ICameraWindows? cameraWindows = null)
    {
        _notifications = notifications;
        DashboardsPage = dashboardsPage;
        PrintersPage = printersPage;
        LibraryPage = libraryPage;
        HistoryPage = historyPage;
        _libraryClient = libraryClient;
        AgentsPage = agentsPage;
        WorkspacesPage = workspacesPage;
        SettingsPage = settingsPage;
        _workspacesClient = workspacesClient;
        _dashboardsClient = dashboardsClient;
        _appSettings = appSettings;
        AppStateService = appState;
        _logger = logger ?? NullLogger<MainViewModel>.Instance;

        WeakReferenceMessenger.Default.Register<WorkspaceEntityChanged>(this, HandleWorkspaceChanged);
        WeakReferenceMessenger.Default.Register<OpenPrinterPageRequested>(this, (_, message) =>
            PrinterPage = new PrinterPageViewModel(
                message.Card,
                () => PrinterPage = null,
                _appSettings,
                _notifications,
                HistoryPage.ForPrinter(message.Card.Item.Id, message.Card.Item.Name),
                cameraWindows,
                AppStateService));
        WeakReferenceMessenger.Default.Register<NavigateToPageRequested>(this, (_, message) =>
            SelectedPage = Pages.FirstOrDefault(page => page.GetType() == message.PageViewModelType) ?? SelectedPage);

        AppStateService.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(ApplicationState.IsUpdateAvailable))
            {
                IsUpdateAvailable = AppStateService.IsUpdateAvailable;
            }
            else if (e.PropertyName == nameof(ApplicationState.SelectedWorkspace))
            {
                OnPropertyChanged(nameof(IsLibraryVisible));
            }
        };
    }

    /// <summary>The page shown under "Agents" (Remote mode).</summary>
    public AgentListViewModel AgentsPage { get; }

    [ObservableProperty]
    public partial ApplicationState AppStateService { get; set; }

    /// <summary>
    /// The library is shown when the backend has one and the user may manage the files of the workspace: everything in
    /// it needs that permission, reading included.
    /// </summary>
    public bool IsLibraryVisible =>
        _isLibraryAvailable && WorkspacePermissions.Allows(AppStateService.SelectedWorkspace?.Permissions, Permission.ManageFiles);

    /// <summary>The page shown under "History".</summary>
    public PrintHistoryViewModel HistoryPage { get; }

    /// <summary>The page shown under "Library".</summary>
    public LibraryViewModel LibraryPage { get; }

    /// <summary>The page shown under "Dashboard"; given to the navigation item as its data context.</summary>
    public DashboardsViewModel DashboardsPage { get; }

    public bool IsRemoteMode => _appSettings.StartupSettings.Mode == ClientMode.Remote;

    [ObservableProperty]
    public partial bool IsUpdateAvailable { get; set; }

    /// <summary>
    /// The printer page opened on top of the current navigation page, or null. Choosing an item in the rail
    /// clears it, and the page's back button does too, so the page the user came from is shown again unchanged.
    /// </summary>
    [ObservableProperty]
    public partial PrinterPageViewModel? PrinterPage { get; set; }

    // The page closes by its back button or by choosing something in the rail; either way it must stop listening.
    partial void OnPrinterPageChanged(PrinterPageViewModel? oldValue, PrinterPageViewModel? newValue) => oldValue?.Stop();

    private IEnumerable<ViewModelBase> Pages => [DashboardsPage, PrintersPage, HistoryPage, LibraryPage, AgentsPage, WorkspacesPage, SettingsPage];

    /// <summary>The page shown under "Printers".</summary>
    public PrinterListViewModel PrintersPage { get; }

    /// <summary>The view model of the page selected in the navigation rail. Setting it selects that page.</summary>
    [ObservableProperty]
    public partial object? SelectedPage { get; set; }

    /// <summary>The page shown under "Settings".</summary>
    public SettingsViewModel SettingsPage { get; }

    [ObservableProperty]
    public partial ObservableCollection<Workspace> Workspaces { get; set; } = [];

    /// <summary>The page shown under "Workspaces" (Remote mode).</summary>
    public WorkspaceListViewModel WorkspacesPage { get; }

    private async Task CreateDefaultEntities(CancellationToken cancellationToken)
    {
        const string DefaultWorkspaceName = "Default";
        const string DefaultDashboardName = "Default";

        // No agent is created here: Local mode's backend provisions its own agent, and a remote agent is paired.
        _logger.LogInformation("No workspaces found; provisioning default workspace '{WorkspaceName}' and dashboard '{DashboardName}'",
            DefaultWorkspaceName, DefaultDashboardName);

        var workspaceResponse = await _workspacesClient.CreateWorkspaceAsync(DefaultWorkspaceName, cancellationToken);
        var ws = new Workspace()
        {
            Id = workspaceResponse.Id,
            Name = workspaceResponse.Name,
            Permissions = workspaceResponse.Permissions
        };
        Workspaces.Add(ws);
        AppStateService.SelectedWorkspace = ws;

        var dashboards = await _dashboardsClient.GetDashboardListAsync(workspaceResponse.Id, cancellationToken);
        if (dashboards.Count == 0)
        {
            _ = await _dashboardsClient.CreateDashboardAsync(
                workspaceResponse.Id,
                new CreateDashboardRequest(DefaultDashboardName, DashboardsViewModel.DefaultType),
                cancellationToken);
        }
    }

    private async void HandleWorkspaceChanged(object recipient, WorkspaceEntityChanged message)
    {
        try
        {
            await LoadData(CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to reload workspaces after WorkspaceEntityChanged ({WorkspaceId})", message.Value.EntityId);
        }
    }

    [RelayCommand]
    private async Task LoadData(CancellationToken cancellationToken)
    {
        try
        {
            await LoadWorkspacesAsync(cancellationToken);
            _isLibraryAvailable = await _libraryClient.IsAvailableAsync(cancellationToken);
            OnPropertyChanged(nameof(IsLibraryVisible));

            // Watches the printers from the start, for the dot on "Printers". A failure is logged by the page itself.
            if (AppStateService.SelectedWorkspace is not null)
            {
                _ = PrintersPage.LoadDataCommand.ExecuteAsync(null).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }

            // The designer has no overlay layer to show the dialog in, and nobody to answer it.
            if (!Avalonia.Controls.Design.IsDesignMode && !_appSettings.ClientSettings.IsSafetyDisclaimerAccepted)
            {
                _logger.LogInformation("Safety disclaimer has not been accepted yet; displaying SafetyDisclaimerView");
                var disclaimerViewModel = new SafetyDisclaimerViewModel(null);
                var accepted = await this.ShowOverlayDialogAsync("Safety Warning & Disclaimer", disclaimerViewModel);
                if (accepted)
                {
                    await _appSettings.UpdateAsync(s => s with { IsSafetyDisclaimerAccepted = true }, cancellationToken);
                }
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("MainViewModel LoadData aborted via cancellation token");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load workspaces in MainViewModel");
            throw;
        }
    }

    private async Task LoadWorkspacesAsync(CancellationToken cancellationToken)
    {
        var response = await _workspacesClient.GetWorkspaceListAsync(cancellationToken);
        Workspaces = [with(response.Select(w => new Workspace()
        {
            Id = w.Id,
            Name = w.Name,
            Permissions = w.Permissions
        }))];

        _logger.LogDebug("Loaded {WorkspaceCount} workspace(s)", Workspaces.Count);

        if (Workspaces.Count == 1)
        {
            AppStateService.SelectedWorkspace = Workspaces.First();
            return;
        }

        if (Workspaces.Count > 1)
        {
            var defaultWorkspaceId = _appSettings.ClientSettings.DefaultWorkspace;
            if (defaultWorkspaceId.HasValue)
            {
                var workspace = Workspaces.FirstOrDefault(w => w.Id == defaultWorkspaceId);
                AppStateService.SelectedWorkspace = workspace ?? Workspaces.First();
            }
            else
            {
                AppStateService.SelectedWorkspace = Workspaces.First();
            }
            return;
        }

        await CreateDefaultEntities(cancellationToken);
    }
}
