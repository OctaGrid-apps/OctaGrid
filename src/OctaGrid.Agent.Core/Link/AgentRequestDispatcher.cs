using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Reflection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.AgentLink;
using OctaGrid.Protocol.AgentLink.Notifications;
using OctaGrid.Protocol.AgentLink.Replies;
using OctaGrid.Protocol.AgentLink.Requests;
using OctaGrid.Protocol.Messaging;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Agent.Core.Link;

/// <summary>
/// The agent's side of the link to a backend: takes a request message, does it with the
/// <see cref="AgentWorker"/> and answers with a reply or an error. It also forwards what the worker reports
/// on its own to the <see cref="AgentNotificationHub"/>. The transport (in process today, SignalR later)
/// calls <see cref="DispatchAsync"/> and <see cref="Connect"/> and never the worker.
/// </summary>
public sealed class AgentRequestDispatcher : IDisposable
{
    private static readonly AgentAck Ack = new();

    private readonly AgentDownloads _downloads;
    private readonly AgentNotificationHub _hub;
    private readonly ILogger<AgentRequestDispatcher> _logger;
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _running = new();

    // Held from reading the connectors until they are published, so the list published last is the newest.
    private readonly Lock _connectorOrder = new();

    // Held from noticing a state change until it is published, so a new connection gets the last changes before newer ones.
    private readonly Lock _stateOrder = new();
    private readonly PrinterStateTracker _states;
    private readonly AgentUploads _uploads;
    private readonly AgentWorker _worker;

    // Held while the transfers of a lost connection are discarded, so that a new one cannot start any among them.
    private readonly Lock _connecting = new();
    private Connection? _connection;

    private readonly TelemetryThrottle _telemetry;

    // Replaced as a whole and read without a lock: lines arrive on connector threads while a request changes it.
    private volatile FrozenSet<Guid> _openConsoles = [];

    public AgentRequestDispatcher(
        AgentWorker worker,
        AgentUploads uploads,
        AgentDownloads downloads,
        AgentNotificationHub hub,
        ILogger<AgentRequestDispatcher>? logger = null,
        TimeProvider? time = null)
    {
        _worker = worker;
        _uploads = uploads;
        _downloads = downloads;
        _hub = hub;
        _states = new PrinterStateTracker(time);
        _telemetry = new TelemetryThrottle(_hub.Publish, time ?? TimeProvider.System);
        _logger = logger ?? NullLogger<AgentRequestDispatcher>.Instance;

        _worker.TelemetryReported += OnTelemetryReported;
        _worker.EventRecorded += OnEventRecorded;
        _worker.ActionsOffered += OnActionsOffered;
        _worker.ActionsChanged += OnActionsChanged;
        _worker.ConsoleLineRecorded += OnConsoleLineRecorded;
        _worker.ConnectorsChanged += OnConnectorsChanged;
    }

    /// <summary>
    /// Handles one request. A failure the app understands (<see cref="AppException"/>) becomes an error in the
    /// reply; cancellation and unexpected exceptions are thrown, for the transport to deal with.
    /// </summary>
    /// <exception cref="OperationCanceledException">
    /// The token was cancelled, or a <see cref="CancelRequest"/> named this request. Nobody waits for a reply then.
    /// </exception>
    public async Task<AgentReplyEnvelope> DispatchAsync(AgentRequestEnvelope envelope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        // Only the kind of request is logged: several requests carry secrets or file content. Camera frame requests are
        // not logged at all, because a visible camera sends many each second.
        if (envelope.Request is not GetCameraFrameRequest)
        {
            _logger.LogDebug("Handling {RequestType} ({CorrelationId})", envelope.Request.GetType().Name, envelope.CorrelationId);
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var tracked = _running.TryAdd(envelope.CorrelationId, stop);
        try
        {
            return new AgentReplyEnvelope(envelope.CorrelationId, await HandleAsync(envelope.Request, stop.Token));
        }
        catch (AppException ex)
        {
            _logger.LogInformation("{RequestType} ({CorrelationId}) was refused: {ErrorTitle}",
                envelope.Request.GetType().Name, envelope.CorrelationId, ex.Title);
            return new AgentReplyEnvelope(envelope.CorrelationId, Reply: null, AgentError.From(ex));
        }
        finally
        {
            if (tracked)
            {
                _running.TryRemove(envelope.CorrelationId, out _);
            }
        }
    }

    /// <summary>
    /// The first message the agent sends when it connects to a backend: who it is and which protocol it speaks.
    /// The transport sends it and lets requests through only once the backend accepted it.
    /// </summary>
    /// <param name="agentId">The agent's id, as it was paired (in Local mode, the local agent's row).</param>
    public static AgentHello Hello(Guid agentId)
    {
        var assembly = typeof(AgentRequestDispatcher).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString()
            ?? "unknown";
        return new AgentHello(agentId, version, AgentProtocol.Version);
    }

    /// <summary>
    /// Sends what the agent reports to a backend that accepted its <see cref="Hello"/>. What it reported while no
    /// backend was connected is lost, so each printer's last state changes and its action list are sent again, and so
    /// are the agent's connectors. The transport calls this for every new connection, also after a short interruption.
    /// </summary>
    /// <param name="send">
    /// Queues a notification for the backend. Called from any thread and while state changes wait, so it must return at
    /// once and never call the agent.
    /// </param>
    /// <returns>
    /// Dispose it when the connection is lost, which also discards the file transfers that ran over it. The transport ends the
    /// requests of that connection first, by cancelling the token of <see cref="DispatchAsync"/>.
    /// </returns>
    public IDisposable Connect(Action<AgentNotification> send)
    {
        ArgumentNullException.ThrowIfNull(send);

        var connection = new Connection(this, send);
        try
        {
            lock (_stateOrder)
            {
                connection.Open();
                foreach (var change in _states.LastReported())
                {
                    send(change);
                }
            }

            // After Open, so a change that this misses is published to the connection.
            lock (_connectorOrder)
            {
                send(new ConnectorsChanged(_worker.ConnectorDescriptors));
            }

            _worker.ReportActionsAgain();

            // Only now: one that fails above must not discard the transfers of the connection before it.
            lock (_connecting)
            {
                _connection = connection;
            }

            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        _worker.TelemetryReported -= OnTelemetryReported;
        _worker.EventRecorded -= OnEventRecorded;
        _worker.ActionsOffered -= OnActionsOffered;
        _worker.ActionsChanged -= OnActionsChanged;
        _worker.ConsoleLineRecorded -= OnConsoleLineRecorded;
        _worker.ConnectorsChanged -= OnConnectorsChanged;
        _telemetry.Dispose();
    }

    private async Task<AgentReply> HandleAsync(AgentRequest request, CancellationToken ct)
    {
        switch (request)
        {
            case StartPrintRequest r:
                RequireFileName(r.FileName);
                RequireBounded(r.Choices);
                await _worker.StartPrintJobAsync(r.PrinterId, r.FileName, r.Choices, ct);
                return Ack;
            case GetPrintStartPlanRequest r:
                RequireFileName(r.FileName);
                return new PrintStartPlanReply(await _worker.GetPrintStartPlanAsync(r.PrinterId, r.FileName, ct));
            case HomePrinterRequest r:
                await _worker.HomePrinterAsync(r.PrinterId, ct);
                return Ack;
            case MovePrinterRequest r:
                await _worker.MovePrinterAsync(r.PrinterId, r.Axis, r.DistanceMm, ct);
                return Ack;
            case SetTemperatureRequest r:
                await _worker.SetTemperatureAsync(r.PrinterId, r.SensorId, r.Celsius, ct);
                return Ack;
            case ExtrudeFilamentRequest r:
                await _worker.ExtrudeFilamentAsync(r.PrinterId, r.SensorId, r.DistanceMm, ct);
                return Ack;
            case EditFilamentRequest r:
                await _worker.EditFilamentAsync(r.PrinterId, r.Edit, ct);
                return Ack;
            case PausePrintRequest r:
                await _worker.PausePrintJobAsync(r.PrinterId, ct);
                return Ack;
            case ResumePrintRequest r:
                await _worker.ResumePrintJobAsync(r.PrinterId, ct);
                return Ack;
            case StopPrintRequest r:
                await _worker.StopPrintJobAsync(r.PrinterId, ct);
                return Ack;

            case TrustPrinterIdentityRequest r:
                await _worker.TrustPrinterIdentityAsync(r.PrinterId, r.Identity, ct);
                return Ack;

            case ListPrinterFilesRequest r:
                return new PrinterFilesReply(await _worker.GetPrinterFilesAsync(r.PrinterId, ct));
            case GetPrinterFileDetailsRequest r:
                RequireFileNames(r.FileNames);
                return new PrinterFilesReply(await _worker.GetPrinterFileDetailsAsync(r.PrinterId, r.FileNames, ct));
            case GetPrintThumbnailRequest r:
                RequireFileName(r.FileName);
                return new PrintThumbnailReply(await _worker.GetThumbnailAsync(r.PrinterId, r.FileName, ct));
            case GetPrintJobDetailsRequest r:
                return new PrintJobDetailsReply(await _worker.GetPrintJobDetailsAsync(r.PrinterId, r.FileName, r.Plate, ct));
            case GetPrintJobPictureRequest r:
                return new PrintThumbnailReply(await _worker.GetPrintJobPictureAsync(r.PrinterId, r.FileName, r.StartedAt, ct));
            case DeletePrinterFileRequest r:
                RequireFileName(r.FileName);
                await _worker.DeleteFileAsync(r.PrinterId, r.FileName, ct);
                return Ack;
            case FindPrinterFileRequest r:
                RequireFileName(r.FileName);
                return new PrinterFileReply(await _worker.FindFileAsync(r.PrinterId, r.FileName, ct));
            case StorePrinterFileRequest r:
                using (var upload = await _uploads.CompleteAsync(r.UploadId, extension: null, ct))
                {
                    // Checked once the upload is taken, so a refused one leaves no file behind.
                    Require(PrinterFileNameRules.IsValidForUpload(r.FileName), "fileName", "A file cannot be stored on the printer under this name.");
                    await _worker.UploadFileAsync(r.PrinterId, upload.Content, r.FileName, r.Overwrite, ct);
                }

                return Ack;
            case DownloadPrinterFileRequest r:
                RequireFileName(r.FileName);
                var (downloadId, length) = await _downloads.BeginAsync(
                    (destination, token) => _worker.DownloadFileAsync(r.PrinterId, r.FileName, destination, token), ct);
                if (ct.IsCancellationRequested)
                {
                    // Nobody learns the id, so nobody else would end it.
                    await _downloads.AbortAsync(downloadId);
                    ct.ThrowIfCancellationRequested();
                }

                return new DownloadStartedReply(downloadId, length, AgentDownloads.MaxChunkSize, AgentDownloads.MaxChunksInFlight);
            case DownloadChunkRequest r:
                return new DownloadChunkReply(await _downloads.ReadAsync(r.DownloadId, r.Sequence, ct));
            case AbortDownloadRequest r:
                await _downloads.AbortAsync(r.DownloadId);
                return Ack;

            case GetPrinterCameraRequest r:
                return new PrinterCameraReply(await _worker.GetCameraAsync(r.PrinterId, ct));
            case GetCameraFrameRequest r:
                return await _worker.GetCameraFrameAsync(r.PrinterId, r.SeenSequence, ct);

            case GetPrinterConsoleRequest r:
                return new PrinterConsoleReply(_worker.GetPrinterConsole(r.PrinterId, r.AfterSequence, r.Limit));
            case SendConsoleCommandRequest r:
                await _worker.SendConsoleCommandAsync(r.PrinterId, r.Command, ct);
                return Ack;
            case GetPrinterActionsRequest r:
                return await _worker.GetPrinterActionsAsync(r.PrinterId, ct);
            case RunConfirmedPrinterActionRequest r:
                await _worker.RunPrinterActionAsync(r.PrinterId, r.Run, r.MaxDanger, r.RequestedBy, ct);
                return Ack;
            case GetPrinterEventsRequest r:
                return new PrinterEventsReply(_worker.GetPrinterEvents(r.PrinterId, r.AfterSequence, r.Limit));
            case GetPrinterBackfillRequest r:
                return new PrinterBackfillReply(r.Printers.Select(p => _worker.GetPrinterBackfill(p.PrinterId, p.After)).ToList());
            case SetWatchedPrintersRequest r:
                _telemetry.SetWatched(r.PrinterIds);
                _openConsoles = r.ConsolePrinterIds.ToFrozenSet();
                return Ack;

            case ApplyPrinterProfilesRequest r:
                await _worker.ApplyProfilesAsync(r.Profiles, r.DisabledPrinterIds, ct, r.ActionSettings);
                _states.Retain(r.Profiles.Select(p => p.PrinterId).ToList());
                return Ack;
            case TestConnectionRequest r:
                return new ConnectionTestReply(await _worker.TestConnectionAsync(r.ConnectorId, r.Settings, ct, r.PrinterId));

            case GetConnectorsRequest:
                return new ConnectorsReply(_worker.ConnectorDescriptors);
            case DiscoverPrintersRequest:
                return new DiscoveredPrintersReply(await _worker.DiscoverPrintersAsync(ct));
            case GetExtensionsRequest:
                return new ExtensionsReply(_worker.GetExtensions());
            case SetExtensionEnabledRequest r:
                await _worker.SetExtensionEnabledAsync(r.ExtensionId, r.Enabled, ct);
                return Ack;
            case InstallExtensionRequest r:
                using (var upload = await _uploads.CompleteAsync(r.UploadId, AgentUploads.PackageExtension, ct))
                {
                    // Unpacking is blocking file work, so it is kept off the caller's thread.
                    var path = upload.Path;
                    return new ExtensionChangeReply(await Task.Run(() => _worker.InstallExtension(path), ct));
                }

            case ApproveExtensionRequest r:
                return new ExtensionChangeReply(await _worker.ApproveExtensionAsync(r.ExtensionId, ct));
            case UninstallExtensionRequest r:
                return new ExtensionChangeReply(await _worker.UninstallExtensionAsync(r.ExtensionId, ct));
            case GetDeveloperFolderRequest:
                return new DeveloperFolderReply(_worker.DeveloperFolder);
            case SetDeveloperFolderRequest r:
                return new ExtensionChangeReply(await _worker.SetDeveloperFolderAsync(r.Folder, ct));
            case ReloadDeveloperExtensionsRequest:
                return new ExtensionChangeReply(await _worker.ReloadDeveloperExtensionsAsync(ct));

            case BeginUploadRequest r:
                var chunksInFlight = Math.Clamp(r.ChunksInFlight, 1, AgentUploads.MaxChunksInFlight);
                var uploadId = _uploads.Begin(r.Length, chunksInFlight);
                if (ct.IsCancellationRequested)
                {
                    // Nobody learns the id, so nobody else would end it.
                    await _uploads.AbortAsync(uploadId);
                    ct.ThrowIfCancellationRequested();
                }

                return new UploadStartedReply(uploadId, AgentUploads.MaxChunkSize, chunksInFlight);
            case UploadChunkRequest r:
                await _uploads.AppendAsync(r.UploadId, r.Sequence, r.Data, ct);
                return Ack;
            case AbortUploadRequest r:
                await _uploads.AbortAsync(r.UploadId);
                return Ack;

            case CancelRequest r:
                // Not awaited: a connector may hang while it is cancelled, and the sender only needs to know it was told.
                _ = StopAsync(r.CorrelationId);
                return Ack;

            default:
                // A request from a newer backend: say so instead of failing in an unexpected way.
                var name = request is UnknownAgentRequest unknown ? unknown.WireName : request.GetType().Name;
                throw new ValidationException("request", $"This agent does not understand '{name}'. Update the agent.");
        }
    }

    // A newer connection may already run transfers of its own. What the old one left is then discarded when it is idle.
    private void Disconnect(Connection connection)
    {
        lock (_connecting)
        {
            if (_connection == connection)
            {
                _connection = null;

                // Takes every transfer off the lists before it first waits.
                _ = DiscardTransfersAsync();
            }
        }
    }

    private async Task DiscardTransfersAsync()
    {
        try
        {
            await Task.WhenAll(_uploads.AbortAllAsync(), _downloads.AbortAllAsync());
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not discard the file transfers of a lost connection");
        }
    }

    private async Task StopAsync(Guid correlationId)
    {
        if (!_running.TryGetValue(correlationId, out var request))
        {
            return;
        }

        try
        {
            await request.CancelAsync();
        }
        catch (ObjectDisposedException)
        {
            // It was answered in the meantime.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "A connector failed while request {CorrelationId} was cancelled", correlationId);
        }
    }

    // The backend checks the same rules. An agent in Remote mode does not rely on that.
    private static void RequireFileName(string fileName) =>
        Require(PrinterFileNameRules.IsValid(fileName), "fileName", "This is not the name of a file on the printer.");

    private static void RequireFileNames(IReadOnlyList<string> fileNames)
    {
        Require(fileNames is { Count: <= PrinterFileNameRules.MaxFiles }, "fileNames", $"Ask for at most {PrinterFileNameRules.MaxFiles} files at once.");
        Require(fileNames.All(PrinterFileNameRules.IsValid), "fileNames", "This is not the name of a file on the printer.");
    }

    private static void RequireBounded(PrintStartChoices? choices)
    {
        if (choices is not null && PrintStartChoicesRules.Validate(choices) is { Count: > 0 } errors)
        {
            throw new ValidationException(errors);
        }
    }

    private static void Require(bool accepted, string field, string message)
    {
        if (!accepted)
        {
            throw new ValidationException(field, message);
        }
    }

    private void OnConnectorsChanged()
    {
        lock (_connectorOrder)
        {
            _hub.Publish(new ConnectorsChanged(_worker.ConnectorDescriptors));
        }
    }

    // Lines can come by the dozen each second, and a console that opens reads what it missed.
    private void OnConsoleLineRecorded(PrinterConsoleLineRecorded recorded)
    {
        if (_openConsoles.Contains(recorded.PrinterId))
        {
            _hub.Publish(recorded);
        }
    }

    private void OnEventRecorded(PrinterEventRecorded recorded) => _hub.Publish(recorded);

    private void OnActionsOffered(PrinterActionsOffered offered) => _hub.Publish(offered);

    private void OnActionsChanged(PrinterActionsChanged changed) => _hub.Publish(changed);

    // Telemetry is sent only for printers somebody shows: it is by far the largest stream. Events and state changes are
    // rare and go out for every printer; the backend follows print jobs by the state changes.
    private void OnTelemetryReported(PrinterTelemetryReported reported)
    {
        lock (_stateOrder)
        {
            if (_states.Observe(reported.Telemetry) is { } changed)
            {
                _hub.Publish(changed);
            }
        }

        _telemetry.Report(reported);
    }

    private sealed class Connection : IDisposable
    {
        private readonly AgentRequestDispatcher _dispatcher;
        private readonly Action<AgentNotification> _send;

        public Connection(AgentRequestDispatcher dispatcher, Action<AgentNotification> send)
        {
            _dispatcher = dispatcher;
            _send = send;
        }

        public void Open() => _dispatcher._hub.Published += Send;

        public void Dispose()
        {
            // Removes only this connection's own handler, also when another one uses the same delegate.
            _dispatcher._hub.Published -= Send;
            _dispatcher.Disconnect(this);
        }

        private void Send(AgentNotification notification) => _send(notification);
    }
}
