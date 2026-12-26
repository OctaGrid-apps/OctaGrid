using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Reactive.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Dashboards;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.ViewModels;

public partial class DashboardsViewModel : ViewModelBase, IDialogParticipant
{
    /// <summary>The kind of dashboard created when a workspace has none yet.</summary>
    public const DashboardType DefaultType = DashboardType.List;

    private readonly IPrinterCommandsClient _printerCommands;
    private readonly ConnectorCatalog? _connectors;
    private readonly IPrintHistoryClient? _printHistory;
    private readonly ApplicationState _appState;
    private readonly IDashboardsClient _dashboardsClient;
    private readonly IByteArrayImageCache _imageCache;
    private readonly ILogger<DashboardsViewModel> _logger;
    private readonly ILoggerFactory _loggerFactory;
    private readonly INotificationService? _notifications;
    private readonly IPrintersClient _printersClient;
    private readonly IAppSettingsStore _settings;
    private readonly SemaphoreSlim _loading = new(1, 1);
    private readonly ITemperatureHistoryStore? _temperatureHistories;
    private readonly PrinterWatcher? _watcher;
    private readonly Dictionary<Guid, SeenConditions> _seenConditions = [];
    private List<PrinterDashboardCardViewModel> _allPrinters = [];
    private bool _isStale = true;
    private bool _isUpdatingFilters;
    private Guid? _workspaceId;

    // Cancelled when another workspace is selected, which ends every load of the one before, whatever started it.
    private CancellationTokenSource _selection = new();

    /// <summary>What the user may do in the selected workspace. Buttons for anything else are not shown.</summary>
    public WorkspacePermissions Permissions { get; }

    public DashboardsViewModel(
        IDashboardsClient dashboardsClient,
        IPrintersClient printersClient,
        ApplicationState appState,
        IPrinterCommandsClient printerCommands,
        IByteArrayImageCache imageCache,
        IAppSettingsStore settings,
        INotificationService? notifications = null,
        ILoggerFactory? loggerFactory = null,
        ITemperatureHistoryStore? temperatureHistories = null,
        WorkspacePermissions? permissions = null,
        PrinterWatcher? watcher = null,
        ConnectorCatalog? connectors = null,
        IPrintHistoryClient? printHistory = null)
    {
        _printHistory = printHistory;
        _connectors = connectors;
        _settings = settings;
        Permissions = permissions ?? WorkspacePermissions.Unrestricted;
        _temperatureHistories = temperatureHistories;
        _watcher = watcher;
        var savedStatus = settings.ClientSettings.DashboardStatusFilter;
        // Connecting leads the row: it is where every printer starts, and it empties out as they report.
        StatusFilters = Enum.GetValues<UniversalPrinterState>()
            .OrderBy(state => state != UniversalPrinterState.Connecting)
            .Select(state => new PrinterStatusFilterViewModel(state) { IsSelected = state == savedStatus })
            .ToList();
        foreach (var filter in StatusFilters)
        {
            filter.PropertyChanged += OnStatusFilterChanged;
        }

        _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
        _printerCommands = printerCommands;
        _imageCache = imageCache;
        var logger = _loggerFactory.CreateLogger<DashboardsViewModel>();
        _dashboardsClient = dashboardsClient;
        _printersClient = printersClient;
        _notifications = notifications;
        _appState = appState;
        _logger = logger;
        _appState.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ApplicationState.SelectedWorkspace) && _appState.SelectedWorkspace is not null)
            {
                // It is also set again when it is only renamed or read again.
                if (_appState.SelectedWorkspace.Id != _workspaceId)
                {
                    _selection.Cancel();
                    _selection = new CancellationTokenSource();
                }

                LoadDataCommand.Execute(null);
            }
        };
        // Printers are added, edited and deleted on other pages; the next time this page is shown it loads them again.
        WeakReferenceMessenger.Default.Register<PrinterEntityUpsert>(this, (_, _) => _isStale = true);
        WeakReferenceMessenger.Default.Register<PrinterEntityDelete>(this, (_, _) => _isStale = true);
        // Connectors are read in the background, so they can arrive after the cards were built. The cards are
        // built again then, or they would keep showing a connector as unavailable.
        WeakReferenceMessenger.Default.Register<ConnectorCatalogChanged>(this, (_, _) => _ = ReloadForConnectorsAsync());
        _logger.LogDebug("DashboardsViewModel initialized");
    }

    /// <summary>The connector choices: all printers, then each connector that has a printer on the dashboard.</summary>
    [ObservableProperty]
    public partial ObservableCollection<ConnectorFilterOption> ConnectorOptions { get; set; } = [ConnectorFilterOption.All];

    [ObservableProperty]
    public partial ObservableCollection<DashboardResponse> Dashboards { get; set; } = [];

    /// <summary>Why the last load failed, when that left no cards to show; null otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorMessage { get; private set; }

    public bool HasError => ErrorMessage is not null;

    /// <summary>
    /// True when the last load found no printers in the workspace. False until a load succeeds, so the empty state
    /// does not show while the printers load or when loading them failed.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool HasNoPrinters { get; set; }

    /// <summary>True when the last load found printers in the workspace, but none of them enabled.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool HasOnlyDisabledPrinters { get; set; }

    /// <summary>True when the dashboard has no printer to show, whatever the filter.</summary>
    public bool IsEmpty => HasNoPrinters || HasOnlyDisabledPrinters;

    /// <summary>True when printers exist but the filter hides all of them.</summary>
    [ObservableProperty]
    public partial bool IsFilterHidingAll { get; set; }

    [ObservableProperty]
    public partial ObservableCollection<PrinterDashboardCardViewModel> Printers { get; set; } = [];

    [ObservableProperty]
    public partial ConnectorFilterOption SelectedConnector { get; set; } = ConnectorFilterOption.All;

    [ObservableProperty]
    public partial DashboardResponse? SelectedDashboard { get; set; }

    /// <summary>One selectable badge per printer state, with the number of printers in it.</summary>
    public IReadOnlyList<PrinterStatusFilterViewModel> StatusFilters { get; }

    private UniversalPrinterState? SelectedStatus => StatusFilters.FirstOrDefault(f => f.IsSelected)?.State;

    /// <summary>
    /// The badge a printer counts toward. One that has not reported yet is still connecting, unless its connector is
    /// not loaded: then nothing will ever report for it, and it gets no badge rather than one that never resolves.
    /// </summary>
    private static UniversalPrinterState? BadgeState(PrinterStatusWidget printer) =>
        printer.IsStateKnown ? printer.State
        : printer.IsConnectorAvailable ? UniversalPrinterState.Connecting
        : null;

    private void ApplyFilter()
    {
        var byConnector = _allPrinters
            .Where(p => SelectedConnector?.ConnectorId is null || p.Item.ConnectorId == SelectedConnector.ConnectorId)
            .ToList();

        foreach (var filter in StatusFilters)
        {
            filter.Count = byConnector.Count(p => BadgeState(p.Item) == filter.State);
        }

        // Printers that have not reported yet stay visible, so a restored filter does not blank the page at startup.
        var status = SelectedStatus;
        var visible = byConnector.Where(p => status is null || !p.Item.IsStateKnown || p.Item.State == status).ToList();
        // Replacing the collection re-creates every card view, so only do it when membership changed.
        if (!visible.SequenceEqual(Printers))
        {
            Printers = [with(visible)];
        }

        IsFilterHidingAll = _allPrinters.Count > 0 && visible.Count == 0;
    }

    private void BuildConnectorOptions()
    {
        var names = (_connectors?.Connectors ?? []).ToDictionary(c => c.Id, c => c.DisplayName, StringComparer.OrdinalIgnoreCase);
        var options = new List<ConnectorFilterOption> { ConnectorFilterOption.All };
        options.AddRange(_allPrinters
            .Select(p => p.Item.ConnectorId)
            .Distinct()
            .Select(id => new ConnectorFilterOption(id, names.GetValueOrDefault(id, id)))
            .OrderBy(o => o.DisplayName, StringComparer.CurrentCultureIgnoreCase));

        // A saved connector that has no printers here is treated as "All" without forgetting the saved choice.
        var saved = _settings.ClientSettings.DashboardConnectorFilter;
        _isUpdatingFilters = true;
        try
        {
            ConnectorOptions = [with(options)];
            SelectedConnector = options.FirstOrDefault(o => o.ConnectorId == saved) ?? ConnectorFilterOption.All;
        }
        finally
        {
            _isUpdatingFilters = false;
        }
    }

    private bool IsDashboardSelected() => SelectedDashboard is not null;

    [RelayCommand]
    private Task LoadData(CancellationToken cancellationToken) => LoadSerialized(startOver: false, cancellationToken);

    // Loads run one at a time. Two at once would both build cards from the same old ones,
    // and on an empty workspace both would create the default dashboard.
    private async Task LoadSerialized(bool startOver, CancellationToken commandToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(commandToken, _selection.Token);
        var cancellationToken = linked.Token;
        try
        {
            await _loading.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            _isStale = true;
            _logger.LogInformation("Loading dashboard data was aborted via cancellation token");
            return;
        }

        try
        {
            var workspaceId = _appState.SelectedWorkspace?.Id;
            var workspaceChanged = _workspaceId != workspaceId;
            _workspaceId = workspaceId;
            if (startOver || workspaceChanged)
            {
                foreach (var card in _allPrinters)
                {
                    card.Detach();
                    card.Item.PropertyChanged -= OnPrinterPropertyChanged;
                }

                _allPrinters = [];
            }

            if (workspaceChanged)
            {
                // Nothing of the other workspace may stay on the page, also when this load fails.
                Dashboards = [];
                SelectedDashboard = null;
                HasNoPrinters = false;
                HasOnlyDisabledPrinters = false;
                ErrorMessage = null;
                BuildConnectorOptions();
                ApplyFilter();
            }

            await LoadDataCore(cancellationToken);
        }
        finally
        {
            _loading.Release();
        }
    }

    private async Task LoadDataCore(CancellationToken cancellationToken)
    {
        if (_appState.SelectedWorkspace is null)
        {
            _logger.LogWarning("LoadData skipped: No workspace selected");
            return;
        }

        var workspaceId = _appState.GetWorkspaceId();
        _logger.LogInformation("Loading dashboard data for workspace {WorkspaceId}", workspaceId);

        try
        {
            // Remember the open dashboard before the list is replaced, which can clear the selection.
            var openDashboardId = SelectedDashboard?.Id;

            var response = await _dashboardsClient.GetDashboardListAsync(workspaceId, cancellationToken);
            _logger.LogInformation("Loaded {Count} dashboards for workspace {WorkspaceId}", response.Count, workspaceId);

            if (response.Count == 0)
            {
                _logger.LogInformation("Workspace {WorkspaceId} has no dashboards; provisioning default dashboard", workspaceId);
                const string DefaultDashboardName = "Default";
                var defaultDashboard = await _dashboardsClient.CreateDashboardAsync(
                    workspaceId,
                    new CreateDashboardRequest(DefaultDashboardName, DefaultType),
                    cancellationToken);
                response = [defaultDashboard];
            }

            Dashboards = [with(response)];

            // Stay on the open dashboard; if it is gone (deleted), fall back to the workspace default.
            var next = response.FirstOrDefault(d => d.Id == openDashboardId)
                ?? response.FirstOrDefault(d => d.IsDefault)
                ?? response[0];
            if (next.Id != openDashboardId)
            {
                _logger.LogInformation("Selecting dashboard: {DashboardName} ({DashboardId})", next.Name, next.Id);
            }

            SelectedDashboard = next;

            _logger.LogDebug("Loading enabled printers for workspace {WorkspaceId}", workspaceId);
            // Cleared before the request, so a change that arrives while it runs marks the page stale again.
            _isStale = false;
            var printers = await _printersClient.GetPrintersListAsync(workspaceId, new GetPrintersQuery(Enabled: true), cancellationToken);
            var existing = _allPrinters.ToDictionary(card => card.Item.Id);
            var cards = printers.Select(printer =>
            {
                var isAvailable = IsConnectorAvailable(printer.AgentId, printer.ConnectorId);
                // A card that still fits keeps what it already knows (state, thumbnail), so nothing has to be asked again.
                if (existing.Remove(printer.Id, out var card)
                    && string.Equals(card.Item.ConnectorId, printer.ConnectorId, StringComparison.OrdinalIgnoreCase)
                    && card.Item.AgentId == printer.AgentId
                    && card.Item.IsConnectorAvailable == isAvailable)
                {
                    card.Item.Name = printer.Name;
                    return card;
                }

                if (card is not null)
                {
                    card.Detach();
                    card.Item.PropertyChanged -= OnPrinterPropertyChanged;
                }

                if (!_seenConditions.TryGetValue(printer.Id, out var seen))
                {
                    _seenConditions[printer.Id] = seen = new SeenConditions();
                }

                var created = new PrinterDashboardCardViewModel(new PrinterStatusWidget(seen)
                {
                    Id = printer.Id,
                    Name = printer.Name,
                    ConnectorId = printer.ConnectorId,
                    AgentId = printer.AgentId,
                    IsConnectorAvailable = isAvailable,
                }, _printerCommands, _imageCache, _loggerFactory, temperatureHistory: _temperatureHistories?.GetOrCreate(printer.Id), permissions: Permissions, watcher: _watcher, connectors: _connectors, settings: _settings, notifications: _notifications, printHistory: _printHistory, workspaceId: workspaceId);
                created.Item.PropertyChanged += OnPrinterPropertyChanged;
                return created;
            }).ToList();

            foreach (var removed in existing.Values)
            {
                removed.Detach();
                removed.Item.PropertyChanged -= OnPrinterPropertyChanged;
            }

            _allPrinters = cards;

            // The dashboard shows enabled printers only; asking for all of them tells "none added" from "none enabled".
            var hasAnyPrinter = printers.Count > 0
                || (await _printersClient.GetPrintersListAsync(workspaceId, new GetPrintersQuery(Enabled: null), cancellationToken)).Count > 0;
            HasNoPrinters = !hasAnyPrinter;
            HasOnlyDisabledPrinters = hasAnyPrinter && printers.Count == 0;

            ErrorMessage = null;
            BuildConnectorOptions();
            ApplyFilter();
            _logger.LogInformation("Loaded {Count} printers for workspace {WorkspaceId}", printers.Count, workspaceId);
        }
        catch (OperationCanceledException)
        {
            _isStale = true;
            _logger.LogInformation("Loading dashboard data was aborted via cancellation token");
        }
        catch (Exception ex)
        {
            _isStale = true;
            _logger.LogError(ex, "Failed to load dashboard data for workspace {WorkspaceId}", workspaceId);
            if (_allPrinters.Count == 0)
            {
                HasNoPrinters = false;
                HasOnlyDisabledPrinters = false;
                ErrorMessage = ex is AppException ? ex.Message : "The dashboard could not be loaded.";
                ApplyFilter();
                return;
            }

            throw;
        }
    }

    /// <summary>
    /// Called whenever the page is shown. The cards keep receiving telemetry while the page is hidden, so the data is
    /// only loaded again when something it was built from changed: the printers, or which connectors are loaded.
    /// </summary>
    [RelayCommand]
    private Task Show(CancellationToken cancellationToken)
    {
        if (!_isStale && !ConnectorsChanged())
        {
            return Task.CompletedTask;
        }

        return LoadData(cancellationToken);
    }

    private async Task ReloadForConnectorsAsync()
    {
        if (_appState.SelectedWorkspace is null || !ConnectorsChanged())
        {
            return;
        }

        try
        {
            await LoadData(CancellationToken.None);
        }
        catch (Exception ex)
        {
            // LoadData logged it; the next time the page is shown it tries again.
            _logger.LogDebug(ex, "Reloading the dashboard after the connectors changed failed");
        }
    }

    private bool IsConnectorAvailable(Guid? agentId, string connectorId) => _connectors?.Find(agentId, connectorId) is not null;

    private bool ConnectorsChanged() =>
        _allPrinters.Any(card => card.Item.IsConnectorAvailable != IsConnectorAvailable(card.Item.AgentId, card.Item.ConnectorId));

    /// <summary>Opens the dialog that creates, renames and deletes dashboards and picks the default one.</summary>
    [RelayCommand]
    private async Task ManageDashboards(CancellationToken cancellationToken)
    {
        if (_appState.SelectedWorkspace is null)
        {
            return;
        }

        _logger.LogInformation("Opening the dashboard management dialog");
        var workspaceId = _appState.GetWorkspaceId();
        var viewModel = new ManageDashboardsViewModel(
            _dashboardsClient,
            workspaceId,
            Dashboards,
            _notifications,
            _loggerFactory.CreateLogger<ManageDashboardsViewModel>());

        var changed = await this.ShowOverlayDialogAsync("Manage dashboards", viewModel);
        if (changed == true)
        {
            await LoadData(cancellationToken);
        }
    }

    /// <summary>Shows the printers page, where printers are added and enabled.</summary>
    [RelayCommand]
    private void OpenPrintersPage()
    {
        _logger.LogInformation("Opening the printers page from the dashboard");
        WeakReferenceMessenger.Default.Send(new NavigateToPageRequested(typeof(PrinterListViewModel)));
    }

    private void OnPrinterPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PrinterStatusWidget.State) or nameof(PrinterStatusWidget.IsConnectorAvailable))
        {
            ApplyFilter();
        }
    }

    partial void OnSelectedConnectorChanged(ConnectorFilterOption value)
    {
        // The ComboBox writes null back while its ItemsSource is being replaced.
        if (_isUpdatingFilters || value is null)
        {
            return;
        }

        ApplyFilter();
        _settings.StartUpdate(s => s with { DashboardConnectorFilter = value.ConnectorId }, _logger);
    }

    partial void OnSelectedDashboardChanged(DashboardResponse? oldValue, DashboardResponse? newValue)
    {
        _logger.LogDebug("Selected dashboard changed: {OldDashboard} -> {NewDashboard}", oldValue?.Name ?? "None", newValue?.Name ?? "None");
        RefreshPrintersCommand.NotifyCanExecuteChanged();
    }

    private void OnStatusFilterChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_isUpdatingFilters || e.PropertyName != nameof(PrinterStatusFilterViewModel.IsSelected)
            || sender is not PrinterStatusFilterViewModel changed)
        {
            return;
        }

        // Only one status can be selected at a time; clicking the selected badge again clears the filter.
        _isUpdatingFilters = true;
        try
        {
            if (changed.IsSelected)
            {
                foreach (var other in StatusFilters.Where(f => f != changed))
                {
                    other.IsSelected = false;
                }
            }
        }
        finally
        {
            _isUpdatingFilters = false;
        }

        ApplyFilter();
        _settings.StartUpdate(s => s with { DashboardStatusFilter = SelectedStatus }, _logger);
    }

    [RelayCommand(CanExecute = nameof(IsDashboardSelected))]
    private Task RefreshPrinters(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Refreshing printers triggered");
        // An explicit refresh starts every card over, so each printer is asked for its state again.
        return LoadSerialized(startOver: true, cancellationToken);
    }
}
