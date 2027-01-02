using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Agent.Core.Connectors;
using OctaGrid.Agent.Core.Events;
using OctaGrid.Agent.Core.Files;
using OctaGrid.Extensions.Abstractions;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol;
using OctaGrid.Protocol.AgentLink.Notifications;
using OctaGrid.Protocol.AgentLink.Replies;
using OctaGrid.Protocol.Messaging;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Agent.Core;

/// <summary>
/// Keeps one live <see cref="IPrinterSession"/> per enabled printer, created by the printer's connector,
/// and routes commands to the capabilities each session supports.
/// </summary>
public class PrinterOrchestrator : IAsyncDisposable
{
    private const string NoCameraSupport = "This printer's connector cannot show cameras.";

    private readonly Lock _dispatch = new();

    private sealed record RunningPrinter(
        PrinterProfile Profile,
        IReadOnlyList<string> TargetKeys,
        IPrinterSession Session,
        CancellationTokenSource Cts,
        CancellationToken Stopping,
        Task ExecutionTask,
        LastState State,
        CameraFeed? Camera,
        Action StopWatchingActions
    );

    /// <param name="Ids">The connector action ids last raised.</param>
    /// <param name="SendAgain">Whether they are raised again even when they did not change.</param>
    private sealed record OfferedActions(string[] Ids, bool SendAgain);

    /// <summary>The state a session last reported, which decides whether an action may run.</summary>
    private sealed class LastState
    {
        public long ActionChanges;
        public bool Retiring { get; set; }

        private readonly Lock _handoff = new();
        private TemperatureSensor? _activeNozzle;
        private volatile bool _abandoned;
        private bool _changingFilament;
        private FilamentSlot[] _editableSlots = [];
        private volatile bool _editingFilament;
        private volatile bool _moving;
        private volatile int _state = (int)UniversalPrinterState.Connecting;
        private TemperatureSensor?[] _temperatures = [];

        /// <summary>
        /// Whether the session did not stop in time. What it still reports is dropped: its printer has a newer session,
        /// or none.
        /// </summary>
        public bool Abandoned => _abandoned;

        public UniversalPrinterState Current => (UniversalPrinterState)_state;

        public bool IsOnline => IsOnlineState(Current);

        public void Abandon() => _abandoned = true;

        public void Set(PrinterTelemetry telemetry)
        {
            lock (_handoff)
            {
                _state = (int)telemetry.State;
                _changingFilament = telemetry.IsChangingFilament;

                // Not cleaned yet: a connector may send null for the list or an entry, or change its list later.
                _temperatures = [.. telemetry.Temperatures ?? []];
                _activeNozzle = ExtrusionRules.ActiveNozzle(telemetry);
                _editableSlots = [.. (telemetry.FilamentUnits ?? []).SelectMany(u => u?.Slots ?? []).Where(s => s?.Id is not null)];
            }
        }

        public Task Submit(PrinterActionDescriptor action, PrinterActionRun run, PrinterActionDanger maxDanger, Func<Task> send)
        {
            // Serialize the last state check and synchronous handoff, never the wait for the printer's reply.
            lock (_handoff)
            {
                ValidateRun(action, run, maxDanger, Current);
                return send();
            }
        }

        public Task SubmitMotion(Func<Task> send) =>
            SubmitMovement(send, () =>
            {
                if (!MotionRules.CanMoveIn(Current))
                {
                    throw new ActionUnavailableException($"The printer cannot be moved now: it is {Current}.");
                }
            });

        public Task SubmitExtrusion(string sensorId, Func<Task> send) =>
            SubmitMovement(send, () =>
            {
                if (!ExtrusionRules.CanExtrudeIn(Current))
                {
                    throw new ActionUnavailableException($"Filament cannot be moved now: the printer is {Current}.");
                }

                if (_activeNozzle is not { } nozzle || nozzle.Id != sensorId)
                {
                    throw new ActionUnavailableException("This nozzle is not the active one.");
                }

                if (ExtrusionRules.RequiredTemperature(nozzle) is null)
                {
                    throw new ValidationException("sensorId", "This nozzle cannot extrude by hand.");
                }

                if (!ExtrusionRules.IsHotEnough(nozzle))
                {
                    throw new ActionUnavailableException("The nozzle is not hot enough.");
                }
            });

        // Accepts one axis or filament command at a time from any user, so that commands cannot queue behind a slow one.
        private async Task SubmitMovement(Func<Task> send, Action validate)
        {
            Task sent;
            lock (_handoff)
            {
                validate();

                if (_changingFilament)
                {
                    throw new ActionUnavailableException("The printer is changing filament.");
                }

                if (_moving)
                {
                    throw new ActionUnavailableException("The printer has not finished the last move yet.");
                }

                sent = send();
                _moving = true;
            }

            try
            {
                await sent.ConfigureAwait(false);
            }
            finally
            {
                _moving = false;
            }
        }

        // Takes any number at a time: a target replaces the one before it.
        public Task SubmitTemperature(string sensorId, int celsius, Func<Task> send)
        {
            lock (_handoff)
            {
                if (!TemperatureRules.CanSetIn(Current, celsius))
                {
                    throw new ActionUnavailableException(Current is UniversalPrinterState.Printing
                        ? "A heater cannot be turned off while printing."
                        : $"The temperature cannot be set now: the printer is {Current}.");
                }

                if (_changingFilament)
                {
                    throw new ActionUnavailableException("The printer is changing filament.");
                }

                if (Array.Find(_temperatures, t => t?.Id == sensorId)?.MaxTarget is not (> 0 and <= TemperatureRules.MaxCelsius and var max))
                {
                    throw new ValidationException("sensorId", "This temperature cannot be set.");
                }

                if (!TemperatureRules.IsAllowed(celsius, max))
                {
                    throw new ValidationException("celsius", $"The highest temperature here is {max} °C.");
                }

                return send();
            }
        }

        // One at a time: an edit can be several commands, and those of two edits must not mix.
        public async Task SubmitFilamentEdit(FilamentEdit edit, Func<Task> send)
        {
            Task sent;
            lock (_handoff)
            {
                if (!MotionRules.CanMoveIn(Current))
                {
                    throw new ActionUnavailableException($"The filament cannot be set now: the printer is {Current}.");
                }

                if (_changingFilament)
                {
                    throw new ActionUnavailableException("The printer is changing filament.");
                }

                if (_editingFilament)
                {
                    throw new ActionUnavailableException("The printer has not finished the last filament edit yet.");
                }

                if (Array.Find(_editableSlots, s => s.Id == edit.SlotId) is not { } slot)
                {
                    throw new ValidationException("slotId", "The filament in this slot cannot be changed.");
                }

                if (!edit.IsFor(slot.Type, slot.Color))
                {
                    throw new ConflictException();
                }

                sent = send();
                _editingFilament = true;
            }

            try
            {
                await sent.ConfigureAwait(false);
            }
            finally
            {
                _editingFilament = false;
            }
        }

        public static bool IsOnlineState(UniversalPrinterState state) =>
            state is not (UniversalPrinterState.Offline or UniversalPrinterState.Connecting);
    }

    /// <summary>Passes a session's telemetry on, keeping the state it reports and telling when the printer comes online.</summary>
    private sealed class StateKeepingSink : ITelemetrySink
    {
        private readonly Action _cameOnline;
        private readonly ITelemetrySink _inner;
        private readonly LastState _state;

        public StateKeepingSink(ITelemetrySink inner, LastState state, Action cameOnline)
        {
            _inner = inner;
            _state = state;
            _cameOnline = cameOnline;
        }

        public void Send(PrinterTelemetry telemetry)
        {
            if (_state.Abandoned)
            {
                return;
            }

            var wasOnline = _state.IsOnline;
            _state.Set(telemetry);
            _inner.Send(telemetry);
            if (!wasOnline && _state.IsOnline)
            {
                _cameOnline();
            }
        }
    }

    /// <summary>Passes on what a session writes to its console, until the session is abandoned.</summary>
    private sealed class SessionConsoleSink : IConsoleSink
    {
        private readonly IConsoleSink _inner;
        private readonly LastState _state;

        public SessionConsoleSink(IConsoleSink inner, LastState state)
        {
            _inner = inner;
            _state = state;
        }

        public void WriteLine(string text)
        {
            if (!_state.Abandoned)
            {
                _inner.WriteLine(text);
            }
        }
    }

    private readonly PrinterConsoleLog? _console;
    private readonly string _dataRoot;
    private readonly PrinterFileCache? _fileCache;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<PrinterOrchestrator> _logger;

    // The last start plan asked for per printer, until the start that follows takes the plate's picture from it.
    private readonly ConcurrentDictionary<Guid, PrintStartPlan> _plans = new();
    private readonly ConnectorRegistry _registry;
    private readonly ConcurrentDictionary<Guid, RunningPrinter> _sessions = new();

    // The connector action ids last raised per printer, so that an unchanged list is sent again only when asked for.
    private readonly ConcurrentDictionary<Guid, OfferedActions> _offeredActions = new();
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _reportGates = new();

    // 1 once the first settings push has arrived; only that one sends the action lists again.
    private int _settingsPushed;

    // What users set about the printers' actions (their own actions, changes and order), as the backend last pushed it.
    private Dictionary<Guid, PrinterActionSettings> _actionSettings = [];
    private readonly TimeSpan _stopTimeout;
    private readonly ITelemetrySink _telemetry;
    private readonly TimeProvider _time;
    private volatile bool _stopping;

    /// <param name="stopTimeout">How long to wait for a session to end after it is told to stop. Defaults to ten seconds.</param>
    /// <param name="console">Where the console output of sessions that report it is kept. Without it, that output is dropped.</param>
    /// <param name="fileCache">
    /// Caches file details and thumbnails. Without it, every request reads from the printer.
    /// </param>
    public PrinterOrchestrator(
        ConnectorRegistry registry,
        ITelemetrySink telemetry,
        ILoggerFactory? loggerFactory = null,
        string? dataRoot = null,
        TimeSpan? stopTimeout = null,
        PrinterConsoleLog? console = null,
        PrinterFileCache? fileCache = null,
        TimeProvider? timeProvider = null)
    {
        _time = timeProvider ?? TimeProvider.System;
        _console = console;
        _fileCache = fileCache;
        _stopTimeout = stopTimeout ?? TimeSpan.FromSeconds(10);
        _registry = registry;
        _telemetry = telemetry;
        _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
        _logger = _loggerFactory.CreateLogger<PrinterOrchestrator>();
        _dataRoot = dataRoot ?? ConnectorContext.DefaultRoot;
    }

    public async Task ApplyProfilesAsync(IReadOnlyList<PrinterProfile> desiredProfiles,
        IReadOnlyDictionary<Guid, PrinterActionSettings>? settings = null)
    {
        var desiredMap = desiredProfiles.ToDictionary(p => p.PrinterId);
        var currentIds = _sessions.Keys.ToList();

        lock (_dispatch)
        {
            foreach (var (id, running) in _sessions)
            {
                if (!desiredMap.TryGetValue(id, out var desired) || !ProfilesEqual(running.Profile, desired))
                {
                    running.State.Retiring = true;
                }
            }
        }

        if (settings is not null)
        {
            SetActionSettings(settings);
        }

        // 1. Remove deleted printers
        foreach (var id in currentIds)
        {
            if (!desiredMap.ContainsKey(id))
            {
                _logger.LogInformation("Removing session for deleted or disabled printer {PrinterId}", id);
                await StopSessionAsync(id);
                _reportGates.TryRemove(id, out _);

                // Nothing reports for this printer any more, so tell clients it is offline instead of
                // leaving its last state on screen. (A restart or shutdown does not send this.)
                _telemetry.Send(new PrinterTelemetry(id));
            }
        }

        // 2. Add or update changed printers
        foreach (var desired in desiredProfiles)
        {
            if (_sessions.TryGetValue(desired.PrinterId, out var session))
            {
                // Recreate the session if the connector or its settings changed
                if (!ProfilesEqual(session.Profile, desired))
                {
                    _logger.LogInformation("Restarting session for printer {PrinterId} due to profile change ({ConnectorId})",
                        desired.PrinterId, desired.ConnectorId);
                    await StopSessionAsync(desired.PrinterId);
                    StartSession(desired);
                }
            }
            else
            {
                StartSession(desired);
            }
        }

        _logger.LogDebug("PrinterOrchestrator active session count: {ActiveSessions}", _sessions.Count);
    }

    /// <summary>How many printers currently have a session created by the given connector.</summary>
    public int ActiveSessionCount(string connectorId) =>
        _sessions.Values.Count(s => string.Equals(s.Profile.ConnectorId, connectorId, StringComparison.OrdinalIgnoreCase));

    /// <exception cref="NotFoundException">The printer has no running session.</exception>
    /// <exception cref="ValidationException">The printer's connector has no file storage.</exception>
    public async Task DeleteFileAsync(Guid printerId, string fileName, CancellationToken cancellationToken)
    {
        await RequireCapability<IFileStorage>(printerId, "fileName", "This printer's connector cannot delete files.")
            .DeleteFileAsync(fileName, cancellationToken);
    }

    /// <exception cref="NotFoundException">The printer has no running session.</exception>
    /// <exception cref="ValidationException">The printer's connector cannot download files.</exception>
    public async Task DownloadFileAsync(Guid printerId, string fileName, Stream destination, CancellationToken cancellationToken)
    {
        await RequireCapability<IFileDownload>(printerId, "fileName", "This printer's connector cannot download files.")
            .DownloadFileAsync(fileName, destination, cancellationToken);
    }

    /// <summary>The printer's camera, or null when it has none.</summary>
    /// <exception cref="NotFoundException">The printer has no running session, or is not connected.</exception>
    /// <exception cref="ValidationException">The printer's connector cannot show cameras.</exception>
    public Task<PrinterCamera?> GetCameraAsync(Guid printerId, CancellationToken cancellationToken) =>
        RequireCapability<ICameraSource>(printerId, "printerId", NoCameraSupport).GetCameraAsync(cancellationToken);

    /// <summary>The newest picture of the printer's camera, other than the one named; see <see cref="CameraFeed"/>.</summary>
    /// <exception cref="NotFoundException">The printer has no running session, or is not connected.</exception>
    /// <exception cref="ValidationException">The printer's connector cannot show cameras.</exception>
    /// <exception cref="CameraUnavailableException">The camera sends no pictures.</exception>
    public Task<CameraFrameReply> GetCameraFrameAsync(Guid printerId, long? seenSequence, CancellationToken cancellationToken)
    {
        RequireCapability<ICameraSource>(printerId, "printerId", NoCameraSupport);
        return _sessions.TryGetValue(printerId, out var session) && session.Camera is { } camera
            ? camera.NextAsync(seenSequence, cancellationToken)
            : throw new NotFoundException("The printer is not connected.");
    }

    public async ValueTask DisposeAsync()
    {
        // First, so a change that is still running does not connect the printers stopped here again.
        _stopping = true;

        // All at once: the app waits only a short time when it closes, and one slow session must not use it up.
        await Task.WhenAll(_sessions.Keys.Select(StopSessionAsync));
        GC.SuppressFinalize(this);
    }

    /// <summary>The printer's files, with details from the file cache filled in.</summary>
    public async Task<IReadOnlyList<PrintMetadata>> GetPrinterFilesAsync(Guid printerId, CancellationToken cancellationToken)
    {
        if (!TryGetCapability<IFileStorage>(printerId, "get printer files", out var files))
        {
            return [];
        }

        var listing = await files.ListFilesAsync(cancellationToken);
        return _fileCache is null ? listing : await _fileCache.ApplyListingAsync(printerId, listing, cancellationToken);
    }

    /// <summary>The full metadata of listed files; empty when the printer's connector lists everything at once.</summary>
    public async Task<IReadOnlyList<PrintMetadata>> GetPrinterFileDetailsAsync(
        Guid printerId, IReadOnlyList<string> fileNames, CancellationToken cancellationToken)
    {
        if (!_sessions.TryGetValue(printerId, out var session) || session.Session is not IFileDetails details)
        {
            return [];
        }

        var read = await details.GetFileDetailsAsync(fileNames, cancellationToken);
        if (_fileCache is not null)
        {
            await _fileCache.StoreDetailsAsync(printerId, read, cancellationToken);
        }

        return read;
    }

    /// <summary>
    /// What a print job's file says about the print: the printed plate's planned values when the file has plates, else
    /// the file's. Null when the printer has no such file. The planned values of a file with several plates are left
    /// out unless <paramref name="plate"/> names the one printed.
    /// </summary>
    /// <param name="fileName">The file's name, or the job name the printer reports for it.</param>
    /// <exception cref="NotFoundException">The printer has no running session, so its files cannot be read now.</exception>
    public async Task<PrintJobDetails?> GetPrintJobDetailsAsync(Guid printerId, string fileName, int? plate, CancellationToken cancellationToken)
    {
        if (!_sessions.TryGetValue(printerId, out var session))
        {
            throw new NotFoundException("The printer is not connected.");
        }

        if (await FindPrintFileAsync(printerId, fileName, cancellationToken) is not { } file)
        {
            return null;
        }

        var plates = await ReadPlatesAsync(session.Session, file.FileName, cancellationToken);
        var details = new PrintJobDetails(file.FileName, file.FileSize, file.ModifiedAt) { MaterialType = file.MaterialType };
        var wholeFile = plates.Count <= 1;
        var printed = plate is { } number ? plates.FirstOrDefault(p => p.Number == number) : plates is [var only] ? only : null;
        if (printed is null && !wholeFile)
        {
            return details;
        }

        var filaments = printed?.Filaments ?? [];
        return details with
        {
            EstimatedTimeSeconds = printed?.EstimatedTimeSeconds ?? (wholeFile ? file.EstimatedTimeSeconds : null),
            FilamentWeightGrams = printed?.FilamentWeightGrams ?? (wholeFile ? file.FilamentWeightGrams : null),
            // A length is recorded for the whole file only.
            FilamentLengthMm = wholeFile ? file.FilamentLengthMm : null,
            MaterialType = filaments.Count > 0
                ? string.Join(", ", filaments.Select(f => f.Type).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
                : file.MaterialType,
            Colors = [.. filaments.Select(f => f.Color).OfType<string>().Where(c => c.Length > 0)],
        };
    }

    // Read without keeping it as the printer's plan: that is the plan of the start the user is choosing for. A file the
    // connector cannot plan a start for (a Bambu printer plans .3mf files only) is still a print; its listing has its
    // details.
    private static async Task<IReadOnlyList<PrintPlate>> ReadPlatesAsync(
        IPrinterSession session, string fileName, CancellationToken cancellationToken)
    {
        if (session is not IPrintStartOptions options)
        {
            return [];
        }

        try
        {
            return (await options.GetStartPlanAsync(fileName, cancellationToken)).Plates;
        }
        catch (ValidationException)
        {
            return [];
        }
    }

    // The listed file the name or job name stands for, with its details read; null when there is none, or when a job
    // name fits more than one file.
    private async Task<PrintMetadata?> FindPrintFileAsync(Guid printerId, string fileName, CancellationToken cancellationToken)
    {
        var listing = await GetPrinterFilesAsync(printerId, cancellationToken);
        var file = listing.FirstOrDefault(f => string.Equals(f.FileName, fileName, StringComparison.Ordinal));
        if (file is null)
        {
            var named = listing.Where(f => PrintFileNames.IsJobOf(f.FileName, fileName)).Take(2).ToList();
            file = named.Count == 1 ? named[0] : null;
        }

        return file is { DetailsPending: true }
            ? (await GetPrinterFileDetailsAsync(printerId, [file.FileName], cancellationToken)).FirstOrDefault(f => f.FileName == file.FileName) ?? file
            : file;
    }

    /// <summary>A file's thumbnail, from the file cache when it holds one.</summary>
    public Task<PrintThumbnail?> GetThumbnailAsync(Guid printerId, string fileName, CancellationToken cancellationToken) =>
        GetThumbnailAsync(printerId, fileName, fromPrinter: false, cancellationToken);

    /// <summary>A file's thumbnail, from the file cache when it holds one.</summary>
    /// <param name="printerId">The printer.</param>
    /// <param name="fileName">A listed file, or the print job's name as the printer reports it.</param>
    /// <param name="fromPrinter">
    /// Bypasses the file cache. For the current print job, whose file may have been replaced since the last
    /// listing the cache checks against.
    /// </param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public async Task<PrintThumbnail?> GetThumbnailAsync(
        Guid printerId, string fileName, bool fromPrinter, CancellationToken cancellationToken)
    {
        if (!_sessions.TryGetValue(printerId, out var session) || session.Session is not IThumbnails thumbnails)
        {
            return null;
        }

        if (fromPrinter || _fileCache is null)
        {
            return await thumbnails.GetThumbnailAsync(fileName, cancellationToken);
        }

        if (await _fileCache.GetThumbnailAsync(printerId, fileName, cancellationToken) is { } cached)
        {
            return cached;
        }

        var thumbnail = await thumbnails.GetThumbnailAsync(fileName, cancellationToken);
        if (thumbnail is not null)
        {
            await _fileCache.StoreThumbnailAsync(printerId, fileName, thumbnail, cancellationToken);
        }

        return thumbnail;
    }

    /// <exception cref="NotFoundException">The printer has no running session.</exception>
    /// <exception cref="ValidationException">The printer's connector cannot control prints.</exception>
    public async Task PausePrintJobAsync(Guid printerId, CancellationToken cancellationToken)
    {
        await PrintControl(printerId).PausePrintAsync(cancellationToken);
    }

    /// <exception cref="NotFoundException">The printer has no running session.</exception>
    /// <exception cref="ValidationException">The printer's connector cannot control prints.</exception>
    public async Task ResumePrintJobAsync(Guid printerId, CancellationToken cancellationToken)
    {
        await PrintControl(printerId).ResumePrintAsync(cancellationToken);
    }

    /// <exception cref="NotFoundException">The printer has no running session.</exception>
    /// <exception cref="ValidationException">The printer's connector cannot move it.</exception>
    /// <exception cref="ActionUnavailableException">The printer is not ready.</exception>
    public Task HomePrinterAsync(Guid printerId, CancellationToken cancellationToken) =>
        MoveWhenReady(printerId, motion => motion.HomeAsync(cancellationToken));

    /// <exception cref="NotFoundException">The printer has no running session.</exception>
    /// <exception cref="ValidationException">The move is out of bounds, or the printer's connector cannot move it.</exception>
    /// <exception cref="ActionUnavailableException">The printer is not ready.</exception>
    public Task MovePrinterAsync(Guid printerId, MotionAxis axis, double distanceMm, CancellationToken cancellationToken) =>
        MotionRules.IsAllowed(axis, distanceMm)
            ? MoveWhenReady(printerId, motion => motion.MoveAsync(axis, distanceMm, cancellationToken))
            : throw new ValidationException("distanceMm", "This move is not allowed.");

    /// <exception cref="NotFoundException">The printer has no running session.</exception>
    /// <exception cref="ValidationException">
    /// The length is not allowed, the nozzle cannot extrude, or the printer's connector cannot move filament.
    /// </exception>
    /// <exception cref="ActionUnavailableException">
    /// The printer's state does not allow it now, or the nozzle is not the active one or not hot enough.
    /// </exception>
    public async Task ExtrudeFilamentAsync(Guid printerId, string sensorId, int distanceMm, CancellationToken cancellationToken)
    {
        if (!ExtrusionRules.IsAllowed(distanceMm))
        {
            throw new ValidationException("distanceMm", "This length is not allowed.");
        }

        if (!_sessions.TryGetValue(printerId, out var printer))
        {
            throw new NotFoundException("The printer is not connected.");
        }

        var control = printer.Session as IExtrusionControl
            ?? throw new ValidationException("printerId", "This printer's connector cannot extrude or retract filament.");
        await printer.State.SubmitExtrusion(sensorId, () => control.ExtrudeAsync(sensorId, distanceMm, cancellationToken));
    }

    /// <exception cref="NotFoundException">The printer has no running session.</exception>
    /// <exception cref="ValidationException">
    /// The type or colour is not allowed, the slot cannot be changed, or the printer's connector cannot set filament.
    /// </exception>
    /// <exception cref="ActionUnavailableException">The printer's state does not allow it now.</exception>
    /// <exception cref="ConflictException">The slot no longer holds what the user saw.</exception>
    public async Task EditFilamentAsync(Guid printerId, FilamentEdit edit, CancellationToken cancellationToken)
    {
        if (!PrinterActionRules.IsColor(edit.Color))
        {
            throw new ValidationException("color", "This is not a colour.");
        }

        if (!_sessions.TryGetValue(printerId, out var printer))
        {
            throw new NotFoundException("The printer is not connected.");
        }

        var editor = printer.Session as IFilamentEditor
            ?? throw new ValidationException("printerId", "This printer's connector cannot set filament.");
        if ((edit.Type ?? edit.ExpectedType) is null)
        {
            throw new ValidationException("type", "Choose a filament type.");
        }

        if (edit.Type is { } type
            && !(_registry.TryGet(printer.Profile.ConnectorId, out var connector) && connector.Descriptor.FilamentTypes.Contains(type)))
        {
            throw new ValidationException("type", "This filament type cannot be set on this printer.");
        }

        await printer.State.SubmitFilamentEdit(edit, () => editor.EditFilamentAsync(edit, cancellationToken));
    }

    private Task MoveWhenReady(Guid printerId, Func<IMotionControl, Task> send)
    {
        if (!_sessions.TryGetValue(printerId, out var printer))
        {
            throw new NotFoundException("The printer is not connected.");
        }

        var motion = printer.Session as IMotionControl
            ?? throw new ValidationException("printerId", "This printer's connector cannot move the printer.");
        return printer.State.SubmitMotion(() => send(motion));
    }

    /// <exception cref="NotFoundException">The printer has no running session.</exception>
    /// <exception cref="ValidationException">
    /// The heater cannot be set or not that high, or the printer's connector cannot set temperatures.
    /// </exception>
    /// <exception cref="ActionUnavailableException">The printer's state does not allow it now.</exception>
    public async Task SetTemperatureAsync(Guid printerId, string sensorId, int celsius, CancellationToken cancellationToken)
    {
        if (!_sessions.TryGetValue(printerId, out var printer))
        {
            throw new NotFoundException("The printer is not connected.");
        }

        var control = printer.Session as ITemperatureControl
            ?? throw new ValidationException("printerId", "This printer's connector cannot set temperatures.");
        await printer.State.SubmitTemperature(sensorId, celsius, () => control.SetTemperatureAsync(sensorId, celsius, cancellationToken));
    }

    /// <exception cref="NotFoundException">The printer has no running session.</exception>
    /// <exception cref="ValidationException">The printer's connector remembers no identity, or waits for another one.</exception>
    public async Task TrustPrinterIdentityAsync(Guid printerId, string identity, CancellationToken cancellationToken)
    {
        await RequireCapability<IPrinterIdentityTrust>(printerId, "identity", "This printer's connector has nothing to trust.")
            .TrustIdentityAsync(identity, cancellationToken);
    }

    /// <summary>
    /// Sends a command the user typed to the printer. The command is checked here again, whatever the client did, because
    /// it is the one thing that reaches a printer unchanged. It is written to the console first, so what the printer
    /// answers reads as a reply.
    /// </summary>
    /// <exception cref="ValidationException">The command is not one line of plain text, or the printer cannot take commands.</exception>
    /// <exception cref="NotFoundException">The printer has no running session.</exception>
    public async Task SendConsoleCommandAsync(Guid printerId, string command, CancellationToken cancellationToken)
    {
        if (!ConsoleCommandRules.TryNormalize(command, out var normalized, out var error))
        {
            throw new ValidationException("command", error!);
        }

        if (!_sessions.TryGetValue(printerId, out var session))
        {
            throw new NotFoundException("The printer is not connected.");
        }

        if (session.Session is not IConsoleInput input)
        {
            throw new ValidationException("command", "This printer's connector cannot send commands.");
        }

        _logger.LogInformation("Sending console command {CommandName} to printer {PrinterId}",
            ConsoleCommandName.ForLog(normalized), printerId);
        _console?.Echo(printerId, $"> {normalized}");
        await input.SendCommandAsync(normalized, cancellationToken);
    }

    /// <summary>
    /// Replaces what users set about the printers' actions, by printer. A printer that is not listed has nothing set.
    /// The actions users wrote are offered only by printers whose connector takes console commands or runs them itself
    /// (<see cref="IUserActions"/>), and only those <see cref="UserPrinterActionRules"/> accepts; a change
    /// <see cref="PrinterActionOverrideRules"/> refuses is skipped, unless only its list of states is empty: that action
    /// runs in no state. Raises <see cref="ActionsChanged"/> for each running
    /// printer whose settings differ from the ones it had.
    /// </summary>
    public void SetActionSettings(IReadOnlyDictionary<Guid, PrinterActionSettings> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var snapshot = settings.ToDictionary(pair => pair.Key,
            pair => JsonSerializer.Deserialize<PrinterActionSettings>(Json(pair.Value), ProtocolJson.Options)!);
        IReadOnlyDictionary<Guid, PrinterActionSettings> before;
        lock (_dispatch)
        {
            before = _actionSettings;
            _actionSettings = snapshot;
        }

        // Clients hear of a saved change before it reaches the agent, so what they read then can still be the old list.
        foreach (var printerId in _sessions.Keys)
        {
            if (!IsSame(before.GetValueOrDefault(printerId), snapshot.GetValueOrDefault(printerId)))
            {
                ActionsChanged?.Invoke(new PrinterActionsChanged(printerId));
            }
        }

        // The backend pushes settings when the agent connects, and a report sent before it was there is lost: the first
        // push sends the lists again. Later pushes follow saved changes, which do not change the connectors' lists.
        if (Interlocked.Exchange(ref _settingsPushed, 1) == 0)
        {
            ReportActionsAgain();
        }
    }

    /// <summary>Raises <see cref="ActionsOffered"/> for every online printer again, also when its actions did not change.</summary>
    public void ReportActionsAgain()
    {
        foreach (var (printerId, running) in _sessions)
        {
            // Kept until the list is sent, which can be later when the printer is offline or does not answer now. A
            // report that replaces it meanwhile is raised after this, so it needs no mark.
            if (_offeredActions.TryGetValue(printerId, out var last))
            {
                _offeredActions.TryUpdate(printerId, last with { SendAgain = true }, last);
            }

            // The session can end meanwhile, and its Cts is then disposed; its token still works.
            ReportActions(printerId, running.Session as IPrinterActions, running.State, cameOnline: true, running.Stopping);
        }
    }

    /// <summary>
    /// The actions the printer offers now: its connector's, then the ones users wrote, as users changed and ordered
    /// them. Empty when it has none.
    /// </summary>
    /// <exception cref="NotFoundException">The printer has no running session.</exception>
    public async Task<IReadOnlyList<PrinterActionDescriptor>> GetActionsAsync(Guid printerId, CancellationToken cancellationToken) =>
        (await GetActionsReplyAsync(printerId, cancellationToken)).Actions;

    internal async Task<PrinterActionsReply> GetActionsReplyAsync(Guid printerId, CancellationToken cancellationToken)
    {
        if (!_sessions.TryGetValue(printerId, out var printer))
        {
            throw new NotFoundException("The printer is not connected.");
        }

        bool Complete() => printer.State.IsOnline && printer.Session is IPrinterActions { IsActionListComplete: true };

        var complete = Complete();
        var (generation, offered) = await LookupActionsAsync(printer, null, cancellationToken);
        lock (_dispatch)
        {
            CheckSession(printer, generation);
            var actions = Resolve(printer, offered).Select(a => a.Descriptor).ToList();
            return new PrinterActionsReply(actions)
            {
                IsComplete = complete && Complete()
                    && actions.Select(a => a.Id).ToHashSet(StringComparer.Ordinal).IsSupersetOf(offered.Select(a => a.Id)),
            };
        }
    }

    private sealed record EffectiveAction(PrinterActionDescriptor Descriptor, PrinterActionDescriptor? Original, UserPrinterAction? User, string? Target);

    private IEnumerable<EffectiveAction> Resolve(RunningPrinter printer, IReadOnlyList<PrinterActionDescriptor> offered)
    {
        var id = printer.Profile.PrinterId;
        var users = UserActionsOf(id, printer).ToLookup(a => UserPrinterActionRules.ActionIdOf(a.Id), StringComparer.Ordinal);
        var originals = offered.Where(a => !a.Id.StartsWith(UserPrinterActionRules.IdPrefix, StringComparison.Ordinal))
            .ToLookup(a => a.Id, StringComparer.Ordinal);
        var actions = originals.Where(g => g.Count() == 1).Select(g => g.Single())
            .Concat(users.Where(g => g.Count() == 1).Select(g => UserPrinterActionRules.ToDescriptor(g.Single()))).ToArray();
        foreach (var action in PrinterActionOverrideRules.Arrange(actions, OverridesOf(id), OrderOf(id)))
        {
            var user = users[action.Id].SingleOrDefault();
            var verifiable = action.Source != PrinterActionSource.Discovered
                || printer.Session is IVerifiedPrinterActions { IsActionListComplete: true } && !string.IsNullOrWhiteSpace(action.Revision);
            var target = (printer.Session as IPrinterActionTarget)?.GetActionTarget(action.Id);
            verifiable &= printer.Session is not IPrinterActionTarget || !string.IsNullOrWhiteSpace(target);
            var revision = verifiable ? ActionConfirmation.Fingerprint(printer.Profile, printer.TargetKeys, target, action, user) : null;
            yield return new EffectiveAction(action with { ConfirmationRevision = revision }, originals[action.Id].SingleOrDefault(), user, target);
        }
    }

    private static ActionChangedException Changed() =>
        new("The action or printer changed, or could not be verified. Refresh and review the action again.");

    private static async Task<(long? Generation, IReadOnlyList<PrinterActionDescriptor> Offered)> LookupActionsAsync(
        RunningPrinter printer, string? actionId, CancellationToken cancellationToken)
    {
        if (printer.Session is not IPrinterActions actions || actionId?.StartsWith(UserPrinterActionRules.IdPrefix, StringComparison.Ordinal) == true)
        {
            return (null, []);
        }

        var generation = Interlocked.Read(ref printer.State.ActionChanges);
        return (generation, await actions.GetActionsAsync(cancellationToken));
    }

    private void CheckSession(RunningPrinter printer, long? generation)
    {
        if (printer.State.Retiring || !ReferenceEquals(printer, _sessions.GetValueOrDefault(printer.Profile.PrinterId))
            || (generation.HasValue && generation != Interlocked.Read(ref printer.State.ActionChanges)))
        {
            throw Changed();
        }
    }

    /// <summary>
    /// Runs one of the printer's actions, after checking it against the action as it is listed now, with what users
    /// changed about it: the user may run
    /// one that dangerous, the values are the declared ones within their limits, and the printer is in one of the
    /// action's states. Each separately submitted line must still be allowed.
    /// An action a user wrote is filled in by <see cref="UserPrinterActionRules.Render"/> and handed to the session whole
    /// (<see cref="IUserActions"/>), or sent line by line through the printer's console.
    /// </summary>
    /// <param name="printerId">The printer.</param>
    /// <param name="run">The action and its values.</param>
    /// <param name="maxDanger">The most dangerous action the user may run.</param>
    /// <param name="cancellationToken">Cancels the run, also between two lines of a user's action.</param>
    /// <param name="onSending">Called with the action once it passed every check, just before it is sent.</param>
    /// <returns>The action that ran.</returns>
    /// <exception cref="NotFoundException">The printer has no running session, or no such action.</exception>
    /// <exception cref="ForbiddenException">The action is more dangerous than <paramref name="maxDanger"/>.</exception>
    /// <exception cref="ValidationException">The printer's connector has no actions and cannot run ones users wrote, or the values do not fit the action.</exception>
    /// <exception cref="ActionUnavailableException">The printer is not in one of the action's states.</exception>
    /// <exception cref="ActionChangedException">The confirmed definition or target cannot be verified.</exception>
    public async Task<PrinterActionDescriptor> RunActionAsync(
        Guid printerId,
        PrinterActionRun run,
        PrinterActionDanger maxDanger,
        CancellationToken cancellationToken,
        Action<PrinterActionDescriptor>? onSending = null)
    {
        if (!_sessions.TryGetValue(printerId, out var printer))
        {
            throw new NotFoundException("The printer is not connected.");
        }

        run = run with { Arguments = new Dictionary<string, string>(run.Arguments, StringComparer.Ordinal) };
        var (generation, offered) = await LookupActionsAsync(printer, run.ActionId, cancellationToken);
        Task sent;
        PrinterActionDescriptor action;
        lock (_dispatch)
        {
            CheckSession(printer, generation);
            if (printer.Session is not IPrinterActions && !TakesUserActions(printer.Session))
            {
                throw new ValidationException("actionId", "This printer's connector has no actions.");
            }

            var resolved = Resolve(printer, offered).FirstOrDefault(a => a.Descriptor.Id == run.ActionId);
            if (resolved is null)
            {
                throw run.ConfirmedRevision is null
                    ? new NotFoundException("The printer has no such action. Reload its actions and try again.")
                    : Changed();
            }

            action = resolved.Descriptor;
            if (run.ConfirmedRevision is not null && run.ConfirmedRevision != action.ConfirmationRevision)
            {
                throw Changed();
            }

            ValidateRun(action, run, maxDanger, printer.State.Current);
            if (!PrinterActionRules.IsConfirmationRevision(run.ConfirmedRevision))
            {
                throw Changed();
            }

            cancellationToken.ThrowIfCancellationRequested();
            var settings = _actionSettings;
            onSending?.Invoke(action);
            CheckSession(printer, generation);
            if (settings != _actionSettings && Resolve(printer, offered).FirstOrDefault(a => a.Descriptor.Id == run.ActionId)
                ?.Descriptor.ConfirmationRevision != run.ConfirmedRevision)
            {
                throw Changed();
            }

            Task Submit() => StartActionAsync(printer, resolved, run, maxDanger, cancellationToken);

            sent = printer.Session is IPrinterActionTarget target
                ? target.DispatchAsync(run.ActionId, resolved.Target!, Submit)
                : Submit();
        }

        try
        {
            await sent;
        }
        catch (Exception ex) when (ex is not AppException)
        {
            // The exception itself is not logged: its message can hold values the user typed or lines of a script.
            _logger.LogWarning("Action {ActionId} was not confirmed by printer {PrinterId}: {ErrorType} {StackTrace}",
                action.Id, printerId, ex.GetType().FullName, ex.StackTrace);
            throw new UnconfirmedCommandException("The action may have run. Check the printer before issuing another command.");
        }

        return action;
    }

    private static void ValidateRun(PrinterActionDescriptor action, PrinterActionRun run, PrinterActionDanger maxDanger, UniversalPrinterState state)
    {
        if (action.Danger > maxDanger)
        {
            throw new ForbiddenException($"You may not run {action.Name}: it needs permission to send commands to the printer.");
        }

        var errors = PrinterActionRules.Validate(action, run);
        if (errors.Count > 0)
        {
            throw new ValidationException(errors);
        }

        if (action.AvailableStates.Count == 0)
        {
            throw new ActionUnavailableException($"{action.Name} is not set up: choose the printer states in which it may run.");
        }

        if (!action.AvailableStates.Contains(state))
        {
            throw new ActionUnavailableException($"{action.Name} cannot run now: the printer is {state}.");
        }
    }

    private static bool TakesUserActions(IPrinterSession session) => session is IUserActions or IConsoleInput;

    private Task StartActionAsync(RunningPrinter printer, EffectiveAction action, PrinterActionRun run,
        PrinterActionDanger maxDanger, CancellationToken cancellationToken)
    {
        if (action.User is { } definition)
        {
            var lines = UserPrinterActionRules.Render(definition, run.Arguments);
            if (printer.Session is IUserActions whole)
            {
                return printer.State.Submit(action.Descriptor, run, maxDanger, () => whole.RunGcodeAsync(lines, cancellationToken));
            }

            var send = ((IConsoleInput)printer.Session).PrepareActionLineSender();
            var commands = lines.Select<string, Func<CancellationToken, Task>>(line => ct => send(line, ct));
            return RunCommandsAsync(printer, action.Descriptor, run, maxDanger, commands.ToList(), cancellationToken);
        }

        if (printer.Session is IVerifiedPrinterActions verified)
        {
            return printer.State.Submit(action.Descriptor, run, maxDanger,
                () => verified.RunVerifiedActionAsync(action.Original!, run, cancellationToken));
        }

        if (printer.Session is IMultiCommandPrinterActions multiple)
        {
            var commands = multiple.PrepareCommands(run).ToList();
            return RunCommandsAsync(printer, action.Descriptor, run, maxDanger, commands, cancellationToken);
        }

        return printer.State.Submit(action.Descriptor, run, maxDanger,
            () => ((IPrinterActions)printer.Session).RunActionAsync(run, cancellationToken));
    }

    private async Task RunCommandsAsync(RunningPrinter printer, PrinterActionDescriptor action, PrinterActionRun run, PrinterActionDanger maxDanger,
        List<Func<CancellationToken, Task>> commands, CancellationToken cancellationToken)
    {
        if (commands.Count == 0)
        {
            throw Changed();
        }

        // The caller holds both the agent and connector guards for the first submission only.
        await printer.State.Submit(action, run, maxDanger, () => commands[0](cancellationToken));
        for (var i = 1; i < commands.Count; i++)
        {
            try
            {
                var (generation, offered) = await LookupActionsAsync(printer, run.ActionId, cancellationToken);
                Task sent;
                lock (_dispatch)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    CheckSession(printer, generation);
                    var current = Resolve(printer, offered).FirstOrDefault(a => a.Descriptor.Id == run.ActionId);
                    if (current is null || current.Descriptor.ConfirmationRevision != run.ConfirmedRevision)
                    {
                        throw Changed();
                    }

                    var command = commands[i];
                    Task Submit() => printer.State.Submit(current.Descriptor, run, maxDanger, () => command(cancellationToken));
                    sent = printer.Session is IPrinterActionTarget target
                        ? target.DispatchAsync(run.ActionId, current.Target!, Submit)
                        : Submit();
                }

                await sent;
            }
            catch (Exception ex)
            {
                // The built-in connectors log the cause of an unconfirmed command themselves.
                if (ex is not UnconfirmedCommandException)
                {
                    // The exception itself is not logged: its message can hold values the user typed or lines of a script.
                    _logger.LogWarning("Action {ActionId} was only partly confirmed by printer {PrinterId}: {ErrorType} {StackTrace}",
                        action.Id, printer.Profile.PrinterId, ex.GetType().FullName, ex.StackTrace);
                }

                throw new UnconfirmedCommandException("Only part of this action was confirmed. Check the printer before issuing another command.");
            }
        }
    }

    // The changes the backend pushed for the printer that pass the rules, also those left with no states.
    private List<PrinterActionOverride> OverridesOf(Guid printerId)
    {
        if (!_actionSettings.TryGetValue(printerId, out var settings))
        {
            return [];
        }

        return settings.Overrides.Where(o =>
        {
            // No states are left when this agent knows none of the chosen ones. The change still applies, so the action
            // runs in no state; without it, the action would run in the connector's.
            var checkedChange = o.AvailableStates is { Count: 0 } ? o with { AvailableStates = null } : o;
            if (PrinterActionOverrideRules.Validate(checkedChange).Count == 0)
            {
                return true;
            }

            _logger.LogWarning("Skipping a change of an action of printer {PrinterId}: it breaks the rules for a change", printerId);
            return false;
        }).ToList();
    }

    private IReadOnlyList<string> OrderOf(Guid printerId) =>
        _actionSettings.TryGetValue(printerId, out var settings) && PrinterActionOverrideRules.ValidateOrder(settings.Order).Count == 0
            ? settings.Order
            : [];

    // What the backend pushed for the printer, if its connector can run them and they pass the rules.
    private IEnumerable<UserPrinterAction> UserActionsOf(Guid printerId, RunningPrinter printer)
    {
        if (!TakesUserActions(printer.Session) || !_actionSettings.TryGetValue(printerId, out var settings))
        {
            return [];
        }

        return settings.UserActions.Where(a =>
        {
            if (UserPrinterActionRules.Validate(a).Count == 0)
            {
                return true;
            }

            _logger.LogWarning("Skipping action {ActionId} of printer {PrinterId}: it breaks the rules for a user's action", a.Id, printerId);
            return false;
        });
    }

    /// <summary>
    /// What starting a file involves, from a connector that offers start choices (<see cref="IPrintStartOptions"/>);
    /// null when it offers none.
    /// </summary>
    /// <exception cref="NotFoundException">The printer has no running session.</exception>
    /// <exception cref="ValidationException">The printer's connector cannot start prints.</exception>
    public async Task<PrintStartPlan?> GetPrintStartPlanAsync(Guid printerId, string fileName, CancellationToken cancellationToken)
    {
        if (PrintSession(printerId) is not IPrintStartOptions options)
        {
            return null;
        }

        var plan = await options.GetStartPlanAsync(fileName, cancellationToken);

        // Kept for the start that usually follows, which takes the started plate's picture from it.
        _plans[printerId] = plan;
        return plan;
    }

    /// <summary>
    /// Starts a file. The user's <paramref name="choices"/> go to a connector that offers start choices; any other
    /// starts the file as it always does. Unlike the other print commands, a start that cannot be sent fails: the user
    /// just confirmed it, and silence would read as a print that started. So does a start with chosen spools that the
    /// session cannot apply: it would print from others.
    /// </summary>
    /// <exception cref="NotFoundException">The printer has no running session.</exception>
    /// <exception cref="ValidationException">The printer's connector cannot start prints, or not from chosen spools.</exception>
    public async Task StartPrintJobAsync(Guid printerId, string fileName, PrintStartChoices? choices, CancellationToken cancellationToken)
    {
        var session = PrintSession(printerId);
        if (choices is not null && session is IPrintStartOptions options)
        {
            await options.StartPrintAsync(fileName, choices, cancellationToken);
        }
        else if (choices?.Spools is not null)
        {
            throw new ValidationException("spools", "This printer's connection cannot print from chosen spools. Nothing was started.");
        }
        else
        {
            await ((IPrintControl)session).StartPrintAsync(fileName, cancellationToken);
        }

        await RememberJobPictureAsync(printerId, fileName, choices, cancellationToken);
    }

    /// <summary>
    /// The picture of the print OctaGrid last started on the printer, when <paramref name="name"/> is that file's
    /// name or the job name the printer reports for it; null otherwise.
    /// </summary>
    public Task<PrintThumbnail?> GetJobPictureAsync(Guid printerId, string name, CancellationToken cancellationToken) =>
        GetJobPictureAsync(printerId, name, keptSince: null, cancellationToken);

    /// <summary>As <see cref="GetJobPictureAsync(Guid, string, CancellationToken)"/>, kept at or after <paramref name="keptSince"/>.</summary>
    public async Task<PrintThumbnail?> GetJobPictureAsync(Guid printerId, string name, DateTimeOffset? keptSince, CancellationToken cancellationToken) =>
        _fileCache is null ? null : await _fileCache.Jobs.FindAsync(printerId, name, keptSince, cancellationToken);

    // Keeps the started plate's picture, from the plan the start dialog showed, or the file's own thumbnail. The
    // print has started by now, so nothing here may fail the start: a missing picture only means the card asks the
    // printer, as before.
    private async Task RememberJobPictureAsync(Guid printerId, string fileName, PrintStartChoices? choices, CancellationToken cancellationToken)
    {
        _plans.TryRemove(printerId, out var plan);
        if (_fileCache is null)
        {
            return;
        }

        try
        {
            var plate = plan is not null && string.Equals(plan.FileName, fileName, StringComparison.Ordinal)
                ? choices?.Plate is { } number
                    ? plan.Plates.FirstOrDefault(p => p.Number == number)
                    : plan.Plates.Count == 1 ? plan.Plates[0] : null
                : null;
            var picture = plate?.Thumbnail ?? await GetThumbnailAsync(printerId, fileName, cancellationToken);
            if (picture is not null)
            {
                await _fileCache.Jobs.RememberAsync(printerId, fileName, picture, cancellationToken);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not keep the picture of '{FileName}' started on printer {PrinterId}", fileName, printerId);
        }
    }

    // The session of a printer that can start prints, or why it cannot.
    private IPrinterSession PrintSession(Guid printerId)
    {
        if (!_sessions.TryGetValue(printerId, out var session))
        {
            throw new NotFoundException("The printer is not connected.");
        }

        return session.Session is IPrintControl
            ? session.Session
            : throw new ValidationException("fileName", "This printer's connector cannot start prints.");
    }

    /// <exception cref="NotFoundException">The printer has no running session.</exception>
    /// <exception cref="ValidationException">The printer's connector cannot control prints.</exception>
    public async Task StopPrintJobAsync(Guid printerId, CancellationToken cancellationToken)
    {
        await PrintControl(printerId).StopPrintAsync(cancellationToken);
    }

    /// <summary>
    /// The file on the printer that an upload under this name replaces; null when there is none.
    /// </summary>
    /// <exception cref="NotFoundException">The printer has no running session.</exception>
    /// <exception cref="ValidationException">The printer's connector has no file storage.</exception>
    public Task<PrintMetadata?> FindFileAsync(Guid printerId, string fileName, CancellationToken cancellationToken) =>
        FileStorage(printerId).FindFileAsync(fileName, cancellationToken);

    /// <summary>
    /// Sends a file to the printer's storage. Like a start, an upload that cannot be sent fails: the user waits for it,
    /// and silence would read as a file that arrived.
    /// </summary>
    /// <exception cref="NotFoundException">The printer has no running session.</exception>
    /// <exception cref="ValidationException">The printer's connector has no file storage.</exception>
    /// <exception cref="FileExistsException">The printer has the file already and <paramref name="overwrite"/> is false.</exception>
    public async Task UploadFileAsync(Guid printerId, Stream stream, string fileName, bool overwrite, CancellationToken cancellationToken)
    {
        var files = FileStorage(printerId);
        if (!overwrite && await files.FindFileAsync(fileName, cancellationToken) is { } existing)
        {
            throw FileExistsException.Named(existing.FileName);
        }

        try
        {
            await files.UploadFileAsync(stream, fileName, cancellationToken);
        }
        finally
        {
            // An upload that failed or was cancelled may have replaced the file too.
            if (_plans.TryGetValue(printerId, out var plan) && string.Equals(plan.FileName, fileName, StringComparison.OrdinalIgnoreCase))
            {
                _plans.TryRemove(KeyValuePair.Create(printerId, plan));
            }

            if (_fileCache is not null)
            {
                await _fileCache.ForgetAsync(printerId, fileName);
            }
        }
    }

    private IFileStorage FileStorage(Guid printerId) =>
        RequireCapability<IFileStorage>(printerId, "fileName", "This printer's connector cannot store files.");

    /// <summary>
    /// Two profiles are the same when they would produce the same session. Settings are compared by
    /// content: profiles are rebuilt from the database on every refresh, so reference equality would
    /// restart every session each time.
    /// </summary>
    private static bool ProfilesEqual(PrinterProfile a, PrinterProfile b) =>
        a.PrinterId == b.PrinterId
        && string.Equals(a.ConnectorId, b.ConnectorId, StringComparison.OrdinalIgnoreCase)
        && a.Settings.Count == b.Settings.Count
        && a.Settings.All(kv => b.Settings.TryGetValue(kv.Key, out var other) && other == kv.Value);

    private IPrintControl PrintControl(Guid printerId) =>
        RequireCapability<IPrintControl>(printerId, "printerId", "This printer's connector cannot control prints.");

    /// <summary>
    /// For a command: one that cannot reach the printer fails, because a reply without an error tells the user the
    /// printer did it.
    /// </summary>
    private T RequireCapability<T>(Guid printerId, string field, string unsupported)
        where T : class
    {
        if (!_sessions.TryGetValue(printerId, out var session))
        {
            throw new NotFoundException("The printer is not connected.");
        }

        return session.Session as T ?? throw new ValidationException(field, unsupported);
    }

    private bool TryGetCapability<T>(Guid printerId, string operation, out T capability)
        where T : class
    {
        if (!_sessions.TryGetValue(printerId, out var session))
        {
            _logger.LogWarning("Cannot {Operation}: no active session for printer {PrinterId}", operation, printerId);
            capability = null!;
            return false;
        }

        if (session.Session is not T supported)
        {
            _logger.LogWarning("Cannot {Operation}: the connector for printer {PrinterId} does not support it", operation, printerId);
            capability = null!;
            return false;
        }

        capability = supported;
        return true;
    }

    private void StartSession(PrinterProfile profile)
    {
        if (_stopping)
        {
            return;
        }

        // A printer whose connector is missing must not stop the other printers from starting.
        if (!_registry.TryGet(profile.ConnectorId, out var connector))
        {
            _logger.LogError("Cannot start printer {PrinterId}: connector '{ConnectorId}' is not available",
                profile.PrinterId, profile.ConnectorId);
            return;
        }

        // Nor must a connector that fails to create or set up its session.
        try
        {
            StartSession(profile, connector);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Cannot start printer {PrinterId}: connector '{ConnectorId}' failed to start its session",
                profile.PrinterId, profile.ConnectorId);

            // After a failed restart, clients would otherwise keep the state of the previous session.
            _telemetry.Send(new PrinterTelemetry(profile.PrinterId));
        }
    }

    private void StartSession(PrinterProfile profile, IConnector connector)
    {
        _logger.LogInformation("Starting session for printer {PrinterId} ({ConnectorId})",
            profile.PrinterId, connector.Descriptor.Id);

        var context = new ConnectorContext(
            _loggerFactory.CreateLogger($"Connector.{connector.Descriptor.Id}"),
            ConnectorContext.FolderOf(_dataRoot, connector.Descriptor.Id, profile.PrinterId));

        // Read before the session runs: a failure later would leave it running without anyone to stop it.
        var targetKeys = ActionConfirmation.TargetKeys(connector.Descriptor.Settings);

        // An extension's nullable annotations are not enforced.
        var session = connector.CreateSession(profile, context)
            ?? throw new InvalidOperationException("The connector returned no session.");

        var state = new LastState();
        var cts = new CancellationTokenSource();
        var actions = session as IPrinterActions;
        var sink = new StateKeepingSink(_telemetry, state, () => ReportActions(profile.PrinterId, actions, state, cameOnline: true, cts.Token));
        void onActionsChanged(object? _1, EventArgs _2)
        {
            Interlocked.Increment(ref state.ActionChanges);
            ActionsChanged?.Invoke(new PrinterActionsChanged(profile.PrinterId));
            ReportActions(profile.PrinterId, actions, state, cameOnline: false, cts.Token);
        }

        try
        {
            // Before the session runs, so its first lines are not lost.
            if (_console is not null && session is IConsoleOutput consoleOutput)
            {
                consoleOutput.SetConsoleSink(new SessionConsoleSink(_console.CreateSink(profile.PrinterId), state));
            }

            actions?.ActionsChanged += onActionsChanged;
        }
        catch
        {
            state.Abandon();
            _ = Task.Run(() => DisposeSessionAsync(profile.PrinterId, session));
            throw;
        }

        // Until the connector reports, clients would otherwise keep the previous session's state (or none).
        // The connector replaces this with Offline if its attempt fails.
        _telemetry.Send(new PrinterTelemetry(profile.PrinterId) { State = UniversalPrinterState.Connecting });

        var task = Task.Run(async () =>
        {
            try
            {
                await session.RunAsync(sink, cts.Token);
            }
            catch (OperationCanceledException)
            {
                _logger.LogDebug("Session loop cancelled for printer {PrinterId}", profile.PrinterId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unhandled fault in printer worker for printer {PrinterId} ({ConnectorId})",
                    profile.PrinterId, profile.ConnectorId);
            }
        });

        var camera = session is ICameraSource source ? new CameraFeed(source, _time, _logger, cts.Token) : null;
        var snapshot = profile with { Settings = new Dictionary<string, string>(profile.Settings) };
        _sessions[profile.PrinterId] = new RunningPrinter(snapshot, targetKeys, session, cts, cts.Token, task, state, camera, () =>
        {
            actions?.ActionsChanged -= onActionsChanged;
        });
    }

    /// <summary>
    /// Raised with the ids of a printer's connector actions when it comes online and when its connector says they
    /// changed, only when they differ from the ids raised last for it, and for every printer again after the first
    /// <see cref="SetActionSettings"/> and on <see cref="ReportActionsAgain"/>. Raised on a thread pool thread.
    /// </summary>
    public event Action<PrinterActionsOffered>? ActionsOffered;

    /// <summary>
    /// Raised each time a printer's connector says its actions changed, also when only a toggle did, and when what users
    /// set about them changed. Raised on the thread of whoever changed them, so handlers must return quickly.
    /// </summary>
    public event Action<PrinterActionsChanged>? ActionsChanged;

    // The records hold lists, which they compare by reference.
    private static bool IsSame(PrinterActionSettings? a, PrinterActionSettings? b) => Json(a) == Json(b);

    private static string Json(PrinterActionSettings? settings) =>
        JsonSerializer.Serialize(settings ?? new PrinterActionSettings(), ProtocolJson.Options);

    private void ReportActions(Guid printerId, IPrinterActions? actions, LastState state, bool cameOnline, CancellationToken cancellationToken)
    {
        if (actions is not null && ActionsOffered is not null)
        {
            _ = ReportActionsAsync(printerId, actions, state, cameOnline, cancellationToken);
        }
    }

    private async Task ReportActionsAsync(Guid printerId, IPrinterActions actions, LastState state, bool cameOnline, CancellationToken cancellationToken)
    {
        // One report at a time per printer, so a list read earlier is never sent after one read later.
        var gate = _reportGates.GetOrAdd(printerId, _ => new SemaphoreSlim(1, 1));
        try
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                // Only a connected printer is known to list all its actions.
                var generation = Interlocked.Read(ref state.ActionChanges);
                if (!state.IsOnline || !actions.IsActionListComplete)
                {
                    return;
                }

                var ids = (await actions.GetActionsAsync(cancellationToken))
                    .Select(a => a.Id)
                    .Distinct(StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal)
                    .Take(PrinterActionOverrideRules.MaxOrder)
                    .ToArray();

                // A connector that reads its actions from the printer may not have them yet when the printer comes
                // online; it raises ActionsChanged once it has, and an empty list then counts, also when sent again.
                var last = _offeredActions.GetValueOrDefault(printerId);
                if (cancellationToken.IsCancellationRequested || (cameOnline && ids.Length == 0 && last is not { Ids.Length: 0 })
                    || generation != Interlocked.Read(ref state.ActionChanges)
                    || !actions.IsActionListComplete)
                {
                    return;
                }

                if (last is { SendAgain: false } && last.Ids.SequenceEqual(ids, StringComparer.Ordinal))
                {
                    return;
                }

                _offeredActions[printerId] = new OfferedActions(ids, SendAgain: false);
                ActionsOffered?.Invoke(new PrinterActionsOffered(printerId, ids));
            }
            finally
            {
                gate.Release();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            // Only what is forgotten later depends on it: the next change or connect sends the list again.
            _logger.LogWarning(ex, "Could not read the actions of printer {PrinterId}", printerId);
        }
    }

    private async Task StopSessionAsync(Guid printerId)
    {
        RunningPrinter? session;
        lock (_dispatch)
        {
            _sessions.TryRemove(printerId, out session);
        }

        if (session is not null)
        {
            session.StopWatchingActions();
            _offeredActions.TryRemove(printerId, out _);
            _logger.LogDebug("Stopping session for printer {PrinterId}", printerId);

            // A connector that ignores cancellation, or hangs while it is cancelled or disposed, must not hold up every
            // later change of printers. On its own thread, because a connector may block it.
            var ending = Task.Run(() => EndSessionAsync(printerId, session));
            await ending.WaitAsync(_stopTimeout).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (!ending.IsCompleted)
            {
                _logger.LogWarning("Session for printer {PrinterId} ({ConnectorId}) did not stop within {TimeoutSeconds}s; abandoning it",
                    printerId, session.Profile.ConnectorId, _stopTimeout.TotalSeconds);
                session.State.Abandon();
            }
        }
    }

    // Goes on after the session was abandoned, when nobody waits for it, so it reports every failure itself.
    private async Task EndSessionAsync(Guid printerId, RunningPrinter session)
    {
        try
        {
            session.Cts.Cancel();
        }
        catch (AggregateException ex)
        {
            _logger.LogWarning(ex, "The connector of printer {PrinterId} failed while its session was cancelled", printerId);
        }

        try
        {
            await session.ExecutionTask;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Printer session {PrinterId} faulted while stopping", printerId);
        }

        await DisposeSessionAsync(printerId, session.Session);

        session.Cts.Dispose();
        _logger.LogInformation("Stopped session for printer {PrinterId}", printerId);
    }

    private async Task DisposeSessionAsync(Guid printerId, IPrinterSession session)
    {
        try
        {
            await session.DisposeAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not clean up the session for printer {PrinterId}", printerId);
        }
    }
}
