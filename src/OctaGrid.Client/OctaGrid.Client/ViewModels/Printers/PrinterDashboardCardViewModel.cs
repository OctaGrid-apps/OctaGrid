using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.ViewModels;

public partial class PrinterDashboardCardViewModel : ViewModelBase, IDialogParticipant
{
    // How long a just-started file name is kept while the printer still reports an idle state.
    private static readonly TimeSpan StartGrace = TimeSpan.FromSeconds(30);

    private readonly IPrinterCommandsClient _printerCommands;
    private readonly ConnectorCatalog? _connectors;
    private readonly IByteArrayImageCache _imageCache;
    private readonly ILogger<PrinterDashboardCardViewModel> _logger;
    private readonly ILoggerFactory _loggerFactory;
    private readonly INotificationService? _notifications;

    // Where the file lists keep the chosen sort order; without it they open newest first.
    private readonly IAppSettingsStore? _settings;
    private readonly TimeProvider _timeProvider;
    private readonly IDisposable? _watch;
    private string? _bedSensorId;
    private string? _nozzleSensorId;
    private string? _previousFileName;

    // The job and state the thumbnail was last asked for. Asking on every report would read the printer's storage
    // several times a second while a job without a picture runs.
    private (string? FileName, UniversalPrinterState State) _thumbnailAskedFor;
    private DateTimeOffset _startedAt;
    private string? _startedFileName;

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
        INotificationService? notifications = null)
    {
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

        WeakReferenceMessenger.Default.Register<PrinterTelemetryData, Guid>(this, item.Id, HandlePrinterTelemetry);

        // Registered first, so the state that watching returns reaches this card.
        _watch = watcher?.Watch(item.Id);
    }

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

    /// <summary>True when the printer's connector can take commands typed in its console (the console must report as well).</summary>
    internal bool SupportsConsoleCommands => Supports(ConnectorCapabilities.Console | ConnectorCapabilities.ConsoleCommands);

    /// <summary>The console of this printer, for the printer page. Loads nothing until asked.</summary>
    internal PrinterConsoleViewModel CreateConsoleViewModel() =>
        new(Item.Id, _printerCommands, _loggerFactory.CreateLogger<PrinterConsoleViewModel>(), SupportsConsoleCommands, Permissions);

    /// <summary>The history of this printer, for the dialog and for the printer page. Loads nothing until asked.</summary>
    internal PrinterEventsViewModel CreateEventsViewModel() =>
        new(Item.Id, Item.Name, _printerCommands, _loggerFactory.CreateLogger<PrinterEventsViewModel>());

    /// <summary>The files on this printer, for the file dialog and for the printer page. Loads nothing until asked.</summary>
    internal FilePickerViewModel CreateFilesViewModel() =>
        new(Item.Id, _printerCommands, _imageCache, _loggerFactory.CreateLogger<FilePickerViewModel>(), Permissions, _settings, _notifications);

    // A value the shown sensor did not report keeps its last one. When the card moves to another sensor (another tool
    // became active) it takes that sensor's values as they are, unknown ones included, so it never shows one sensor's
    // reading under another.
    private static void Show(TemperatureSensor sensor, ref string? shownId, Action<double?> setCurrent, Action<double?> setTarget)
    {
        var switched = sensor.Id != shownId;
        shownId = sensor.Id;
        if (switched || sensor.Current is not null)
        {
            setCurrent(sensor.Current);
        }

        if (switched || sensor.Target is not null)
        {
            setTarget(sensor.Target);
        }
    }

    private void HandlePrinterTelemetry(object recipient, PrinterTelemetryData message)
    {
        // TODO(BeardVis): show every nozzle MainTemperatures.Nozzles returns once the card layout has room for several
        // (OCT-69, step 3).
        if (MainTemperatures.Nozzles(message.Value) is [var nozzle, ..])
        {
            Show(nozzle, ref _nozzleSensorId, v => Item.NozzleTemperature = v, v => Item.NozzleTargetTemperature = v);
        }

        if (MainTemperatures.Bed(message.Value) is { } bed)
        {
            Show(bed, ref _bedSensorId, v => Item.BedTemperature = v, v => Item.BedTargetTemperature = v);
        }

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
        Item.State = message.Value.State;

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
    }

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

    [RelayCommand]
    private async Task ShowEvents()
    {
        var events = CreateEventsViewModel();
        await this.ShowOverlayDialogAsync($"{Item.Name} events", events);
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
    /// Asks the user how to start a file, in the start dialog. Returns null when they cancel. Tests replace it, because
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
        var start = new PrintStartViewModel(Item.Id, Item.Name, fileName, _printerCommands, _loggerFactory.CreateLogger<PrintStartViewModel>());
        PrintStartChoices? answer;
        using (cancellationToken.Register(start.LoadCommand.Cancel))
        {
            try
            {
                answer = await AskToStart(start);
            }
            finally
            {
                // Reading the file can take a while; once the dialog is closed nobody waits for it.
                start.LoadCommand.Cancel();
            }
        }

        if (answer is not { } choices)
        {
            _logger.LogInformation("User cancelled starting '{FileName}' on printer {PrinterId}", fileName, Item.Id);
            return false;
        }

        _logger.LogInformation("User starting print job '{FileName}' on printer {PrinterId} ('{PrinterName}'), plate {Plate}",
            fileName, Item.Id, Item.Name, choices.Plate);
        await _printerCommands.StartPrintJobAsync(Item.Id, fileName, choices, cancellationToken);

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
