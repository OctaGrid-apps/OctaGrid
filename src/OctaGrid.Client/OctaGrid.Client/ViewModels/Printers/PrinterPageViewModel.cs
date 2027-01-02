using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Client.ViewModels;

/// <summary>The tabs of the printer page, in the order they are shown.</summary>
public enum PrinterPageTab
{
    Overview,
    Files,
    Events,

    /// <summary>Only shown when the page was given the printer's history.</summary>
    History,

    /// <summary>Only shown for printers whose connector reports a console.</summary>
    Console,
}

/// <summary>
/// The page of one printer, opened from a dashboard card. It shows the card's live <see cref="PrinterStatusWidget" />
/// and reuses the card's commands, so the card and the page cannot disagree about what a button does. The file list and
/// the events load when their tab is shown; the temperature history loads when the page opens.
/// </summary>
public partial class PrinterPageViewModel : ViewModelBase
{
    private readonly IAppSettingsStore _appSettings;
    private readonly INotificationService? _notifications;
    private readonly Action _close;
    private readonly IDisposable? _historyWatch;

    // The history arrives on a thread of its own; the legend is changed on the thread that opened the page.
    private readonly SynchronizationContext? _uiContext = SynchronizationContext.Current;
    private bool _consoleRequested;
    private bool _eventsRequested;
    private bool _historyRequested;
    private bool _stopped;

    public PrinterPageViewModel(
        PrinterDashboardCardViewModel card,
        Action close,
        IAppSettingsStore appSettings,
        INotificationService? notifications = null,
        PrintHistoryViewModel? history = null,
        ICameraWindows? cameraWindows = null,
        ApplicationState? appState = null)
    {
        History = history;
        Card = card;
        _close = close;
        _appSettings = appSettings;
        _notifications = notifications;
        Files = card.CreateFilesViewModel();
        PrinterEvents = card.CreateEventsViewModel();
        PrinterConsole = card.CreateConsoleViewModel();
        PrinterActions = card.CreateActionsViewModel();
        Camera = card.CreateCameraViewModel(appSettings, cameraWindows, appState);
        Motion = card.CreateMotionViewModel();
        Extrusion = card.CreateExtrusionViewModel();
        Temperature = card.CreateTemperatureViewModel();
        Filament = card.CreateFilamentViewModel();
        PrinterActions.IsSharedWorkspace = appSettings.StartupSettings.Mode == ClientMode.Remote;
        HasActions = card.SupportsActions || card.SupportsUserActions;
        TemperatureChart = card.CreateTemperatureChartViewModel(appSettings);
        HasConsole = card.SupportsConsole;
        PrinterConsole.IsExpertMode = appSettings.ClientSettings.IsExpertMode;
        PrinterActions.IsExpertMode = appSettings.ClientSettings.IsExpertMode;
        Files.IsOffline = IsPrinterOffline;

        Item.PropertyChanged += OnItemPropertyChanged;
        Item.UnseenConditionAppeared += OnUnseenConditionAppeared;
        Card.PropertyChanged += OnCardPropertyChanged;
        Card.TemperatureHistory.Merged += OnHistoryMerged;

        // History can arrive on another thread after the chart read it and before the line above.
        TemperatureChart.DescribeHistory();

        Files.PropertyChanged += OnFilesPropertyChanged;
        PrinterEvents.PropertyChanged += OnEventsPropertyChanged;
        appSettings.SettingsChanged += OnSettingsChanged;
        appSettings.ChangeTakenBack += OnSettingsChanged;

        // The Overview tab, where the actions are, is the one the page opens on. An offline printer is asked too: its
        // agent still lists the actions users wrote, which can be added and edited while it is off.
        if (HasActions && Item.IsConnectorAvailable)
        {
            WeakReferenceMessenger.Default.Register<PrinterActionsChangedData, Guid>(this, Item.Id, (_, _) => PrinterActions.Refresh());
            WeakReferenceMessenger.Default.Register<PrinterEntityUpsert>(this, OnPrinterSaved);
            PrinterActions.FollowPermissions();
            LoadActions();
        }

        LoadCamera();
        _historyWatch = card.WatchHistory();
    }

    /// <summary>The card that owns the printer's telemetry and commands.</summary>
    public PrinterDashboardCardViewModel Card { get; }

    /// <summary>The files on the printer.</summary>
    public FilePickerViewModel Files { get; }

    /// <summary>The files as rows with their own Print, Download and Delete commands; they follow <see cref="Files" />.</summary>
    public ObservableCollection<PrinterFileRowViewModel> FileRows { get; } = [];

    /// <summary>
    /// Whether the Console tab is shown: the printer's connector has to report a console. Decided when the page opens.
    /// </summary>
    public bool HasConsole { get; }

    /// <summary>
    /// Whether the Actions card is shown: the printer's connector offers actions, or can run the ones users write.
    /// Decided when the page opens.
    /// </summary>
    public bool HasActions { get; }

    /// <summary>What the printer can do on request (a light, macros), on the Overview tab.</summary>
    public PrinterActionsViewModel PrinterActions { get; }

    /// <summary>The printer's camera on the Overview tab. The card appears once the printer reports a camera.</summary>
    public PrinterCameraViewModel Camera { get; }

    /// <summary>Homing and moving the printer, on the Overview tab.</summary>
    public PrinterMotionViewModel Motion { get; }

    /// <summary>Extrudes and retracts filament, on the Overview tab.</summary>
    public PrinterExtrusionViewModel Extrusion { get; }

    /// <summary>Setting the target of a heater, from its tile on the Overview tab.</summary>
    public PrinterTemperatureViewModel Temperature { get; }

    /// <summary>Setting the filament in a slot, from the Filament card on the Overview tab.</summary>
    public PrinterFilamentViewModel Filament { get; }

    /// <summary>What the printer wrote to its console, newest last. Only read; nothing can be sent from here.</summary>
    public PrinterConsoleViewModel PrinterConsole { get; }

    /// <summary>The temperature chart and its legend.</summary>
    public TemperatureChartViewModel TemperatureChart { get; }

    /// <summary>What happened to the printer (state changes, warnings), newest first.</summary>
    public PrinterEventsViewModel PrinterEvents { get; }

    /// <summary>The printer's prints and what they add up to; read when the History tab is first shown.</summary>
    public PrintHistoryViewModel? History { get; }

    public bool HasHistory => History is not null;

    /// <summary>The name of the connector the printer uses, shown under the printer's name.</summary>
    public string ConnectorName => Card.ConnectorName;

    /// <summary>The live status of the printer.</summary>
    public PrinterStatusWidget Item => Card.Item;

    /// <summary>The index of the shown tab, as a <see cref="PrinterPageTab" />.</summary>
    [ObservableProperty]
    public partial int SelectedTabIndex { get; set; }

    private void OnCardPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PrinterDashboardCardViewModel.Sensors))
        {
            TemperatureChart.Describe(Card.Sensors);
        }
    }

    private void OnHistoryMerged(object? sender, EventArgs e)
    {
        if (_uiContext is null)
        {
            DescribeHistory();
        }
        else
        {
            _uiContext.Post(_ => DescribeHistory(), null);
        }
    }

    private void DescribeHistory()
    {
        if (!_stopped)
        {
            TemperatureChart.DescribeHistory();
        }
    }

    /// <summary>Stops listening for the printer's events. Called when the page is closed, however it was closed.</summary>
    internal void Stop()
    {
        if (_stopped)
        {
            return;
        }

        _stopped = true;
        WeakReferenceMessenger.Default.Unregister<PrinterActionsChangedData, Guid>(this, Item.Id);
        WeakReferenceMessenger.Default.Unregister<PrinterEntityUpsert>(this);
        PrinterActions.StopFollowingPermissions();
        Item.PropertyChanged -= OnItemPropertyChanged;
        Item.UnseenConditionAppeared -= OnUnseenConditionAppeared;
        Card.PropertyChanged -= OnCardPropertyChanged;
        Card.TemperatureHistory.Merged -= OnHistoryMerged;
        _historyWatch?.Dispose();
        Files.PropertyChanged -= OnFilesPropertyChanged;
        PrinterEvents.PropertyChanged -= OnEventsPropertyChanged;
        Files.StopLoadingThumbnails();
        Files.StopFollowingUpload();
        _appSettings.SettingsChanged -= OnSettingsChanged;
        _appSettings.ChangeTakenBack -= OnSettingsChanged;
        PrinterEvents.Stop();
        PrinterConsole.Stop();
        Camera.Stop();
        History?.Stop();

        // What was done here (a pin, a customized action, a light switched on) shows on the card.
        Card.RefreshPinnedActions();
    }

    partial void OnSelectedTabIndexChanged(int value)
    {
        Camera.IsTabShown = value == (int)PrinterPageTab.Overview;
        switch ((PrinterPageTab)value)
        {
            case PrinterPageTab.Files:
                // The files can change on the printer at any time, so they are asked for each time the tab is shown.
                LoadFiles();
                break;

            case PrinterPageTab.Events when !_eventsRequested && !_stopped:
                // Once is enough: the list keeps itself up to date from the live events.
                _eventsRequested = true;
                _ = PrinterEvents.LoadCommand.ExecuteAsync(null).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                break;

            case PrinterPageTab.Events when Item.UnseenSeverity is not null:
                CatchUpShownEvents();
                break;

            case PrinterPageTab.History when History is not null && !_historyRequested && !_stopped:
                // Once is enough: the history reads itself again when a print job in the workspace changes.
                _historyRequested = true;
                _ = History.LoadDataCommand.ExecuteAsync(null).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                break;

            case PrinterPageTab.Console when HasConsole && !_consoleRequested && !_stopped:
                _consoleRequested = true;
                _ = PrinterConsole.LoadCommand.ExecuteAsync(null).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                break;
        }
    }

    private void OnEventsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PrinterEventsViewModel.IsLoading))
        {
            MarkShownEventsSeen();
        }
    }

    private void OnUnseenConditionAppeared(object? sender, EventArgs e) => CatchUpShownEvents();

    // A condition can arrive before its event. The agent records the event first, so reading again brings it, and the dot
    // goes once that is done.
    private void CatchUpShownEvents()
    {
        if (!_stopped && SelectedTabIndex == (int)PrinterPageTab.Events)
        {
            _ = PrinterEvents.CatchUpAsync();
        }
    }

    // Events that failed to load were not shown, so the dot stays: nothing else tells the user about them.
    private void MarkShownEventsSeen()
    {
        if (!_stopped && SelectedTabIndex == (int)PrinterPageTab.Events && PrinterEvents.IsUpToDate)
        {
            Item.MarkConditionsSeen();
        }
    }

    // A state is only trusted once the printer reported one: until then the default (Offline) means "not known yet", and
    // asking for the files is still worth a try.
    private bool IsPrinterOffline =>
        !Item.IsConnectorAvailable || (Item.IsStateKnown && Item.State == UniversalPrinterState.Offline);

    // ExecuteAsync does not check CanExecute, so the offline check is made here; asking an offline printer only fails.
    private void LoadFiles()
    {
        if (!_stopped && Files.LoadDataCommand.CanExecute(null))
        {
            _ = Files.LoadDataCommand.ExecuteAsync(null).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    [RelayCommand]
    private void GoBack() => _close();

    // The card's command and the file list log what goes wrong before they rethrow, so a failure is only reported here:
    // a row's button must show the user what happened, and must not let the error escape from the click.
    private async Task PrintFileAsync(PrintMetadataListItem file, CancellationToken cancellationToken)
    {
        // The start dialog reads the file from the printer; the list's own reads would make it wait for a connection.
        Files.PauseFillingIn();
        try
        {
            // The job is what the user wants to see next, unless they cancelled the start.
            if (await Card.StartFileAsync(file.Metadata.FileName, cancellationToken))
            {
                SelectedTabIndex = (int)PrinterPageTab.Overview;
            }
        }
        catch (OperationCanceledException)
        {
            // Nothing to report: the user or the page ended it.
        }
        catch (AppException ex)
        {
            _notifications?.ShowError("The print could not be started", ex.Message);
        }
        catch (Exception)
        {
            _notifications?.ShowError("The print could not be started", "Something went wrong. Check the printer and try again.");
        }
        finally
        {
            // A closed page reads nothing more.
            if (!_stopped)
            {
                Files.ResumeFillingIn();
            }
        }
    }

    private async Task DeleteFileAsync(PrintMetadataListItem file, CancellationToken cancellationToken)
    {
        try
        {
            await Files.DeleteItemAsync(file, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Nothing to report.
        }
        catch (AppException ex)
        {
            _notifications?.ShowError("The file could not be deleted", ex.Message);
        }
        catch (Exception)
        {
            _notifications?.ShowError("The file could not be deleted", "Something went wrong. Check the printer and try again.");
        }
    }

    // Pins and hiding are kept by the backend, so the agent does not report a change that someone else made to them. The
    // agent reports the rest once it has it, which is after this message: asked now, it could still list the old order.
    private void OnPrinterSaved(object recipient, PrinterEntityUpsert message)
    {
        if (message.Value.EntityId == Item.Id)
        {
            _ = PrinterActions.RefreshPinsAsync();
        }
    }

    private void LoadCamera()
    {
        if (Card.SupportsCamera && Item.IsConnectorAvailable)
        {
            _ = Camera.LoadAsync();
        }
    }

    private void LoadActions() =>
        _ = PrinterActions.LoadCommand.ExecuteAsync(null).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

    // Expert mode can be turned off while the page is open (in Settings, or in another window), and a change to it that
    // could not be saved is taken back; the command box and the editing of actions follow.
    private void OnSettingsChanged(object? sender, ClientSettings settings)
    {
        PrinterConsole.IsExpertMode = settings.IsExpertMode;
        PrinterActions.IsExpertMode = settings.IsExpertMode;
    }

    // The rows follow the file list, which is replaced as a whole each time it is loaded.
    private void OnFilesPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(FilePickerViewModel.Files))
        {
            return;
        }

        FileRows.Clear();
        foreach (var file in Files.Files)
        {
            FileRows.Add(new PrinterFileRowViewModel(
                file, PrintFileAsync, DeleteFileAsync, () => Item.CanStartNewPrint, Card.Permissions,
                Card.SupportsFileDownload ? Files.DownloadItemAsync : null));
        }
    }

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PrinterStatusWidget.State))
        {
            PrinterActions.State = Item.State;
            Motion.State = Item.State;
            Extrusion.State = Item.State;
            Temperature.State = Item.State;
        }

        if (e.PropertyName is nameof(PrinterStatusWidget.IsChangingFilament))
        {
            Motion.IsChangingFilament = Item.IsChangingFilament;
            Extrusion.IsChangingFilament = Item.IsChangingFilament;
            Temperature.IsChangingFilament = Item.IsChangingFilament;
        }

        if (e.PropertyName is nameof(PrinterStatusWidget.ActiveNozzle))
        {
            Extrusion.Nozzle = Item.ActiveNozzle;
        }

        if (e.PropertyName is nameof(PrinterStatusWidget.State) or nameof(PrinterStatusWidget.IsConnectorAvailable))
        {
            var wasOffline = Files.IsOffline;
            Files.IsOffline = IsPrinterOffline;

            // A connector may learn its actions only once connected (Klipper's macros), so ask again when the printer is back.
            if (wasOffline && !Files.IsOffline && HasActions && !_stopped)
            {
                LoadActions();
            }

            // A connecting printer is not offline, but cannot report its camera yet. Every later state asks again until
            // a camera is found.
            if (!Files.IsOffline && Item.State != UniversalPrinterState.Connecting)
            {
                LoadCamera();
            }

            // The printer came back while its files are on screen: show them without making the user ask.
            if (wasOffline && !Files.IsOffline && SelectedTabIndex == (int)PrinterPageTab.Files)
            {
                LoadFiles();
            }
        }

        if (e.PropertyName is nameof(PrinterStatusWidget.CanStartNewPrint))
        {
            foreach (var row in FileRows)
            {
                row.PrintCommand.NotifyCanExecuteChanged();
            }
        }
    }
}
