using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Messaging;
using OctaGrid.Protocol.PrintHistory;

namespace OctaGrid.Client.ViewModels;

public partial class PrinterDashboardCardViewModel : ViewModelBase, IDialogParticipant
{
    // How long a just-started file name is kept while the printer still reports an idle state.
    private static readonly TimeSpan StartGrace = TimeSpan.FromSeconds(30);

    // A printer can come online before its connector has read everything it offers (Klipper's macros), so pinned actions
    // it did not list are asked for again a few times.
    private const int PinnedActionsAttempts = 5;
    private static readonly TimeSpan PinnedActionsRetry = TimeSpan.FromSeconds(2);

    // The running job's time is shown to the second.
    private static readonly TimeSpan RunningForTick = TimeSpan.FromSeconds(1);

    private readonly IPrinterCommandsClient _printerCommands;
    private readonly ConnectorCatalog? _connectors;
    private readonly IByteArrayImageCache _imageCache;
    private readonly ILogger<PrinterDashboardCardViewModel> _logger;
    private readonly ILoggerFactory _loggerFactory;
    private readonly INotificationService? _notifications;
    private readonly IPrintHistoryClient? _printHistory;
    private readonly Guid _workspaceId;

    // The timer ticks on a thread of its own; what it shows is changed on the thread that created the card.
    private readonly SynchronizationContext? _uiContext;

    // Where the file lists keep the chosen sort order; without it they open newest first.
    private readonly IAppSettingsStore? _settings;
    private readonly TimeProvider _timeProvider;
    private readonly IDisposable? _watch;
    private readonly PrinterWatcher? _watcher;
    private string? _previousFileName;

    // The job and state the thumbnail was last asked for. Asking on every report would read the printer's storage
    // several times a second while a job without a picture runs.
    private (string? FileName, UniversalPrinterState State) _thumbnailAskedFor;
    private DateTimeOffset _startedAt;
    private string? _startedFileName;

    // The start of the running job as the print history saw it, for a printer that does not report its elapsed time.
    private bool _jobRunning;
    private DateTimeOffset? _jobStart;
    private int _jobStartRequest;
    private ITimer? _runningForTimer;
    private int _pinnedActionsRequest;
    private bool _detached;

    public PrinterDashboardCardViewModel(
        PrinterStatusWidget item,
        IPrinterCommandsClient printerCommands,
        IByteArrayImageCache imageCache,
        ILoggerFactory? loggerFactory = null,
        TimeProvider? timeProvider = null,
        TemperatureHistory? temperatureHistory = null,
        WorkspacePermissions? permissions = null,
        PrinterWatcher? watcher = null,
        ConnectorCatalog? connectors = null,
        IAppSettingsStore? settings = null,
        INotificationService? notifications = null,
        IPrintHistoryClient? printHistory = null,
        Guid workspaceId = default)
    {
        _printHistory = printHistory;
        _workspaceId = workspaceId;
        _uiContext = SynchronizationContext.Current;
        _connectors = connectors;
        _settings = settings;
        _notifications = notifications;
        _timeProvider = timeProvider ?? TimeProvider.System;
        TemperatureHistory = temperatureHistory ?? new TemperatureHistory(_timeProvider);
        Item = item;
        Permissions = permissions ?? WorkspacePermissions.Unrestricted;
        _printerCommands = printerCommands;
        _imageCache = imageCache;
        _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
        _logger = _loggerFactory.CreateLogger<PrinterDashboardCardViewModel>();
        AskToStart = ShowStartDialogAsync;
        ShowEventsDialog = events => this.ShowOverlayDialogAsync($"{Item.Name} events", events);

        WeakReferenceMessenger.Default.Register<PrinterTelemetryData, Guid>(this, item.Id, HandlePrinterTelemetry);
        WeakReferenceMessenger.Default.Register<PrintJobEntityChanged>(this, HandlePrintJobChanged);
        WeakReferenceMessenger.Default.Register<PrinterEntityUpsert>(this, HandlePrinterChanged);
        WeakReferenceMessenger.Default.Register<PrinterActionsChangedData, Guid>(this, item.Id, (_, _) => OnActionsChanged());

        PinnedActions = new PrinterActionsViewModel(
            item.Id, printerCommands, Permissions, _loggerFactory.CreateLogger<PrinterActionsViewModel>(), notifications, timeProvider: _timeProvider)
        {
            PrinterName = () => Item.Name,
            State = item.State,
        };
        RefreshPinnedActions();

        // Registered first, so the state that watching returns reaches this card.
        _watcher = watcher;
        _watch = watcher?.Watch(item.Id);
    }

    /// <summary>The printer matches the filters of the dashboard.</summary>
    [ObservableProperty]
    public partial bool MatchesFilter { get; set; } = true;

    /// <summary>Where the card is among the dashboard's cards, from 0.</summary>
    [ObservableProperty]
    public partial int SortIndex { get; set; }

    [ObservableProperty]
    public partial PrinterStatusWidget Item { get; private set; }

    /// <summary>
    /// The recent temperatures of this printer. They are collected from telemetry by the app and handed to the card, because
    /// the card itself is created again when the printer changes or the workspace is reloaded.
    /// </summary>
    public TemperatureHistory TemperatureHistory { get; }

    /// <summary>The temperatures the printer reported last, as the chart lists them. A new list only when they changed.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<ChartSensor> Sensors { get; private set; } = [];

    /// <summary>What the user may do with this printer. Buttons for anything else are not shown.</summary>
    public WorkspacePermissions Permissions { get; }

    /// <summary>The connector's display name, or its id while the printer's agent offers no connector with that id.</summary>
    internal string ConnectorName =>
        Connector?.DisplayName ?? Item.ConnectorId;

    /// <summary>True when the printer's connector can report a console. Printers without one show no Console tab.</summary>
    internal bool SupportsConsole => Supports(ConnectorCapabilities.Console);

    /// <summary>True when the printer's connector can send a copy of a file on the printer.</summary>
    internal bool SupportsFileDownload => Supports(ConnectorCapabilities.FileDownload);

    /// <summary>True when the printer's connector can take commands typed in its console (the console must report as well).</summary>
    internal bool SupportsConsoleCommands => Supports(ConnectorCapabilities.Console | ConnectorCapabilities.ConsoleCommands);

    /// <summary>True when the printer's connector offers actions (a light, macros). Printers without them show no Actions card.</summary>
    internal bool SupportsActions => Supports(ConnectorCapabilities.Actions);

    /// <summary>True when the printer's connector can run actions users write: it takes their G-code itself, or through its console.</summary>
    internal bool SupportsUserActions => Supports(ConnectorCapabilities.UserActions) || SupportsConsoleCommands;

    /// <summary>The printer's pinned actions, the first few of which the card shows.</summary>
    public PrinterActionsViewModel PinnedActions { get; }

    /// <summary>The pinned actions could not be read although the printer is online, and there are no earlier ones to show.</summary>
    [ObservableProperty]
    public partial bool HasPinnedActionsError { get; private set; }

    /// <summary>
    /// Reads the pinned actions again, after something that can change them: which are pinned, how they look, whether a
    /// toggle is on.
    /// </summary>
    [RelayCommand]
    internal void RefreshPinnedActions() => _ = LoadPinnedActionsAsync();

    // A running load reads once more instead of being replaced, so a printer that reports often cannot keep it from ending.
    private void OnActionsChanged()
    {
        if (PinnedActions.LoadCommand.IsRunning)
        {
            PinnedActions.Refresh();
            return;
        }

        RefreshPinnedActions();
    }

    private async Task LoadPinnedActionsAsync()
    {
        var request = ++_pinnedActionsRequest;
        HasPinnedActionsError = false;
        if (_detached || !Item.IsConnectorAvailable || !(SupportsActions || SupportsUserActions))
        {
            return;
        }

        for (var attempt = 0; attempt < PinnedActionsAttempts; attempt++)
        {
            if (attempt > 0)
            {
                await Task.Delay(PinnedActionsRetry, _timeProvider);
                if (_detached || request != _pinnedActionsRequest)
                {
                    return;
                }
            }

            await PinnedActions.LoadCommand.ExecuteAsync(null).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);

            // An offline printer is asked again once it is back.
            if (request != _pinnedActionsRequest || IsOffline(Item.State) || (!PinnedActions.HasLoadError && !PinnedActions.IsMissingPinned))
            {
                return;
            }
        }

        HasPinnedActionsError = PinnedActions is { HasLoadError: true, HasDashboardActions: false };
    }

    private static bool IsOffline(UniversalPrinterState state) =>
        state is UniversalPrinterState.Offline or UniversalPrinterState.Connecting;

    private void HandlePrinterChanged(object recipient, PrinterEntityUpsert message)
    {
        if (message.Value.EntityId == Item.Id)
        {
            RefreshPinnedActions();
        }
    }

    /// <summary>The actions of this printer, for the printer page. Loads nothing until asked.</summary>
    internal PrinterActionsViewModel CreateActionsViewModel() =>
        new(Item.Id, _printerCommands, Permissions, _loggerFactory.CreateLogger<PrinterActionsViewModel>(), _notifications, SupportsUserActions, _timeProvider)
        {
            State = Item.State,
        };

    /// <summary>The console of this printer, for the printer page. Loads nothing until asked.</summary>
    internal PrinterConsoleViewModel CreateConsoleViewModel() =>
        new(Item.Id, _printerCommands, _loggerFactory.CreateLogger<PrinterConsoleViewModel>(), SupportsConsoleCommands, Permissions, _watcher);

    /// <summary>The history of this printer, for the dialog and for the printer page. Loads nothing until asked.</summary>
    internal PrinterEventsViewModel CreateEventsViewModel() =>
        new(Item.Id, Item.Name, _printerCommands, _loggerFactory.CreateLogger<PrinterEventsViewModel>());

    /// <summary>Whether the connector can show cameras. The printer itself is asked when its page opens.</summary>
    internal bool SupportsCamera => Supports(ConnectorCapabilities.Camera);

    /// <summary>Creates the camera card for the printer page. It sends no requests until it is loaded.</summary>
    internal PrinterCameraViewModel CreateCameraViewModel(IAppSettingsStore settings, ICameraWindows? windows, ApplicationState? appState) =>
        new(Item.Id, () => Item.Name, _printerCommands, settings, _loggerFactory.CreateLogger<PrinterCameraViewModel>(), windows, appState, _timeProvider);

    /// <summary>The motion card of this printer, for the printer page.</summary>
    internal PrinterMotionViewModel CreateMotionViewModel() =>
        new(Item.Id, Supports(ConnectorCapabilities.Motion), _printerCommands, _loggerFactory.CreateLogger<PrinterMotionViewModel>())
        {
            State = Item.State,
            IsChangingFilament = Item.IsChangingFilament,
        };

    /// <summary>Extrudes and retracts this printer's filament, for the printer page.</summary>
    internal PrinterExtrusionViewModel CreateExtrusionViewModel() =>
        new(Item.Id, Supports(ConnectorCapabilities.Extrusion), _printerCommands, _loggerFactory.CreateLogger<PrinterExtrusionViewModel>())
        {
            State = Item.State,
            IsChangingFilament = Item.IsChangingFilament,
            Nozzle = Item.ActiveNozzle,
        };

    /// <summary>Sets this printer's temperatures, for the printer page.</summary>
    internal PrinterTemperatureViewModel CreateTemperatureViewModel() =>
        new(Item.Id, Supports(ConnectorCapabilities.TemperatureControl), _printerCommands, _loggerFactory.CreateLogger<PrinterTemperatureViewModel>(), _notifications)
        {
            State = Item.State,
            IsChangingFilament = Item.IsChangingFilament,
        };

    /// <summary>Sets the filament in this printer's slots, for the printer page.</summary>
    internal PrinterFilamentViewModel CreateFilamentViewModel() =>
        new(Item, Supports(ConnectorCapabilities.FilamentEditing), Connector?.FilamentTypes ?? [], _printerCommands,
            _loggerFactory.CreateLogger<PrinterFilamentViewModel>(), _notifications);

    /// <summary>The temperature chart of this printer, for the printer page.</summary>
    internal TemperatureChartViewModel CreateTemperatureChartViewModel(IAppSettingsStore settings) =>
        new(TemperatureHistory, settings, Sensors, _loggerFactory.CreateLogger<TemperatureChartViewModel>());

    /// <summary>Has <see cref="TemperatureHistory"/> filled in, for a chart. The card itself does not draw it.</summary>
    internal IDisposable? WatchHistory() => _watcher?.Watch(Item.Id, withHistory: true);

    /// <summary>The files on this printer, for the file dialog and for the printer page. Loads nothing until asked.</summary>
    internal FilePickerViewModel CreateFilesViewModel() =>
        new(Item.Id, _printerCommands, _imageCache, _loggerFactory.CreateLogger<FilePickerViewModel>(), Permissions, _settings, _notifications);

    private void HandlePrinterTelemetry(object recipient, PrinterTelemetryData message)
    {
        var temperatures = MainTemperatures.Of(message.Value);
        Item.ShowTemperatures(temperatures);
        Item.ActiveNozzle = MainTemperatures.ActiveNozzle(message.Value, temperatures);
        Item.ShowFilaments(message.Value.FilamentUnits);
        Item.IsChangingFilament = message.Value.IsChangingFilament;

        var sensors = ChartSensor.From(message.Value);
        if (!sensors.SequenceEqual(Sensors))
        {
            Sensors = sensors;
        }

        ResolveStartedFileName(message.Value.State);

        // While a just-started file is unconfirmed, an idle printer's file name is the previous job's.
        if (message.Value.PrintStatus.FileName is not null && _startedFileName is null)
        {
            Item.PrintFileName = message.Value.PrintStatus.FileName;
        }

        if (message.Value.PrintStatus.Progress.HasValue)
        {
            Item.Progress = message.Value.PrintStatus.Progress.Value;
        }

        Item.TotalLayerCount = message.Value.PrintStatus.LayersCount;
        Item.CurrentLayer = message.Value.PrintStatus.CurrentLayer;
        Item.PrintTime = message.Value.PrintStatus.PrintDuration;
        Item.PrintTimeTotal = message.Value.PrintStatus.TotalDuration;
        Item.RemainingTime = message.Value.PrintStatus.RemainingTime;
        var wasOffline = IsOffline(Item.State);
        Item.State = message.Value.State;
        PinnedActions.State = Item.State;
        if (wasOffline && !IsOffline(Item.State))
        {
            RefreshPinnedActions();
        }

        FollowJobStart(message.Value);

        RefreshThumbnail();

        Item.SetConditions(message.Value.Conditions);
    }

    /// <summary>
    /// Stops listening to the printer once the card has left the dashboard, so it is not updated in the background, and
    /// stops watching it, so the backend no longer sends its telemetry unless something else shows it.
    /// </summary>
    public void Detach()
    {
        WeakReferenceMessenger.Default.UnregisterAll(this);
        _watch?.Dispose();
        _detached = true;
        ForgetJobStart();
    }

    /// <summary>
    /// Shows how long ago the running job started, for a printer that reports only the time left (Bambu Lab). The start
    /// comes from the print history, so it survives a restart of the app; a job the history did not see start shows none.
    /// </summary>
    private void FollowJobStart(PrinterTelemetry telemetry)
    {
        var reportsElapsed = telemetry.PrintStatus.PrintDuration > TimeSpan.Zero || telemetry.PrintStatus.TotalDuration > TimeSpan.Zero;
        if (!IsJobRunning(telemetry.State) || reportsElapsed || _printHistory is null)
        {
            ForgetJobStart();
            return;
        }

        if (!_jobRunning)
        {
            _jobRunning = true;
            _ = LoadJobStartAsync();
        }
    }

    // The history records a job after the printer reported it, so the first look can come too early; the job's start is
    // announced as a change, and so is a next job that started without the printer going idle in between.
    private void HandlePrintJobChanged(object recipient, PrintJobEntityChanged message)
    {
        // A change that names no printer can be to this printer's job.
        if (_jobRunning && message.Value.WorkspaceId == _workspaceId && message.Value.Kind == ChangeKind.Upserted
            && (message.Value.PrinterId ?? Item.Id) == Item.Id)
        {
            _ = LoadJobStartAsync();
        }
    }

    private async Task LoadJobStartAsync()
    {
        var request = ++_jobStartRequest;
        try
        {
            var page = await _printHistory!.GetHistoryAsync(
                _workspaceId,
                new GetPrintHistoryQuery { PrinterIds = [Item.Id], Limit = 1 },
                CancellationToken.None);
            if (request != _jobStartRequest)
            {
                return;
            }

            // A start only first seen while the job already ran would make the time too short, so it is not shown.
            _jobStart = page.Jobs is [{ Outcome: null } job] && (job.StartObserved || job.StartedAtFromElapsed) ? job.StartedAt : null;
            ShowRunningFor();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Failed to read the start of the running job on printer {PrinterId}", Item.Id);
        }
    }

    private void ShowRunningFor()
    {
        if (_jobStart is not { } start)
        {
            StopRunningForTimer();
            Item.RunningFor = null;
            return;
        }

        var elapsed = _timeProvider.GetUtcNow() - start;
        Item.RunningFor = elapsed > TimeSpan.Zero ? elapsed : TimeSpan.Zero;
        _runningForTimer ??= _timeProvider.CreateTimer(_ => OnRunningForTick(), null, RunningForTick, RunningForTick);
    }

    private void OnRunningForTick()
    {
        if (_uiContext is null)
        {
            ShowRunningFor();
        }
        else
        {
            _uiContext.Post(_ => ShowRunningFor(), null);
        }
    }

    private void ForgetJobStart()
    {
        _jobRunning = false;
        _jobStart = null;
        // An answer still on its way belongs to the job that ended.
        _jobStartRequest++;
        StopRunningForTimer();
        Item.RunningFor = null;
    }

    private void StopRunningForTimer()
    {
        _runningForTimer?.Dispose();
        _runningForTimer = null;
    }

    private static bool IsJobRunning(UniversalPrinterState state) =>
        state is UniversalPrinterState.Preparing or UniversalPrinterState.Printing or UniversalPrinterState.Paused;

    [RelayCommand]
    private void OpenPage() => WeakReferenceMessenger.Default.Send(new OpenPrinterPageRequested(this));

    /// <summary>
    /// Ends the "just started" window once the printer confirms the job, or drops the optimistic file name
    /// when the printer still reports an idle state after <see cref="StartGrace" /> (the job was rejected).
    /// </summary>
    private void ResolveStartedFileName(UniversalPrinterState state)
    {
        if (_startedFileName is null)
        {
            return;
        }

        if (state is UniversalPrinterState.Preparing or UniversalPrinterState.Printing or UniversalPrinterState.Paused)
        {
            _startedFileName = null;
        }
        else if (_timeProvider.GetUtcNow() - _startedAt > StartGrace)
        {
            Item.PrintFileName = _previousFileName;
            _startedFileName = null;
        }
    }

    /// <summary>Shows the events until the user closes them. Replaced in tests, where no one closes a dialog.</summary>
    internal Func<PrinterEventsViewModel, Task> ShowEventsDialog { get; set; }

    [RelayCommand]
    private async Task ShowEvents()
    {
        var events = CreateEventsViewModel();
        events.PropertyChanged += OnEventsPropertyChanged;
        Item.UnseenConditionAppeared += OnUnseenConditionAppeared;
        try
        {
            await ShowEventsDialog(events);
        }
        finally
        {
            events.PropertyChanged -= OnEventsPropertyChanged;
            Item.UnseenConditionAppeared -= OnUnseenConditionAppeared;
        }

        // Events that failed to load were not shown, so the dot stays.
        void OnEventsPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(PrinterEventsViewModel.IsLoading) && events.IsUpToDate)
            {
                Item.MarkConditionsSeen();
            }
        }

        // The condition can arrive before its event. The agent records the event first, so reading again brings it.
        void OnUnseenConditionAppeared(object? sender, EventArgs e) => _ = events.CatchUpAsync();
    }

    [RelayCommand]
    private async Task ShowPrinterFiles(CancellationToken cancellationToken)
    {
        var dashboardViewModel = CreateFilesViewModel();
        _ = dashboardViewModel.LoadDataCommand.ExecuteAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        try
        {
            await this.ShowOverlayDialogAsync(null, dashboardViewModel);
        }
        finally
        {
            dashboardViewModel.StopFollowingUpload();
        }
    }

    /// <summary>
    /// Shows the start dialog, which starts the file with what the user chooses. Returns null when they cancel. Tests replace it, because
    /// a headless test has no one to answer a dialog.
    /// </summary>
    internal Func<PrintStartViewModel, Task<PrintStartChoices?>> AskToStart { get; set; }

    /// <summary>
    /// Starts printing a file that is already on the printer, after the user confirmed it in the start dialog. Used by
    /// the printer page's file list.
    /// </summary>
    /// <returns>False when the user cancelled the start.</returns>
    internal async Task<bool> StartFileAsync(string fileName, CancellationToken cancellationToken)
    {
        try
        {
            return await StartFileCoreAsync(fileName, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to start file '{FileName}' on printer {PrinterId} ('{PrinterName}')", fileName, Item.Id, Item.Name);
            throw;
        }
    }

    private async Task<PrintStartChoices?> ShowStartDialogAsync(PrintStartViewModel start)
    {
        _ = start.LoadCommand.ExecuteAsync(null).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        return await this.ShowOverlayDialogAsync($"Start print on {Item.Name}", start);
    }

    private async Task<bool> StartFileCoreAsync(string fileName, CancellationToken cancellationToken)
    {
        var start = new PrintStartViewModel(Item.Id, Item.Name, fileName, _printerCommands, _loggerFactory.CreateLogger<PrintStartViewModel>(), watcher: _watcher);
        if (await start.AskAsync(AskToStart, cancellationToken) is null)
        {
            _logger.LogInformation("User cancelled starting '{FileName}' on printer {PrinterId}", fileName, Item.Id);
            return false;
        }

        // Printers report the file name late (often only once printing), so show the chosen one while preparing.
        _previousFileName = Item.PrintFileName;
        _startedFileName = fileName;
        _startedAt = _timeProvider.GetUtcNow();
        Item.PrintFileName = fileName;
        RefreshThumbnail();
        return true;
    }

    [RelayCommand]
    private async Task StartPauseButtonClicked(CancellationToken cancellationToken)
    {
        try
        {
            if (Item.State == UniversalPrinterState.Printing)
            {
                _logger.LogInformation("User requested pause on printer {PrinterId} ('{PrinterName}')", Item.Id, Item.Name);
                await _printerCommands.PausePrintJobAsync(Item.Id, cancellationToken);
            }
            else if (Item.State == UniversalPrinterState.Paused)
            {
                _logger.LogInformation("User requested resume on printer {PrinterId} ('{PrinterName}')", Item.Id, Item.Name);
                await _printerCommands.ResumePrintJobAsync(Item.Id, cancellationToken);
            }
            else if (Item.State is UniversalPrinterState.Idle or UniversalPrinterState.Completed
                     or UniversalPrinterState.Cancelled or UniversalPrinterState.Failed)
            {
                var dashboardViewModel = CreateFilesViewModel();
                _ = dashboardViewModel.LoadDataCommand.ExecuteAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

                PrintMetadata? result;
                try
                {
                    result = await this.ShowOverlayDialogAsync(null, dashboardViewModel);
                }
                finally
                {
                    dashboardViewModel.StopFollowingUpload();
                }

                if (result is null)
                {
                    return;
                }

                await StartFileCoreAsync(result.FileName, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to execute Start/Pause command on printer {PrinterId} ('{PrinterName}')", Item.Id, Item.Name);
            throw;
        }
    }

    [RelayCommand]
    private async Task StopButtonClicked(CancellationToken cancellationToken)
    {
        try
        {
            _logger.LogInformation("User requested stop print job on printer {PrinterId} ('{PrinterName}')", Item.Id, Item.Name);
            await _printerCommands.StopPrintJobAsync(Item.Id, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to stop print job on printer {PrinterId} ('{PrinterName}')", Item.Id, Item.Name);
            throw;
        }
    }

    private ConnectorDescriptor? Connector => _connectors?.Find(Item.AgentId, Item.ConnectorId);

    private bool Supports(ConnectorCapabilities capabilities) =>
        Connector?.Capabilities.HasFlag(capabilities) == true;

    /// <summary>
    /// Asks for the job's picture when the job changed, or when the state changed while it still has none: a job's
    /// file can still be on its way to the printer while it prepares, so the first answer may have no picture.
    /// </summary>
    private void RefreshThumbnail()
    {
        var asking = (Item.PrintFileName, Item.State);
        var newJob = _thumbnailAskedFor.FileName != Item.PrintFileName;
        if (asking == _thumbnailAskedFor || (!newJob && Item.ThumbnailData.Length > 0))
        {
            return;
        }

        if (newJob)
        {
            // The previous job's picture is not this one's.
            Item.ThumbnailData = [];
        }

        _thumbnailAskedFor = asking;
        _ = TryGetThumbnail();
    }

    private async Task TryGetThumbnail()
    {
        if (string.IsNullOrWhiteSpace(Item.PrintFileName))
        {
            return;
        }

        // The cache is shared by all printers, and two printers can run jobs of the same name.
        var key = $"{Item.Id}/job/{Item.PrintFileName}";
        try
        {
            if (_imageCache.TryGetBytes(key, out var bytes) && bytes is not null)
            {
                Item.ThumbnailData = bytes;
            }
            else
            {
                var fileName = Item.PrintFileName;
                var response = await _printerCommands.GetThumbnailAsync(Item.Id, fileName, CancellationToken.None);
                if (response is not null)
                {
                    _imageCache.Add(key, response.Data);

                    // Reading the printer's storage takes a while; by then another job may be shown.
                    if (Item.PrintFileName == fileName)
                    {
                        Item.ThumbnailData = response.Data;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to load thumbnail for file '{FileName}' on printer {PrinterId}", Item.PrintFileName, Item.Id);
        }
    }
}
