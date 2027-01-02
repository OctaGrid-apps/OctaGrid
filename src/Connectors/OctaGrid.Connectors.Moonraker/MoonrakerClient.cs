using System.Globalization;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using StreamJsonRpc;

namespace OctaGrid.Connectors.Moonraker;

internal sealed class MoonrakerClient : IPrinterSession, IPrintControl, IFileStorage, IFileDetails, IFileDownload, IThumbnails, IConsoleOutput, IConsoleInput, IVerifiedPrinterActions, ICameraSource, IMotionControl, ITemperatureControl, IExtrusionControl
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
    private const string LostBeforeAnswer =
        "The connection to the printer was lost before it answered, so the command may or may not run. Check the printer before you try again.";
    private const string ConnectionLost = "The connection to the printer was lost.";

    // Metadata requests sent at once: Moonraker answers them from its own database, but runs on a small host.
    private const int DetailsConcurrency = 4;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan MaxReconnectDelay = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan FileCommandTimeout = TimeSpan.FromSeconds(30);

    // Moonraker answers once Klipper has run the command. Pause, resume and cancel are often the user's own macros, which
    // may heat or wait, and Klipper first finishes the command it is running.
    private static readonly TimeSpan PrintCommandTimeout = TimeSpan.FromMinutes(10);

    // Short, so that a move and its restore together end before the agent gives up on the move.
    private static readonly TimeSpan RestoreTimeout = TimeSpan.FromMinutes(1);

    // The default websocket handler follows redirects to whatever server the printer names, and takes the API key along.
    private static readonly HttpMessageInvoker WebSockets = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });

    // Null when the address names no Moonraker server, and then there is no file client either.
    private readonly MoonrakerAddress? _address;
    private readonly MoonrakerApiKey? _apiKey;
    private readonly MoonrakerCamera _camera;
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
    /// <param name="webcams">Replaces the default HTTP handler for webcam pictures in tests.</param>
    public MoonrakerClient(
        PrinterProfile profile, ILoggerFactory? loggerFactory = null, HttpMessageInvoker? webSockets = null, TimeProvider? time = null,
        HttpMessageHandler? webcams = null)
    {
        _time = time ?? TimeProvider.System;
        _profile = profile;
        _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
        _logger = _loggerFactory.CreateLogger<MoonrakerClient>();
        _apiKey = MoonrakerApiKey.Of(profile);
        _webSockets = webSockets ?? WebSockets;
        _camera = new MoonrakerCamera(_logger, _time, webcams);
        if (MoonrakerAddress.TryParse(profile.Get("url"), out var address))
        {
            _address = address;
            _fileClient = new MoonrakerFileClient(address.Http, _loggerFactory.CreateLogger<MoonrakerFileClient>(), _apiKey);
        }
    }

    private Guid PrinterId => _profile.PrinterId;

    public async Task<PrinterCamera?> GetCameraAsync(CancellationToken cancellationToken) =>
        (await FindWebcamAsync(cancellationToken).ConfigureAwait(false))?.Camera;

    public async IAsyncEnumerable<byte[]> StreamCameraAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var webcam = await FindWebcamAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new CameraUnavailableException("This printer has no camera OctaGrid can show.");
        await foreach (var picture in _camera.StreamAsync(webcam, cancellationToken).ConfigureAwait(false))
        {
            yield return picture;
        }
    }

    private async Task<MoonrakerWebcam?> FindWebcamAsync(CancellationToken cancellationToken)
    {
        var rpc = RequireRpc();
        try
        {
            var list = await CallAsync(rpc, "server.webcams.list", parameters: null, QueryTimeout, cancellationToken).ConfigureAwait(false);
            return _address is null ? null : MoonrakerWebcam.FirstShowable(list, _address.Http);
        }
        catch (RemoteMethodNotFoundException)
        {
            // Older versions of Moonraker have no webcam list.
            return null;
        }
        catch (Exception ex) when (!IsCancelled(ex, cancellationToken))
        {
            _logger.LogWarning(ex, "Moonraker printer {PrinterId} did not list its webcams", PrinterId);
            throw new CameraUnavailableException("The printer did not say which cameras it has.");
        }
    }

    public async Task DeleteFileAsync(string fileName, CancellationToken cancellationToken)
    {
        var rpc = RequireRpc();

        _logger.LogInformation("Deleting file '{FileName}' on Moonraker printer {PrinterId}", fileName, PrinterId);
        await RunFileCommandAsync(
            rpc, "server.files.delete_file", new { path = $"{DefaultGCodeRoot}/{fileName}" }, $"delete \"{fileName}\"", cancellationToken).ConfigureAwait(false);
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
        var files = await RunFileCommandAsync(rpc, "server.files.list", parameters: null, "list its files", cancellationToken).ConfigureAwait(false);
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

    public Task HomeAsync(CancellationToken cancellationToken) =>
        RunPrintCommandAsync(RequireRpc(), "printer.gcode.script", new { script = "G28" }, "home", cancellationToken);

    public Task MoveAsync(MotionAxis axis, double distanceMm, CancellationToken cancellationToken)
    {
        var feedRate = axis == MotionAxis.Z ? 600 : 3000;
        return RunRelativeAsync(
            string.Create(CultureInfo.InvariantCulture, $"G91\nG1 {axis}{distanceMm:0.###} F{feedRate}"),
            "move", "The printer may still be in relative positioning mode: send G90 before other commands.", cancellationToken);
    }

    public Task ExtrudeAsync(string sensorId, int distanceMm, CancellationToken cancellationToken) =>
        RunRelativeAsync(
            string.Create(CultureInfo.InvariantCulture, $"M83\nG1 E{distanceMm} F300"),
            distanceMm < 0 ? "retract filament" : "extrude filament",
            "The printer may still be in relative extrusion mode: send M82 if your G-code needs absolute mode.", cancellationToken);

    // Runs a move between saving and restoring Klipper's G-code state, which holds the positioning modes and the speed.
    private async Task RunRelativeAsync(string move, string action, string notRestored, CancellationToken cancellationToken)
    {
        const string Restore = "RESTORE_GCODE_STATE NAME=octagrid_move";
        var rpc = RequireRpc();
        var script = $"SAVE_GCODE_STATE NAME=octagrid_move\n{move}\nM400\n{Restore}";
        // Not sent yet, so there is nothing to restore.
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await RunPrintCommandAsync(rpc, "printer.gcode.script", new { script }, action, cancellationToken).ConfigureAwait(false);
        }
        // Moonraker answers this when it did not pass the script on, so there is nothing to restore.
        catch (Exception ex) when (!ex.Message.Contains("Klippy Host not connected", StringComparison.Ordinal))
        {
            // Klipper drops the rest of a script at the line it refuses (an axis not homed, a nozzle too cold), which
            // would leave the printer in relative mode. A move nobody waits for any more can still be refused, so the
            // restore is queued behind it, whatever the caller's token says.
            try
            {
                await RunPrintCommandAsync(rpc, "printer.gcode.script", new { script = Restore }, "restore its positioning mode", CancellationToken.None, RestoreTimeout)
                    .ConfigureAwait(false);
            }
            catch (AppException)
            {
                var reason = ex is AppException ? ex.Message.TrimEnd('.') : "The move was cancelled";
                throw new UnconfirmedCommandException($"{reason}. {notRestored}");
            }

            throw;
        }
    }

    public Task SetTemperatureAsync(string sensorId, int celsius, CancellationToken cancellationToken)
    {
        var rpc = RequireRpc();
        if (_listener?.FindSensor(sensorId) is not { } heater || !TemperatureRules.IsAllowed(celsius, heater.MaxTarget))
        {
            throw new ValidationException("celsius", "This temperature cannot be set on this printer.");
        }

        var script = string.Create(CultureInfo.InvariantCulture, $"SET_HEATER_TEMPERATURE HEATER={heater.ObjectName} TARGET={celsius}");
        return RunPrintCommandAsync(rpc, "printer.gcode.script", new { script }, "set the temperature", cancellationToken);
    }

    public async Task PausePrintAsync(CancellationToken cancellationToken)
    {
        var rpc = RequireRpc();

        _logger.LogInformation("Pausing print job on Moonraker printer {PrinterId}", PrinterId);
        await RunPrintCommandAsync(rpc, "printer.print.pause", parameters: null, "pause the print", cancellationToken).ConfigureAwait(false);
    }

    public async Task ResumePrintAsync(CancellationToken cancellationToken)
    {
        var rpc = RequireRpc();

        _logger.LogInformation("Resuming print job on Moonraker printer {PrinterId}", PrinterId);
        await RunPrintCommandAsync(rpc, "printer.print.resume", parameters: null, "resume the print", cancellationToken).ConfigureAwait(false);
    }

    public async Task RunAsync(ITelemetrySink telemetry, CancellationToken cancellationToken)
    {
        // Retrying cannot help: the session is started again when the printer's settings change.
        if (_address is null)
        {
            // The address is not logged: as typed it may hold a user name and password.
            _logger.LogError("Moonraker printer {PrinterId} has an address that names no server", PrinterId);
            ReportOffline(telemetry, MoonrakerAddress.Unusable);
            return;
        }

        if (_apiKey is { IsUsable: false })
        {
            _logger.LogError("Moonraker printer {PrinterId} has an API key that cannot be sent", PrinterId);
            ReportOffline(telemetry, MoonrakerApiKey.Unusable);
            return;
        }

        var uri = _address.WebSocket;
        var delay = _reconnectDelay;
        string? lastOffline = null;

        while (!cancellationToken.IsCancellationRequested)
        {
            var established = false;
            var redirected = false;
            string failure;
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

                _logger.LogInformation("Connected to Moonraker printer {PrinterId} at {Uri}", PrinterId, uri);

                // From here on the printer can report a state, even before it is subscribed to, so any end is a new outage.
                lastOffline = null;
                await RunSessionAsync(PrinterId, ws, telemetry, cancellationToken).ConfigureAwait(false);
                established = true;
                failure = ConnectionLost;
                _logger.LogInformation("Moonraker connection to {Uri} closed for printer {PrinterId}", uri, PrinterId);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                failure = redirected ? MoonrakerAddress.Redirected : Describe(ex, uri);
                _logger.LogWarning(ex, "Moonraker connection to {Uri} failed for printer {PrinterId}", uri, PrinterId);
            }

            // A printer that stays unreachable is reported once, not with every attempt.
            if (failure != lastOffline)
            {
                ReportOffline(telemetry, failure);
            }

            lastOffline = failure;

            // Reset the backoff after a session that worked, otherwise grow it: a server that accepts the socket but
            // refuses the subscribe has not worked.
            delay = established
                ? _reconnectDelay
                : TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaxReconnectDelay.Ticks));

            _logger.LogDebug("Reconnecting to Moonraker printer {PrinterId} in {DelaySeconds}s", PrinterId, delay.TotalSeconds);
            try
            {
                await Task.Delay(delay, _time, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private static string Describe(Exception ex, Uri uri) => ex switch
    {
        RemoteInvocationException refused => $"The printer's Moonraker refused the connection: {refused.Message}",
        ConnectionLostException or ObjectDisposedException => ConnectionLost,
        TimeoutException or OperationCanceledException => $"The printer did not answer in time at {uri.Authority}.",
        _ => $"Could not connect to the printer at {uri.Authority}. Check that it is on and that its address is right.",
    };

    private void ReportOffline(ITelemetrySink telemetry, string reason) =>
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
            // There is no time limit, because a command such as a calibration can run for as long as it needs.
            await CallAsync(rpc, "printer.gcode.script", new { script = command }, Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsRefusal(ex))
        {
            // Klipper refused the command (an unknown command, a value out of range, a printer in shutdown): the reason is
            // for the user, so it is passed on as a rejected command and not as a fault of the connection.
            throw new ValidationException("command", ex.Message);
        }
        catch (Exception ex) when (!IsCancelled(ex, cancellationToken))
        {
            _logger.LogWarning(ex, "Moonraker printer {PrinterId} did not confirm a console command", PrinterId);
            throw new UnconfirmedCommandException(LostBeforeAnswer);
        }
    }

    public void SetConsoleSink(IConsoleSink sink) => _console = sink;

    public async Task StartPrintAsync(string fileName, CancellationToken cancellationToken)
    {
        var rpc = RequireRpc();

        _logger.LogInformation("Starting print job '{FileName}' on Moonraker printer {PrinterId}", fileName, PrinterId);
        await RunPrintCommandAsync(rpc, "printer.print.start", new { filename = fileName }, "start the print", cancellationToken).ConfigureAwait(false);
    }

    public async Task StopPrintAsync(CancellationToken cancellationToken)
    {
        var rpc = RequireRpc();

        _logger.LogInformation("Stopping print job on Moonraker printer {PrinterId}", PrinterId);
        await RunPrintCommandAsync(rpc, "printer.print.cancel", parameters: null, "stop the print", cancellationToken).ConfigureAwait(false);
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

    internal async Task SubmitActionAsync(JsonRpc rpc, string command, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await rpc.InvokeWithParameterObjectAsync<JsonElement>("printer.gcode.script", new { script = command }, cancellationToken: cancellationToken);
        }
        catch (Exception ex)
        {
            // The exception itself is not logged: its message can hold values the user typed or lines of a script.
            _logger.LogWarning("An action was not confirmed by Moonraker printer {PrinterId}: {ErrorType} {StackTrace}",
                PrinterId, ex.GetType().FullName, ex.StackTrace);
            throw new UnconfirmedCommandException(ex is RemoteInvocationException
                ? "Klipper rejected or aborted the action. Check the printer for partial execution."
                : "The action may have run. Check the printer before issuing another command.");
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

    // Not the file list: that leaves out files Moonraker does not take for G-code, which an upload replaces all the same.
    public async Task<PrintMetadata?> FindFileAsync(string fileName, CancellationToken cancellationToken)
    {
        var rpc = RequireRpc();
        var folder = await RunFileCommandAsync(
            rpc, "server.files.get_directory", new { path = "gcodes" }, "list its files", cancellationToken).ConfigureAwait(false);
        return FindIn(folder, StoredName(fileName));
    }

    // Moonraker trims the name of an upload and unpacks a .ufp into a .gcode of the same name.
    internal static string StoredName(string fileName)
    {
        var name = fileName.Trim();
        return name.EndsWith(".ufp", StringComparison.OrdinalIgnoreCase) ? Path.ChangeExtension(name, ".gcode") : name;
    }

    internal static PrintMetadata? FindIn(JsonElement folder, string fileName)
    {
        if (folder.ValueKind != JsonValueKind.Object
            || !folder.TryGetProperty("files", out var files)
            || files.ValueKind != JsonValueKind.Array)
        {
            throw new StorageUnavailableException("The printer did not say which files it has. Try again.");
        }

        foreach (var file in files.EnumerateArray())
        {
            if (file.TryGetProperty("filename", out var name)
                && name.ValueKind == JsonValueKind.String
                && string.Equals(name.GetString(), fileName, StringComparison.Ordinal))
            {
                return new PrintMetadata(fileName, file.TryGetDouble("size", out var size) ? (long)size : 0, null, null, null);
            }
        }

        return null;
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

    // A physical action: without an answer nobody knows whether the printer took it, so it is never sent again here.
    private async Task RunPrintCommandAsync(
        JsonRpc rpc, string method, object? parameters, string action, CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        var limit = timeout ?? PrintCommandTimeout;
        try
        {
            await CallAsync(rpc, method, parameters, limit, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!IsCancelled(ex, cancellationToken))
        {
            _logger.LogWarning(ex, "Moonraker printer {PrinterId} did not {PrintAction}", PrinterId, action);
            throw ex switch
            {
                // Klipper went away with the command, unlike "Klippy Host not connected", which has the same code and means
                // that it was not sent.
                RemoteInvocationException { ErrorCode: 503, Message: "Klippy Disconnected" } => new UnconfirmedCommandException(LostBeforeAnswer),
                // Not called a refusal: a macro that fails halfway has run in part.
                _ when IsRefusal(ex) => new ValidationException("printer", $"The printer reported an error when asked to {action}: {ex.Message}"),
                TimeoutException => new UnconfirmedCommandException(
                    $"The printer did not answer within {limit.TotalMinutes:0} minutes, so it may or may not {action}. Check the printer before you try again."),
                _ => new UnconfirmedCommandException(LostBeforeAnswer),
            };
        }
    }

    private async Task<JsonElement> RunFileCommandAsync(
        JsonRpc rpc, string method, object? parameters, string action, CancellationToken cancellationToken)
    {
        try
        {
            return await CallAsync(rpc, method, parameters, FileCommandTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!IsCancelled(ex, cancellationToken))
        {
            _logger.LogWarning(ex, "Moonraker printer {PrinterId} failed the file request {Method}", PrinterId, method);
            throw new StorageUnavailableException(ex switch
            {
                _ when IsRefusal(ex) => $"The printer refused to {action}: {ex.Message}",
                TimeoutException => $"The printer did not answer within {FileCommandTimeout.TotalSeconds:0} seconds. Try again.",
                _ => $"{ConnectionLost} Try again when it is connected.",
            });
        }
    }

    private static bool IsRefusal(Exception ex) => ex is RemoteInvocationException or RemoteMethodNotFoundException;

    // JSON-RPC reports a request the printer cancelled as a cancellation too; only the caller's own is one.
    private static bool IsCancelled(Exception ex, CancellationToken cancellationToken) =>
        ex is OperationCanceledException && cancellationToken.IsCancellationRequested;

    // The token only ends the wait: given to JSON-RPC, a cancelled call would still wait for Moonraker's answer. So a call
    // that was cancelled before is stopped here, and one that is given up has its late failure observed.
    private async Task<JsonElement> CallAsync(
        JsonRpc rpc, string method, object? parameters, TimeSpan timeout, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var call = rpc.InvokeWithParameterObjectAsync<JsonElement>(method, parameters, CancellationToken.None);
        try
        {
            return await call.WaitAsync(timeout, _time, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (!call.IsCompleted)
            {
                _ = call.ContinueWith(
                    static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            }
        }
    }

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
        catch (Exception ex) when (ct.IsCancellationRequested || ex is OperationCanceledException or ConnectionLostException or ObjectDisposedException)
        {
            // The session ended; the next one subscribes again.
        }
    }

    // Returns when a session that had subscribed ends. Throws when it never got that far.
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

            // Completes when the connection drops, and fails when it was not closed properly. No polling needed.
            try
            {
                await rpc.Completion.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "Moonraker connection to printer {PrinterId} broke off", printerId);
            }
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
            sessionListener.Close();
            await session.CancelAsync().ConfigureAwait(false);
            rpc.Dispose();
            await subscribingAgain.ConfigureAwait(false);
        }
    }
}
