using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using FluentFTP;
using FluentFTP.Exceptions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MQTTnet;
using MQTTnet.Exceptions;
using MQTTnet.Protocol;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;
using OctaGrid.PrintFiles;
using ActionChangedException = OctaGrid.Extensions.Models.Exceptions.ActionChangedException;
using ActionUnavailableException = OctaGrid.Extensions.Models.Exceptions.ActionUnavailableException;
using AppException = OctaGrid.Extensions.Models.Exceptions.AppException;
using CameraUnavailableException = OctaGrid.Extensions.Models.Exceptions.CameraUnavailableException;
using ConflictException = OctaGrid.Extensions.Models.Exceptions.ConflictException;
using NotFoundException = OctaGrid.Extensions.Models.Exceptions.NotFoundException;
using StorageUnavailableException = OctaGrid.Extensions.Models.Exceptions.StorageUnavailableException;
using UnconfirmedCommandException = OctaGrid.Extensions.Models.Exceptions.UnconfirmedCommandException;
using ValidationException = OctaGrid.Extensions.Models.Exceptions.ValidationException;

namespace OctaGrid.Connectors.BambuLab;

internal sealed class MqttClient : IPrinterSession, IPrintControl, IPrintStartOptions, IFileStorage, IFileDetails, IFileDownload, IThumbnails, IMultiCommandPrinterActions, IUserActions, IPrinterActionTarget, IPrinterIdentityTrust, ICameraSource, IMotionControl, ITemperatureControl, IExtrusionControl, IFilamentEditor
{
    private const int DefaultPort = 8883;

    private static readonly TimeSpan InitialStateRetryInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaxReconnectDelay = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan PushAllMinInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan TestReplyTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan VersionTimeout = TimeSpan.FromSeconds(5);
    private const string NoSdCardMessage =
        "This printer has no SD card. Files in its internal storage can only be started from the printer's screen.";
    private const string NotConnectedMessage = BambuCommandReplies.NotConnectedMessage;

    // Where the printer saves the files of prints sent from Bambu Studio, Bambu Handy or MakerWorld.
    private const string CacheFolder = "/cache";

    private readonly BambuActions _actions = new();
    private readonly MqttClientFactory _factory = new();
    private readonly BambuFileCache _files = new();

    // Project titles keyed by file path, size and modification time. Null when a file has no readable title.
    private readonly ConcurrentDictionary<(string Path, long Size, DateTime Modified), string?> _titles = new();
    private readonly BambuCommandReplies _replies = new();
    private readonly BambuCertificates _certificates;
    private readonly BambuDiscovery? _discovery;
    private readonly BambuFtpPool<AsyncFtpClient>? _ftp;
    private readonly ILogger<MqttClient> _logger;
    private readonly int _port;
    private readonly PrinterProfile _profile;
    private readonly string? _savedHost;
    private readonly TimeProvider _time;
    private readonly string _url;
    private volatile IMqttClient? _client;
    private long _lastPushAll;
    private volatile string? _serial;

    // Set while the session is at an announced address, and added to every report of it.
    private volatile PrinterCondition? _addressChange;

    // Where the printer answered last: its saved address, or the one it announced after it got a new one.
    private volatile string? _host;

    // Kept across connections, to find the printer again by what it announces and to know it at a new address.
    private volatile string? _learnedSerial;

    // The report's gcode_file, which on some models names the job's .3mf. Written by the MQTT thread.
    private volatile string? _jobFile;

    // The model, from the printer's get_version answer: empty when the answer does not name it.
    private readonly TaskCompletionSource<string> _productName = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private volatile bool _liveViewOff;

    // The error the printer holds, from its last report: named when it refuses a command.
    private long _printError;

    // home_flag as the current session last reported it; -1 until a report carries it. Written by the MQTT thread.
    private long _homeFlag = -1;

    // Whether the current session's reports say the printer takes set_bed_temp. Written by the MQTT thread.
    private volatile bool _hasBedCommand;

    // Of the current session's reports. Written by the MQTT thread.
    private volatile IReadOnlyDictionary<string, BambuSlot> _editableSlots = new Dictionary<string, BambuSlot>();
    private volatile string? _calibrationDiameter;

    // The files of the last listing by name, replaced as a whole on each listing.
    private volatile IReadOnlyDictionary<string, FtpListItem> _listed = new Dictionary<string, FtpListItem>();

    // The spools of the current session's reports. Written by the MQTT thread.
    private volatile BambuLoadedFilaments _loaded = BambuLoadedFilaments.None;

    // -1 until the first report, then 0 (no card) or 1. Written by the MQTT thread.
    private int _sdCard = -1;

    // How far the printer's clock is off, in ticks, as the last upload showed. Kept across sessions: a reconnect does
    // not set the clock.
    private long _clockOffsetTicks;

    // Set when the user trusted a certificate, so the next attempt is made at once.
    private readonly SemaphoreSlim _retryNow = new(0, 1);
    private volatile string? _retryHost;

    // Guards the two below, so a certificate found by a file transfer never overtakes a newer report.
    private readonly Lock _reportGate = new();
    private ITelemetrySink? _telemetry;
    private volatile PrinterTelemetry? _lastReport;

    /// <param name="createFtpClient">Replaces the FTPS connection to the printer in tests.</param>
    /// <param name="certificates">The certificates the printer is known by; by default they last as long as this session.</param>
    /// <param name="time">Measures how long to wait for the printer: in a connection test, and before its full state is asked for again.</param>
    public MqttClient(
        PrinterProfile profile,
        ILogger<MqttClient>? logger = null,
        BambuDiscovery? discovery = null,
        Func<AsyncFtpClient>? createFtpClient = null,
        BambuCertificates? certificates = null,
        TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        _certificates = certificates ?? new BambuCertificates();
        _certificates.Changed += OnCertificatesChanged;
        _profile = profile;
        _url = profile.Get("url") ?? string.Empty;
        _logger = logger ?? NullLogger<MqttClient>.Instance;
        _discovery = discovery;
        if (TryGetEndpoint(out var host, out var port))
        {
            _savedHost = host;
            _host = host;
        }

        _port = port;

        // A profile change starts a new session, so the access code is fixed for this one.
        if (profile.Settings.TryGetValue("apiKey", out var accessCode) && !string.IsNullOrEmpty(accessCode))
        {
            _ftp = BambuFtpPool.Create(createFtpClient ?? (() => BambuFtps.CreateClient(_host ?? _url, accessCode, _certificates, _logger)), _logger);
        }
    }

    public event EventHandler? ActionsChanged;

    private Guid PrinterId => _profile.PrinterId;

    private bool HasNoSdCard => Volatile.Read(ref _sdCard) == 0;

    private string? KnownSerial =>
        _profile.Settings.GetValueOrDefault("serialNumber") is { Length: > 0 } configured ? configured : _learnedSerial;

    public async Task<PrinterCamera?> GetCameraAsync(CancellationToken cancellationToken)
    {
        RequireConnection();
        return BambuCamera.Describe(await GetProductNameAsync(cancellationToken).ConfigureAwait(false));
    }

    public async IAsyncEnumerable<byte[]> StreamCameraAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        RequireConnection();
        var productName = await GetProductNameAsync(cancellationToken).ConfigureAwait(false);
        if (BambuCamera.Describe(productName) is null)
        {
            throw new CameraUnavailableException("This printer has no camera OctaGrid can show.");
        }

        var isVideo = BambuModel.HasVideoCamera(productName);
        if (isVideo && _liveViewOff)
        {
            throw new CameraUnavailableException("LAN live view is off. Turn it on in the printer's settings.");
        }

        var host = _host;
        if (host is null || !_profile.Settings.TryGetValue("apiKey", out var accessCode) || string.IsNullOrEmpty(accessCode))
        {
            throw new NotFoundException(BambuLogin.NoAccessCodeMessage);
        }

        var pictures = isVideo
            ? BambuVideoCamera.StreamAsync(
                host, token => BambuCamera.ConnectAsync(host, BambuVideoCamera.Port, token), _certificates, accessCode,
                BambuVideoCamera.CreateDecoder, _time, _logger, cancellationToken)
            : BambuCamera.StreamAsync(
                token => BambuCamera.ConnectAsync(host, token), _certificates, accessCode, _time, cancellationToken);
        await foreach (var picture in pictures.ConfigureAwait(false))
        {
            yield return picture;
        }
    }

    private void RequireConnection()
    {
        if (_client is not { IsConnected: true })
        {
            throw new NotFoundException(NotConnectedMessage);
        }
    }

    public async Task DeleteFileAsync(string fileName, CancellationToken cancellationToken)
    {
        if (_ftp is null)
        {
            throw new NotFoundException("The printer's LAN access code is not configured.");
        }

        if (HasNoSdCard)
        {
            throw new StorageUnavailableException(NoSdCardMessage);
        }

        _logger.LogInformation("Deleting '{FileName}' on Bambu printer {PrinterId}", fileName, PrinterId);
        await BambuUpload.DeleteAsync(_ftp, client => new BambuFtpCard(client), fileName, _logger, cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        // Each session owns and disposes its own IMqttClient, and PrinterOrchestrator awaits RunAsync
        // before disposing the device client; only the pooled FTPS connections remain.
        if (_ftp is not null)
        {
            await _ftp.DisposeAsync();
        }

        _certificates.Changed -= OnCertificatesChanged;
        GC.SuppressFinalize(this);
    }

    public async Task<IReadOnlyList<PrintMetadata>> ListFilesAsync(CancellationToken cancellationToken)
    {
        if (_ftp is null)
        {
            _logger.LogWarning("Cannot list files on Bambu printer {PrinterId}: LAN access code is not configured", PrinterId);
            return [];
        }

        if (HasNoSdCard)
        {
            throw new StorageUnavailableException(NoSdCardMessage);
        }

        // One folder listing. Files read before come with their details; the rest are read when the app asks for
        // them (GetFileDetailsAsync), so the list shows at once however many files the card holds.
        var started = Stopwatch.GetTimestamp();
        var threeMfFiles = await ListThreeMfFilesAsync(_ftp, cancellationToken);
        var files = threeMfFiles
            .Select(i => _files.TryGet(i.Name, i.Size, ModifiedAt(i), out var entry)
                ? entry.Metadata
                : new PrintMetadata(i.Name, i.Size, null, null, null, ModifiedAt(i), DetailsPending: true))
            .ToList();

        _logger.LogInformation("Listed {FileCount} 3MF file(s) on Bambu printer {PrinterId}, {PendingCount} without details, in {ElapsedMs}ms",
            files.Count, PrinterId, files.Count(f => f.DetailsPending), (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        return files;
    }

    public async Task<IReadOnlyList<PrintMetadata>> GetFileDetailsAsync(IReadOnlyList<string> fileNames, CancellationToken cancellationToken)
    {
        if (_ftp is null || HasNoSdCard)
        {
            return [];
        }

        // The names come from the last listing, which has each file's size and time; a name it lacks is gone.
        var listed = _listed;
        var items = fileNames
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(name => listed.GetValueOrDefault(name))
            .OfType<FtpListItem>()
            .ToList();

        var started = Stopwatch.GetTimestamp();
        var read = 0;
        var details = new PrintMetadata?[items.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, items.Count), new ParallelOptions
        {
            MaxDegreeOfParallelism = _ftp.MaxConnections,
            CancellationToken = cancellationToken,
        }, async (index, ct) =>
        {
            var item = items[index];
            if (_files.TryGet(item.Name, item.Size, ModifiedAt(item), out var cached))
            {
                details[index] = cached.Metadata;
                return;
            }

            try
            {
                details[index] = (await ReadFileAsync(_ftp, item, ct))?.Metadata ?? ListedOnly(item);
                Interlocked.Increment(ref read);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Left out, so nothing keeps it as a file without details and the next listing offers it again.
                _logger.LogWarning(ex, "Failed to read 3MF file '{FileName}' on Bambu printer {PrinterId}", item.Name, PrinterId);
            }
        });

        _logger.LogDebug("Read {ReadCount} of {FileCount} requested 3MF file(s) on Bambu printer {PrinterId} in {ElapsedMs}ms",
            read, items.Count, PrinterId, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        return [.. details.OfType<PrintMetadata>()];
    }

    private static PrintMetadata ListedOnly(FtpListItem item) => new(item.Name, item.Size, null, null, null, ModifiedAt(item));

    /// <summary>
    /// The thumbnail of a .3mf file on the card, or of the print job when <paramref name="fileName"/>
    /// is a job name as the printer reports it.
    /// </summary>
    public async Task<PrintThumbnail?> GetThumbnailAsync(string fileName, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(fileName) || _ftp is null || HasNoSdCard)
        {
            return null;
        }

        try
        {
            var name = fileName.TrimStart('/', '\\').Replace('\\', '/');
            BambuFileCache.Entry? entry;
            if (name.EndsWith(".3mf", StringComparison.OrdinalIgnoreCase))
            {
                // Checked against the file as it is now, not only by name: a file uploaded again under the same name
                // keeps its old entry until the next listing.
                entry = await _ftp.RunAsync(async ftp =>
                {
                    var item = await ftp.GetObjectInfo("/" + name, token: cancellationToken);
                    if (item is null)
                    {
                        return null;
                    }

                    return _files.TryGetWithThumbnail(CacheKey(item), item.Size, ModifiedAt(item), out var cached)
                        ? cached
                        : await ReadFileAsync(ftp, item, cancellationToken);
                }, cancellationToken);

                // A job's name can end in .3mf too, and its file may be in the cache folder.
                entry ??= await GetJobFileAsync(_ftp, name, cancellationToken);
            }
            else
            {
                entry = await GetJobFileAsync(_ftp, name, cancellationToken);
            }

            return entry?.Thumbnail is { Length: > 0 } thumbnail ? new PrintThumbnail("image/png", thumbnail) : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Failed to fetch thumbnail for '{FileName}' on Bambu printer {PrinterId}", fileName, PrinterId);
            return null;
        }
    }

    // FluentFTP gives no time zone. The printers' vsftpd lists UTC times; the H2 series lists dates only.
    private static DateTimeOffset? ModifiedAt(FtpListItem item) =>
        item.Modified == DateTime.MinValue ? null : new DateTimeOffset(DateTime.SpecifyKind(item.Modified, DateTimeKind.Utc));

    // Lists the card again: the job's file may have been added or replaced since the last listing. Prints sent from
    // Bambu Studio, Bambu Handy or MakerWorld are in the cache folder; files copied to the card, and some LAN prints,
    // in its root. When both hold a match, the newer one is the job's: the other is left from an earlier print.
    private async Task<BambuFileCache.Entry?> GetJobFileAsync(BambuFtpPool<AsyncFtpClient> pool, string jobName, CancellationToken cancellationToken)
    {
        var jobFile = _jobFile;
        var cached = await ListCacheFolderAsync(pool, cancellationToken);
        var root = await ListThreeMfFilesAsync(pool, cancellationToken);
        var item = new[] { Find(cached), Find(root) }
            .OfType<FtpListItem>()
            .OrderByDescending(i => i.Modified)
            .FirstOrDefault()
            ?? await FindByTitleAsync(pool, jobName, [.. cached, .. root], cancellationToken);
        if (item is null)
        {
            // Without a card, or for jobs the printer keeps in its internal storage, there is no file to read.
            _logger.LogDebug("No file on the card of Bambu printer {PrinterId} matches print job '{JobName}' ({JobFile})",
                PrinterId, jobName, jobFile);
            return null;
        }

        return _files.TryGetWithThumbnail(CacheKey(item), item.Size, ModifiedAt(item), out var entry)
            ? entry
            : await ReadFileAsync(pool, item, cancellationToken);

        FtpListItem? Find(IReadOnlyList<FtpListItem> files) =>
            BambuFileCache.ResolveJobFile(jobName, files.Select(i => i.Name), jobFile) is { } name
                ? files.First(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase))
                : null;
    }

    // For a print started at the printer, the job name is the project title stored in the file, not the file name.
    // Files are searched newest first to limit reads. Returns null when several files with the same modification time
    // share the title: the H2 series lists dates only, so they cannot be ordered.
    private async Task<FtpListItem?> FindByTitleAsync(
        BambuFtpPool<AsyncFtpClient> pool, string jobName, IReadOnlyList<FtpListItem> files, CancellationToken cancellationToken)
    {
        // The firmware may report the title with its XML escapes, so both forms are compared.
        var title = WebUtility.HtmlDecode(jobName);
        var newestFirst = files
            .DistinctBy(f => (f.Name, f.Size, f.Modified))
            .GroupBy(f => f.Modified)
            .OrderByDescending(g => g.Key);
        foreach (var sameTime in newestFirst)
        {
            List<FtpListItem> matches = [];
            foreach (var file in sameTime)
            {
                var found = await ReadTitleAsync(pool, file, cancellationToken);
                if (found is not null && (found == title || found == jobName))
                {
                    matches.Add(file);
                }
            }

            if (matches.Count > 0)
            {
                return matches.Count == 1 ? matches[0] : null;
            }
        }

        return null;
    }

    private async Task<string?> ReadTitleAsync(BambuFtpPool<AsyncFtpClient> pool, FtpListItem item, CancellationToken cancellationToken)
    {
        var key = (CacheKey(item), item.Size, item.Modified);
        if (_titles.TryGetValue(key, out var title))
        {
            return title;
        }

        try
        {
            var model = await pool.RunAsync(
                ftp => TailThreeMfFtpReader.ReadEntryAsync(
                    // Turns a failed download into an exception; otherwise the file would be cached as having no title.
                    new TransferWatch(new FtpThreeMfSource(ftp)), item, ThreeMfExtractor.ModelEntryName, _logger, cancellationToken),
                cancellationToken);
            title = model is null ? null : ThreeMfExtractor.ReadTitle(model);
        }
        catch (Exception ex) when (BambuFtpPool.IsRefusedContent(ex))
        {
            _logger.LogDebug(ex, "No readable title in '{FileName}' on Bambu printer {PrinterId}", item.Name, PrinterId);
        }
        catch (Exception ex) when (ex is FtpCommandException || ex.InnerException is FtpCommandException)
        {
            // Not cached, so that the file is retried later. The search continues with the remaining files.
            _logger.LogDebug(ex, "Bambu printer {PrinterId} did not send '{FileName}'", PrinterId, item.Name);
            return null;
        }

        _titles[key] = title;
        return title;
    }

    // The .3mf files in the cache folder, or none when the card has no such folder.
    private async Task<IReadOnlyList<FtpListItem>> ListCacheFolderAsync(BambuFtpPool<AsyncFtpClient> pool, CancellationToken cancellationToken)
    {
        try
        {
            var listing = await pool.RunAsync(ftp => ftp.GetListing(CacheFolder, cancellationToken), cancellationToken);
            var files = listing.Where(IsPrintableFile).ToList();
            _files.SetListing(files.Select(i => i.Name).ToList(), CacheFolder.TrimStart('/'));
            return files;
        }
        catch (FtpCommandException ex)
        {
            _logger.LogDebug(ex, "Bambu printer {PrinterId} has no readable {Folder} folder", PrinterId, CacheFolder);
            return [];
        }
    }

    private static bool IsPrintableFile(FtpListItem item) =>
        item.Type == FtpObjectType.File && item.Name.EndsWith(".3mf", StringComparison.OrdinalIgnoreCase) && item.Size > 0;

    // Files read before are cached by their path from the root, so a file in the cache folder never stands in for a
    // file of the same name in the root. A root file's key is its name, as the file list knows it.
    private static string CacheKey(FtpListItem item) =>
        string.IsNullOrEmpty(item.FullName) ? item.Name : item.FullName.TrimStart('/');

    // Lists the printable files on the card and drops cache entries of files that are gone.
    private async Task<IReadOnlyList<FtpListItem>> ListThreeMfFilesAsync(BambuFtpPool<AsyncFtpClient> pool, CancellationToken cancellationToken)
    {
        var listing = await pool.RunAsync(ftp => ftp.GetListing("/", cancellationToken), cancellationToken);
        var files = listing.Where(IsPrintableFile).ToList();
        _files.SetListing(files.Select(i => i.Name).ToList());
        _listed = files.ToDictionary(i => i.Name, StringComparer.OrdinalIgnoreCase);
        return files;
    }

    private Task<BambuFileCache.Entry?> ReadFileAsync(BambuFtpPool<AsyncFtpClient> pool, FtpListItem item, CancellationToken cancellationToken) =>
        pool.RunAsync(ftp => ReadFileAsync(ftp, item, cancellationToken), cancellationToken);

    private async Task<BambuFileCache.Entry?> ReadFileAsync(AsyncFtpClient ftp, FtpListItem item, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var result = await TailThreeMfFtpReader.ExtractFromTailAsync(new FtpThreeMfSource(ftp), item, extractThumbnail: true, logger: _logger, cancellationToken: cancellationToken);
        _logger.LogDebug("Read 3MF file '{FileName}' ({FileSize} bytes) in {ElapsedMs}ms on Bambu printer {PrinterId}",
            item.Name, item.Size, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds, PrinterId);

        var modifiedAt = ModifiedAt(item);
        if (result is not { } read)
        {
            return _files.StoreUnread(CacheKey(item), new BambuFileCache.Entry(item.Size, modifiedAt, ListedOnly(item), null));
        }

        var metadata = read.Metadata with { FileName = item.Name, FileSize = item.Size, ModifiedAt = modifiedAt };
        var entry = new BambuFileCache.Entry(item.Size, modifiedAt, metadata, read.Thumbnail);
        _files.Store(CacheKey(item), entry);
        return entry;
    }

    public bool IsActionListComplete => _client is { IsConnected: true } && _actions.IsComplete;

    public Task<IReadOnlyList<PrinterActionDescriptor>> GetActionsAsync(CancellationToken cancellationToken) =>
        Task.FromResult(_actions.Actions());

    public string? GetActionTarget(string actionId)
    {
        lock (_actions.Gate)
        {
            if (_serial is not { Length: > 0 } serial)
            {
                return null;
            }

            return actionId == BambuActions.ChamberLight ? $"{serial}:{_actions.LightTarget}" : serial;
        }
    }

    public Task DispatchAsync(string actionId, string target, Func<Task> submit)
    {
        lock (_actions.Gate)
        {
            if (target != GetActionTarget(actionId))
            {
                throw new ActionChangedException("The printer or its lights changed. Refresh and review the action again.");
            }

            return submit();
        }
    }

    public Task RunActionAsync(PrinterActionRun run, CancellationToken cancellationToken) =>
        Task.FromException(new ActionChangedException("Update the agent to verify each light command."));

    public IReadOnlyList<Func<CancellationToken, Task>> PrepareCommands(PrinterActionRun run)
    {
        var client = _client ?? throw new NotFoundException(NotConnectedMessage);
        var commands = new List<Func<CancellationToken, Task>>();
        foreach (var command in _actions.Commands(run))
        {
            commands.Add(ct => client == _client
                ? SendAsync(command, "switch the chamber light", ct)
                : throw new NotFoundException(NotConnectedMessage));
        }

        return commands;
    }

    // One message for the whole action, so a lost connection cannot cut it short between two lines.
    public Task RunGcodeAsync(IReadOnlyList<string> commands, CancellationToken cancellationToken) =>
        SendAsync(Payload.GcodeLines(commands), "run the action", cancellationToken);

    public Task HomeAsync(CancellationToken cancellationToken) =>
        SendAsync(Payload.GcodeLines(["G28"]), "home", cancellationToken);

    // The firmware is not known to reject a move on an axis that is not homed, so it is rejected here.
    public Task MoveAsync(MotionAxis axis, double distanceMm, CancellationToken cancellationToken)
    {
        var homeFlag = Interlocked.Read(ref _homeFlag);
        return BambuReportMapper.IsHomed(homeFlag < 0 ? null : homeFlag, axis)
            ? SendAsync(Payload.Move(axis, distanceMm), "move", cancellationToken)
            : throw new ValidationException("printer", "Home the printer first.");
    }

    public Task SetTemperatureAsync(string sensorId, int celsius, CancellationToken cancellationToken)
    {
        if (_client is null)
        {
            throw new NotFoundException(NotConnectedMessage);
        }

        // Without _reportGate: the agent holds a lock here that sending a report, which holds the gate, waits for.
        var last = _lastReport;
        var heater = last?.Temperatures.FirstOrDefault(t => t.Id == sensorId);
        if (!TemperatureRules.IsAllowed(celsius, heater?.MaxTarget))
        {
            throw new ValidationException("celsius", "This temperature cannot be set on this printer.");
        }

        return heater!.Role == TemperatureRole.Bed
            ? SendAsync(Payload.SetBedTemperature(celsius, _hasBedCommand), "set the bed temperature", cancellationToken)
            : SendAsync(
                Payload.SetNozzleTemperature(celsius, last!.Tools.FirstOrDefault(t => t.Id == heater.ToolId)?.Index),
                "set the nozzle temperature", cancellationToken);
    }

    public Task ExtrudeAsync(string sensorId, int distanceMm, CancellationToken cancellationToken)
    {
        if (_client is null)
        {
            throw new NotFoundException(NotConnectedMessage);
        }

        // Read without _reportGate, as in SetTemperatureAsync. The report can be newer than the one the agent checked.
        var last = _lastReport;
        var nozzle = last is null ? null : ExtrusionRules.ActiveNozzle(last);
        if (nozzle?.Id != sensorId)
        {
            throw new ActionUnavailableException("This nozzle is not the active one.");
        }

        if (nozzle.MinExtrudeTemperature is null)
        {
            throw new ValidationException("sensorId", "This nozzle cannot extrude by hand.");
        }

        var extruder = last!.Tools.FirstOrDefault(t => t.Id == nozzle.ToolId)?.Index ?? 0;
        return SendAsync(Payload.Extrude(distanceMm, extruder), distanceMm < 0 ? "retract filament" : "extrude filament", cancellationToken);
    }

    public async Task EditFilamentAsync(FilamentEdit edit, CancellationToken cancellationToken)
    {
        if (_client is null)
        {
            throw new NotFoundException(NotConnectedMessage);
        }

        if (!_editableSlots.TryGetValue(edit.SlotId, out var slot))
        {
            throw new ValidationException("slotId", "The filament in this slot cannot be changed.");
        }

        var current = slot.Filament ?? BambuFilament.Unset;
        if (!edit.IsFor(current.Type.Length > 0 ? current.Type : null, current.Color.Length > 0 ? current.Color : null))
        {
            throw new ConflictException();
        }

        // The same type keeps its profile, which can be a brand's and not the generic one.
        var preset = edit.Type == current.Type ? null : BambuFilamentPreset.All.FirstOrDefault(p => p.Type == edit.Type);
        if (preset is null && (current.Type.Length == 0 || (edit.Type ?? current.Type) != current.Type))
        {
            throw new ValidationException("type", "This filament type cannot be set on this printer.");
        }

        // The command always carries the whole profile, so an unreported part would overwrite the printer's.
        if (preset is null && current is not { Code.Length: > 0, MinTemperature: > 0, MaxTemperature: > 0 })
        {
            throw new ActionUnavailableException("The printer has not reported this filament's profile. Choose another type.");
        }

        if (preset is { FitsAms: false } && !slot.IsHolder)
        {
            throw new ValidationException("type", "An AMS cannot feed TPU. Choose TPU-AMS, or use the external spool.");
        }

        var filament = preset is null
            ? current
            : new BambuFilament(preset.Type, string.Empty) { Code = preset.Code, MinTemperature = preset.MinTemperature, MaxTemperature = preset.MaxTemperature };

        // Decided before the first command: a connection that ends after it clears the diameter.
        var reset = preset is not null && _calibrationDiameter is { } diameter ? Payload.ResetCalibration(slot, preset.Code, diameter) : null;
        await SendAsync(Payload.SetFilament(slot, filament with { Color = edit.Color.ToUpperInvariant() }), "set the filament", cancellationToken).ConfigureAwait(false);

        if (reset is not null)
        {
            try
            {
                await SendAsync(reset, "reset the calibration", cancellationToken).ConfigureAwait(false);
            }
            catch (AppException)
            {
                throw new UnconfirmedCommandException("The filament was saved, but its calibration may not have been reset. Check it on the printer.");
            }
        }
    }

    public Task PausePrintAsync(CancellationToken cancellationToken) =>
        SendAsync(Payload.Pause(), "pause the print", cancellationToken);

    public Task ResumePrintAsync(CancellationToken cancellationToken) =>
        SendAsync(Payload.Resume(), "resume the print", cancellationToken);

    public async Task TrustIdentityAsync(string identity, CancellationToken cancellationToken)
    {
        if (await _certificates.TrustAsync(identity, cancellationToken).ConfigureAwait(false) is { } host)
        {
            _retryHost = host;
            lock (_retryNow)
            {
                if (_retryNow.CurrentCount == 0)
                {
                    _retryNow.Release();
                }
            }
        }

        _logger.LogInformation("The user trusted a new certificate of Bambu printer {PrinterId}", PrinterId);
    }

    public async Task RunAsync(ITelemetrySink telemetry, CancellationToken cancellationToken)
    {
        lock (_reportGate)
        {
            _telemetry = telemetry;
        }

        try
        {
            await ConnectUntilCancelledAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (_reportGate)
            {
                _telemetry = null;
            }

            await _certificates.CloseAsync().ConfigureAwait(false);
        }
    }

    private async Task ConnectUntilCancelledAsync(CancellationToken cancellationToken)
    {
        if (_savedHost is not { } savedHost)
        {
            _logger.LogWarning("Bambu printer {PrinterId} has invalid endpoint '{Endpoint}'", PrinterId, _url);
            ReportOffline(BambuLogin.InvalidAddressMessage(_url));
            await WaitUntilCancelledAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        _profile.Settings.TryGetValue("apiKey", out var accessCode);
        if (string.IsNullOrEmpty(accessCode))
        {
            _logger.LogWarning("Bambu printer {PrinterId} ({Host}:{Port}) is missing LAN access code", PrinterId, savedHost, _port);
            ReportOffline(BambuLogin.NoAccessCodeMessage);
            await WaitUntilCancelledAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        using var listening = _discovery?.Listen();
        var host = savedHost;
        var port = _port;
        var delay = ReconnectDelay;
        string? lastOffline = null;

        while (!cancellationToken.IsCancellationRequested)
        {
            var established = false;
            var announced = IsAnnounced(host, savedHost);
            string failure;
            try
            {
                _logger.LogDebug("Connecting to Bambu MQTT broker on printer {PrinterId} at {Host}:{Port}", PrinterId, host, port);
                established = await RunSessionAsync(host, port, accessCode, announced, cancellationToken)
                    .ConfigureAwait(false);
                failure = "The connection to the printer was lost.";
                _logger.LogInformation("Bambu MQTT session ended for printer {PrinterId} at {Host}:{Port}", PrinterId, host, port);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                failure = BambuLogin.Describe(ex, host, port);
                _logger.LogWarning(ex, "Bambu MQTT connection to {Host}:{Port} failed for printer {PrinterId}: {FailureReason}",
                    host, port, PrinterId, failure);
            }

            _addressChange = null;
            if (!established)
            {
                host = NextHost(host, savedHost);
                failure = Outage(failure, announced, lastOffline, IsAnnounced(host, savedHost) ? host : null);
            }

            // A dropped session is a new outage and is always reported; repeated failed attempts of
            // the same outage are not, or the UI would be re-notified on every backoff tick.
            if (established || failure != lastOffline)
            {
                ReportOffline(failure);
            }

            lastOffline = failure;

            // Reset the backoff after a session that actually worked, otherwise grow it.
            delay = established
                ? ReconnectDelay
                : TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaxReconnectDelay.Ticks));

            var wait = RetryWait(delay, IsAnnounced(host, savedHost));
            _logger.LogDebug("Reconnecting to Bambu printer {PrinterId} in {DelaySeconds}s", PrinterId, wait.TotalSeconds);
            try
            {
                if (await _retryNow.WaitAsync(wait, cancellationToken).ConfigureAwait(false))
                {
                    host = _retryHost ?? host;
                    delay = ReconnectDelay;
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>Prints a .3mf from the storage's root with the default options; see <see cref="StartPrintAsync(string, PrintStartChoices, CancellationToken)"/>.</summary>
    public Task StartPrintAsync(string fileName, CancellationToken cancellationToken) =>
        StartPrintAsync(fileName, new PrintStartChoices(), cancellationToken);

    /// <summary>
    /// The plates of a .3mf in the storage's root, each with its picture and the spools its filaments would print from, and
    /// the start options. A plate whose filaments have no matching spool says why it cannot start.
    /// </summary>
    public async Task<PrintStartPlan> GetStartPlanAsync(string fileName, CancellationToken cancellationToken)
    {
        // As in StartPrintAsync, before the file is read: that checks the connection again.
        var productName = await GetProductNameAsync(cancellationToken);
        // One read for the plates and their pictures: which plates have pictures is only known from the archive.
        var (name, plates, loaded, pictures) = await ReadPlatesAsync(fileName, BambuSliceInfo.IsPlatePicture, cancellationToken);
        var described = plates
            .Select(plate =>
            {
                var matched = BambuFilamentMatcher.TryMatch(productName, plate, loaded, out var mapping, out var problem);
                return new PrintPlate(
                    plate.Index,
                    EstimatedTimeSeconds: plate.EstimatedTimeSeconds,
                    FilamentWeightGrams: plate.WeightGrams,
                    Filaments: BambuFilamentMatcher.Describe(plate, loaded, matched ? mapping : null),
                    Thumbnail: BambuSliceInfo.PlatePicture(plate, pictures),
                    Problem: matched ? null : problem)
                {
                    NeedsSpools = !matched && BambuFilamentMatcher.CanChooseSpools(productName, plate, loaded),
                };
            })
            .ToList();
        return new PrintStartPlan(name, described, BambuStartOptions.Fields)
        {
            SpoolNotice = loaded.HasAmsHt ? "OctaGrid cannot print from an AMS HT yet, so its spool is not listed." : null,
        };
    }

    /// <summary>
    /// Prints a plate of a .3mf from the storage's root, from the spools the user chose or else the ones that match best.
    /// Without chosen spools each of the plate's filaments needs a loaded spool of the same type. When that or a choice does
    /// not fit, nothing is sent and the reason is thrown.
    /// </summary>
    public async Task StartPrintAsync(string fileName, PrintStartChoices choices, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(choices);
        // Before the spools are read: waiting for it afterwards would leave them time to change.
        var productName = await GetProductNameAsync(cancellationToken);
        var (name, plates, loaded, _) = await ReadPlatesAsync(fileName, static _ => false, cancellationToken);
        var plate = choices.Plate is { } number
            ? plates.FirstOrDefault(p => p.Index == number)
                ?? throw new ValidationException("plate", $"The file has no plate {number}.")
            : plates.Count == 1
                ? plates[0]
                : throw new ValidationException("plate", $"The file has {plates.Count} plates. Choose the one to print.");

        BambuFilamentMapping filaments;
        string problem;
        var mapped = choices.Spools is { } chosen
            ? BambuFilamentMatcher.TryApply(productName, plate, loaded, chosen, out filaments, out problem)
            : BambuFilamentMatcher.TryMatch(productName, plate, loaded, out filaments, out problem);
        if (!mapped)
        {
            throw new ValidationException("fileName", problem);
        }

        // The spools are matched again here, so one changed while the dialog was open could print from a spool the user
        // was never shown. Chosen spools were compared with what the user saw above, which leaves the file's own filaments.
        if (choices.ShownFilaments is { } shown
            && !BambuFilamentMatcher.IsAsShown(shown, BambuFilamentMatcher.Describe(plate, loaded, filaments), choices.Spools is not null))
        {
            throw new ValidationException("fileName", "The file or the loaded spools changed while the print was set up. Read the file again to see which spools it uses now.");
        }

        if (!BambuStartOptions.TryApply(ProjectFileOptions.ForFile(productName, name, plate.Index, filaments), choices.Options, out var options, out var optionProblem))
        {
            throw new ValidationException("options", optionProblem);
        }

        _logger.LogInformation(
            "Starting plate {Plate} of '{FileName}' on Bambu printer {PrinterId} (AMS: {UseAms}, trays: {AmsMapping}, levelling: {BedLevelling}, flow: {FlowCalibration}, vibration: {VibrationCalibration}, timelapse: {Timelapse})",
            plate.Index, name, PrinterId, filaments.UseAms, string.Join(",", options.AmsMapping ?? []),
            options.BedLevelling, options.FlowCalibration, options.VibrationCalibration, options.Timelapse);
        await SendAsync(Payload.PrintProjectFile(options), "start the print", cancellationToken);
    }

    // Checks that a file can be started at all and reads its sliced plates, now rather than from a cache: the file may
    // have been replaced since it was listed. Entries passing alsoRead come back from the same read.
    private async Task<(string Name, IReadOnlyList<BambuPlate> Plates, BambuLoadedFilaments Loaded, IReadOnlyDictionary<string, byte[]> Entries)> ReadPlatesAsync(
        string fileName, Func<string, bool> alsoRead, CancellationToken cancellationToken)
    {
        var name = fileName?.Trim() ?? string.Empty;
        if (name.Length == 0 || name.IndexOfAny(['/', '\\']) >= 0 || name.Any(char.IsControl)
            || !name.EndsWith(".3mf", StringComparison.OrdinalIgnoreCase))
        {
            throw new ValidationException("fileName", "Only .3mf files on the printer's SD card can be started.");
        }

        if (_client is not { IsConnected: true } || _ftp is null)
        {
            throw new NotFoundException(NotConnectedMessage);
        }

        if (HasNoSdCard)
        {
            throw new StorageUnavailableException(NoSdCardMessage);
        }

        var needsNozzles = KnownSpools().HasSeveralExternalHolders;

        var entries = await ReadEntriesAsync(
            name,
            entry => string.Equals(entry, BambuSliceInfo.EntryName, StringComparison.OrdinalIgnoreCase)
                || (needsNozzles && string.Equals(entry, BambuSliceInfo.ProjectSettingsEntryName, StringComparison.OrdinalIgnoreCase))
                || alsoRead(entry),
            cancellationToken);
        var plates = entries.TryGetValue(BambuSliceInfo.EntryName, out var sliceInfo)
            ? BambuSliceInfo.ReadPlates(sliceInfo, entries.GetValueOrDefault(BambuSliceInfo.ProjectSettingsEntryName))
            : [];
        if (plates.Count == 0)
        {
            throw new ValidationException("fileName", "The file has no sliced plate. Slice it and export the sliced file.");
        }

        // Taken after the read, which can be long enough for a spool to be changed.
        return (name, plates, KnownSpools(), entries);
    }

    private BambuLoadedFilaments KnownSpools() =>
        _loaded is { Known: true } loaded
            ? loaded
            : throw new ValidationException("fileName", BambuFilamentMatcher.SpoolsUnknownMessage);

    // Reads entries of a file in the card's root. A missing file is NotFound; any other failure means nothing was
    // sent, and the user can try again.
    private async Task<IReadOnlyDictionary<string, byte[]>> ReadEntriesAsync(
        string name, Func<string, bool> isWanted, CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<string, byte[]>? entries;
        try
        {
            entries = await _ftp!.RunAsync(async ftp =>
            {
                var item = await ftp.GetObjectInfo("/" + name, token: cancellationToken);
                return item is null
                    ? null
                    : await TailThreeMfFtpReader.ReadEntriesAsync(new FtpThreeMfSource(ftp), item, isWanted, _logger, cancellationToken);
            }, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not AppException)
        {
            _logger.LogWarning(ex, "Failed to read '{FileName}' to start it on Bambu printer {PrinterId}", name, PrinterId);
            throw new StorageUnavailableException($"OctaGrid could not read '{name}' from the printer's SD card. Try again in a moment.");
        }

        return entries ?? throw new NotFoundException($"'{name}' is not on the printer's SD card.");
    }

    public Task StopPrintAsync(CancellationToken cancellationToken) =>
        SendAsync(Payload.Stop(), "stop the print", cancellationToken);

    /// <summary>
    /// Publishes a command and waits for the printer's answer. A refusal is thrown with the printer's reason. No answer
    /// in time is uncertain for printer actions. Other commands can rely on subsequent state reports, but a start whose
    /// connection is lost is uncertain too.
    /// </summary>
    private async Task SendAsync(BambuCommand command, string action, CancellationToken cancellationToken)
    {
        if (_client is not { IsConnected: true } client || _serial is not { } serial)
        {
            throw new NotFoundException(NotConnectedMessage);
        }

        var reply = _replies.Expect(command);
        try
        {
            // The session may have ended since the check above. Its end clears _client before failing the waiting
            // commands, so a command registered too late for that is caught here instead of timing out as sent.
            if (!ReferenceEquals(_client, client))
            {
                throw new NotFoundException(NotConnectedMessage);
            }

            await SubmitAsync(client, serial, command, cancellationToken).ConfigureAwait(false);

            BambuCommandReply? answer;
            try
            {
                answer = await BambuCommandReplies.WaitAsync(
                    reply, ReplyTimeout, command.RequiresReply, TimeProvider.System, cancellationToken, command.UnconfirmedWhenLost).ConfigureAwait(false);
            }
            catch (UnconfirmedCommandException ex)
            {
                _logger.LogWarning("Bambu printer {PrinterId} did not confirm the {Command} command: {Reason}", PrinterId, command.Name, ex.Message);
                throw;
            }

            if (answer is null)
            {
                _logger.LogWarning("Bambu printer {PrinterId} did not answer the {Command} command within {TimeoutSeconds}s",
                    PrinterId, command.Name, ReplyTimeout.TotalSeconds);
                return;
            }

            if (!answer.Succeeded)
            {
                _logger.LogWarning("Bambu printer {PrinterId} refused the {Command} command: {Result} ({Reason})",
                    PrinterId, command.Name, answer.Result, answer.Reason);
                throw new ValidationException("printer", answer.RefusalMessage(action, Interlocked.Read(ref _printError)));
            }

            _logger.LogDebug("Bambu printer {PrinterId} accepted the {Command} command", PrinterId, command.Name);
        }
        finally
        {
            _replies.Forget(command);
        }
    }

    internal async Task SubmitAsync(IMqttClient client, string serial, BambuCommand command, CancellationToken cancellationToken)
    {
        try
        {
            await PublishAsync(client, serial, command, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (BambuCommandReplies.IsSendFailure(ex, cancellationToken))
        {
            // The exception itself is not logged: its message can hold values the user typed or lines of a script.
            _logger.LogWarning("Failed to send the {Command} command to Bambu printer {PrinterId}: {ErrorType} {StackTrace}",
                command.Name, PrinterId, ex.GetType().FullName, ex.StackTrace);
            throw BambuCommandReplies.SendFailure(ex, command.UnconfirmedWhenLost);
        }
    }

    /// <summary>
    /// Signs in with the entered settings and asks for the printer's reports, then disconnects. It shares nothing with a
    /// running session. The certificate must be the remembered one, but a first one is not remembered: the settings may
    /// never be saved.
    /// </summary>
    public async Task<ConnectionTestResult> TestConnectionAsync(CancellationToken cancellationToken)
    {
        if (_savedHost is not { } host)
        {
            return ConnectionTestResult.Fail(BambuLogin.InvalidAddressMessage(_url));
        }

        if (_profile.Settings.GetValueOrDefault("apiKey") is not { Length: > 0 } accessCode)
        {
            return ConnectionTestResult.Fail(BambuLogin.NoAccessCodeMessage);
        }

        var serial = _profile.Settings.GetValueOrDefault("serialNumber") is { Length: > 0 } configured ? configured : null;
        using var client = _factory.CreateMqttClient();
        try
        {
            // A printer may accept a subscription for any serial number, so a wrong one is only found by the certificate.
            await BambuLogin.ConnectAsync(
                    client, _certificates, host, _port, accessCode, serial, announced: false, requireSerial: serial is not null, cancellationToken)
                .ConfigureAwait(false);
            using var timeout = new CancellationTokenSource(TestReplyTimeout, _time);
            using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            try
            {
                await BambuLogin.SubscribeAsync(client, serial, waiting.Token).ConfigureAwait(false);
                return ConnectionTestResult.Ok();
            }
            catch (Exception ex) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                // MQTTnet reports the end of the wait in more than one way, so the exception's type does not tell.
                _logger.LogDebug(ex, "Bambu connection test: {Host}:{Port} did not answer after the login", host, _port);
                return ConnectionTestResult.Fail("Connected, but the printer did not answer in time.");
            }
        }
        catch (Exception ex)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _logger.LogDebug(ex, "Bambu connection test failed for {Host}:{Port}", host, _port);
            return ConnectionTestResult.Fail(_certificates.TestRefusal ?? BambuLogin.Describe(ex, host, _port));
        }
        finally
        {
            await BambuLogin.DisconnectQuietlyAsync(client).ConfigureAwait(false);
        }
    }

    public async Task<PrintMetadata?> FindFileAsync(string fileName, CancellationToken cancellationToken) =>
        await BambuUpload.FindAsync(RequireCardForUpload(), client => new BambuFtpCard(client), fileName, _logger, cancellationToken) is { } file
            ? new PrintMetadata(file.Name, file.Size, null, null, null)
            : null;

    private BambuFtpPool<AsyncFtpClient> RequireCardForUpload()
    {
        if (_ftp is null)
        {
            throw new NotFoundException("The printer's LAN access code is not configured.");
        }

        return HasNoSdCard
            ? throw new StorageUnavailableException("This printer has no SD card. Insert one to upload files.")
            : _ftp;
    }

    public async Task UploadFileAsync(Stream content, string fileName, CancellationToken cancellationToken)
    {
        var ftp = RequireCardForUpload();
        var started = Stopwatch.GetTimestamp();
        _logger.LogInformation("Uploading '{FileName}' to Bambu printer {PrinterId}", fileName, PrinterId);
        await BambuUpload.RunAsync(ftp, client => new BambuFtpCard(client), content, fileName, _logger, cancellationToken);
        var written = DateTimeOffset.UtcNow;
        _logger.LogInformation("Uploaded '{FileName}' to Bambu printer {PrinterId} in {ElapsedMs}ms",
            fileName, PrinterId, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);

        await CheckClockAsync(ftp, "/" + fileName, written, cancellationToken);
    }

    // Never fails the upload: the file has arrived, and the clock is only worth a warning.
    private async Task CheckClockAsync(BambuFtpPool<AsyncFtpClient> pool, string path, DateTimeOffset written, CancellationToken cancellationToken)
    {
        try
        {
            var stamped = await pool.RunAsync(ftp => ftp.GetModifiedTime(path, cancellationToken), cancellationToken);
            var offset = BambuClock.Offset(stamped, written);
            if (Interlocked.Exchange(ref _clockOffsetTicks, offset.Ticks) != offset.Ticks && offset != TimeSpan.Zero)
            {
                _logger.LogWarning("The clock of Bambu printer {PrinterId} is off by {ClockOffset}", PrinterId, offset);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Could not read the time of the file uploaded to Bambu printer {PrinterId}", PrinterId);
        }
    }

    public async Task DownloadFileAsync(string fileName, Stream destination, CancellationToken cancellationToken)
    {
        var name = fileName?.Trim() ?? string.Empty;
        if (name.Length == 0 || name.IndexOfAny(['/', '\\']) >= 0 || name.Any(char.IsControl))
        {
            throw new ValidationException("fileName", "Only files on the printer's SD card can be downloaded.");
        }

        if (_ftp is null)
        {
            throw new NotFoundException("The printer's LAN access code is not configured.");
        }

        if (HasNoSdCard)
        {
            throw new StorageUnavailableException(NoSdCardMessage);
        }

        var started = Stopwatch.GetTimestamp();
        var written = false;
        bool? downloaded;
        try
        {
            // FluentFTP's DownloadStream reports a failed transfer as false, not as an exception; null is a missing file.
            downloaded = await _ftp.RunAsync<bool?>(async ftp =>
            {
                // The pool runs this again when a kept connection turns out to be lost. Once bytes may have gone to the
                // destination, a second run would append the file to its own beginning, so it fails instead.
                if (written)
                {
                    throw new StorageUnavailableException($"The connection to the printer was lost while downloading '{name}'. Try again.");
                }

                if (await ftp.GetObjectInfo("/" + name, token: cancellationToken) is not { Type: FtpObjectType.File })
                {
                    return null;
                }

                written = true;
                return await ftp.DownloadStream(destination, "/" + name, token: cancellationToken);
            }, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not AppException)
        {
            if (ex.InnerException is AppException refused)
            {
                throw refused;
            }

            _logger.LogWarning(ex, "Failed to download '{FileName}' from Bambu printer {PrinterId}", name, PrinterId);
            throw new StorageUnavailableException($"OctaGrid could not read '{name}' from the printer's SD card. Try again in a moment.");
        }

        if (downloaded is null)
        {
            throw new NotFoundException($"'{name}' is not on the printer's SD card.");
        }

        if (downloaded == false)
        {
            _logger.LogWarning("FTP download of '{FileName}' from Bambu printer {PrinterId} reported failure", name, PrinterId);
            throw new StorageUnavailableException($"OctaGrid could not read '{name}' from the printer's SD card. Try again in a moment.");
        }

        _logger.LogInformation("Downloaded '{FileName}' from Bambu printer {PrinterId} in {ElapsedMs}ms",
            name, PrinterId, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    private static bool TryGetSerialFromTopic(string topic, out string serial)
    {
        var parts = topic.Split('/');
        if (parts is ["device", { Length: > 0 } id, "report"])
        {
            serial = id;
            return true;
        }

        serial = string.Empty;
        return false;
    }

    private static async Task WaitUntilCancelledAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void OnMessage(
            MqttApplicationMessageReceivedEventArgs e,
            IMqttClient client,
            BambuReportMapper mapper,
            TaskCompletionSource stateKnown,
            CancellationToken ct)
    {
        // Serial not configured: the first report's topic (device/<serial>/report) tells us. The
        // pushall couldn't be addressed before this, so it goes out now.
        if (_serial is null && TryGetSerialFromTopic(e.ApplicationMessage.Topic, out var learned))
        {
            lock (_actions.Gate)
            {
                if (client != _client)
                {
                    return;
                }

                _serial = learned;
                _learnedSerial = learned;
            }

            ActionsChanged?.Invoke(this, EventArgs.Empty);
            _logger.LogInformation("Learned serial number '{SerialNumber}' for Bambu printer {PrinterId}", learned, PrinterId);
            _ = RequestFullStateAsync(client, ct);
        }

        using var document = JsonDocument.Parse(e.ApplicationMessage.Payload);
        var root = document.RootElement;
        if (root.TryGetProperty("info", out var info) && BambuModel.TryReadProductName(info, out var productName))
        {
            _productName.TrySetResult(productName);

            // The model limits the temperatures, and an idle printer may not report again for a while.
            mapper.ProductName = productName;
            if (client == _client && mapper.IsStateKnown)
            {
                Report(mapper.Snapshot());
            }

            return;
        }

        // Answers to "system" commands, such as switching a light, come in their own object.
        if (root.TryGetProperty("system", out var system) && system.ValueKind == JsonValueKind.Object)
        {
            _replies.TryComplete(system);
            return;
        }

        if (!root.TryGetProperty("print", out var print) || print.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        bool actionsChanged;
        lock (_actions.Gate)
        {
            if (client != _client)
            {
                return;
            }

            var wasLightOn = _actions.IsLightOn;
            actionsChanged = _actions.ApplyReport(print) || _actions.IsLightOn != wasLightOn;
        }

        if (actionsChanged)
        {
            ActionsChanged?.Invoke(this, EventArgs.Empty);
        }

        // Only some reports carry it. The address itself is ignored, because it could name another host.
        if (print.TryGetProperty("ipcam", out var ipcam) && ipcam.ValueKind == JsonValueKind.Object
            && ipcam.TryGetProperty("rtsp_url", out var liveView) && liveView.ValueKind == JsonValueKind.String)
        {
            _liveViewOff = liveView.GetString() == "disable";
        }

        mapper.ClockOffset = TimeSpan.FromTicks(Interlocked.Read(ref _clockOffsetTicks));
        var changed = mapper.Apply(print);
        if (mapper.HasSdCard is { } hasSdCard)
        {
            Volatile.Write(ref _sdCard, hasSdCard ? 1 : 0);
        }

        _loaded = mapper.LoadedFilaments;
        _jobFile = mapper.JobFile;
        Interlocked.Exchange(ref _printError, mapper.PrintError);
        Interlocked.Exchange(ref _homeFlag, mapper.HomeFlag ?? -1);
        _hasBedCommand = mapper.HasBedCommand;
        _editableSlots = mapper.EditableSlots;
        _calibrationDiameter = mapper.CalibrationDiameter;
        _replies.TryComplete(print);

        if (mapper.IsStateKnown)
        {
            stateKnown.TrySetResult();
        }

        if (changed)
        {
            Report(mapper.Snapshot());
        }
    }

    // The reason goes out as the one condition. The next report carries no
    // conditions, so it clears itself as soon as the printer is back.
    private void ReportOffline(string reason) =>
        Report(new PrinterTelemetry(PrinterId)
        {
            State = UniversalPrinterState.Offline,
            Conditions = [new PrinterCondition("connection.failed", PrinterSeverity.Error, reason)]
        });

    private void Report(PrinterTelemetry report)
    {
        lock (_reportGate)
        {
            _lastReport = report;
            _telemetry?.Send(WithCertificates(report));
        }
    }

    private void OnCertificatesChanged()
    {
        lock (_reportGate)
        {
            if (_lastReport is { } last)
            {
                _telemetry?.Send(WithCertificates(last));
            }
        }
    }

    internal static PrinterCondition AddressChange(string host, int port, string savedHost) =>
        new("connection.address_changed", PrinterSeverity.Info, $"The printer was found at {host}, but its saved address is {savedHost}.")
        {
            SuggestedAddress = port == DefaultPort ? host : $"{host}:{port}"
        };

    internal static PrinterTelemetry WithAddressChange(PrinterTelemetry report, PrinterCondition? change) =>
        // Offline reports are resent when certificates change, and an outage has no address to suggest.
        change is null || report.State == UniversalPrinterState.Offline ? report : report with { Conditions = [.. report.Conditions, change] };

    // A certificate that waits for the user is why there is no connection, so it replaces the reason of the attempt.
    private PrinterTelemetry WithCertificates(PrinterTelemetry report)
    {
        report = WithAddressChange(report, _addressChange);

        var waiting = _certificates.Conditions;
        return waiting.Count == 0
            ? report
            : report with
            {
                Conditions = waiting.Any(c => c.Code == BambuCertificates.ConditionCode) ? waiting : [.. report.Conditions, .. waiting],
            };
    }

    /// <summary>
    /// Asks the printer to publish its complete state. Never throws: a failure here means the
    /// connection is going away, which surfaces through the disconnect handling, not as an error.
    /// </summary>
    private async Task RequestFullStateAsync(IMqttClient client, CancellationToken cancellationToken)
    {
        if (_serial is not { } serial || !client.IsConnected)
        {
            return;
        }

        var now = _time.GetTimestamp();
        var last = Interlocked.Read(ref _lastPushAll);
        if (last != 0 && _time.GetElapsedTime(last, now) < PushAllMinInterval)
        {
            return;
        }

        Interlocked.Exchange(ref _lastPushAll, now);

        try
        {
            var message = new MqttApplicationMessageBuilder()
                .WithTopic(BambuTopics.Request(serial))
                .WithPayload(Payload.PushAll().Json)
                .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtMostOnce)
                .Build();

            await client.PublishAsync(message, cancellationToken).ConfigureAwait(false);

            if (!_productName.Task.IsCompleted)
            {
                await PublishAsync(client, serial, Payload.GetVersion(), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is MqttCommunicationException or ObjectDisposedException or OperationCanceledException)
        {
            _logger.LogDebug(ex, "Failed to publish pushall state request to Bambu printer {PrinterId}", PrinterId);
        }
    }

    /// <summary>
    /// The printer's product name, asked for again when the answer to the first request was lost. Empty when the
    /// printer does not say.
    /// </summary>
    /// <exception cref="NotFoundException">The connection was lost while asking.</exception>
    private async Task<string> GetProductNameAsync(CancellationToken cancellationToken)
    {
        if (!_productName.Task.IsCompleted && _client is { IsConnected: true } client && _serial is { } serial)
        {
            var command = Payload.GetVersion();
            var reply = _replies.Expect(command);
            try
            {
                // As in SendAsync: a session that ended before the line above does not fail the reply.
                if (!ReferenceEquals(_client, client))
                {
                    throw new NotFoundException(NotConnectedMessage);
                }

                await PublishAsync(client, serial, command, cancellationToken).ConfigureAwait(false);
                if (!await BambuCommandReplies.WaitForAsync(_productName.Task, reply, VersionTimeout, TimeProvider.System, cancellationToken).ConfigureAwait(false))
                {
                    _logger.LogWarning("Bambu printer {PrinterId} did not say which model it is within {TimeoutSeconds}s", PrinterId, VersionTimeout.TotalSeconds);
                }
            }
            catch (Exception ex) when (BambuCommandReplies.IsSendFailure(ex, cancellationToken))
            {
                _logger.LogWarning(ex, "Failed to ask Bambu printer {PrinterId} which model it is", PrinterId);
                throw BambuCommandReplies.SendFailure(ex, required: false);
            }
            finally
            {
                _replies.Forget(command);
            }
        }

        return _productName.Task.IsCompletedSuccessfully ? await _productName.Task.ConfigureAwait(false) : string.Empty;
    }

    private static Task<MqttClientPublishResult> PublishAsync(IMqttClient client, string serial, BambuCommand command, CancellationToken cancellationToken) =>
        client.PublishAsync(
            new MqttApplicationMessageBuilder()
                .WithTopic(BambuTopics.Request(serial))
                .WithPayload(command.Json)
                .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtMostOnce)
                .Build(),
            cancellationToken);

    /// <summary>
    /// One connection's lifetime. Returns true if the session was established and then ended (the
    /// connection dropped); throws if it never got established. A fresh IMqttClient per session
    /// avoids carrying half-dead state from a failed one into the next attempt. At an address the printer
    /// <paramref name="announced"/>, the host must prove it is the printer before the access code goes to it.
    /// </summary>
    private async Task<bool> RunSessionAsync(string host, int port, string accessCode, bool announced, CancellationToken ct)
    {
        var serialToProve = KnownSerial;
        using var client = _factory.CreateMqttClient();
        var mapper = new BambuReportMapper(PrinterId);
        if (_productName.Task.IsCompletedSuccessfully)
        {
            mapper.ProductName = await _productName.Task.ConfigureAwait(false);
        }

        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stateKnown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_actions.Gate)
        {
            _serial = _profile.Settings.GetValueOrDefault("serialNumber") is { Length: > 0 } configured ? configured : null;
        }
        _loaded = BambuLoadedFilaments.None;
        _jobFile = null;
        Interlocked.Exchange(ref _lastPushAll, 0);

        // Handlers must never throw into MQTTnet's receive loop.
        client.ApplicationMessageReceivedAsync += e =>
        {
            try
            {
                OnMessage(e, client, mapper, stateKnown, ct);
            }
            catch (JsonException ex)
            {
                // A malformed report isn't worth dropping the connection over.
                _logger.LogDebug(ex, "Ignored malformed JSON report from Bambu printer {PrinterId}", PrinterId);
            }

            return Task.CompletedTask;
        };
        client.DisconnectedAsync += _ =>
        {
            disconnected.TrySetResult();
            return Task.CompletedTask;
        };

        var key = await BambuLogin.ConnectAsync(client, _certificates, host, port, accessCode, serialToProve, announced, requireSerial: false, ct).ConfigureAwait(false);

        // Only now: another device at the printer's address refuses the access code and must not be remembered.
        await _certificates.RememberFirstAsync(key, ct).ConfigureAwait(false);

        _host = host;
        if (announced)
        {
            _addressChange = AddressChange(host, port, _savedHost!);
            _logger.LogWarning(
                "Bambu printer {PrinterId} answered at {Host}, the address it announced, instead of its saved address {SavedHost}; update the printer's address to keep it",
                PrinterId, host, _savedHost);
        }

        _client = client;
        try
        {
            var reportTopic = await BambuLogin.SubscribeAsync(client, _serial, ct).ConfigureAwait(false);
            _logger.LogInformation("Connected and subscribed to Bambu printer {PrinterId} at {Host}:{Port} (topic: {Topic})",
                PrinterId, host, port, reportTopic);

            await RequestFullStateAsync(client, ct).ConfigureAwait(false);

            // A partial report can populate telemetry without the printer's state or the chamber-light inventory.
            // MQTT keep-alive detects dead peers and completes `disconnected` via DisconnectedAsync.
            while (true)
            {
                var retrying = !stateKnown.Task.IsCompleted || !_actions.IsComplete;
                var wait = retrying ? InitialStateRetryInterval : Timeout.InfiniteTimeSpan;
                var finished = await Task.WhenAny(disconnected.Task, Task.Delay(wait, _time, ct)).ConfigureAwait(false);

                if (finished == disconnected.Task)
                {
                    return true;
                }

                if (ct.IsCancellationRequested)
                {
                    await BambuLogin.DisconnectQuietlyAsync(client).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                }

                if (!stateKnown.Task.IsCompleted || !_actions.IsComplete)
                {
                    await RequestFullStateAsync(client, ct).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            lock (_actions.Gate)
            {
                _client = null;
                _actions.Reset();
                Interlocked.Exchange(ref _homeFlag, -1);
                _hasBedCommand = false;
                _editableSlots = new Dictionary<string, BambuSlot>();
                _calibrationDiameter = null;
            }
            _replies.FailAll(new NotFoundException(NotConnectedMessage));
            ActionsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private static bool IsAnnounced(string host, string savedHost) => !string.Equals(host, savedHost, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Where to try after an attempt at <paramref name="failedHost"/> failed: after the saved address, the address the
    /// printer announced, if any; after any other, the saved address again, so a wrong announcement cannot keep the
    /// session from it.
    /// </summary>
    internal static string NextHost(string failedHost, string savedHost, string? announced) =>
        IsAnnounced(failedHost, savedHost) || announced is null ? savedHost : announced;

    // An address not tried since the saved one failed needs no backoff; the saved address still gets it, which bounds
    // the attempts when the announcement is wrong.
    internal static TimeSpan RetryWait(TimeSpan backoff, bool tryingAnnounced) => tryingAnnounced ? ReconnectDelay : backoff;

    /// <summary>
    /// What to report after a failed attempt. Attempts alternate between the saved and the announced address, so the
    /// outage is told by what the saved address answered and where the printer announced itself, which reads the same
    /// on every attempt: an attempt at the announced address keeps the <paramref name="reported"/> reason.
    /// </summary>
    internal static string Outage(string failure, bool atAnnouncedAddress, string? reported, string? tryingNext)
    {
        if (atAnnouncedAddress)
        {
            return reported ?? failure;
        }

        return tryingNext is null ? failure : $"{failure} The printer announced itself at {tryingNext}; trying that address too.";
    }

    private string NextHost(string failedHost, string savedHost)
    {
        var announced = KnownSerial is { } serial && _discovery?.TryGetAddress(serial, out var address) == true
            ? address.ToString()
            : null;
        var next = NextHost(failedHost, savedHost, announced);
        if (IsAnnounced(next, savedHost))
        {
            _logger.LogInformation(
                "Bambu printer {PrinterId} did not answer at {SavedHost}; trying {Host}, where it announced itself",
                PrinterId, savedHost, next);
        }

        return next;
    }

    private bool TryGetEndpoint(out string host, out int port)
    {
        host = string.Empty;
        port = DefaultPort;

        // Parsed as a URI authority so "192.168.1.50", "192.168.1.50:8883" and "[fe80::1]" all work.
        if (!Uri.TryCreate($"mqtts://{_url}", UriKind.Absolute, out var uri) || uri.Host.Length == 0)
        {
            return false;
        }

        host = uri.Host;
        port = uri.Port == -1 ? DefaultPort : uri.Port;
        return true;
    }
}
