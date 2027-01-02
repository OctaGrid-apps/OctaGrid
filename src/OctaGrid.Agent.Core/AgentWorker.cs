using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Agent.Core.Connectors;
using OctaGrid.Agent.Core.Events;
using OctaGrid.Agent.Core.Extensions;
using OctaGrid.Agent.Core.Files;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink.Notifications;
using OctaGrid.Protocol.AgentLink.Replies;
using OctaGrid.Protocol.Extensions;
using OctaGrid.Protocol.Messaging;

using OctaGrid.Protocol.Printers;

namespace OctaGrid.Agent.Core;

public class AgentWorker : IAsyncDisposable
{
    // The plate picture is kept when OctaGrid's start command succeeds, which comes before the printer reports printing
    // by as long as it heats, levels and calibrates.
    private static readonly TimeSpan PlatePictureLead = TimeSpan.FromHours(1);

    // How long the connectors scan the network. Bambu Lab printers announce themselves every few seconds.
    internal static readonly TimeSpan DiscoveryTime = TimeSpan.FromSeconds(6);

    // An extension's scan is stopped this long after its time is up, in case it does not stop by itself.
    private static readonly TimeSpan DiscoveryGrace = TimeSpan.FromSeconds(2);

    // What one connector's scan may add to the answer.
    internal const int MaxDiscoveredPerConnector = 100;

    private readonly SemaphoreSlim _applyGate = new(1, 1);
    private readonly string _connectorDataRoot;
    private readonly PrinterConsoleLog _console;
    private readonly PrinterEventLog _events;
    private readonly ExtensionManager _extensions;
    private readonly PrinterFileCache? _fileCache;
    private readonly ILogger<AgentWorker> _logger;
    private readonly PrinterOrchestrator _orchestrator;
    private readonly SemaphoreSlim _reloadGate = new(1, 1);
    private readonly PrinterTelemetryLog _telemetry;
    private readonly TimeProvider _time;
    private DeveloperExtensionWatcher? _developerWatcher;
    private IReadOnlyList<Guid> _disabledPrinterIds = [];
    private volatile bool _stopping;
    private IReadOnlyList<PrinterProfile> _profiles = [];

    /// <param name="extensions">The installed extensions and which of them are enabled.</param>
    /// <param name="fileCache">Caches file details and thumbnails across restarts. Optional.</param>
    /// <param name="connectorDataRoot">
    /// The parent of each connector's private folder. Defaults to <see cref="ConnectorContext.DefaultRoot"/>.
    /// </param>
    public AgentWorker(
        ExtensionManager extensions,
        ILoggerFactory? loggerFactory = null,
        TimeProvider? timeProvider = null,
        PrinterFileCache? fileCache = null,
        string? connectorDataRoot = null)
    {
        var factory = loggerFactory ?? NullLoggerFactory.Instance;
        _logger = factory.CreateLogger<AgentWorker>();
        _extensions = extensions;
        _fileCache = fileCache;
        _connectorDataRoot = connectorDataRoot ?? ConnectorContext.DefaultRoot;
        _time = timeProvider ?? TimeProvider.System;
        _events = new PrinterEventLog(timeProvider, logger: factory.CreateLogger<PrinterEventLog>());
        _console = new PrinterConsoleLog(timeProvider, logger: factory.CreateLogger<PrinterConsoleLog>());
        _telemetry = new PrinterTelemetryLog(timeProvider);
        _orchestrator = new PrinterOrchestrator(
            extensions.Registry,
            new EventRecordingTelemetrySink(
                new HistorySink(this), _events, factory.CreateLogger<EventRecordingTelemetrySink>()),
            factory,
            _connectorDataRoot,
            console: _console,
            fileCache: fileCache,
            timeProvider: timeProvider);
    }

    /// <summary>
    /// Raised for every snapshot a printer reports, with the history sample stored from it, so clients can show both
    /// live. Raised on the thread of the connector that reported it; a handler that throws does not affect the connector
    /// or the other handlers. Handlers must return quickly, because they delay that connector.
    /// </summary>
    public event Action<PrinterTelemetryReported>? TelemetryReported;

    /// <summary>
    /// Raised when the connectors this agent offers may have changed: an extension was turned on or off,
    /// approved, removed or reloaded. Read <see cref="ConnectorDescriptors"/> for the new set.
    /// </summary>
    public event Action? ConnectorsChanged;

    /// <summary>Raised when a printer writes a console line, so clients can show it live. See <see cref="PrinterConsoleLog.Recorded"/>.</summary>
    public event Action<PrinterConsoleLineRecorded>? ConsoleLineRecorded
    {
        add => _console.Recorded += value;
        remove => _console.Recorded -= value;
    }

    /// <summary>Raised when an event is recorded for a printer, so clients can show it live. See <see cref="PrinterEventLog.Recorded"/>.</summary>
    public event Action<PrinterEventRecorded>? EventRecorded
    {
        add => _events.Recorded += value;
        remove => _events.Recorded -= value;
    }

    /// <summary>Raised with the ids of a printer's connector actions when they change. See <see cref="PrinterOrchestrator.ActionsOffered"/>.</summary>
    public event Action<PrinterActionsOffered>? ActionsOffered
    {
        add => _orchestrator.ActionsOffered += value;
        remove => _orchestrator.ActionsOffered -= value;
    }

    /// <inheritdoc cref="PrinterOrchestrator.ReportActionsAgain"/>
    public void ReportActionsAgain() => _orchestrator.ReportActionsAgain();

    /// <summary>Raised when a printer's actions or the state of its toggles change. See <see cref="PrinterOrchestrator.ActionsChanged"/>.</summary>
    public event Action<PrinterActionsChanged>? ActionsChanged
    {
        add => _orchestrator.ActionsChanged += value;
        remove => _orchestrator.ActionsChanged -= value;
    }

    /// <summary>Descriptors of the enabled connectors, for clients.</summary>
    public IReadOnlyList<ConnectorDescriptor> ConnectorDescriptors => _extensions.EnabledDescriptors;

    /// <summary>The folder developer extensions are loaded from, or null when none is set.</summary>
    public string? DeveloperFolder => _extensions.DeveloperFolder;

    /// <summary>
    /// Tells the agent which printers it runs. The backend sends the complete set when the agent starts and
    /// whenever a printer is added, changed or removed. The agent keeps it, so it can start the same printers
    /// again after an extension is turned on or reloaded.
    /// </summary>
    /// <param name="profiles">Every printer the agent has to run, with settings and secrets.</param>
    /// <param name="cancellationToken">Cancels waiting for an earlier change and the cache cleanup.</param>
    public Task ApplyProfilesAsync(IReadOnlyList<PrinterProfile> profiles, CancellationToken cancellationToken) =>
        ApplyProfilesAsync(profiles, [], cancellationToken);

    /// <inheritdoc cref="ApplyProfilesAsync(IReadOnlyList{PrinterProfile}, CancellationToken)"/>
    /// <param name="profiles">Every printer the agent has to run, with settings and secrets.</param>
    /// <param name="disabledPrinterIds">
    /// The agent's disabled printers: not run, but their cached data is kept.
    /// </param>
    /// <param name="cancellationToken">Cancels waiting for an earlier change and the cache cleanup.</param>
    /// <param name="actionSettings">What users set about the printers' actions, by printer; null leaves what the agent has.</param>
    public Task ApplyProfilesAsync(
        IReadOnlyList<PrinterProfile> profiles,
        IReadOnlyList<Guid> disabledPrinterIds,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<Guid, PrinterActionSettings>? actionSettings = null)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(disabledPrinterIds);
        return ApplyAsync((profiles.ToList(), disabledPrinterIds.ToList()), cancellationToken, actionSettings);
    }

    /// <summary>Trusts an installed extension and loads it. Printers that were waiting for its connector start.</summary>
    public async Task<ExtensionInstallResult> ApproveExtensionAsync(string extensionId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = await ChangeConnectorsAsync(() => _extensions.Approve(extensionId));
        _logger.LogInformation("Approval of extension '{ExtensionId}': {Success} {Message}", extensionId, result.Success, result.Message);
        if (result.Success)
        {
            await ReapplyProfilesAsync();
        }

        return result;
    }

    public Task DeleteFileAsync(Guid printerId, string fileName, CancellationToken cancellationToken) =>
            _orchestrator.DeleteFileAsync(printerId, fileName, cancellationToken);

    public Task<PrinterCamera?> GetCameraAsync(Guid printerId, CancellationToken cancellationToken) =>
        _orchestrator.GetCameraAsync(printerId, cancellationToken);

    public Task<CameraFrameReply> GetCameraFrameAsync(Guid printerId, long? seenSequence, CancellationToken cancellationToken) =>
        _orchestrator.GetCameraFrameAsync(printerId, seenSequence, cancellationToken);

    public Task DownloadFileAsync(Guid printerId, string fileName, Stream destination, CancellationToken cancellationToken) =>
        _orchestrator.DownloadFileAsync(printerId, fileName, destination, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        _logger.LogInformation("Disposing AgentWorker and stopping all printer sessions");
        GC.SuppressFinalize(this);
        _stopping = true;
        _developerWatcher?.Dispose();

        // Not behind the gate: a change may be waiting for one slow session, and the other printers must be told to stop.
        await _orchestrator.DisposeAsync();

        // Whoever asked for a change may have stopped waiting for it. It may have been starting a session just now.
        await _applyGate.WaitAsync();
        try
        {
            await _orchestrator.DisposeAsync();
        }
        finally
        {
            _applyGate.Release();
        }
    }

    /// <summary>All installed extensions with their current state.</summary>
    public IReadOnlyList<ExtensionInfo> GetExtensions() =>
        _extensions.GetExtensions()
            .Select(e => e with { ActivePrinters = _orchestrator.ActiveSessionCount(e.Id) })
            .ToList();

    /// <summary>
    /// What a printer wrote to its console, oldest first, for a client that needs to catch up. See
    /// <see cref="PrinterConsoleLog.Get"/> for the cursor rules.
    /// </summary>
    public ConsolePage GetPrinterConsole(Guid printerId, long? afterSequence, int limit) =>
        _console.Get(printerId, afterSequence, limit);

    /// <summary>
    /// What happened to a printer, oldest first, for a client that needs to catch up. See
    /// <see cref="PrinterEventLog.Get"/> for the cursor rules.
    /// </summary>
    public PrinterEventPage GetPrinterEvents(Guid printerId, long? afterSequence, int limit) =>
        _events.Get(printerId, afterSequence, limit);

    /// <summary>
    /// The last snapshot and recent history of a printer, for a client that starts showing it. See
    /// <see cref="PrinterTelemetryLog.Get"/>.
    /// </summary>
    public PrinterBackfill GetPrinterBackfill(Guid printerId, DateTimeOffset? after) => _telemetry.Get(printerId, after);

    public Task<IReadOnlyList<PrintMetadata>> GetPrinterFilesAsync(Guid printerId, CancellationToken cancellationToken) =>
            _orchestrator.GetPrinterFilesAsync(printerId, cancellationToken);

    public Task<IReadOnlyList<PrintMetadata>> GetPrinterFileDetailsAsync(
        Guid printerId, IReadOnlyList<string> fileNames, CancellationToken cancellationToken) =>
            _orchestrator.GetPrinterFileDetailsAsync(printerId, fileNames, cancellationToken);

    /// <summary>
    /// A file's thumbnail. For the job the printer is running, the picture of the plate OctaGrid started comes first;
    /// otherwise the current job's thumbnail bypasses the file cache, because its file may have been replaced since
    /// the last listing.
    /// </summary>
    public async Task<PrintThumbnail?> GetThumbnailAsync(Guid printerId, string fileName, CancellationToken cancellationToken)
    {
        var current = _telemetry.CurrentFileName(printerId);
        if (current is not null
            && (string.Equals(fileName, current, StringComparison.Ordinal) || PrintFileNames.IsJobOf(fileName, current))
            && await _orchestrator.GetJobPictureAsync(printerId, fileName, cancellationToken) is { } picture)
        {
            return picture;
        }

        return await _orchestrator.GetThumbnailAsync(
            printerId,
            fileName,
            fromPrinter: string.Equals(current, fileName, StringComparison.Ordinal),
            cancellationToken);
    }

    /// <summary>
    /// The picture of the print the printer reports now, for its history: the plate OctaGrid started, when it started
    /// this print, else the file's picture read from the printer. Never from the file cache, whose entry may describe an
    /// older file of the same name. Null when the printer reports another file, or there is no picture.
    /// </summary>
    /// <param name="printerId">The printer.</param>
    /// <param name="fileName">The print's file, as the printer reported it.</param>
    /// <param name="startedAt">When the print started, as the backend recorded it.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public async Task<PrintThumbnail?> GetPrintJobPictureAsync(Guid printerId, string fileName, DateTimeOffset startedAt, CancellationToken cancellationToken)
    {
        var current = _telemetry.CurrentFileName(printerId);
        if (current is null || !(string.Equals(fileName, current, StringComparison.Ordinal) || PrintFileNames.IsJobOf(fileName, current)))
        {
            return null;
        }

        return await _orchestrator.GetJobPictureAsync(printerId, fileName, startedAt - PlatePictureLead, cancellationToken)
            ?? await _orchestrator.GetThumbnailAsync(printerId, current, fromPrinter: true, cancellationToken);
    }

    /// <summary>
    /// What a print job's file says about the print, for its history. See
    /// <see cref="PrinterOrchestrator.GetPrintJobDetailsAsync"/>.
    /// </summary>
    public Task<PrintJobDetails?> GetPrintJobDetailsAsync(Guid printerId, string fileName, int? plate, CancellationToken cancellationToken) =>
        _orchestrator.GetPrintJobDetailsAsync(printerId, fileName, plate, cancellationToken);

    /// <summary>Installs an extension package. Nothing from it runs until the user approves it.</summary>
    public ExtensionInstallResult InstallExtension(string packagePath)
    {
        var result = _extensions.Install(packagePath);
        _logger.LogInformation("Install of extension package {Package}: {Success} {Message}", packagePath, result.Success, result.Message);
        return result;
    }

    public Task HomePrinterAsync(Guid printerId, CancellationToken cancellationToken) =>
            _orchestrator.HomePrinterAsync(printerId, cancellationToken);

    public Task MovePrinterAsync(Guid printerId, MotionAxis axis, double distanceMm, CancellationToken cancellationToken) =>
            _orchestrator.MovePrinterAsync(printerId, axis, distanceMm, cancellationToken);

    public Task SetTemperatureAsync(Guid printerId, string sensorId, int celsius, CancellationToken cancellationToken) =>
            _orchestrator.SetTemperatureAsync(printerId, sensorId, celsius, cancellationToken);

    public Task ExtrudeFilamentAsync(Guid printerId, string sensorId, int distanceMm, CancellationToken cancellationToken) =>
            _orchestrator.ExtrudeFilamentAsync(printerId, sensorId, distanceMm, cancellationToken);

    public Task EditFilamentAsync(Guid printerId, FilamentEdit edit, CancellationToken cancellationToken) =>
            _orchestrator.EditFilamentAsync(printerId, edit, cancellationToken);

    public Task PausePrintJobAsync(Guid printerId, CancellationToken cancellationToken) =>
            _orchestrator.PausePrintJobAsync(printerId, cancellationToken);

    /// <summary>
    /// Loads the developer folder again, for example after a build. The printers that use a developer extension
    /// restart their session with the new version.
    /// </summary>
    public async Task<ExtensionInstallResult> ReloadDeveloperExtensionsAsync(CancellationToken cancellationToken)
    {
        await _reloadGate.WaitAsync(cancellationToken);
        try
        {
            try
            {
                _extensions.BeginDeveloperReload();
                await ReapplyProfilesAsync();    // stops the sessions that use the old version
                _extensions.CompleteDeveloperReload();
            }
            finally
            {
                ConnectorsChanged?.Invoke();
            }

            await ReapplyProfilesAsync();    // starts them again with the new one
            return ExtensionInstallResult.Ok(null, "Developer extensions reloaded.");
        }
        finally
        {
            _reloadGate.Release();
        }
    }

    public Task TrustPrinterIdentityAsync(Guid printerId, string identity, CancellationToken cancellationToken) =>
            _orchestrator.TrustPrinterIdentityAsync(printerId, identity, cancellationToken);

    public Task ResumePrintJobAsync(Guid printerId, CancellationToken cancellationToken) =>
            _orchestrator.ResumePrintJobAsync(printerId, cancellationToken);

    /// <summary>
    /// Sends a command the user typed to a printer.
    /// See <see cref="PrinterOrchestrator.SendConsoleCommandAsync"/> for the checks and errors.
    /// </summary>
    public Task SendConsoleCommandAsync(Guid printerId, string command, CancellationToken cancellationToken) =>
        _orchestrator.SendConsoleCommandAsync(printerId, command, cancellationToken);

    /// <summary>
    /// Sets the developer folder (or clears it with null), loads what is in it and, while it is set, reloads
    /// whenever a build changes the folder. A folder is refused while developer mode is not allowed on this agent.
    /// </summary>
    public async Task<ExtensionInstallResult> SetDeveloperFolderAsync(string? folder, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(folder) && !_extensions.IsDeveloperModeAllowed)
        {
            _logger.LogWarning("Refused developer folder {Folder}: developer mode is off on this agent", folder);
            return ExtensionInstallResult.Fail("Developer mode is off. Turn it on in Settings > Advanced.");
        }

        if (!string.IsNullOrWhiteSpace(folder) && !Directory.Exists(folder))
        {
            return ExtensionInstallResult.Fail("That folder does not exist.");
        }

        if (_extensions.DeveloperFolder is null && !string.IsNullOrWhiteSpace(folder))
        {
            _extensions.CleanUpShadowCopies(_time);
        }

        cancellationToken.ThrowIfCancellationRequested();
        _developerWatcher?.Dispose();
        _developerWatcher = null;
        _extensions.SetDeveloperFolder(folder);

        if (_extensions.DeveloperFolder is { } watched)
        {
            _developerWatcher = new DeveloperExtensionWatcher(watched, () => _ = ReloadOnChangeAsync(), timeProvider: _time);
        }

        await ReloadDeveloperExtensionsAsync(CancellationToken.None);
        _logger.LogInformation("Developer folder is now {Folder}", _extensions.DeveloperFolder ?? "(off)");
        return ExtensionInstallResult.Ok(null, _extensions.DeveloperFolder is null ? "The developer folder is cleared." : "The developer folder is set.");
    }

    /// <summary>
    /// Turns an extension on or off. Printers that use a disabled connector stop their session; they
    /// start again when it is enabled.
    /// </summary>
    public async Task SetExtensionEnabledAsync(string extensionId, bool enabled, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!await ChangeConnectorsAsync(() => _extensions.SetEnabled(extensionId, enabled)))
        {
            _logger.LogWarning("Cannot {Action} extension '{ExtensionId}': it is not installed",
                enabled ? "enable" : "disable", extensionId);
            return;
        }

        _logger.LogInformation("Extension '{ExtensionId}' {State}", extensionId, enabled ? "enabled" : "disabled");
        await ReapplyProfilesAsync();
    }

    /// <summary>The actions a printer offers now. See <see cref="PrinterOrchestrator.GetActionsAsync"/>.</summary>
    public Task<PrinterActionsReply> GetPrinterActionsAsync(Guid printerId, CancellationToken cancellationToken) =>
            _orchestrator.GetActionsReplyAsync(printerId, cancellationToken);

    /// <summary>Runs a printer's action. See <see cref="PrinterOrchestrator.RunActionAsync"/> for the checks and errors.</summary>
    /// <param name="printerId">The printer.</param>
    /// <param name="run">The action and its values.</param>
    /// <param name="maxDanger">The most dangerous action the user may run.</param>
    /// <param name="requestedBy">The name of the user who asked, recorded with the printer's events; null when not known.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    public async Task RunPrinterActionAsync(
        Guid printerId, PrinterActionRun run, PrinterActionDanger maxDanger, string? requestedBy, CancellationToken cancellationToken)
    {
        // Kept from before the send: the action can be renamed or deleted while the printer is waited for.
        var name = run.ActionId;
        try
        {
            await _orchestrator.RunActionAsync(printerId, run, maxDanger, cancellationToken, action => name = action.Name);
            RecordRun(string.Empty);
        }
        catch (UnconfirmedCommandException)
        {
            // The printer may well have run it, so the history says so.
            RecordRun(", but the printer did not confirm it");
            throw;
        }

        void RecordRun(string outcome) => _events.Record(
            printerId,
            PrinterSeverity.Info,
            "action.run",
            string.IsNullOrWhiteSpace(requestedBy) ? $"Ran {name}{outcome}." : $"{requestedBy} ran {name}{outcome}.");
    }

    public Task<PrintStartPlan?> GetPrintStartPlanAsync(Guid printerId, string fileName, CancellationToken cancellationToken) =>
            _orchestrator.GetPrintStartPlanAsync(printerId, fileName, cancellationToken);

    public Task StartPrintJobAsync(Guid printerId, string fileName, PrintStartChoices? choices, CancellationToken cancellationToken) =>
            _orchestrator.StartPrintJobAsync(printerId, fileName, choices, cancellationToken);

    public Task StopPrintJobAsync(Guid printerId, CancellationToken cancellationToken) =>
            _orchestrator.StopPrintJobAsync(printerId, cancellationToken);

    /// <summary>Checks that a printer can be reached with the given settings, before it is saved.</summary>
    /// <param name="connectorId">The connector to test with.</param>
    /// <param name="settings">The settings entered for the printer, including secrets, by the keys the connector declared.</param>
    /// <param name="cancellationToken">Cancels the test.</param>
    /// <param name="printerId">The saved printer the settings are for, or null for one that is not saved yet.</param>
    public async Task<ConnectionTestResult> TestConnectionAsync(
        string connectorId, IReadOnlyDictionary<string, string> settings, CancellationToken cancellationToken, Guid? printerId = null)
    {
        // Settings can hold secrets, so only the connector id is logged.
        _logger.LogInformation("Testing printer connection with connector '{ConnectorId}'", connectorId);

        if (_extensions.IsDisabled(connectorId))
        {
            _logger.LogWarning("Connection test failed: connector '{ConnectorId}' is disabled", connectorId);
            return ConnectionTestResult.Fail($"The extension for connector '{connectorId}' is disabled. Enable it under Settings > Extensions.");
        }

        if (!_extensions.TryGetConnector(connectorId, out var connector))
        {
            _logger.LogWarning("Connection test failed: connector '{ConnectorId}' is not available", connectorId);
            return ConnectionTestResult.Fail($"Connector '{connectorId}' is not available.");
        }

        var profile = new PrinterProfile(
            Guid.NewGuid(),
            connector.Descriptor.Id,
            settings.Where(kv => !string.IsNullOrEmpty(kv.Value)).ToDictionary(kv => kv.Key, kv => kv.Value));
        // A saved printer's own folder holds what the connector remembers of it, such as its certificate.
        var context = new ConnectorContext(
            _logger,
            printerId is { } id
                ? ConnectorContext.FolderOf(_connectorDataRoot, connector.Descriptor.Id, id)
                : Path.Combine(_connectorDataRoot, connector.Descriptor.Id, "connection-test"));

        await using var session = connector.CreateSession(profile, context);
        var result = await session.TestConnectionAsync(cancellationToken);
        if (result.Success)
        {
            _logger.LogInformation("Connection test succeeded for connector '{ConnectorId}'", connectorId);
        }
        else
        {
            _logger.LogWarning("Connection test failed for connector '{ConnectorId}': {Error}", connectorId, result.Error);
        }

        return result;
    }

    /// <summary>
    /// The printers the enabled connectors find on the network in <see cref="DiscoveryTime"/>. A connector whose scan
    /// fails or overruns adds what it found until then, and a found printer is always attributed to the connector that
    /// found it.
    /// </summary>
    public async Task<IReadOnlyList<DiscoveredPrinter>> DiscoverPrintersAsync(CancellationToken cancellationToken)
    {
        var scans = _extensions.EnabledConnectors
            .Where(c => c is IPrinterDiscovery)
            .Select(c => ScanAsync(c, cancellationToken))
            .ToList();
        var found = (await Task.WhenAll(scans)).SelectMany(p => p).ToList();
        _logger.LogInformation("Found {PrinterCount} printer(s) on the network with {ConnectorCount} connector(s)", found.Count, scans.Count);
        return found;
    }

    private async Task<IReadOnlyList<DiscoveredPrinter>> ScanAsync(IConnector connector, CancellationToken cancellationToken)
    {
        var connectorId = connector.Descriptor.Id;
        var found = new List<DiscoveredPrinter>();
        using var overrun = new CancellationTokenSource(DiscoveryTime + DiscoveryGrace, _time);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(overrun.Token, cancellationToken);
        try
        {
            var options = new DiscoveryOptions(DiscoveryTime, []);
            await foreach (var printer in ((IPrinterDiscovery)connector).ScanAsync(options, stop.Token).WithCancellation(stop.Token))
            {
                if (printer is null || string.IsNullOrWhiteSpace(printer.Name) || string.IsNullOrWhiteSpace(printer.Address)
                    || printer.SuggestedSettings is null)
                {
                    // An extension's nullable annotations are not enforced, and the client would fail on the whole answer.
                    _logger.LogWarning("The network scan of connector '{ConnectorId}' found a printer without a name, address or settings", connectorId);
                    continue;
                }

                found.Add(printer with { ConnectorId = connectorId });
                if (found.Count == MaxDiscoveredPerConnector)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("The network scan of connector '{ConnectorId}' did not stop when its time was up", connectorId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "The network scan of connector '{ConnectorId}' failed", connectorId);
        }

        return found;
    }

    /// <summary>Removes an installed extension. Printers that use it stop their session.</summary>
    public async Task<ExtensionInstallResult> UninstallExtensionAsync(string extensionId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = await ChangeConnectorsAsync(() => _extensions.Uninstall(extensionId));
        _logger.LogInformation("Removal of extension '{ExtensionId}': {Success} {Message}", extensionId, result.Success, result.Message);
        if (result.Success)
        {
            await ReapplyProfilesAsync();
        }

        return result;
    }

    public Task<PrintMetadata?> FindFileAsync(Guid printerId, string fileName, CancellationToken cancellationToken) =>
        _orchestrator.FindFileAsync(printerId, fileName, cancellationToken);

    public Task UploadFileAsync(Guid printerId, Stream stream, string fileName, bool overwrite, CancellationToken cancellationToken) =>
        _orchestrator.UploadFileAsync(printerId, stream, fileName, overwrite, cancellationToken);

    // One at a time, and the set is replaced and read inside the gate: otherwise a re-apply that read the old set
    // could finish last, stop the session of a printer added in between, and forget its history.
    private async Task ApplyAsync(
        (IReadOnlyList<PrinterProfile> Profiles, IReadOnlyList<Guid> DisabledPrinterIds)? replacement,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<Guid, PrinterActionSettings>? actionSettings = null)
    {
        await _applyGate.WaitAsync(cancellationToken);
        try
        {
            if (_stopping)
            {
                _logger.LogDebug("The agent is stopping; it starts no printers");
                return;
            }

            if (replacement is { } next)
            {
                _profiles = next.Profiles;
                _disabledPrinterIds = next.DisabledPrinterIds;
            }

            var profiles = _profiles;
            // Profiles carry secrets, so only their number is logged.
            _logger.LogInformation("Applying {ProfileCount} printer profile(s)", profiles.Count);
            await _orchestrator.ApplyProfilesAsync(WithoutDisabledConnectors(profiles), actionSettings);

            // A printer that was deleted takes its history with it; one whose connector is only turned off keeps it.
            var printerIds = profiles.Select(p => p.PrinterId).ToList();
            _events.Retain(printerIds);
            _console.Retain(printerIds);
            _telemetry.Retain(printerIds);

            // Disabled printers and printers of disabled connectors keep their file cache.
            if (_fileCache is not null)
            {
                await _fileCache.PruneAsync(printerIds.Concat(_disabledPrinterIds).ToList(), cancellationToken);
            }
        }
        finally
        {
            _applyGate.Release();
        }
    }

    // Applies the printers the agent already has again, after the set of usable connectors changed. That change is made
    // already, so this cannot be cancelled: the printers would keep running with the old set.
    private Task ReapplyProfilesAsync() => ApplyAsync(null, CancellationToken.None);

    // The backend goes by the last report, so it is made before the caller restarts the printers, which can take long or fail.
    // A change that could not be saved took effect all the same, so it is reported too and the printers follow it here.
    private async Task<T> ChangeConnectorsAsync<T>(Func<T> change)
    {
        T result;
        try
        {
            result = change();
        }
        catch
        {
            ConnectorsChanged?.Invoke();
            try
            {
                await ReapplyProfilesAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not apply the printers after an extension change that failed");
            }

            throw;
        }

        ConnectorsChanged?.Invoke();
        return result;
    }

    private async Task ReloadOnChangeAsync()
    {
        try
        {
            _logger.LogInformation("The developer folder changed; reloading developer extensions");
            await ReloadDeveloperExtensionsAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to reload developer extensions");
        }
    }

    // A printer whose connector the user disabled gets no session; unknown connectors are passed
    // through so the orchestrator can report them.
    private List<PrinterProfile> WithoutDisabledConnectors(IReadOnlyList<PrinterProfile> profiles) =>
        profiles.Where(p => !_extensions.IsDisabled(p.ConnectorId)).ToList();

    private void OnTelemetry(PrinterTelemetry telemetry)
    {
        // The history is a side feature: if recording fails, the live state must still reach the clients.
        TelemetrySample? sample = null;
        try
        {
            sample = _telemetry.Record(telemetry);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not record the telemetry history of printer {PrinterId}", telemetry.PrinterId);
        }

        if (TelemetryReported is not { } handlers)
        {
            return;
        }

        var reported = new PrinterTelemetryReported(telemetry, sample);
        foreach (var handler in handlers.GetInvocationList().Cast<Action<PrinterTelemetryReported>>())
        {
            try
            {
                handler(reported);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "A handler of telemetry for printer {PrinterId} failed", telemetry.PrinterId);
            }
        }
    }

    /// <summary>The end of the sink chain the printer sessions write to: records history, then raises the event.</summary>
    private sealed class HistorySink : ITelemetrySink
    {
        private readonly AgentWorker _worker;

        public HistorySink(AgentWorker worker)
        {
            _worker = worker;
        }

        public void Send(PrinterTelemetry telemetry) => _worker.OnTelemetry(telemetry);
    }
}
