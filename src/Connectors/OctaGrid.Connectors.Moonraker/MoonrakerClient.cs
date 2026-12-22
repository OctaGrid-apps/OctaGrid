using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using StreamJsonRpc;

namespace OctaGrid.Connectors.Moonraker;

internal sealed class MoonrakerClient : IPrinterSession, IPrintControl, IFileStorage, IFileDetails, IFileDownload, IThumbnails, IConsoleOutput, IConsoleInput, IVerifiedPrinterActions
{
    // Subscribed to besides the temperatures. print_stats.message holds why a print failed (state "error");
    // webhooks.state_message only explains Klipper itself.
    internal static readonly IReadOnlyDictionary<string, string[]> StatusObjects = new Dictionary<string, string[]>
    {
        ["webhooks"] = ["state", "state_message"],
        ["print_stats"] = ["filename", "state", "message", "total_duration", "print_duration", "filament_used", "info"],
        ["display_status"] = ["progress"],
        ["gcode_move"] = ["gcode_position"],
    };

    private const string DefaultGCodeRoot = "gcodes";

    // Metadata requests sent at once: Moonraker answers them from its own database, but runs on a small host.
    private const int DetailsConcurrency = 4;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan MaxReconnectDelay = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(10);

    // The default websocket handler follows redirects to whatever server the printer names, and takes the API key along.
    private static readonly HttpMessageInvoker WebSockets = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });

    // Null when the address names no Moonraker server, and then there is no file client either.
    private readonly MoonrakerAddress? _address;
    private readonly MoonrakerApiKey? _apiKey;
    private readonly MoonrakerFileClient? _fileClient;
    private readonly ILogger<MoonrakerClient> _logger;
    private readonly ILoggerFactory _loggerFactory;
    private readonly PrinterProfile _profile;
    private readonly TimeSpan _reconnectDelay = TimeSpan.FromSeconds(5);
    private readonly TimeProvider _time;
    private readonly HttpMessageInvoker _webSockets;
    private IConsoleSink? _console;

    private volatile MacroCatalog _macros = new();

    /// <inheritdoc />
    public event EventHandler? ActionsChanged;
    private volatile JsonRpc? _jsonRpc;
    private MoonrakerListener? _listener;

    // The files of the last listing by path, replaced as a whole on each listing.
    private volatile IReadOnlyDictionary<string, PrintMetadata> _listed = new Dictionary<string, PrintMetadata>();

    /// <param name="profile">The printer and its settings.</param>
    /// <param name="loggerFactory">Optional logger factory.</param>
    /// <param name="webSockets">Opens the websocket in place of the default handler; for tests.</param>
    /// <param name="time">Times how long a session waits for an answer; for tests.</param>
    public MoonrakerClient(
        PrinterProfile profile, ILoggerFactory? loggerFactory = null, HttpMessageInvoker? webSockets = null, TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        _profile = profile;
        _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
        _logger = _loggerFactory.CreateLogger<MoonrakerClient>();
        _apiKey = MoonrakerApiKey.Of(profile);
        _webSockets = webSockets ?? WebSockets;
        if (MoonrakerAddress.TryParse(profile.Get("url"), out var address))
        {
            _address = address;
            _fileClient = new MoonrakerFileClient(address.Http, _loggerFactory.CreateLogger<MoonrakerFileClient>(), _apiKey);
        }
    }

    private Guid PrinterId => _profile.PrinterId;

    public async Task DeleteFileAsync(string fileName, CancellationToken cancellationToken)
    {
        var rpc = RequireRpc();

        _logger.LogInformation("Deleting file '{FileName}' on Moonraker printer {PrinterId}", fileName, PrinterId);
        await rpc.InvokeWithParameterObjectAsync<JsonElement>("server.files.delete_file", new { path = $"{DefaultGCodeRoot}/{fileName}" }, cancellationToken: cancellationToken);
    }

    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }

    // The caller's cancellationToken is honoured (MoonrakerFileClient still bounds the RPC with its own timeout).
    public async Task<PrintThumbnail?> GetThumbnailAsync(string fileName, CancellationToken cancellationToken)
    {
        // Captured once: the session can end (and null these) while the call is in flight.
        var rpc = _jsonRpc;
        var listener = _listener;
        if (rpc is null)
        {
            return null;
        }

        // ToDo: Cache the result for the current file name
        var result = await MoonrakerFileClient.GetFileMetadataAsync(rpc, fileName, cancellationToken, _logger).ConfigureAwait(false);

        listener?.OnFileMetadata(fileName, result.EstimatedTimeSeconds, result.Layers);

        if (result.ThumbnailFilePath is null || _fileClient is null)
        {
            return null;
        }

        var thumbnail = await _fileClient.DownloadBestThumbnailAsync(fileName, result.ThumbnailFilePath, cancellationToken).ConfigureAwait(false);
        return thumbnail;
    }

    /// <summary>
    /// The files as one listing gives them: path, size and date, with <see cref="PrintMetadata.DetailsPending"/> set.
    /// What the slicer recorded is read per file, and only for the files the app shows (<see cref="GetFileDetailsAsync"/>).
    /// </summary>
    public async Task<IReadOnlyList<PrintMetadata>> ListFilesAsync(CancellationToken cancellationToken)
    {
        var rpc = RequireRpc();

        _logger.LogDebug("Listing files on Moonraker printer {PrinterId}", PrinterId);
        var files = await rpc.InvokeWithParameterObjectAsync<JsonElement>("server.files.list", cancellationToken: cancellationToken);
        var listed = ParseListing(files);
        _listed = listed.ToDictionary(f => f.FileName, StringComparer.Ordinal);

        _logger.LogDebug("Listed {FileCount} file(s) on Moonraker printer {PrinterId}", listed.Count, PrinterId);
        return listed;
    }

    /// <summary>
    /// What the slicer recorded in the named files, read a few at a time. A file the last listing did not show is left
    /// out; one whose metadata cannot be read keeps what the listing said.
    /// </summary>
    public async Task<IReadOnlyList<PrintMetadata>> GetFileDetailsAsync(IReadOnlyList<string> fileNames, CancellationToken cancellationToken)
    {
        var rpc = RequireRpc();
        var listed = _listed;
        var files = fileNames
            .Distinct(StringComparer.Ordinal)
            .Select(name => listed.GetValueOrDefault(name))
            .OfType<PrintMetadata>()
            .ToList();

        var details = new PrintMetadata[files.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, files.Count), new ParallelOptions
        {
            MaxDegreeOfParallelism = DetailsConcurrency,
            CancellationToken = cancellationToken,
        }, async (index, ct) =>
        {
            var read = await MoonrakerFileClient.GetFileMetadataAsync(rpc, files[index].FileName, ct, _logger).ConfigureAwait(false);
            details[index] = Describe(files[index], read);
        }).ConfigureAwait(false);

        return details;
    }

    /// <summary>
    /// The files of a <c>server.files.list</c> answer: path, size and modified time (Unix seconds), with the slicer's
    /// details still to be read.
    /// </summary>
    internal static IReadOnlyList<PrintMetadata> ParseListing(JsonElement files) =>
        files.ValueKind != JsonValueKind.Array
            ? []
            : files.EnumerateArray()
                .Select(f => (
                    Path: f.TryGetProperty("path", out var path) && path.ValueKind == JsonValueKind.String ? path.GetString() : null,
                    Size: f.TryGetDouble("size", out var size) ? (long)size : 0,
                    ModifiedAt: f.TryGetDouble("modified", out var modified)
                        ? DateTimeOffset.FromUnixTimeMilliseconds((long)(modified * 1000))
                        : (DateTimeOffset?)null))
                .Where(f => !string.IsNullOrWhiteSpace(f.Path))
                .Select(f => new PrintMetadata(f.Path!, f.Size, null, null, null, f.ModifiedAt, DetailsPending: true))
                .ToList();

    /// <summary>
    /// A listed file with what its metadata says. When the metadata could not be read, the file keeps what the listing
    /// said, and is no longer pending; the file cache asks for it again with the next listing.
    /// </summary>
    internal static PrintMetadata Describe(PrintMetadata listed, MoonrakerFileClient.FileMetadataResult read) =>
        read.FileName is null
            ? listed with { DetailsPending = false }
            : listed with
            {
                FileSize = listed.FileSize > 0 ? listed.FileSize : read.FileSize,
                MaterialType = read.MaterialType,
                NozzleDiameter = read.NozzleDiameter,
                EstimatedTimeSeconds = read.EstimatedTimeSeconds,
                FilamentWeightGrams = read.FilamentWeightGrams,
                FilamentLengthMm = read.FilamentLengthMm,
                DetailsPending = false,
            };

    public async Task PausePrintAsync(CancellationToken cancellationToken)
    {
        var rpc = RequireRpc();

        _logger.LogInformation("Pausing print job on Moonraker printer {PrinterId}", PrinterId);
        await rpc.InvokeWithParameterObjectAsync<JsonElement>("printer.print.pause", cancellationToken: cancellationToken);
    }

    public async Task ResumePrintAsync(CancellationToken cancellationToken)
    {
        var rpc = RequireRpc();

        _logger.LogInformation("Resuming print job on Moonraker printer {PrinterId}", PrinterId);
        await rpc.InvokeWithParameterObjectAsync<JsonElement>("printer.print.resume", cancellationToken: cancellationToken);
    }

    public async Task RunAsync(ITelemetrySink telemetry, CancellationToken cancellationToken)
    {
        // Retrying cannot help: the session is started again when the printer's settings change.
        if (_address is null)
        {
            // The address is not logged: as typed it may hold a user name and password.
            _logger.LogError("Moonraker printer {PrinterId} has an address that names no server", PrinterId);
            ReportUnusable(telemetry, MoonrakerAddress.Unusable);
            return;
        }

        if (_apiKey is { IsUsable: false })
        {
            _logger.LogError("Moonraker printer {PrinterId} has an API key that cannot be sent", PrinterId);
            ReportUnusable(telemetry, MoonrakerApiKey.Unusable);
            return;
        }

        var uri = _address.WebSocket;
        var delay = _reconnectDelay;

        while (!cancellationToken.IsCancellationRequested)
        {
            var connected = false;
            var redirected = false;
            try
            {
                using var ws = new ClientWebSocket();
                // Ping every 15s AND fail the socket if no pong arrives within the timeout. Without a
                // timeout a frozen peer is never detected (the socket just looks open forever), so
                // pending requests hang and the reconnect loop below never gets a chance to run.
                ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
                ws.Options.KeepAliveTimeout = TimeSpan.FromSeconds(10);
                ws.Options.CollectHttpResponseDetails = true;
                _apiKey?.AddTo(ws.Options);

                _logger.LogDebug("Connecting to Moonraker printer {PrinterId} at {Uri}", PrinterId, uri);
                using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    connectCts.CancelAfter(ConnectTimeout);
                    try
                    {
                        await ws.ConnectAsync(uri, _webSockets, connectCts.Token).ConfigureAwait(false);
                    }
                    catch (WebSocketException) when (MoonrakerAddress.IsRedirect(ws.HttpStatusCode))
                    {
                        redirected = true;
                        throw;
                    }
                }

                connected = true;
                _logger.LogInformation("Connected to Moonraker printer {PrinterId} at {Uri}", PrinterId, uri);
                await RunSessionAsync(PrinterId, ws, telemetry, cancellationToken).ConfigureAwait(false);
                _logger.LogInformation("Moonraker connection to {Uri} closed for printer {PrinterId}", uri, PrinterId);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Moonraker connection to {Uri} failed for printer {PrinterId}", uri, PrinterId);
            }

            if (redirected)
            {
                ReportUnusable(telemetry, MoonrakerAddress.Redirected);
            }
            else if (!connected)
            {
                telemetry.Send(new PrinterTelemetry(PrinterId) { State = UniversalPrinterState.Offline });
            }

            // Reset backoff after a successful connection, otherwise grow it.
            delay = connected
                ? _reconnectDelay
                : TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaxReconnectDelay.Ticks));

            _logger.LogDebug("Reconnecting to Moonraker printer {PrinterId} in {DelaySeconds}s", PrinterId, delay.TotalSeconds);
            try
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private void ReportUnusable(ITelemetrySink telemetry, string reason) =>
        telemetry.Send(new PrinterTelemetry(PrinterId)
        {
            State = UniversalPrinterState.Offline,
            Conditions = [new PrinterCondition("connection.failed", PrinterSeverity.Error, reason)],
        });

    public async Task SendCommandAsync(string command, CancellationToken cancellationToken)
    {
        var rpc = RequireRpc();

        try
        {
            // The answer is not awaited here: Klipper reports it as console output (notify_gcode_response), and the call
            // returns once the command has run.
            await rpc.InvokeWithParameterObjectAsync<JsonElement>("printer.gcode.script", new { script = command }, cancellationToken: cancellationToken);
        }
        catch (RemoteInvocationException ex)
        {
            // Klipper refused the command (an unknown command, a value out of range, a printer in shutdown): the reason is
            // for the user, so it is passed on as a rejected command and not as a fault of the connection.
            throw new ValidationException("command", ex.Message);
        }
    }

    public void SetConsoleSink(IConsoleSink sink) => _console = sink;

    public async Task StartPrintAsync(string fileName, CancellationToken cancellationToken)
    {
        var rpc = RequireRpc();

        _logger.LogInformation("Starting print job '{FileName}' on Moonraker printer {PrinterId}", fileName, PrinterId);
        await rpc.InvokeWithParameterObjectAsync<JsonElement>("printer.print.start", new { filename = fileName }, cancellationToken: cancellationToken);
    }

    public async Task StopPrintAsync(CancellationToken cancellationToken)
    {
        var rpc = RequireRpc();

        _logger.LogInformation("Stopping print job on Moonraker printer {PrinterId}", PrinterId);
        await rpc.InvokeWithParameterObjectAsync<JsonElement>("printer.print.cancel", cancellationToken: cancellationToken);
    }

    public bool IsActionListComplete => _macros.IsComplete;

    public Func<string, CancellationToken, Task> PrepareActionLineSender()
    {
        var catalog = _macros;
        var rpc = RequireRpc();
        return catalog.BindSender((line, ct) => catalog == _macros && rpc == _jsonRpc
            ? SubmitActionAsync(rpc, line, ct)
            : throw new ActionChangedException("The printer reconnected. Review the action again."));
    }

    public Task<IReadOnlyList<PrinterActionDescriptor>> GetActionsAsync(CancellationToken cancellationToken) =>
        Task.FromResult(_macros.Actions);

    public Task RunActionAsync(PrinterActionRun run, CancellationToken cancellationToken)
    {
        return Task.FromException(_jsonRpc is null
            ? new NotFoundException("The printer is not connected.")
            : new ActionChangedException("Update the agent to verify this macro before running it."));
    }

    public async Task RunVerifiedActionAsync(PrinterActionDescriptor expected, PrinterActionRun run, CancellationToken cancellationToken)
    {
        var catalog = _macros;
        var macro = KlipperMacros.MacroOf(run.ActionId);
        if (macro is null || expected.Id != run.ActionId)
        {
            throw new ActionChangedException("The macro changed. Refresh and review it again.");
        }

        var command = KlipperMacros.CommandOf(macro, expected.Parameters, run.Arguments);
        await catalog.DispatchAsync(expected, () => SubmitActionAsync(RequireRpc(), command, cancellationToken));
    }

    internal static async Task SubmitActionAsync(JsonRpc rpc, string command, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await rpc.InvokeWithParameterObjectAsync<JsonElement>("printer.gcode.script", new { script = command }, cancellationToken: cancellationToken);
        }
        catch (RemoteInvocationException)
        {
            throw new UnconfirmedCommandException("Klipper rejected or aborted the action. Check the printer for partial execution.");
        }
        catch (Exception)
        {
            throw new UnconfirmedCommandException("The action may have run. Check the printer before issuing another command.");
        }
    }

    // Deliberately independent of RunAsync/_jsonRpc/_listener: this runs before the printer is
    // saved, so there is no session (and may never be one, if the test fails). It opens its own
    // socket and RPC channel, confirms the peer actually answers JSON-RPC (not just that the port
    // is open), and tears both down — never touching the instance fields the live session owns.
    public async Task<ConnectionTestResult> TestConnectionAsync(CancellationToken cancellationToken)
    {
        if (_address is null)
        {
            return ConnectionTestResult.Fail(MoonrakerAddress.Unusable);
        }

        try
        {
            var uri = _address.WebSocket;

            using var ws = new ClientWebSocket();
            ws.Options.CollectHttpResponseDetails = true;
            _apiKey?.AddTo(ws.Options);

            try
            {
                using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                connectCts.CancelAfter(ConnectTimeout);
                await ws.ConnectAsync(uri, _webSockets, connectCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogDebug("Moonraker connection test timed out connecting to {Uri}", uri);
                return ConnectionTestResult.Fail($"Timed out connecting to {uri}.");
            }
            catch (WebSocketException ex)
            {
                _logger.LogDebug(ex, "Moonraker connection test WebSocket error for {Uri}", uri);
                return ConnectionTestResult.Fail(MoonrakerAddress.IsRedirect(ws.HttpStatusCode)
                    ? MoonrakerAddress.Redirected
                    : ex.InnerException?.Message ?? ex.Message);
            }

            // A reachable websocket isn't proof it's actually Moonraker — confirm it answers JSON-RPC.
            var handler = new WebSocketMessageHandler(ws, new SystemTextJsonFormatter());
            var rpc = new JsonRpc(handler);
            rpc.StartListening();

            try
            {
                var call = rpc.InvokeWithParameterObjectAsync<JsonElement>("server.info", argument: null, cancellationToken: CancellationToken.None);
                await call.WaitAsync(QueryTimeout, cancellationToken).ConfigureAwait(false);
                return ConnectionTestResult.Ok();
            }
            catch (TimeoutException)
            {
                _logger.LogDebug("Moonraker connection test RPC server.info timed out for {Uri}", uri);
                return ConnectionTestResult.Fail("Connected, but the server did not answer in time.");
            }
            catch (Exception ex) when (ex is ConnectionLostException or RemoteInvocationException)
            {
                _logger.LogDebug(ex, "Moonraker connection test RPC server.info failed for {Uri}", uri);
                return ConnectionTestResult.Fail($"Connected, but the request failed: {ex.Message}");
            }
            finally
            {
                await CloseQuietlyAsync(ws).ConfigureAwait(false);
                rpc.Dispose();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Unexpected error during Moonraker connection test for {Uri}", _address.WebSocket);
            // Last-resort net: a connection test must report failure, never crash the caller.
            return ConnectionTestResult.Fail(ex.Message);
        }
    }

    public async Task UploadFileAsync(Stream content, string fileName, CancellationToken cancellationToken)
    {
        var files = _fileClient ?? throw new StorageUnavailableException(MoonrakerAddress.Unusable);
        await files.UploadFileAsync(content, fileName, cancellationToken).ConfigureAwait(false);
    }

    public async Task DownloadFileAsync(string fileName, Stream destination, CancellationToken cancellationToken)
    {
        var files = _fileClient ?? throw new StorageUnavailableException(MoonrakerAddress.Unusable);
        await files.DownloadFileAsync(fileName, destination, cancellationToken).ConfigureAwait(false);
    }

    private static async Task CloseQuietlyAsync(ClientWebSocket ws)
    {
        if (ws.State != WebSocketState.Open)
        {
            return;
        }

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Shutting down", cts.Token)
                .ConfigureAwait(false);
        }
        catch
        {
            // Best effort only.
        }
    }

    // An expected condition (the printer is off or still reconnecting), not a bug: an AppException carries a message the
    // user can be shown as is, where a bare InvalidOperationException would only say that something went wrong.
    private JsonRpc RequireRpc() =>
        _jsonRpc ?? throw new NotFoundException("The printer is not connected.");

    // Layers and the estimated time come from the file's metadata. Asked for here, whenever the printer reports another
    // file, rather than only when the UI happens to fetch a thumbnail (which it skips when it has one cached).
    private async Task LoadFileMetadataAsync(JsonRpc? rpc, MoonrakerListener? listener, string fileName, CancellationToken ct)
    {
        if (rpc is null || listener is null)
        {
            return;
        }

        try
        {
            var result = await MoonrakerFileClient.GetFileMetadataAsync(rpc, fileName, ct, _logger).ConfigureAwait(false);
            if (result.FileName is not null)
            {
                listener.OnFileMetadata(fileName, result.EstimatedTimeSeconds, result.Layers);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The session ended; the next one asks again.
        }
    }

    // Finds the printer's sensors and subscribes to them and the print status. Moonraker answers a subscribe with the
    // full status of what it now covers, and a new subscribe replaces the connection's previous one.
    private async Task SubscribeAsync(JsonRpc rpc, MoonrakerListener listener, MacroCatalog catalog, object generation, List<Task> unanswered, CancellationToken ct)
    {
        var sensors = await DiscoverSensorsAsync(rpc, unanswered, ct).ConfigureAwait(false);
        listener.UseSensors(sensors);
        await DiscoverMacrosAsync(rpc, catalog, generation, ct, unanswered).ConfigureAwait(false);

        var status = await AskAsync(rpc, "printer.objects.subscribe", sensors.SubscribeParams(StatusObjects), unanswered, ct).ConfigureAwait(false);
        listener.OnStatusQueried(status);
        _logger.LogDebug(
            "Subscribed to Moonraker objects for printer {PrinterId} with {SensorCount} temperature sensors and {ToolCount} tools",
            PrinterId, sensors.Sensors.Count, sensors.Tools.Count);
    }

    // Bounded: a peer that accepts the socket but never answers must not hang the session. A call that timed out is still
    // open, because JSON-RPC cannot take it back, so it is added to the unanswered ones.
    private async Task<JsonElement> AskAsync(JsonRpc rpc, string method, object parameters, List<Task>? unanswered, CancellationToken ct)
    {
        var call = rpc.InvokeWithParameterObjectAsync<JsonElement>(method, parameters, CancellationToken.None);
        try
        {
            return await call.WaitAsync(QueryTimeout, _time, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            unanswered?.Add(call);
            throw;
        }
    }

    internal async Task DiscoverMacrosAsync(
        JsonRpc rpc, MacroCatalog catalog, object generation, CancellationToken ct, List<Task>? unanswered = null)
    {
        try
        {
            var actions = KlipperMacros.ReadCatalog(
                await AskAsync(rpc, "printer.objects.query", KlipperMacros.Query, unanswered, ct).ConfigureAwait(false));
            if (actions is not null && catalog.Publish(generation, actions))
            {
                ActionsChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (RemoteRpcException)
        {
            // Klipper is not ready yet. Its ready notification starts another subscribe, which finds them then.
            _logger.LogDebug("Moonraker printer {PrinterId} could not list its macros yet", PrinterId);
        }
        catch (TimeoutException ex)
        {
            // Macros are an extra: a slow answer must not cost the session its telemetry.
            _logger.LogWarning(ex, "Moonraker printer {PrinterId} did not list its macros in time", PrinterId);
        }
    }

    private async Task<KlipperSensors> DiscoverSensorsAsync(JsonRpc rpc, List<Task> unanswered, CancellationToken ct)
    {
        try
        {
            var answer = await AskAsync(rpc, "printer.objects.query", KlipperSensors.DiscoveryQuery, unanswered, ct).ConfigureAwait(false);
            return KlipperSensors.Discover(answer);
        }
        catch (RemoteInvocationException ex)
        {
            // Klipper is not ready yet. Its ready notification starts another subscribe, which finds them then.
            _logger.LogDebug(ex, "Moonraker printer {PrinterId} could not list its sensors yet; using the nozzle and bed", PrinterId);
            return KlipperSensors.Default;
        }
    }

    private object InvalidateMacros(MacroCatalog catalog)
    {
        var generation = catalog.Invalidate();
        if (catalog == _macros)
        {
            ActionsChanged?.Invoke(this, EventArgs.Empty);
        }

        return generation;
    }

    // After a Klipper restart: its configuration, and with it the sensors, may have changed. Each item is the macro
    // generation of a ready notification.
    private async Task SubscribeWhenReadyAsync(
        JsonRpc rpc,
        MoonrakerListener listener,
        MacroCatalog catalog,
        ChannelReader<object> ready,
        List<Task> unanswered,
        CancellationToken ct)
    {
        try
        {
            while (await ready.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                // Otherwise a printer that never answers would collect another open call with every notification. The
                // generation is taken afterwards, so it is the newest.
                await Task.WhenAll(unanswered).WaitAsync(ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                ct.ThrowIfCancellationRequested();
                unanswered.Clear();
                if (!ready.TryRead(out var generation))
                {
                    continue;
                }

                try
                {
                    await SubscribeAsync(rpc, listener, catalog, generation, unanswered, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested && ex is not (ConnectionLostException or ObjectDisposedException))
                {
                    // Also a cancellation the printer answered with, which must not end the wait for the next notification.
                    _logger.LogWarning(ex, "Failed to subscribe again to Moonraker printer {PrinterId} after Klippy became ready", PrinterId);
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ConnectionLostException or ObjectDisposedException)
        {
            // The session ended; the next one subscribes again.
        }
    }

    private async Task RunSessionAsync(Guid printerId, ClientWebSocket ws, ITelemetrySink telemetry, CancellationToken ct)
    {
        using var session = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var sessionEnded = session.Token;
        var catalog = new MacroCatalog();
        var generation = catalog.Invalidate();
        _macros = catalog;

        // The peer decides how many ready notifications it sends, so only the newest waits. One that arrives during a
        // subscribe still causes another: that subscribe may have read the sensors and macros before Klipper was ready.
        var ready = Channel.CreateBounded<object>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });
        var readyGate = new Lock();
        void onKlippyReady()
        {
            // Together: the generation that waits has to be the newest, or its macros would be refused and none would
            // be left to fill the catalog.
            lock (readyGate)
            {
                ready.Writer.TryWrite(InvalidateMacros(catalog));
            }
        }

        JsonRpc? sessionRpc = null;
        MoonrakerListener? sessionListener = null;
        sessionListener = new MoonrakerListener(
            printerId,
            telemetry,
            _loggerFactory.CreateLogger<MoonrakerListener>(),
            _console,
            fileName => _ = LoadFileMetadataAsync(sessionRpc, sessionListener, fileName, sessionEnded),
            onKlippyReady,
            () => InvalidateMacros(catalog));
        _listener = sessionListener;
        var handler = new WebSocketMessageHandler(ws, new SystemTextJsonFormatter());
        var rpc = new JsonRpc(handler, _listener);
        sessionRpc = rpc;
        _jsonRpc = rpc;
        rpc.StartListening();
        var subscribingAgain = Task.CompletedTask;
        var unanswered = new List<Task>();

        // Everything after StartListening is inside the try, so a failed or hung subscribe still
        // tears the connection down (and the fields are cleared) instead of leaking a dead session.
        try
        {
            await SubscribeAsync(rpc, sessionListener, catalog, generation, unanswered, ct).ConfigureAwait(false);
            subscribingAgain = SubscribeWhenReadyAsync(rpc, sessionListener, catalog, ready.Reader, unanswered, sessionEnded);

            // Completes when the connection drops. No polling needed.
            await rpc.Completion.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await CloseQuietlyAsync(ws).ConfigureAwait(false);
            throw;
        }
        finally
        {
            // Don't leave the fields pointing at a disposed connection: commands would keep
            // invoking on it and get their pending calls cancelled.
            InvalidateMacros(catalog);
            _macros = new MacroCatalog();
            _jsonRpc = null;
            _listener = null;
            await session.CancelAsync().ConfigureAwait(false);
            rpc.Dispose();
            await subscribingAgain.ConfigureAwait(false);
        }
    }
}
