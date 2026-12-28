using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Messaging;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.ViewModels;

public partial class PrinterListViewModel : ViewModelBase, IDialogParticipant
{
    // By id, because a reload or a change notification replaces a printer's row while its switch is being saved.
    private readonly HashSet<Guid> _changingEnabled = [];

    // By id, because the rows are replaced on every edit and reload while what a printer reported still holds.
    private readonly Dictionary<Guid, WatchedPrinter> _watched = [];

    // A read or a load that began before a printer was deleted still returns it. Ids are never used again.
    private readonly HashSet<Guid> _deleted = [];

    // The latest change of each printer since the first of the running loads began: their answers can be older.
    private readonly Dictionary<Guid, EntityChanged> _changedWhileLoading = [];
    private int _runningLoads;

    private readonly IPrinterCommandsClient _printerCommands;
    private readonly IAgentsClient? _agents;
    private readonly IAppSettingsStore? _appSettings;
    private readonly ConnectorCatalog? _connectors;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ApplicationState _appState;
    private readonly ILogger<PrinterListViewModel> _logger;
    private readonly INotificationService _notification;
    private readonly IPrintersClient _printersClient;
    private readonly PrinterWatcher? _watcher;
    private Guid? _workspaceId;

    // Stays set when a load fails or a workspace is selected, so the page loads again for every workspace after that.
    private bool _loadRequested;

    /// <summary>What the user may do in the selected workspace. Buttons for anything else are not shown.</summary>
    public WorkspacePermissions Permissions { get; }

    public PrinterListViewModel(
        IPrintersClient printersClient,
        INotificationService notification,
        ApplicationState appState,
        IPrinterCommandsClient printerCommands,
        ILoggerFactory? loggerFactory = null,
        WorkspacePermissions? permissions = null,
        ConnectorCatalog? connectors = null,
        IAgentsClient? agents = null,
        PrinterWatcher? watcher = null,
        IAppSettingsStore? appSettings = null)
    {
        _appSettings = appSettings;
        _watcher = watcher;
        _connectors = connectors;
        _agents = agents;
        _printersClient = printersClient;
        Permissions = permissions ?? WorkspacePermissions.Unrestricted;
        _notification = notification;
        _appState = appState;
        _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
        _logger = _loggerFactory.CreateLogger<PrinterListViewModel>();
        _printerCommands = printerCommands;
        WeakReferenceMessenger.Default.Register<PrinterEntityUpsert>(this, HandlePrinterEntityUpsert);
        WeakReferenceMessenger.Default.Register<PrinterEntityDelete>(this, HandlePrinterEntityDelete);
        // Connectors are read in the background, so they can arrive after the rows were built.
        WeakReferenceMessenger.Default.Register<ConnectorCatalogChanged>(this, (_, _) => RefreshConnectors());
        _workspaceId = appState.SelectedWorkspace?.Id;
        _appState.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ApplicationState.SelectedWorkspace))
            {
                HandleWorkspaceSelected();
            }
        };
    }

    private bool IsExpertMode => _appSettings?.ClientSettings.IsExpertMode ?? false;

    [ObservableProperty]
    public partial ObservableCollection<PrinterListItem> Printers { get; set; } = [];

    /// <summary>How many printers the workspace has, or null until a load has succeeded.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPrinters), nameof(HasNoPrinters), nameof(PrinterCountText))]
    public partial int? PrinterCount { get; private set; }

    public bool HasPrinters => PrinterCount > 0;

    /// <summary>True once a load has found that the workspace has no printers; false while that is not known.</summary>
    public bool HasNoPrinters => PrinterCount == 0;

    public string PrinterCountText => PrinterCount == 1 ? "1 printer" : $"{PrinterCount ?? 0} printers";

    private void UpdatePrinterCount() => PrinterCount = Printers.Count;

    /// <summary>True when a printer was found somewhere else than its saved address.</summary>
    public bool HasAddressChanges => Printers.Any(row => row.LiveState?.SuggestedAddress is not null);

    private PrinterListItem ToListItem(PrinterResponse printer)
    {
        var item = printer.ToPrinterListItem(_connectors?.Find(printer.AgentId, printer.ConnectorId));
        return item with
        {
            Saved = printer,
            LiveState = item.Enabled && item.IsConnectorAvailable ? Watch(printer) : null,
            IsChangingEnabled = _changingEnabled.Contains(printer.Id),
        };
    }

    private WatchedPrinterState Watch(PrinterResponse printer)
    {
        if (_watched.TryGetValue(printer.Id, out var watched)
            && watched.AgentId == printer.AgentId
            && string.Equals(watched.ConnectorId, printer.ConnectorId, StringComparison.OrdinalIgnoreCase))
        {
            return watched.State;
        }

        // What another agent or connector reported says nothing about the printer now.
        watched?.State.Dispose();
        var state = new WatchedPrinterState(printer.Id, _watcher);
        state.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(WatchedPrinterState.SuggestedAddress))
            {
                OnPropertyChanged(nameof(HasAddressChanges));
            }
        };
        _watched[printer.Id] = new WatchedPrinter(printer.AgentId, printer.ConnectorId, state);
        return state;
    }

    // Called after the rows changed: a printer that was disabled or removed, or lost its connector, has no row with a state.
    private void ReleaseUnusedWatches()
    {
        var used = Printers.Where(row => row.LiveState is not null).Select(row => row.Id).ToHashSet();
        foreach (var (printerId, watched) in _watched.Where(pair => !used.Contains(pair.Key)).ToList())
        {
            watched.State.Dispose();
            _watched.Remove(printerId);
        }

        OnPropertyChanged(nameof(HasAddressChanges));
    }

    private void RefreshConnectors()
    {
        for (var i = 0; i < Printers.Count; i++)
        {
            if (Printers[i] is not { Saved: { } saved } row)
            {
                continue;
            }

            // Replacing a row closes its open menu, so only rows that look different are replaced.
            var refreshed = ToListItem(saved);
            if (refreshed.IsConnectorAvailable != row.IsConnectorAvailable
                || refreshed.ConnectorName != row.ConnectorName
                || refreshed.Address != row.Address)
            {
                Printers[i] = refreshed;
            }
        }

        ReleaseUnusedWatches();
    }

    private void HandleWorkspaceSelected()
    {
        // The selected workspace is also set again when it is only renamed or read again.
        if (_workspaceId == _appState.SelectedWorkspace?.Id)
        {
            return;
        }

        _workspaceId = _appState.SelectedWorkspace?.Id;
        Printers = [];
        PrinterCount = null;
        ReleaseUnusedWatches();
        if (_loadRequested && _workspaceId is not null)
        {
            LoadDataCommand.Execute(null);
        }
    }

    private void SetChangingEnabled(Guid printerId, bool changing)
    {
        if (changing)
        {
            _changingEnabled.Add(printerId);
        }
        else
        {
            _changingEnabled.Remove(printerId);
        }

        foreach (var row in Printers.Where(p => p.Id == printerId))
        {
            row.IsChangingEnabled = changing;
        }
    }

    // Several printers can be switched at once; the view locks only the row that is being saved. No cancellation token:
    // the command would cancel the save of the first printer when a second one is switched.
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ChangePrinterEnabled(PrinterListItem printer)
    {
        SetChangingEnabled(printer.Id, true);
        try
        {
            _logger.LogInformation("Changing printer {PrinterId} ('{PrinterName}') enabled state to {Enabled}",
                printer.Id, printer.Name, printer.Enabled);
            await _printersClient.SetPrinterEnabledAsync(printer.Id, printer.Enabled, CancellationToken.None);
            _notification.ShowSuccess(printer.Name, printer.Enabled ? "Printer enabled." : "Printer disabled.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to change enabled state for printer {PrinterId}", printer.Id);
            throw;
        }
        finally
        {
            SetChangingEnabled(printer.Id, false);
        }
    }

    [RelayCommand]
    private async Task CreatePrinter(CancellationToken cancellationToken)
    {
        var printerViewModel = new EditPrinterViewModel(
            new PrinterViewModel(new Printer()), _appState.GetWorkspaceId(), _printerCommands, _connectors, _loggerFactory.CreateLogger<EditPrinterViewModel>(),
            Printers.ToList());

        var result = await this.ShowOverlayDialogAsync("Create new printer", printerViewModel);
        if (result is null)
        {
            return;
        }

        var workspaceId = _appState.GetWorkspaceId();

        try
        {
            _logger.LogInformation("Creating printer '{PrinterName}' ({ConnectorId}) in workspace {WorkspaceId}",
                result.Name, result.ConnectorId, workspaceId);
            var request = new CreatePrinterRequest(result.Name, result.ConnectorId, result.Settings, result.Secrets, result.Enabled);
            _ = await _printersClient.CreatePrinterAsync(workspaceId, request, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to create printer '{PrinterName}' in workspace {WorkspaceId}", result.Name, workspaceId);
            throw;
        }
    }

    [RelayCommand]
    private async Task DeletePrinter(PrinterListItem printer, CancellationToken cancellationToken)
    {
        var confirm = new ConfirmViewModel(
            string.Empty,
            "Delete printer",
            $"Delete \"{printer.Name}\"? Its settings and saved credentials are removed. Its print history is kept. This cannot be undone.");
        if (await this.ShowOverlayDialogAsync("Delete printer", confirm) == true)
        {
            try
            {
                _logger.LogInformation("Deleting printer {PrinterId} ('{PrinterName}')", printer.Id, printer.Name);
                await _printersClient.DeletePrinterAsync(printer.Id, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Failed to delete printer {PrinterId} ('{PrinterName}')", printer.Id, printer.Name);
                throw;
            }
        }
    }

    [RelayCommand]
    private Task EditPrinter(PrinterListItem printer, CancellationToken cancellationToken) =>
        ShowEditDialogAsync(printer, newAddress: null, cancellationToken);

    /// <summary>Explains that a printer was found at a new address, and saves that address if the user asks to.</summary>
    [RelayCommand]
    private async Task ShowAddressChange(PrinterListItem printer, CancellationToken cancellationToken)
    {
        if (printer.LiveState?.SuggestedAddress is not { } found)
        {
            return;
        }

        var workspaceId = _appState.GetWorkspaceId();
        var saved = await _printersClient.GetPrinterAsync(workspaceId, printer.Id, cancellationToken);
        // The finding belongs to the configuration the row showed.
        if (_workspaceId != workspaceId || saved.Version != printer.Version)
        {
            return;
        }

        var connector = _connectors?.Find(saved.AgentId, saved.ConnectorId);
        // The session reports the old finding until it restarts with the saved address.
        if (PrinterDisplay.Address(connector, saved.Settings) == found)
        {
            return;
        }

        var canUpdate = Permissions.CanManagePrinters && connector is not null;
        // Changing where saved secrets are sent takes entering them again, for a user who may not read them.
        var mustEdit = !Permissions.CanExportPrinterSecrets && saved.SecretKeys is { Count: > 0 };

        var dialog = new ConfirmViewModel(
            $"{saved.Name} is saved with the address {PrinterDisplay.Address(connector, saved.Settings)}, but OctaGrid found it at {found}.\n\n"
                + "It's connected now. Until you update the saved address, connecting can take longer.",
            !canUpdate ? string.Empty : mustEdit ? "Edit printer" : "Update address",
            cancelText: canUpdate ? "Not now" : "Close");
        if (!await ShowAddressDialog(dialog) || !canUpdate || _workspaceId != workspaceId)
        {
            return;
        }

        if (mustEdit)
        {
            await ShowEditDialogAsync(printer, found, cancellationToken);
            return;
        }

        _logger.LogInformation("Updating the address of printer {PrinterId} ('{PrinterName}')", saved.Id, saved.Name);
        var settings = new Dictionary<string, string>([.. saved.Settings]) { [PrinterDisplay.AddressKey(connector)] = found };
        try
        {
            _ = await _printersClient.UpdatePrinterAsync(
                saved.Id, new UpdatePrinterRequest(saved.Name, saved.ConnectorId, settings, null, saved.Version, saved.Enabled), cancellationToken);
            _notification.ShowSuccess(saved.Name, "Address updated.");
        }
        catch (ConflictException)
        {
            await ReloadRowAsync(saved.Id);
            throw;
        }
    }

    /// <summary>Shows the dialog about a changed address. Replaced in tests, where no one closes a dialog.</summary>
    internal Func<ConfirmViewModel, Task<bool>> ShowAddressDialog
    {
        get => field ??= async dialog => await this.ShowOverlayDialogAsync("Printer address changed", dialog) == true;
        set;
    }

    /// <summary>Shows the dialog that edits a printer. Replaced in tests, where no one closes a dialog.</summary>
    internal Func<EditPrinterViewModel, Task> ShowEditDialog
    {
        get => field ??= async editor => await this.ShowOverlayDialogAsync("Edit printer", editor);
        set;
    }

    private async Task ShowEditDialogAsync(PrinterListItem printer, string? newAddress, CancellationToken cancellationToken)
    {
        var workspaceId = _appState.GetWorkspaceId();
        // The rows do not know which secrets are saved.
        var saved = await _printersClient.GetPrinterAsync(workspaceId, printer.Id, cancellationToken);
        if (_workspaceId != workspaceId)
        {
            return;
        }

        var printerViewModel = new EditPrinterViewModel(new PrinterViewModel(new Printer()
        {
            Id = saved.Id,
            Name = saved.Name,
            Settings = [with(saved.Settings)],
            ConnectorId = saved.ConnectorId,
            Enabled = saved.Enabled,
            SavedSecretKeys = saved.SecretKeys ?? [],
        }), workspaceId, _printerCommands, _connectors, _loggerFactory.CreateLogger<EditPrinterViewModel>(),
            Printers.ToList(), Permissions, saved.AgentId, _watcher, SaveAsync);

        // Set after the dialog took note of the saved values, so closing it asks about the unsaved address.
        if (newAddress is not null && saved.Version == printer.Version)
        {
            var key = PrinterDisplay.AddressKey(_connectors?.Find(saved.AgentId, saved.ConnectorId));
            if (printerViewModel.Item.Fields.FirstOrDefault(f => f.Key == key) is { } field)
            {
                field.Value = newAddress;
            }
        }

        await ShowEditDialog(printerViewModel);

        async Task SaveAsync(Printer result, CancellationToken cancellationToken)
        {
            _logger.LogInformation("Updating printer {PrinterId} ('{PrinterName}', {ConnectorId})",
                printer.Id, result.Name, result.ConnectorId);
            try
            {
                _ = await _printersClient.UpdatePrinterAsync(printer.Id, new UpdatePrinterRequest(result.Name, result.ConnectorId, result.Settings, result.Secrets, saved.Version, result.Enabled), cancellationToken);
            }
            catch (ConflictException)
            {
                // The change notification of this row may be late or lost.
                await ReloadRowAsync(printer.Id);
                throw;
            }
        }
    }

    /// <summary>
    /// Asks which printers to export and whether with their secrets and custom actions, then where to save the file, and writes it. Reports the
    /// outcome to the user and never throws: a half-written file is removed.
    /// </summary>
    /// <param name="pickTarget">Opens the save picker with a suggested file name; null when the user cancelled it.</param>
    [RelayCommand]
    private async Task ExportPrinters(Func<string, Task<FileSaveTarget?>> pickTarget, CancellationToken cancellationToken)
    {
        var printers = Printers.ToList();
        if (printers.Count == 0)
        {
            return;
        }

        var request = await this.ShowOverlayDialogAsync("Export printers", new ExportPrintersViewModel(printers, Permissions, IsExpertMode));
        if (request is null)
        {
            return;
        }

        var target = await pickTarget(request.IncludeSecrets ? "octagrid-printers-with-secrets.json" : "octagrid-printers.json");
        if (target is not null)
        {
            await WriteExportAsync(request, target, cancellationToken);
        }
    }

    /// <summary>
    /// Writes the export to where the user chose and reports the outcome. Never throws: a target it emptied and could not
    /// finish is removed, and one it could not open is left alone.
    /// </summary>
    internal async Task WriteExportAsync(ExportPrinterProfilesRequest request, FileSaveTarget target, CancellationToken cancellationToken)
    {
        var workspaceId = _appState.GetWorkspaceId();
        var targetOpened = false;
        var saved = false;
        try
        {
            _logger.LogInformation("Exporting {PrinterCount} printer(s) from workspace {WorkspaceId}, IncludeSecrets={IncludeSecrets}, IncludeActions={IncludeActions}",
                request.PrinterIds.Count, workspaceId, request.IncludeSecrets, request.IncludeActions);
            await using (var destination = await target.OpenAsync())
            {
                targetOpened = true;
                await _printersClient.ExportPrinterProfilesAsync(workspaceId, request, destination, cancellationToken);
            }

            saved = true;
            _notification.ShowSuccess("Printers exported", request.PrinterIds.Count == 1 ? "1 printer was saved to the file." : $"{request.PrinterIds.Count} printers were saved to the file.");
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Exporting printers from workspace {WorkspaceId} was cancelled", workspaceId);
        }
        catch (AppException ex)
        {
            _logger.LogWarning("Printers were not exported from workspace {WorkspaceId}: {Reason}", workspaceId, ex.Title);
            _notification.ShowError("Printers not exported", Describe(ex));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to export printers from workspace {WorkspaceId}", workspaceId);
            _notification.ShowError("Printers not exported", "Something went wrong. Check the folder you chose, then try again.");
        }
        finally
        {
            // Only a target this export opened was emptied; one that could not be opened still holds the user's file.
            if (targetOpened && !saved && target.DeleteAsync is { } delete)
            {
                try
                {
                    await delete();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Could not remove the unfinished printer export");
                }
            }
        }
    }

    /// <summary>
    /// Reads a printer profile file the user picked, lets them choose what to import and enter missing secrets, and creates
    /// the printers. Reports the outcome to the user and never throws.
    /// </summary>
    /// <param name="pickFile">Opens the file picker and the chosen file; null when the user cancelled it. Disposed here.</param>
    [RelayCommand]
    private async Task ImportPrinters(Func<Task<Stream?>> pickFile, CancellationToken cancellationToken)
    {
        var workspaceId = _appState.GetWorkspaceId();
        try
        {
            PrinterProfilesFile file;
            await using (var content = await pickFile())
            {
                if (content is null)
                {
                    return;
                }

                file = await _printersClient.ReadPrinterProfilesAsync(workspaceId, content, cancellationToken);
            }

            var agents = _agents is null
                ? []
                : (await _agents.GetAgentListAsync(workspaceId, cancellationToken)).Select(a => new ImportAgentChoice(a.Id, a.Name)).ToList();
            var existing = Printers.Select(p => p.Name);
            var choice = new ImportPrintersViewModel(
                file,
                existing,
                agents,
                agentId => agentId is { } id ? _connectors?.ForAgent(id) ?? [] : _connectors?.Connectors ?? [],
                Permissions,
                IsExpertMode);
            var request = await this.ShowOverlayDialogAsync("Import printers", choice);
            if (request is null)
            {
                return;
            }

            _logger.LogInformation("Importing {PrinterCount} printer(s) into workspace {WorkspaceId}", request.Printers.Count, workspaceId);
            var created = await _printersClient.ImportPrinterProfilesAsync(workspaceId, request, cancellationToken);
            _notification.ShowSuccess("Printers imported", created.Count == 1 ? "1 printer was added." : $"{created.Count} printers were added.");
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Importing printers into workspace {WorkspaceId} was cancelled", workspaceId);
        }
        catch (AppException ex)
        {
            _logger.LogWarning("Printers were not imported into workspace {WorkspaceId}: {Reason}", workspaceId, ex.Title);
            _notification.ShowError("Printers not imported", Describe(ex));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to import printers into workspace {WorkspaceId}", workspaceId);
            _notification.ShowError("Printers not imported", "Something went wrong. The details are in the log.");
        }
    }

    // A validation failure with several problems has a message that only says there are some; each problem names its printer.
    internal static string Describe(AppException ex) =>
        ex is ValidationException validation
            ? string.Join(Environment.NewLine, validation.Failures.Values.SelectMany(m => m))
            : ex.Message;

    private void HandlePrinterEntityDelete(object recipient, PrinterEntityDelete message)
    {
        _deleted.Add(message.Value.EntityId);
        var printer = Printers.FirstOrDefault(p => p.Id == message.Value.EntityId);
        if (printer is not null)
        {
            Printers.Remove(printer);
            UpdatePrinterCount();
            ReleaseUnusedWatches();
        }
    }

    private async void HandlePrinterEntityUpsert(object recipient, PrinterEntityUpsert message)
    {
        if (_runningLoads > 0)
        {
            _changedWhileLoading[message.Value.EntityId] = message.Value;
        }

        await UpdateRowAsync(message.Value);
    }

    private Task UpdateRowAsync(EntityChanged change) =>
        Printers.Any(p => p.Id == change.EntityId && p.Version >= change.Version) ? Task.CompletedTask : ReloadRowAsync(change.EntityId);

    // Reports its own failures and never throws.
    private async Task ReloadRowAsync(Guid printerId)
    {
        // Until a load has succeeded there are no rows to update.
        if (_appState.SelectedWorkspace is null || PrinterCount is null || _deleted.Contains(printerId))
        {
            return;
        }

        var wasListed = Printers.Any(p => p.Id == printerId);
        try
        {
            var workspaceId = _appState.GetWorkspaceId();
            var response = await _printersClient.GetPrinterAsync(workspaceId, printerId, CancellationToken.None);
            if (_workspaceId != workspaceId || PrinterCount is null || _deleted.Contains(printerId))
            {
                return;
            }

            // The rows can have changed while the printer was read.
            var current = Printers.FirstOrDefault(p => p.Id == response.Id);
            if (current is not null)
            {
                if (current.Version > response.Version)
                {
                    return;
                }

                Printers[Printers.IndexOf(current)] = ToListItem(response);
            }
            else if (!wasListed)
            {
                Printers.Add(ToListItem(response));
                UpdatePrinterCount();
            }

            ReleaseUnusedWatches();
        }
        catch (NotFoundException)
        {
            // Deleted since, which its own notification handles, or a printer of another workspace.
            _logger.LogDebug("Ignored a change of printer {PrinterId}, which is not in the selected workspace", printerId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to read the changed printer {PrinterId}", printerId);
        }
    }

    [RelayCommand]
    private async Task LoadData(CancellationToken cancellationToken)
    {
        _loadRequested = true;
        if (_appState.SelectedWorkspace is null)
        {
            _logger.LogWarning("PrinterListViewModel LoadData skipped: no workspace selected");
            return;
        }

        var workspaceId = _appState.GetWorkspaceId();
        _runningLoads++;
        try
        {
            var response = await _printersClient.GetPrintersListAsync(workspaceId, new GetPrintersQuery(Enabled: null), cancellationToken);
            // A newer load cancels this one, but its answer can still arrive. It is used only while no load has succeeded.
            if (_workspaceId != workspaceId || (cancellationToken.IsCancellationRequested && PrinterCount is not null))
            {
                return;
            }

            // A row changed while the list was read can be newer than the list.
            var rows = Printers.ToDictionary(row => row.Id);
            var items = response
                .Where(p => !_deleted.Contains(p.Id))
                .Select(p => rows.TryGetValue(p.Id, out var row) && row.Version > p.Version ? row : ToListItem(p));
            Printers = [with(items)];
            UpdatePrinterCount();
            ReleaseUnusedWatches();
            _logger.LogDebug("Loaded {PrinterCount} printer(s) for workspace {WorkspaceId}", response.Count, workspaceId);
            await Task.WhenAll(_changedWhileLoading.Values.ToList().Select(UpdateRowAsync));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to load printers for workspace {WorkspaceId}", workspaceId);
            throw;
        }
        finally
        {
            _runningLoads--;
            if (_runningLoads == 0)
            {
                _changedWhileLoading.Clear();
            }
        }
    }

    private sealed record WatchedPrinter(Guid? AgentId, string ConnectorId, WatchedPrinterState State);
}
