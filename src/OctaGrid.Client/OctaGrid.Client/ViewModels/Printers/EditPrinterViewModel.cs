using System.Collections.ObjectModel;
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

namespace OctaGrid.Client.ViewModels;

public partial class EditPrinterViewModel : ViewModelBase, IDialogParticipant<Printer>, IDismissibleDialog
{
    private readonly IPrinterCommandsClient _printerCommands;
    private readonly ILogger<EditPrinterViewModel> _logger;
    private readonly IReadOnlyList<PrinterListItem> _existing;
    private readonly Guid _workspaceId;
    private readonly IReadOnlyList<object?> _initial;
    private readonly IDisposable? _watch;
    private readonly Guid? _savedPrinterId;
    private readonly Func<Printer, CancellationToken, Task>? _save;

    // Above this many found printers, a filter box is offered.
    internal const int FilterThreshold = 8;

    // Everything the last search found; DiscoveredPrinters is what of it is listed.
    private List<DiscoveredPrinterItem> _found = [];
    private bool _searchFailed;

    // Set while the list is rebuilt, so putting the chosen printer back does not fill the form in again.
    private bool _relisting;

    // The name last filled in from a found printer, so choosing another one replaces it but not a name the user typed.
    private string? _suggestedName;

    /// <param name="save">
    /// Saves the printer before the dialog closes, so a refusal keeps what the user entered. Without it the caller saves
    /// the dialog's result.
    /// </param>
    public EditPrinterViewModel(
        PrinterViewModel printer,
        Guid workspaceId,
        IPrinterCommandsClient printerCommands,
        ConnectorCatalog? connectors = null,
        ILogger<EditPrinterViewModel>? logger = null,
        IReadOnlyList<PrinterListItem>? existingPrinters = null,
        WorkspacePermissions? permissions = null,
        Guid? agentId = null,
        PrinterWatcher? watcher = null,
        Func<Printer, CancellationToken, Task>? save = null)
    {
        _save = save;
        Item = printer;
        Item.MustReenterSecrets = !(permissions ?? WorkspacePermissions.Unrestricted).CanExportPrinterSecrets;
        _existing = existingPrinters ?? [];
        _workspaceId = workspaceId;
        _printerCommands = printerCommands;
        _logger = logger ?? NullLogger<EditPrinterViewModel>.Instance;
        // Agents may have different versions of a connector; the printer's own agent is the one that will use the settings.
        // Another agent's description must not decide which saved values are secrets, so without its own the printer's connector
        // is left out and the form keeps what was saved.
        Connectors = connectors?.Connectors
            .Select(c => connectors.Find(agentId, c.Id) ?? c)
            .Where(c => agentId is null
                || !string.Equals(c.Id, Item.ConnectorId, StringComparison.OrdinalIgnoreCase)
                || connectors.Find(agentId, c.Id) is not null)
            .ToList() ?? [];
        Item.SetConnectors(Connectors);

        if (string.IsNullOrWhiteSpace(Item.ConnectorId) && Connectors.Count > 0)
        {
            Item.ConnectorId = Connectors[0].Id;
        }
        Item.PropertyChanged += OnItemPropertyChanged;
        Item.ErrorsChanged += OnItemErrorsChanged;
        Item.FieldsChanged += OnItemFieldsChanged;
        _initial = Entered();

        _savedPrinterId = Item.SavedPrinterId;
        if (_savedPrinterId is { } printerId && (permissions ?? WorkspacePermissions.Unrestricted).CanManagePrinters)
        {
            WeakReferenceMessenger.Default.Register<PrinterTelemetryData, Guid>(this, printerId, OnTelemetry);

            // Registered first, so the state that watching returns reaches this dialog.
            _watch = watcher?.Watch(printerId);
        }
    }

    /// <summary>
    /// What the saved printer waits for the user to trust before it is connected again, or null. Only set for users who
    /// may trust it.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIdentityToTrust))]
    [NotifyCanExecuteChangedFor(nameof(TrustIdentityCommand))]
    public partial PrinterCondition? IdentityCondition { get; private set; }

    public bool HasIdentityToTrust => IdentityCondition is not null;

    /// <summary>How trusting the certificate went, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTrustMessage))]
    public partial string? TrustMessage { get; private set; }

    public bool HasTrustMessage => TrustMessage is not null;

    private void OnTelemetry(object recipient, PrinterTelemetryData message)
    {
        var waiting = message.Value.Conditions.FirstOrDefault(c => c.IdentityToTrust is not null);
        if (waiting?.IdentityToTrust != IdentityCondition?.IdentityToTrust || waiting?.Message != IdentityCondition?.Message)
        {
            IdentityCondition = waiting;
            if (waiting is not null)
            {
                TrustMessage = null;
            }
        }
    }

    [RelayCommand(CanExecute = nameof(HasIdentityToTrust))]
    private async Task TrustIdentity(CancellationToken cancellationToken)
    {
        if (_savedPrinterId is not { } printerId || IdentityCondition?.IdentityToTrust is not { } identity)
        {
            return;
        }

        TrustMessage = null;
        var confirm = new ConfirmViewModel(
            $"The printer now shows this certificate:\n{identity}",
            "Trust new certificate",
            "OctaGrid will sign in to whatever shows this certificate with the printer's saved credentials. Continue only if you know why it changed, for example after a firmware update or a replaced printer.");
        if (await this.ShowOverlayDialogAsync("Trust new certificate?", confirm) != true)
        {
            return;
        }

        try
        {
            await _printerCommands.TrustPrinterIdentityAsync(printerId, identity, cancellationToken);

            // Another certificate can have appeared meanwhile, and this must not read as if that one were trusted.
            if (IdentityCondition is null || IdentityCondition.IdentityToTrust == identity)
            {
                TrustMessage = "The certificate is trusted.";
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Dialog closed: nothing to show.
        }
        catch (AppException ex)
        {
            TrustMessage = ex.Message;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Trusting the new certificate of printer {PrinterId} failed", printerId);
            TrustMessage = "Trusting the certificate failed. See the log for details.";
        }
    }

    private void OnItemFieldsChanged(object? sender, EventArgs e) => TestConnectionCommand.NotifyCanExecuteChanged();

    private void OnItemErrorsChanged(object? sender, System.ComponentModel.DataErrorsChangedEventArgs e)
    {
        TestConnectionCommand.NotifyCanExecuteChanged();
    }

    public bool HasTestResult => !string.IsNullOrWhiteSpace(TestResultMessage);

    [ObservableProperty]
    public partial bool IsTesting { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TestConnectionCommand))]
    public partial PrinterViewModel Item { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDiscoverPrinters))]
    public partial IReadOnlyList<ConnectorDescriptor> Connectors { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTestResult))]
    public partial string? TestResultMessage { get; set; }

    // Reuses the printer-state brushes (green/red already mean "good"/"bad" there) instead of
    // introducing a second success/error color pair just for this.
    public string TestResultStateKey => TestSucceeded ? "Printing" : "Error";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TestResultStateKey))]
    public partial bool TestSucceeded { get; set; }

    /// <summary>
    /// The id of the chosen connector, spelled as the list has it. The list sets null when the printer's connector is not
    /// available; the printer keeps its connector then.
    /// </summary>
    public string? SelectedConnectorId
    {
        get => Item.Connector?.Id ?? Item.ConnectorId;
        set
        {
            if (value is not null && !string.Equals(value, Item.ConnectorId, StringComparison.OrdinalIgnoreCase))
            {
                Item.ConnectorId = value;
            }
        }
    }

    public bool CanTestPrinterConnection() => Item.CanTestConnection();

    /// <summary>True when one of the connectors can look for printers on the network.</summary>
    public bool CanDiscoverPrinters => Connectors.Any(c => c.Capabilities.HasFlag(ConnectorCapabilities.Discovery));

    /// <summary>The printers the last search found that <see cref="HideAddedPrinters"/> and <see cref="DiscoveryFilter"/> let through.</summary>
    public ObservableCollection<DiscoveredPrinterItem> DiscoveredPrinters { get; } = [];

    public bool HasDiscoveredPrinters => DiscoveredPrinters.Count > 0;

    public bool HasDiscoveryMessage => !string.IsNullOrWhiteSpace(DiscoveryMessage);

    /// <summary>True when the last search found printers that are already saved, so hiding them is offered.</summary>
    public bool HasAddedPrinters => _found.Any(p => p.IsAdded);

    /// <summary>True when the last search found so many printers that the list is easier to filter than to scroll.</summary>
    public bool CanFilterDiscoveredPrinters => _found.Count > FilterThreshold;

    [ObservableProperty]
    public partial bool IsDiscovering { get; set; }

    /// <summary>Why the list shows no printers: none were found, all of them are hidden, or the search failed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDiscoveryMessage))]
    public partial string? DiscoveryMessage { get; set; }

    /// <summary>Leaves out the found printers that are already saved. On by default: they are rarely the ones looked for.</summary>
    [ObservableProperty]
    public partial bool HideAddedPrinters { get; set; } = true;

    /// <summary>Text a found printer's name, model or address must contain to be listed.</summary>
    [ObservableProperty]
    public partial string? DiscoveryFilter { get; set; }

    /// <summary>The found printer the form was filled in from.</summary>
    [ObservableProperty]
    public partial DiscoveredPrinterItem? SelectedDiscoveredPrinter { get; set; }

    partial void OnHideAddedPrintersChanged(bool value) => ShowFound();

    partial void OnDiscoveryFilterChanged(string? value) => ShowFound();

    partial void OnSelectedDiscoveredPrinterChanged(DiscoveredPrinterItem? value)
    {
        if (value is not null && !_relisting)
        {
            UseDiscoveredPrinter(value.Printer);
        }
    }

    /// <summary>Fills in the connector, its settings and, unless the user named the printer, the name.</summary>
    private void UseDiscoveredPrinter(DiscoveredPrinter printer)
    {
        Item.ConnectorId = printer.ConnectorId;
        Item.UseSuggestedSettings(printer.SuggestedSettings);
        if (string.IsNullOrWhiteSpace(Item.Name) || Item.Name == _suggestedName)
        {
            Item.Name = printer.Name;
            _suggestedName = printer.Name;
        }
    }

    /// <summary>
    /// The saved printer a found one already is, among those of the same connector. Settings that name the printer
    /// itself, such as a serial number, decide: a printer that moved to a new address is still the same one, and one
    /// that took over another's old address is not. Only when the two share none of those does the address decide.
    /// The printer being edited is not counted.
    /// </summary>
    private PrinterListItem? SavedAs(DiscoveredPrinter printer)
    {
        var suggested = printer.SuggestedSettings.Where(s => !string.IsNullOrWhiteSpace(s.Value)).ToList();
        var identity = suggested.Where(s => !SameText(s.Value, printer.Address)).ToList();
        var address = suggested.Where(s => SameText(s.Value, printer.Address)).ToList();
        return _existing.FirstOrDefault(saved =>
        {
            if (saved.Id == Item.Id || !string.Equals(saved.ConnectorId, printer.ConnectorId, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var shared = identity.Where(s => HasValue(saved, s.Key)).ToList();
            return shared.Count > 0
                ? shared.All(s => SameText(saved.Settings[s.Key], s.Value))
                : address.Any(s => HasValue(saved, s.Key) && SameText(saved.Settings[s.Key], s.Value));
        });

        static bool HasValue(PrinterListItem saved, string key) =>
            saved.Settings.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value);

        static bool SameText(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private bool Matches(DiscoveredPrinterItem item) =>
        string.IsNullOrWhiteSpace(DiscoveryFilter)
        || item.Name.Contains(DiscoveryFilter.Trim(), StringComparison.CurrentCultureIgnoreCase)
        || item.Detail.Contains(DiscoveryFilter.Trim(), StringComparison.CurrentCultureIgnoreCase);

    /// <summary>Lists the found printers that are not hidden or filtered out, and says why when none is left.</summary>
    private void ShowFound()
    {
        var selected = SelectedDiscoveredPrinter;
        _relisting = true;
        try
        {
            DiscoveredPrinters.Clear();
            foreach (var item in _found.Where(p => !(HideAddedPrinters && p.IsAdded) && Matches(p)))
            {
                DiscoveredPrinters.Add(item);
            }

            // The form keeps what the user changed after choosing, and what the chosen printer filled in even when it
            // is no longer listed.
            SelectedDiscoveredPrinter = selected is not null && DiscoveredPrinters.Contains(selected) ? selected : null;
        }
        finally
        {
            _relisting = false;
        }
        OnPropertyChanged(nameof(HasDiscoveredPrinters));
        OnPropertyChanged(nameof(HasAddedPrinters));
        OnPropertyChanged(nameof(CanFilterDiscoveredPrinters));

        if (_searchFailed || IsDiscovering)
        {
            return;
        }

        var added = _found.Count(p => p.IsAdded);
        DiscoveryMessage = _found.Count == 0
            ? "No printers found. Check that they are turned on and on the same network as this computer."
            : DiscoveredPrinters.Count > 0
                ? null
                : !string.IsNullOrWhiteSpace(DiscoveryFilter)
                    ? $"No printer found matches \u201c{DiscoveryFilter.Trim()}\u201d."
                    : added == 1
                        ? "The printer found is already added."
                        : $"All {added} printers found are already added.";
    }

    [RelayCommand]
    private async Task DiscoverPrinters(CancellationToken cancellationToken)
    {
        IsDiscovering = true;
        _searchFailed = false;
        DiscoveryMessage = null;
        _found = [];
        DiscoveryFilter = null;
        ShowFound();
        try
        {
            var found = await _printerCommands.DiscoverPrintersAsync(_workspaceId, agentId: null, cancellationToken);
            _found = found
                .Select(printer => (Printer: printer, Connector: Connectors.FirstOrDefault(c => string.Equals(c.Id, printer.ConnectorId, StringComparison.OrdinalIgnoreCase))))
                .Where(p => p.Connector is not null)
                .Select(p => new DiscoveredPrinterItem(p.Printer, p.Connector!.DisplayName, SavedAs(p.Printer)?.Name))
                .ToList();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Dialog closed mid-search: nothing to show.
        }
        catch (AppException ex)
        {
            _searchFailed = true;
            DiscoveryMessage = ex.Message;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Looking for printers on the network failed");
            _searchFailed = true;
            DiscoveryMessage = "Looking for printers failed. See the log for details.";
        }
        finally
        {
            IsDiscovering = false;
        }

        if (!cancellationToken.IsCancellationRequested)
        {
            ShowFound();
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        _logger.LogDebug("EditPrinter dialog cancelled by user");
        Cleanup();
        this.ReturnResultFromOverlayDialog(null);
    }

    bool IDismissibleDialog.CanDismiss => !ConfirmCommand.IsRunning;

    bool IDismissibleDialog.HasUnsavedChanges => !Entered().SequenceEqual(_initial);

    void IDismissibleDialog.Dismiss() => Cancel();

    /// <summary>Why the printer was not saved, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSaveError))]
    public partial string? SaveError { get; private set; }

    public bool HasSaveError => SaveError is not null;

    [RelayCommand]
    private async Task Confirm(CancellationToken cancellationToken)
    {
        SaveError = null;
        if (!Item.ValidateAll() || Item.AskForKeptSecretsAgain())
        {
            return;
        }

        _logger.LogDebug("EditPrinter dialog confirmed for printer '{PrinterName}' ({ConnectorId})",
            Item.Name, Item.ConnectorId);
        var printer = Item.ToPrinter();
        if (_save is not null && !await TrySaveAsync(_save, printer, cancellationToken))
        {
            return;
        }

        Cleanup();
        this.ReturnResultFromOverlayDialog(printer);
    }

    // False when the dialog stays open with SaveError, or was closed meanwhile.
    private async Task<bool> TrySaveAsync(Func<Printer, CancellationToken, Task> save, Printer printer, CancellationToken cancellationToken)
    {
        string error;
        try
        {
            await save(printer, cancellationToken);
            return !cancellationToken.IsCancellationRequested;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (ConflictException)
        {
            // Saving over the newer printer is not offered: the form knows neither its settings nor its saved secrets.
            error = "This printer was changed by someone else while you were editing it, so nothing was saved. What you entered is still here. To apply it to the changed printer, close this form and edit the printer again.";
        }
        catch (AppException ex)
        {
            _logger.LogWarning(ex, "Printer {PrinterId} was not saved", _savedPrinterId);
            error = PrinterListViewModel.Describe(ex);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Saving printer {PrinterId} failed", _savedPrinterId);
            error = "Saving the printer failed. See the log for details.";
        }

        if (!cancellationToken.IsCancellationRequested)
        {
            SaveError = error;
        }

        return false;
    }

    // The form as typed, so a value that cannot be read yet also counts as a change.
    private IReadOnlyList<object?> Entered() =>
    [
        Item.Name, Item.ConnectorId, Item.IsEnabled,
        .. Item.Fields.SelectMany(f => new object?[] { f.Key, f.Value, f.IsSavedValueRemoved }),
    ];

    private void Cleanup()
    {
        TestConnectionCommand.Cancel();
        DiscoverPrintersCommand.Cancel();
        TrustIdentityCommand.Cancel();
        ConfirmCommand.Cancel();
        WeakReferenceMessenger.Default.UnregisterAll(this);
        _watch?.Dispose();
        if (Item is not null)
        {
            Item.ErrorsChanged -= OnItemErrorsChanged;
            Item.FieldsChanged -= OnItemFieldsChanged;
            Item.PropertyChanged -= OnItemPropertyChanged;
        }
    }

    private void OnItemPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Item.ConnectorId))
        {
            OnPropertyChanged(nameof(SelectedConnectorId));
            OnPropertyChanged(nameof(CanTestPrinterConnection));
        }
    }

    [RelayCommand(CanExecute = nameof(CanTestPrinterConnection))]
    private async Task TestConnection(CancellationToken cancellationToken)
    {
        IsTesting = true;
        TestResultMessage = null;
        try
        {
            var result = await _printerCommands.TestConnectionAsync(
                _workspaceId, Item.ConnectorId, Item.CollectSettings(), Item.SavedPrinterId, agentId: null, cancellationToken);
            TestSucceeded = result.Success;
            TestResultMessage = result.Success ? "Connected successfully." : result.Error ?? "Connection failed.";
        }
        catch (OperationCanceledException)
        {
            // Dialog closed mid-test — nothing to show.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Connection test threw an exception for connector {ConnectorId}", Item.ConnectorId);
            TestSucceeded = false;
            TestResultMessage = ex.Message;
        }
        finally
        {
            IsTesting = false;
        }
    }
}
